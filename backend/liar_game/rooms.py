"""Authenticated single-worker rooms. Only the host can read/upload PDF data."""
import asyncio
from contextlib import nullcontext
from dataclasses import dataclass, field
from datetime import date, datetime, timezone
import hashlib
import os
import secrets
import sqlite3
import time
import sys
import json
import subprocess
import tempfile
from pathlib import Path
from threading import Event

from fastapi import APIRouter, Depends, HTTPException, Query, Request, UploadFile
from pydantic import BaseModel, Field
from starlette.concurrency import run_in_threadpool

from lobby import Appearance, LobbyClose, read_account
from progression import RoundReward
from . import app as game

VOTING_SECONDS = 60
GENERATION_WINDOW_SECONDS = 24 * 60 * 60
SERVER_GENERATIONS = 60
HOST_GENERATIONS = 20


def enabled():
    # Recheck credits before renewing. Never switch providers or renew automatically.
    today = datetime.now(timezone.utc).date()
    try:
        end = date.fromisoformat(os.environ['LIAR_FREE_UNTIL'])
        url = os.environ['LIAR_LLM_API_URL']
        return (today <= end and today.replace(day=1) == end.replace(day=1)
                and url == game.GEMMA_ENDPOINT
                and os.getenv('LIAR_LLM_MODEL') == 'gemma-4-E4B-it'
                and all(os.getenv('LIAR_LLM_API_KEY','').partition(':')))
    except (ValueError, KeyError):
        return False


@dataclass
class TeamRound:
    turn: int = 1
    deadline: float | None = None
    choice: int | None = None
    extra: str = 'none'
    requested: bool = False
    extra_lines: list | None = None
    task: asyncio.Task | None = None
    stop: Event = field(default_factory=Event)

    def advance_turn(self, g):
        self.turn = 2
        self.requested = False
        self.deadline = None
        self.extra = 'used'
        g.progress = 1

    def check_timeout(self):
        if self.deadline is not None and self.choice is None and time.monotonic() >= self.deadline:
            self.choice = -1
            self.stop.set()

    def save_reward(self, room, member, g):
        if self.choice is None or self.choice < 0 or member in room['rewards']:
            return
        try:
            room['rewards'][member] = RoundReward(member, 'liar', g.id, 1, '', self.choice == g.liar)
        except (sqlite3.Error, OSError) as exc:
            # The decision is final. A participant's next state poll retries only the missing receipt.
            game.LOGGER.warning("Team credit pending: %s", type(exc).__name__)

    def result(self, g, reward):
        index = self.choice
        fields = reward.fields() if reward else {
            'reward_status': 'ineligible' if index == -1 else 'pending', 'account_xp': 0
        }
        return dict(**fields, timed_out=index == -1, chosen=index,
                    chosen_name=game.NAMES[index] if index >= 0 else '미지목',
                    correct=index == g.liar, liar=g.liar, liar_name=game.NAMES[g.liar],
                    concept=g.concept, liar_concept=g.liar_concept, **g.comparison)

    def snapshot(self, room, uid, g, turn):
        self.check_timeout()
        state = dict(progress=g.progress, done=g.progress == 7, turn=self.turn,
                     preparing=self.requested, extra=self.extra, chat_revision=room['chat_revision'],
                     chat='\n'.join(room['chat']),
                     remaining_ms=max(0, round(((self.deadline or 0) - time.monotonic()) * 1000)))
        if self.turn != turn:
            state['lines'] = self.extra_lines if self.turn == 2 else g.lines
        if self.choice is not None:
            self.save_reward(room, uid, g)
            state['result'] = self.result(g, room['rewards'].get(uid))
        return state


async def generate_extra(g, stop):
    return await run_in_threadpool(game.extra_clues, g, stop)


def replay_round(session, previous, extra):
    """Reuse only approved content, never room membership, progress, votes or rewards."""
    order = list(range(len(game.NAMES)))
    secrets.SystemRandom().shuffle(order)
    if order[previous.liar] == previous.liar:
        other = (previous.liar + 1 + secrets.randbelow(len(order) - 1)) % len(order)
        order[previous.liar], order[other] = order[other], order[previous.liar]

    def reseat(lines):
        return [dict(lines[old], speaker=new) for new, old in enumerate(order)]

    g = game.Round(secrets.token_urlsafe(18), previous.concept, previous.liar_concept,
                   order.index(previous.liar), reseat(previous.lines), previous.comparison.copy(),
                   sources=previous.sources, answer_pattern=previous.answer_pattern)
    session.game = g
    return dict(round_id=g.id, names=game.NAMES, total_turns=len(g.lines), progress=1, lines=g.lines), (
        reseat(extra) if extra else None)


class TeamRequest(game.RoundRequest):
    turn: int = Field(default=1, ge=1, le=2)


class Advance(TeamRequest):
    progress: int = Field(ge=2, le=7)


class Choice(TeamRequest):
    candidate: int = Field(ge=0, lt=6)


class Message(TeamRequest):
    # Only the team chat can be sent before a round id exists.
    round_id: str = ''
    text: str = Field(min_length=1, max_length=120)


class SeatVisit(BaseModel):
    appearance: Appearance | None = None
    session_id: str
    visit: str = Field(default="", max_length=64)


class Join(BaseModel):
    team: bool = False
    visit: str = Field(default="", max_length=64)
    code: str = Field(min_length=10, max_length=10)


def parse_upload(pdf, start=None, end=None, model_select=False):
    if not pdf.filename.lower().endswith('.pdf'):
        raise HTTPException(400, 'PDF 파일이 필요합니다.')
    file = pdf.file
    file.seek(0)
    try:
        args = [sys.executable, '-m', 'liar_game.pdf_worker']
        if model_select:
            args.append('--model-select')
        if start is not None and end is not None:
            args.extend([str(start), str(end)])
        parsed = subprocess.run(args,
                                stdin=file, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                env={'PYTHONUTF8': '1'}, cwd=Path(__file__).resolve().parents[1],
                                timeout=25, check=True)
        result = json.loads(parsed.stdout)
    except (ValueError, subprocess.SubprocessError, OSError):
        raise HTTPException(422, 'PDF를 처리하지 못했습니다. 필요한 페이지만 따로 저장해 주세요.')
    if len(result) == 2:
        raise HTTPException(*result)
    doc, pages, labels = result
    game.SESSIONS[doc['session_id']] = game.Session(pages=pages, concept_labels=labels, first_page=start or 1)
    return doc


def router(transport, verify=None):
    rooms = {}
    cache = {}
    uploads = asyncio.Lock()
    generation = asyncio.Lock()
    attempts = []

    async def player(request: Request):
        if verify:
            return await verify(request)
        token = request.headers.get('authorization', '')
        key = hashlib.sha256(token.encode()).digest()
        if key in cache and cache[key][0] > time.time():
            request.state.nickname, request.state.level, request.state.effects = cache[key][2:]
            return cache[key][1]
        try:
            account = await read_account(token, transport)
        except LobbyClose:
            raise HTTPException(401, '로그인을 다시 확인해 주세요.')
        if len(cache) >= 64:
            cache.clear()
        request.state.effects = (account.equipped_mask, account.shop_fx_mask)
        cache[key] = (min(time.time()+30, account.expires_at), account.user_id, account.nickname,
                      account.level, request.state.effects)
        request.state.nickname, request.state.level = account.nickname, account.level
        return account.user_id

    api = APIRouter(prefix='/v1/liar/api')

    def expire(sid):
        room = rooms.pop(sid, None)
        if room and 'team_round' in room:
            room['team_round'].stop.set()
        game.SESSIONS.pop(sid, None)

    def chat_snapshot(room):
        return dict(chat_revision=room['chat_revision'], chat='\n'.join(room['chat']))

    def access(r, uid, host=False):
        room = rooms.get(r.session_id)
        if not room:
            raise HTTPException(410, '방이 만료됐습니다. PDF를 다시 올려 주세요.')
        if uid not in room['members'] or (host and uid != room['host']):
            raise HTTPException(403, '이 작업을 할 권한이 없습니다.')
        waiting_chat = isinstance(r, Message) and room['team'] and not r.round_id
        if isinstance(r, game.RoundRequest) and not waiting_chat:
            game.active_round(game.get_session(r.session_id), r.round_id)
        return room

    def available_slot(room, seat):
        players = room['players']
        if None not in players:
            raise HTTPException(409, '방장 포함 네 자리가 모두 찼습니다.')
        if seat is None:
            return players.index(None)
        if players[seat - 7] is not None:
            free = ', '.join(str(i) for i, member in enumerate(players, 7) if member is None)
            raise HTTPException(409, f'{seat}번은 이미 사용 중입니다. {free}번 중 빈 의자에 앉아 같은 코드로 참가해 주세요.')
        return seat - 7

    def discard_unused(sid):
        room = rooms.get(sid)
        if not room or not room.get('reserved') or len(room['members']) != 1 or sid in game.SESSIONS:
            return
        delay = room['reserved'] - time.monotonic()
        if delay > 0:
            asyncio.get_running_loop().call_later(delay, discard_unused, sid)
        elif not room.get('uploading'):
            expire(sid)

    def new_room(uid, nickname, level, seat=None, team=False):
        if len(rooms) >= 16:
            raise HTTPException(429, '방이 모두 사용 중입니다. 잠시 후 다시 시도하세요.')
        sid = secrets.token_urlsafe(18)
        code = secrets.token_hex(5).upper()
        while any(room['code'] == code for room in rooms.values()):
            code = secrets.token_hex(5).upper()
        players = [None] * 4
        players[(seat or 7) - 7] = uid
        rooms[sid] = dict(host=uid, members={uid}, players=players, names={uid: nickname}, levels={uid: level}, visits={},
                          code=code, votes={}, seen={}, team=team, looks={}, chat=[], chat_revision=0, sent={},
                          setup=asyncio.Lock())
        if team and seat is None:
            # Visiting the room without sitting down shouldn't hold a slot for an hour.
            rooms[sid]['reserved'] = time.monotonic() + 120
            asyncio.get_running_loop().call_later(120, discard_unused, sid)
        asyncio.get_running_loop().call_later(3600, expire, sid)
        return sid

    @api.post('/team-room')
    async def team_room(request: Request, uid=Depends(player), seat: int | None = Query(None, ge=7, le=10)):
        return reserve_room(request, uid, seat, True)

    @api.post('/room')
    async def open_room(request: Request, uid=Depends(player), seat: int | None = Query(None, ge=7, le=10)):
        return reserve_room(request, uid, seat, False)

    def reserve_room(request, uid, seat, team):
        sid = next((sid for sid, room in rooms.items() if room['host'] == uid
                    and room['team'] == team and 'data' not in room), None)
        if sid is None:
            sid = new_room(uid, getattr(request.state, 'nickname', '방장'), getattr(request.state, 'level', 0), seat, team)
        elif seat is None and rooms[sid].get('reserved'):
            rooms[sid]['reserved'] = time.monotonic() + 120
        elif seat is not None:
            room = rooms[sid]
            room.pop('reserved', None)
            prune_waiting(room)
            players = room['players']
            if players[seat - 7] != uid:
                slot = available_slot(room, seat)
                players[players.index(uid)] = None
                players[slot] = uid
        return dict(session_id=sid, code=rooms[sid]['code'])

    def host_room(sid, uid):
        room = rooms.get(sid)
        if not room:
            raise HTTPException(410, '방이 만료되었습니다. 자리에 다시 앉아 주세요.')
        if room['host'] != uid:
            raise HTTPException(403, '방장만 자료를 올릴 수 있습니다.')
        return room

    def matching_documents(uid, key):
        # Reuse only live rooms owned by this account. No global document store.
        if key is None:
            return
        for sid in reversed(rooms):
            room = rooms[sid]
            if room['host'] == uid and room.get('pdf_key') == key and sid in game.SESSIONS:
                yield room, game.SESSIONS[sid]

    def first_screen(room, sid):
        return (room.get('auto_round') and room['team_round'].turn == 1
                and game.get_session(sid).game.progress == 1)

    @api.post('/upload')
    async def upload(request: Request, start_page: int | None = None, end_page: int | None = None,
                     session_id: str | None = None, model_select: bool = False, uid=Depends(player)):
        if (start_page is None) != (end_page is None):
            raise HTTPException(400, "시작과 끝 쪽을 모두 입력해 주세요.")
        room = host_room(session_id, uid) if session_id is not None else None
        size = request.headers.get('content-length', '')
        if not size.isdecimal() or int(size) > game.MAX_UPLOAD + 65536:
            raise HTTPException(413, '10MB 이하 PDF를 올려 주세요.')
        async with room['setup'] if room and room['team'] else nullcontext():
            if session_id is not None:
                room = host_room(session_id, uid)
            return await accept_upload(request, start_page, end_page, session_id, model_select, uid, room)

    async def accept_upload(request, start_page, end_page, session_id, model_select, uid, room):
        reusable = bool(room and room['team'] and model_select)
        if room and ('data' in room or room.get('starting')) and not (reusable and first_screen(room, session_id)):
            raise HTTPException(409, '이미 시작한 방입니다. 새 방에서 PDF를 선택하세요.')
        if uploads.locked():
            raise HTTPException(429, '자료 처리 중입니다. 잠시 후 다시 시도하세요.')
        if room:
            room['uploading'] = True
            room['uploaded_until'] = 0
        try:
            async with uploads:
                doc, parsed, key = await read_pdf(request, start_page, end_page, model_select, uid, reusable, room)
                sid = session_id or new_room(uid, getattr(request.state, 'nickname', '방장'),
                                              getattr(request.state, 'level', 0))
                room = host_room(sid, uid)
                if 'data' in room or room.get('starting'):
                    if key and key == room.get('pdf_key') and first_screen(room, sid):
                        return room['doc']
                    raise HTTPException(409, '이미 시작한 방입니다. 새 방에서 PDF를 선택하세요.')
                game.SESSIONS[sid] = parsed
                room['uploaded_until'] = time.monotonic() + 12
                room['pdf_key'] = key
                room['doc'] = dict(doc, session_id=sid, code=room['code'])
                return room['doc']
        finally:
            if room:
                room['uploading'] = False

    async def read_pdf(request, start_page, end_page, model_select, uid, reusable, room):
        async def decode(pdf):
            key = None
            if reusable:
                if not pdf.filename.lower().endswith('.pdf'):
                    raise HTTPException(400, 'PDF 파일이 필요합니다.')
                await pdf.seek(0)
                digest = await run_in_threadpool(hashlib.file_digest, pdf.file, 'sha256')
                key = (digest.digest(), start_page, end_page)
                if 'data' in room and room.get('pdf_key') != key:
                    raise HTTPException(409, '이미 시작한 방입니다. 새 방에서 PDF를 선택하세요.')
                for prior, parsed in matching_documents(uid, key):
                    # Parsed pages are read-only. Preparing and game belong to this session.
                    return prior['doc'], game.Session(pages=parsed.pages, first_page=parsed.first_page), key
            doc = await run_in_threadpool(parse_upload, pdf, start_page, end_page, model_select)
            return doc, game.SESSIONS.pop(doc['session_id']), key

        if request.headers.get('content-type', '').split(';')[0].strip() == 'application/pdf':
            with tempfile.TemporaryFile() as file:
                async for chunk in request.stream():
                    if file.tell() + len(chunk) > game.MAX_UPLOAD:
                        raise HTTPException(413, '10MB 이하 PDF를 올려 주세요.')
                    file.write(chunk)
                return await decode(UploadFile(file, filename='study.pdf'))
        else:
            async with request.form(max_files=1, max_fields=0) as form:
                if not getattr(form.get('pdf'), 'filename', None):
                    raise HTTPException(400, 'PDF 파일이 필요합니다.')
                return await decode(form['pdf'])

    def release_guest(room, uid):
        room['members'].remove(uid)
        room['players'][room['players'].index(uid)] = None
        room['names'].pop(uid, None)
        room['levels'].pop(uid, None)
        room['looks'].pop(uid, None)
        room['visits'].pop(uid, None)
        room['seen'].pop(uid, None)

    def prune_waiting(room):
        for member, seen in list(room['seen'].items()):
            if time.monotonic() - seen > 60:
                release_guest(room, member)

    @api.post('/seats')
    async def seats(r: SeatVisit, request: Request, uid=Depends(player)):
        room = access(r, uid)
        if 'data' not in room:
            if uid != room['host']:
                room['seen'][uid] = time.monotonic()
            prune_waiting(room)
        room['levels'][uid] = getattr(request.state, 'level', 0)
        extra = {}
        if room['team']:
            mask, fx = getattr(request.state, 'effects', (0, 0))
            look = room['looks'].setdefault(uid, {})
            if r.appearance:
                look['appearance'] = r.appearance.model_dump()
            look.update(back_rewards=mask, shop_fx_mask=fx)
            extra['looks'] = [room['looks'].get(member, {}) for member in room['players']]
            if 'data' not in room and uid == room['host']:
                # The host is awaiting /start. Reuse the seat heartbeat instead of a second poll.
                extra.update(chat_snapshot(room))
        return dict(**extra, levels=[room['levels'].get(member, 0) for member in room['players']],
                    own_seat=7 + room['players'].index(uid), host_seat=7 + room['players'].index(room['host']),
                    names=[room['names'].get(member, '') for member in room['players']])

    @api.post('/leave-seat')
    async def leave_seat(r: SeatVisit, uid=Depends(player)):
        room = rooms.get(r.session_id)
        if (room and uid in room['members'] and uid != room['host'] and r.visit
                and room['visits'].get(uid) == r.visit and not room['votes']
                and ('team_round' not in room or room['team_round'].choice is None)):
            release_guest(room, uid)
        return {}

    def reserve_generation(uid):
        # Both the initial turn and prefetch reserve a slot under the generation lock.
        # A failed model call can consume compute too, so it still counts.
        now = time.monotonic()
        attempts[:] = [(t, u) for t, u in attempts if now - t < GENERATION_WINDOW_SECONDS]
        if len(attempts) >= SERVER_GENERATIONS or sum(u == uid for _, u in attempts) >= HOST_GENERATIONS:
            return False
        attempts.append((now, uid))
        return True

    async def prefetch(room, g, team):
        try:
            async with generation:
                team.check_timeout()
                if team.choice is not None or room.get('team_round') is not team:
                    return
                if not enabled() or not reserve_generation(room['host']):
                    team.extra = 'limited'
                    return
                team.extra_lines = await generate_extra(g, team.stop)
                team.check_timeout()
                if team.choice is not None:
                    return
                team.extra = 'ready'
                if team.requested:
                    team.advance_turn(g)
        except game.ExtraCancelled:
            return
        except Exception as exc:
            game.LOGGER.warning("Extra clues unavailable: %s", type(exc).__name__)
            team.extra = 'failed'
        finally:
            if team.requested:
                team.requested = False
                team.deadline = time.monotonic() + VOTING_SECONDS

    @api.post('/start')
    async def start(r: game.StartRequest, uid=Depends(player)):
        room = access(r, uid, True)
        async with room['setup'] if room['team'] else nullcontext():
            return await begin_round(r, uid, access(r, uid, True))

    async def begin_round(r, uid, room):
        room['uploaded_until'] = 0
        automatic = (room.get('pdf_key') is not None and r.first_concept is None and r.second_concept is None)
        if automatic and first_screen(room, r.session_id):
            return dict(room['data'], code=room['code'], **chat_snapshot(room))
        if room.get('uploading') or (room['team'] and 'data' in room):
            raise HTTPException(409, '진행 중인 방입니다.')
        if not enabled():
            raise HTTPException(503, '무료 AI 이용 설정을 확인할 때까지 새 게임 생성이 중단됩니다.')
        if r.session_id not in game.SESSIONS:
            raise HTTPException(409, '시작할 PDF를 먼저 선택해 주세요.')
        if 'data' in room and len(room['members']) > 1 and not room['ready'].is_set():
            raise HTTPException(409, '현재 방의 투표를 먼저 마쳐 주세요.')
        prior = next(((old, parsed.game) for old, parsed in matching_documents(uid, room.get('pdf_key'))
                      if old.get('auto_round') and parsed.game), None) if automatic else None
        if not prior and generation.locked():
            raise HTTPException(429, '다른 방의 대사를 준비 중입니다. 잠시 후 다시 시도하세요.')
        extra = None
        async with nullcontext() if prior else generation:
            room['starting'] = True
            try:
                if prior:
                    old, previous = prior
                    data, extra = replay_round(game.get_session(r.session_id), previous, old['team_round'].extra_lines)
                    game.LOGGER.info("[LiarGame] start=ready recovery=repeat_pdf")
                else:
                    if not reserve_generation(uid):
                        raise HTTPException(429, '최근 24시간 동안 방장 또는 서버 전체의 AI 생성 한도에 도달했어요.')
                    data = await run_in_threadpool(game.start, r)
            finally:
                room['starting'] = False
            access(r, uid, True)
            if 'data' in room:
                for member in list(room['members'] - {uid}):
                    release_guest(room, member)
            else:
                prune_waiting(room)
            room.update(data=data, votes={}, rewards={}, ready=asyncio.Event(), voting_until=None)
            if room['team']:
                room['auto_round'] = automatic
                room['team_round'] = TeamRound(extra_lines=extra)
                data['turn'] = 1
                return dict(data, code=room['code'], **chat_snapshot(room))
            room.update(chat=[], chat_revision=0, sent={})
            return dict(data, code=room['code'])

    @api.post('/join')
    async def join(r: Join, request: Request, uid=Depends(player), seat: int | None = Query(None, ge=7, le=10)):
        for sid, room in rooms.items():
            if room['code'] != r.code.upper():
                continue
            if room['team'] != r.team:
                raise HTTPException(409, '두 참가자 모두 같은 버전의 라이어룸을 사용해 주세요.')
            if 'data' not in room:
                prune_waiting(room)
            if uid not in room['members']:
                if room['votes'] or ('team_round' in room and (
                        room['team_round'].deadline is not None or room['team_round'].extra != 'none')):
                    raise HTTPException(409, '투표가 시작되어 참가할 수 없습니다.')
                slot = available_slot(room, seat)
                room['players'][slot] = uid
                room['levels'][uid] = getattr(request.state, 'level', 0)
                room['names'][uid] = getattr(request.state, 'nickname', f'{slot + 7}번 참가자')
            if r.visit:
                room['visits'][uid] = r.visit
            room['members'].add(uid)
            if 'data' not in room:
                if uid != room['host']:
                    room['seen'][uid] = time.monotonic()
                preparing = bool(room.get('uploading') or room.get('starting')
                                 or room.get('uploaded_until', 0) > time.monotonic())
                history = chat_snapshot(room) if room['team'] else {}
                return dict(waiting=True, preparing=preparing, code=room['code'], session_id=sid,
                            guest=uid != room['host'], **history)
            g = game.active_round(game.get_session(sid), room['data']['round_id'])
            if room['team']:
                state = room['team_round'].snapshot(room, uid, g, 0)
                return dict(room['data'] | state, session_id=sid, code=room['code'],
                            guest=uid != room['host'], previous_lines=g.lines if state['turn'] == 2 else [])
            return dict(room['data'], session_id=sid, progress=g.progress,
                        code=room['code'], guest=uid != room['host'])
        raise HTTPException(404, '방 코드를 확인해 주세요.')

    @api.post('/state')
    async def state(r: TeamRequest, uid=Depends(player)):
        room = access(r, uid)
        g = game.get_session(r.session_id).game
        if room['team']:
            return room['team_round'].snapshot(room, uid, g, r.turn)
        return dict(progress=g.progress, done=g.progress==7, chat='\n'.join(room['chat']))

    @api.post('/chat')
    async def chat(r: Message, uid=Depends(player)):
        room = access(r, uid)
        if 'team_round' in room:
            team = room['team_round']
            team.check_timeout()
            if team.choice is not None:
                raise HTTPException(409, '토론이 끝났습니다.')
            if not r.round_id and (team.turn != 1 or game.get_session(r.session_id).game.progress != 1):
                raise HTTPException(409, '진행 중인 게임을 확인해 주세요.')
        text = ' '.join(r.text.split())
        if not text or not text.isprintable():
            raise HTTPException(400, '보낼 내용을 확인해 주세요.')
        now = time.monotonic()
        if now - room['sent'].get(uid, -10) < 1:
            raise HTTPException(429, '잠시 후 보내 주세요.')
        room['sent'][uid] = now
        who = '방장' if uid==room['host'] else room['names'][uid]
        room['chat_revision'] += 1
        room['chat'].insert(0, f'{who} · {text}')
        del room['chat'][12:]
        # A send may cross the instant the round becomes available.
        if not r.round_id:
            return chat_snapshot(room)
        return await state(r, uid)

    @api.post('/next')
    async def advance(r: Advance, uid=Depends(player)):
        room = access(r, uid, True)
        if not room['team']:
            return game.next_turn(r)
        team = room['team_round']
        if r.turn != team.turn or team.requested or team.choice is not None:
            raise HTTPException(409, '현재 발언 순서를 확인해 주세요.')
        game.next_turn(r)
        g = game.get_session(r.session_id).game
        if g.progress == 7 and team.deadline is None:
            team.deadline = time.monotonic() + VOTING_SECONDS
            asyncio.get_running_loop().call_later(VOTING_SECONDS, team.check_timeout)
            if team.turn == 1 and team.extra_lines:
                team.extra = 'ready'
            elif team.turn == 1:
                team.extra = 'loading'
                team.task = asyncio.create_task(prefetch(room, g, team))
        return team.snapshot(room, uid, g, r.turn)

    @api.post('/again')
    async def again(r: TeamRequest, uid=Depends(player)):
        room = access(r, uid, True)
        team = room.get('team_round')
        g = game.get_session(r.session_id).game
        if not team or g.progress != 7 or team.turn != 1 or r.turn != 1:
            raise HTTPException(409, '첫 토론에서 한 번만 가능합니다.')
        team.check_timeout()
        if team.choice is not None or team.extra not in ('ready', 'loading'):
            raise HTTPException(409, '추가 발언을 사용할 수 없습니다.')
        if team.extra == 'ready':
            team.advance_turn(g)
        else:
            team.requested = True
            team.deadline = None
        return team.snapshot(room, uid, g, r.turn)

    def team_choice(room, uid, g, r):
        team = room['team_round']
        if uid != room['host']:
            raise HTTPException(403, '방장만 라이어를 지목할 수 있습니다.')
        if team.turn != r.turn or team.requested:
            raise HTTPException(409, '현재 토론을 확인해 주세요.')
        team.check_timeout()
        if team.choice is None:
            team.choice = r.candidate
            team.stop.set()
        for member in room['members']:
            team.save_reward(room, member, g)
        return team.result(g, room['rewards'].get(uid))

    @api.post('/vote')
    async def vote(r: Choice, uid=Depends(player)):
        room = access(r, uid)
        g = game.get_session(r.session_id).game
        if g.progress != 7:
            raise HTTPException(409, '발언을 모두 듣고 지목해 주세요.')
        if room['team']:
            return team_choice(room, uid, g, r)
        votes, ready = room['votes'], room['ready']
        now = time.monotonic()
        deadline = room['voting_until'] or now + VOTING_SECONDS
        if now >= deadline:
            ready.set()
        # A replay always returns the voter's first choice. Late votes earn nothing.
        counted = uid in votes or not ready.is_set()
        chosen = votes.get(uid, r.candidate)
        if counted and uid not in votes:
            try:
                room['rewards'][uid] = RoundReward(uid, 'liar', g.id, 1, '', chosen == g.liar,
                                                   reveal=ready, reveal_delay=deadline - now)
            except (sqlite3.Error, OSError) as exc:
                raise HTTPException(503, '투표를 저장할 수 없습니다. 다시 시도해 주세요.') from exc
            if not votes:
                room['voting_until'] = deadline
                asyncio.get_running_loop().call_later(max(0, deadline - time.monotonic()), ready.set)
            votes[uid] = chosen
        reward = room['rewards'].get(uid)
        if votes.keys() == room['members']:
            ready.set()
        await ready.wait()
        if reward:
            await reward.attempted.wait()
        fields = reward.fields() if reward else {'reward_status': 'ineligible', 'account_xp': 0}
        return dict(**fields, late=not counted, chosen=chosen, chosen_name=game.NAMES[chosen], correct=chosen==g.liar,
                    liar=g.liar, liar_name=game.NAMES[g.liar], concept=g.concept,
                    liar_concept=g.liar_concept, counts=[list(votes.values()).count(i) for i in range(6)],
                    **g.comparison)

    return api

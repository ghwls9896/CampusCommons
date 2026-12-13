"""Authenticated single-worker rooms. Only the host can read/upload PDF data."""
import asyncio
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

from fastapi import APIRouter, Depends, HTTPException, Query, Request, UploadFile
from pydantic import BaseModel, Field
from starlette.concurrency import run_in_threadpool

from lobby import LobbyClose, read_account
from progression import RoundReward
from . import app as game

VOTING_SECONDS = 60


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


class Message(game.RoundRequest):
    text: str = Field(min_length=1, max_length=120)


class SeatVisit(BaseModel):
    session_id: str
    visit: str = Field(default="", max_length=64)


class Join(BaseModel):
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
            request.state.nickname, request.state.level = cache[key][2:]
            return cache[key][1]
        try:
            account = await read_account(token, transport)
        except LobbyClose:
            raise HTTPException(401, '로그인을 다시 확인해 주세요.')
        if len(cache) >= 64:
            cache.clear()
        cache[key] = min(time.time()+30, account.expires_at), account.user_id, account.nickname, account.level
        request.state.nickname, request.state.level = account.nickname, account.level
        return account.user_id

    api = APIRouter(prefix='/v1/liar/api')

    def expire(sid):
        rooms.pop(sid, None)
        game.SESSIONS.pop(sid, None)

    def access(r, uid, host=False):
        room = rooms.get(r.session_id)
        if not room:
            raise HTTPException(410, '방이 만료됐습니다. PDF를 다시 올려 주세요.')
        if uid not in room['members'] or (host and uid != room['host']):
            raise HTTPException(403, '이 작업을 할 권한이 없습니다.')
        if isinstance(r, game.RoundRequest):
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

    def new_room(uid, nickname, level, seat=None):
        if len(rooms) >= 16:
            raise HTTPException(429, '방이 모두 사용 중입니다. 잠시 후 다시 시도하세요.')
        sid = secrets.token_urlsafe(18)
        code = secrets.token_hex(5).upper()
        while any(room['code'] == code for room in rooms.values()):
            code = secrets.token_hex(5).upper()
        players = [None] * 4
        players[(seat or 7) - 7] = uid
        rooms[sid] = dict(host=uid, members={uid}, players=players, names={uid: nickname}, levels={uid: level}, visits={},
                          code=code, votes={}, seen={})
        asyncio.get_running_loop().call_later(3600, expire, sid)
        return sid

    @api.post('/room')
    async def open_room(request: Request, uid=Depends(player), seat: int | None = Query(None, ge=7, le=10)):
        sid = next((sid for sid, room in rooms.items() if room['host'] == uid and 'data' not in room), None)
        if sid is None:
            sid = new_room(uid, getattr(request.state, 'nickname', '방장'), getattr(request.state, 'level', 0), seat)
        elif seat is not None:
            room = rooms[sid]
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
        if 'data' in room or room.get('starting'):
            raise HTTPException(409, '이미 시작한 방입니다. 새 방에서 PDF를 선택하세요.')
        return room

    @api.post('/upload')
    async def upload(request: Request, start_page: int | None = None, end_page: int | None = None,
                     session_id: str | None = None, model_select: bool = False, uid=Depends(player)):
        if (start_page is None) != (end_page is None):
            raise HTTPException(400, "시작과 끝 쪽을 모두 입력해 주세요.")
        if session_id is not None:
            host_room(session_id, uid)
        size = request.headers.get('content-length', '')
        if not size.isdecimal() or int(size) > game.MAX_UPLOAD + 65536:
            raise HTTPException(413, '10MB 이하 PDF를 올려 주세요.')
        if uploads.locked():
            raise HTTPException(429, '자료 처리 중입니다. 잠시 후 다시 시도하세요.')
        async with uploads:
            if request.headers.get('content-type', '').split(';')[0].strip() == 'application/pdf':
                with tempfile.TemporaryFile() as file:
                    async for chunk in request.stream():
                        if file.tell() + len(chunk) > game.MAX_UPLOAD:
                            raise HTTPException(413, '10MB 이하 PDF를 올려 주세요.')
                        file.write(chunk)
                    doc = await run_in_threadpool(parse_upload, UploadFile(file, filename='study.pdf'), start_page, end_page, model_select)
            else:
                async with request.form(max_files=1, max_fields=0) as form:
                    if not getattr(form.get('pdf'), 'filename', None):
                        raise HTTPException(400, 'PDF 파일이 필요합니다.')
                    doc = await run_in_threadpool(parse_upload, form['pdf'], start_page, end_page, model_select)
            parsed = game.SESSIONS.pop(doc['session_id'])
            sid = session_id if session_id is not None else new_room(uid, getattr(request.state, 'nickname', '방장'), getattr(request.state, 'level', 0))
            room = host_room(sid, uid)
            game.SESSIONS[sid] = parsed
            return dict(doc, session_id=sid, code=room['code'])

    def release_guest(room, uid):
        room['members'].remove(uid)
        room['players'][room['players'].index(uid)] = None
        room['names'].pop(uid, None)
        room['levels'].pop(uid, None)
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
        return dict(levels=[room['levels'].get(member, 0) for member in room['players']],
                    own_seat=7 + room['players'].index(uid), host_seat=7 + room['players'].index(room['host']),
                    names=[room['names'].get(member, '') for member in room['players']])

    @api.post('/leave-seat')
    async def leave_seat(r: SeatVisit, uid=Depends(player)):
        room = rooms.get(r.session_id)
        if (room and uid in room['members'] and uid != room['host'] and r.visit
                and room['visits'].get(uid) == r.visit and not room['votes']):
            release_guest(room, uid)
        return {}

    @api.post('/start')
    async def start(r: game.StartRequest, uid=Depends(player)):
        room = access(r, uid, True)
        if not enabled():
            raise HTTPException(503, '무료 AI 이용 설정을 확인할 때까지 새 게임 생성이 중단됩니다.')
        if generation.locked():
            raise HTTPException(429, '다른 방의 대사를 준비 중입니다. 잠시 후 다시 시도하세요.')
        if r.session_id not in game.SESSIONS:
            raise HTTPException(409, '시작할 PDF를 먼저 선택해 주세요.')
        if 'data' in room and len(room['members']) > 1 and not room['ready'].is_set():
            raise HTTPException(409, '현재 방의 투표를 먼저 마쳐 주세요.')
        attempts[:] = [(t,u) for t,u in attempts if time.monotonic()-t < 86400]
        if len(attempts) >= 24 or sum(u==uid for _,u in attempts) >= 8:
            raise HTTPException(429, '오늘의 AI 생성 한도에 도달했습니다.')
        async with generation:
            attempts.append((time.monotonic(), uid))
            room['starting'] = True
            try:
                data = await run_in_threadpool(game.start, r)
            finally:
                room['starting'] = False
            access(r, uid, True)
            if 'data' in room:
                for member in list(room['members'] - {uid}):
                    release_guest(room, member)
            else:
                prune_waiting(room)
            room.update(chat=[], sent={}, data=data, votes={}, rewards={}, ready=asyncio.Event(), voting_until=None)
            return dict(data, code=room['code'])

    @api.post('/join')
    async def join(r: Join, request: Request, uid=Depends(player), seat: int | None = Query(None, ge=7, le=10)):
        for sid, room in rooms.items():
            if room['code'] != r.code.upper():
                continue
            if 'data' not in room:
                prune_waiting(room)
            if uid not in room['members']:
                if room['votes']:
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
                return dict(waiting=True, code=room['code'], session_id=sid, guest=uid != room['host'])
            g = game.active_round(game.get_session(sid), room['data']['round_id'])
            return dict(room['data'], session_id=sid, progress=g.progress,
                        code=room['code'], guest=uid != room['host'])
        raise HTTPException(404, '방 코드를 확인해 주세요.')

    @api.post('/state')
    async def state(r: game.RoundRequest, uid=Depends(player)):
        room = access(r, uid)
        g = game.get_session(r.session_id).game
        return dict(progress=g.progress, done=g.progress==7, chat='\n'.join(room['chat']))

    @api.post('/chat')
    async def chat(r: Message, uid=Depends(player)):
        room = access(r, uid)
        text = ' '.join(r.text.split())
        if not text or not text.isprintable():
            raise HTTPException(400, '보낼 내용을 확인해 주세요.')
        now = time.monotonic()
        if now - room['sent'].get(uid, -10) < 1:
            raise HTTPException(429, '잠시 후 보내 주세요.')
        room['sent'][uid] = now
        who = '방장' if uid==room['host'] else room['names'][uid]
        room['chat'].insert(0, f'{who} · {text}')
        del room['chat'][12:]
        return await state(r, uid)

    @api.post('/next')
    async def advance(r: game.TurnRequest, uid=Depends(player)):
        access(r, uid, True)
        return game.next_turn(r)

    @api.post('/vote')
    async def vote(r: game.VoteRequest, uid=Depends(player)):
        room = access(r, uid)
        g = game.get_session(r.session_id).game
        if g.progress != 7:
            raise HTTPException(409, '발언을 모두 듣고 투표해 주세요.')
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

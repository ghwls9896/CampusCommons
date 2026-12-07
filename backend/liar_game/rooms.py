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
from pathlib import Path

from fastapi import APIRouter, Depends, HTTPException, Request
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


class Join(BaseModel):
    code: str = Field(min_length=10, max_length=10)


def parse_upload(pdf, start=None, end=None):
    if not pdf.filename.lower().endswith('.pdf'):
        raise HTTPException(400, 'PDF 파일이 필요합니다.')
    file = pdf.file
    file.seek(0)
    try:
        args = [sys.executable, '-m', 'liar_game.pdf_worker']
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
            return cache[key][1]
        try:
            account = await read_account(token, transport)
        except LobbyClose:
            raise HTTPException(401, '로그인을 다시 확인해 주세요.')
        if len(cache) >= 64:
            cache.clear()
        cache[key] = min(time.time()+30, account.expires_at), account.user_id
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

    @api.post('/upload')
    async def upload(request: Request, start_page: int | None = None, end_page: int | None = None, uid=Depends(player)):
        if (start_page is None) != (end_page is None):
            raise HTTPException(400, "시작과 끝 쪽을 모두 입력해 주세요.")
        size = request.headers.get('content-length', '')
        if not size.isdecimal() or int(size) > game.MAX_UPLOAD + 65536:
            raise HTTPException(413, '10MB 이하 PDF를 올려 주세요.')
        if uploads.locked() or len(rooms) >= 16:
            raise HTTPException(429, '자료 처리 중입니다. 잠시 후 다시 시도하세요.')
        async with uploads:
            async with request.form(max_files=1, max_fields=0) as form:
                if not getattr(form.get('pdf'), 'filename', None):
                    raise HTTPException(400, 'PDF 파일이 필요합니다.')
                doc = await run_in_threadpool(parse_upload, form['pdf'], start_page, end_page)
            sid = doc['session_id']
            rooms[sid] = dict(host=uid, members={uid}, code=None, votes={})
            asyncio.get_running_loop().call_later(3600, expire, sid)
            return doc

    @api.post('/start')
    async def start(r: game.StartRequest, uid=Depends(player)):
        room = access(r, uid, True)
        if not enabled():
            raise HTTPException(503, '무료 AI 이용 설정을 확인할 때까지 새 게임 생성이 중단됩니다.')
        if generation.locked():
            raise HTTPException(429, '다른 방의 대사를 준비 중입니다. 잠시 후 다시 시도하세요.')
        if len(room['members']) > 1 and not room['ready'].is_set():
            raise HTTPException(409, '현재 방의 투표를 먼저 마쳐 주세요.')
        attempts[:] = [(t,u) for t,u in attempts if time.monotonic()-t < 86400]
        if len(attempts) >= 24 or sum(u==uid for _,u in attempts) >= 8:
            raise HTTPException(429, '오늘의 AI 생성 한도에 도달했습니다.')
        async with generation:
            attempts.append((time.monotonic(), uid))
            data = await run_in_threadpool(game.start, r)
            access(r, uid, True)
            code = secrets.token_hex(5).upper()
            room.update(chat=[], players=[uid], sent={}, members={uid}, code=code, data=data,
                        votes={}, rewards={}, ready=asyncio.Event(), voting_until=None)
            return dict(data, code=code)

    @api.post('/join')
    async def join(r: Join, uid=Depends(player)):
        for sid, room in rooms.items():
            if room['code'] != r.code.upper():
                continue
            g = game.active_round(game.get_session(sid), room['data']['round_id'])
            if uid not in room['members'] and (len(room['members']) >= 6 or room['votes']):
                raise HTTPException(409, '방이 가득 찼거나 투표가 시작됐습니다.')
            if uid not in room['members']:
                room['players'].append(uid)
            room['members'].add(uid)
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
        who = '방장' if uid==room['host'] else f"참가자 {room['players'].index(uid)}"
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

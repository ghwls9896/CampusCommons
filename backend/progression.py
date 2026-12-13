"""Submit server-scored round outcomes to the account database."""
import asyncio
from contextlib import asynccontextmanager, closing, contextmanager
import logging
import os
from pathlib import Path
import sqlite3
import time
import weakref
from urllib.parse import urlsplit

import httpx


class RewardUnavailable(Exception):
    def __init__(self, retryable=False):
        super().__init__('Account reward could not be confirmed')
        self.retryable = retryable


async def grant_reward(user_id, source, event_id, units, mode, success):
    url = os.getenv('SUPABASE_URL', '').strip().rstrip('/')
    key = (os.getenv('SUPABASE_SECRET_KEY') or os.getenv('SUPABASE_SERVICE_ROLE_KEY') or '').strip()
    token = os.getenv('SUPABASE_ROOM_REWARD_TOKEN', '').strip()
    origin = urlsplit(url)
    if (origin.scheme != 'https' or not origin.hostname or origin.username is not None
            or origin.path or origin.query or origin.fragment or not (key or token)):
        raise RewardUnavailable()
    if token:
        endpoint = '/functions/v1/room-reward'
        headers = {'Authorization': 'Bearer ' + token}
    else:
        endpoint = '/rest/v1/rpc/game_reward'
        headers = {'apikey': key}
        if not key.startswith('sb_secret_'):
            headers['Authorization'] = 'Bearer ' + key
    payload = dict(p_user_id=str(user_id), p_source=source, p_event_id=event_id,
                   p_units=units, p_mode=mode, p_success=success)
    async with httpx.AsyncClient(timeout=5) as client:
        for delay in (0, .25, 1):
            if delay:
                await asyncio.sleep(delay)
            try:
                response = await client.post(url + endpoint, headers=headers, json=payload)
            except httpx.TransportError:
                continue  # The write may already have committed. Replay the exact event.
            if response.status_code in (408, 429) or response.status_code >= 500:
                continue
            if response.is_success:
                try:
                    awarded = response.json()['awarded_xp']
                    if type(awarded) is int and awarded >= 0:
                        return awarded
                except (KeyError, ValueError, TypeError):
                    pass
            raise RewardUnavailable()
    raise RewardUnavailable(retryable=True)


# The file contains scored outcomes only. Keep a persistent volume across service replacements.
def reward_outbox_path():
    return Path(os.getenv('GAME_REWARD_OUTBOX') or '.game-rewards/pending.sqlite3').resolve()


def reward_project():
    return os.getenv('SUPABASE_URL', '').strip().rstrip('/')


@contextmanager
def reward_database(path):
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with closing(sqlite3.connect(path, timeout=2)) as db, db:
        db.execute('''CREATE TABLE IF NOT EXISTS pending (
            project TEXT, uid TEXT, source TEXT, event TEXT, units INTEGER, mode TEXT, success INTEGER,
            due REAL NOT NULL, PRIMARY KEY(project,uid,source,event))''')
        yield db


# Strong task references keep accepted votes/rounds independent of client connections.
_active = {}
_receipts = weakref.WeakValueDictionary()


class _Receipt:
    def __init__(self):
        self.status = 'pending'
        self.xp = 0
        self.attempted = asyncio.Event()


class RoundReward:
    def __init__(self, user_id, source, event_id, units, mode, success, *, reveal=None, reveal_delay=0):
        path, project = reward_outbox_path(), reward_project()
        record = (str(user_id), source, event_id, units, mode, success)
        key = (asyncio.get_running_loop(), path, project, *record[:3])
        self.receipt = _receipts.get(key)
        if self.receipt is None:
            self.receipt = _receipts[key] = _Receipt()
        self.attempted = self.receipt.attempted
        if self.receipt.status == 'confirmed':
            return
        # After a restart nobody can vote on the closed in-memory round. Hold its
        # credit until the original voting window has elapsed even in recovery.
        with reward_database(path) as db:
            db.execute('INSERT OR IGNORE INTO pending VALUES (?,?,?,?,?,?,?,?)',
                       (project, *record, time.time() + reveal_delay))
        _start(key, record, reveal)

    def fields(self):
        return {'reward_status': self.receipt.status, 'account_xp': self.receipt.xp}


def _start(key, record, reveal=None):
    if key in _active:
        return
    task = asyncio.create_task(_send(key, record, reveal))
    _active[key] = task
    task.add_done_callback(lambda done: _active.pop(key, None))


async def _send(key, record, reveal):
    _, path, project, uid, source, event = key
    identity = (project, uid, source, event)
    if reveal is not None:
        await reveal.wait()
    awarded = None
    try:
        awarded = await grant_reward(*record)
        with reward_database(path) as db:
            db.execute('DELETE FROM pending WHERE project=? AND uid=? AND source=? AND event=?', identity)
    except (RewardUnavailable, httpx.HTTPError, OSError, ValueError, sqlite3.Error) as exc:
        # Preserve the durable input even for a rollout/configuration failure.
        # A repeated RPC returns the original credit if the first response was lost.
        retry = 5 if isinstance(exc, RewardUnavailable) and exc.retryable else 60
        with reward_database(path) as db:
            db.execute('UPDATE pending SET due=? WHERE project=? AND uid=? AND source=? AND event=?',
                       (time.time() + retry, *identity))
        logging.getLogger(__name__).warning('Retrying %s reward after %s', source, type(exc).__name__)
    finally:
        # A reconnect may subscribe while a previously restored RPC is in flight.
        receipt = _receipts.get(key)
        if receipt:
            if awarded is not None:
                receipt.xp, receipt.status = awarded, 'confirmed'
            receipt.attempted.set()


async def _recover():
    while True:
        path, project = reward_outbox_path(), reward_project()
        if path.is_file():
            try:
                with reward_database(path) as db:
                    rows = db.execute('''SELECT uid,source,event,units,mode,success FROM pending
                        WHERE project=? AND due<=? ORDER BY due LIMIT 16''', (project, time.time())).fetchall()
                for uid, source, event, units, mode, success in rows:
                    key = (asyncio.get_running_loop(), path, project, uid, source, event)
                    _start(key, (uid, source, event, units, mode, bool(success)))
            except (sqlite3.Error, OSError) as exc:
                logging.getLogger(__name__).error('Could not read reward outbox: %s', type(exc).__name__)
        await asyncio.sleep(5)


async def verify_reward_connection(app):
    """One read-only handshake per boot; production health checks never award test XP."""
    token = os.getenv('SUPABASE_ROOM_REWARD_TOKEN', '').strip()
    if not token:
        return
    url = reward_project()
    try:
        if urlsplit(url).scheme != 'https':
            raise ValueError('https required')
        async with httpx.AsyncClient(timeout=10) as client:
            response = await client.get(url + '/functions/v1/room-reward',
                                        headers={'Authorization': 'Bearer ' + token})
            response.raise_for_status()
            if response.json().get('policy_version') != 2:
                raise ValueError('policy mismatch')
        app.state.reward_gateway = 'ready'
    except (ValueError, httpx.HTTPError):
        app.state.reward_gateway = 'unavailable'


@asynccontextmanager
async def run_reward_delivery(app):
    if app is not None:
        await verify_reward_connection(app)
    worker = asyncio.create_task(_recover())
    try:
        yield
    finally:
        worker.cancel()
        await asyncio.gather(worker, return_exceptions=True)
        tasks = [task for key, task in _active.items() if key[0] is asyncio.get_running_loop()]
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)

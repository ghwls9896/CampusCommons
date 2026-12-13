import pytest


@pytest.fixture(autouse=True)
def isolate_reward_delivery(tmp_path, monkeypatch):
    monkeypatch.setenv('GAME_REWARD_OUTBOX', str(tmp_path / 'rewards.sqlite3'))
    for name in ('SUPABASE_ROOM_REWARD_TOKEN', 'SUPABASE_SECRET_KEY', 'SUPABASE_SERVICE_ROLE_KEY'):
        monkeypatch.delenv(name, raising=False)

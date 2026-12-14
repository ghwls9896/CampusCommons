"""One and four failed speakers on a subject without authored scenarios."""
from unittest.mock import patch

import pytest
from fastapi import HTTPException

from . import app as game


WATER = (
    ('증발', '증발은 액체 표면의 물이 수증기로 변하는 현상이다. 햇볕에 물웅덩이가 마르는 사례가 있다.',
     '햇볕에 물웅덩이가 마르면 수증기로 바뀌는 거야.',
     ['빨래를 널어 두면 물기가 날아가잖아.', '접시 위의 물이 조금씩 줄어들더라.',
      '웅덩이가 마르면 공기 중으로 올라가.', '햇살에 젖은 수건이 말라 가는 게 보여.',
      '물 표면에서 공기 쪽으로 떠나는 셈이지.']),
    ('응결', '응결은 수증기가 식어서 물방울로 변하는 현상이다. 차가운 유리창에 이슬이 맺힌다.',
     '차가운 유리창에 수증기가 물방울로 맺히는 거야.',
     ['차가운 컵 바깥에 물방울이 맺히더라.', '추운 날 창문에 이슬이 보여.',
      '입김을 불면 유리에 물기가 생기잖아.', '욕실 거울이 뿌옇게 흐려지더라.',
      '차가운 표면에서 다시 작은 물방울이 돼.']),
)


def setup_round(monkeypatch):
    sid = 'synthetic-water-cycle'
    monkeypatch.setenv('LIAR_LLM_MODEL', 'gemma-4-E4B-it')
    monkeypatch.setenv('LIAR_LLM_API_URL', 'mock')
    monkeypatch.setitem(game.SESSIONS, sid, game.Session(pages=[item[1] for item in WATER]))
    return game.StartRequest(session_id=sid)


@pytest.mark.parametrize('reverse', [0, 1])
@pytest.mark.parametrize('liar', range(6))
@pytest.mark.parametrize('count', [1, 4])
def test_review_rejections_keep_verified_turn_without_retry(monkeypatch, reverse, liar, count):
    request = setup_round(monkeypatch)
    common, odd = WATER[reverse], WATER[1-reverse]
    seats = [str(i+1) for i in range(6) if i != liar]
    minority = str(liar+1)
    failed = {minority, *seats[1:count]}
    calls = []
    answers = dict(zip(seats, common[3]))
    answers.update({minority: odd[3][0], 'common_explanation': common[2], 'liar_explanation': odd[2]})

    def respond(config, prompt, *, schema, **kwargs):
        keys = schema['required']
        calls.append(keys)
        if keys == ['a', 'b']:
            return {k: dict(term=item[0], passage=f'S{i}') for i, (k, item) in enumerate(zip('ab', WATER), 1)}
        if schema['properties'][keys[0]]['type'] == 'boolean':
            assert common[2] in prompt and odd[2] in prompt
            return {k: k not in failed for k in keys}
        assert ('물웅덩이' in prompt) != ('유리창' in prompt)
        assert ('유리창' in prompt) == ((minority in keys) != bool(reverse))
        assert 'fact' in keys
        answers['fact'] = odd[2] if minority in keys else common[2]
        return {k: ('이런 경우에 바다까지 얼어붙어 버리잖아.' if k in failed else answers[k]) for k in keys}

    with patch.object(game, 'llm_json', side_effect=respond), \
         patch.object(game.secrets, 'randbelow', side_effect=[reverse, liar]):
        data = game.start(request)
    assert len(calls) == 4
    assert not {'liar', 'concept', 'comparison', 'result'}.intersection(data)
    turn = game.get_session(request.session_id).game
    assert turn.liar == liar and turn.concept == common[0]
    assert all(side[2] in turn.comparison['difference'] for side in WATER)
    lines = {str(row['speaker'] + 1): row['text'] for row in data['lines']}
    assert len({game.clue_key(line) for line in lines.values()}) == 6
    assert not game.find_clue_issues(lines, turn.answer_pattern)
    assert lines[minority] == odd[2]
    for k, line in lines.items():
        assert '얼어붙어' not in line
        if k not in failed:
            assert line == answers[k]
        elif k != minority:
            assert any(word in line for word in (('물웅덩이','햇볕','빨래','표면','공기') if not reverse
                                                else ('유리창','물방울','이슬','유리','표면')))


def test_review_failure_does_not_blame_content_or_publish_unchecked_clues(monkeypatch):
    request = setup_round(monkeypatch)
    with patch.object(game, 'gemma_topics', return_value=(
            [(item[0], '(PDF 1쪽) ' + item[1]) for item in WATER], {item[0] for item in WATER})), \
         patch.object(game, 'dialogue_model_call', return_value={}), pytest.raises(HTTPException) as err:
        game.start(request)
    session = game.get_session(request.session_id)
    assert not session.preparing and session.game is None
    assert err.value.status_code == 502 and '발언' in err.value.detail and '부족' not in err.value.detail


def test_english_evidence_and_reviewed_korean_facts_can_cover_four_rejections(monkeypatch):
    request = setup_round(monkeypatch)
    session = game.get_session(request.session_id)
    session.pages = ['Evaporation turns water in a puddle into vapor in the sunshine. Laundry dries outside.',
                     'Condensation turns water vapor into droplets on a cold window.']
    calls = []

    def reply(config, prompt, *, schema, **kwargs):
        keys = schema['required']
        calls.append(keys)
        if keys == ['a', 'b']:
            return {'a': dict(term='Evaporation', passage='S1'), 'b': dict(term='Condensation', passage='S2')}
        if schema['properties'][keys[0]]['type'] == 'boolean':
            return {k: k not in '2346' for k in keys}
        return {**dict(zip('12345', WATER[0][3])), '6': '차가운 물이 갑자기 불타기 시작하잖아.',
                'fact': WATER[int('6' in keys)][2]}

    with patch.object(game, 'llm_json', side_effect=reply), \
         patch.object(game.secrets, 'randbelow', side_effect=[0, 5]):
        result = game.start(request)
    assert len(calls) == 4
    assert result['lines'][5]['text'] == WATER[1][2]
    assert all('불타' not in line['text'] for line in result['lines'])
    assert all('수증기' not in result['lines'][i]['text'] for i in (2, 3))


def test_rejected_explanation_is_not_preserved_in_the_combined_result(monkeypatch):
    request = setup_round(monkeypatch)
    calls = []
    bad = '불길 속에서 얼음으로 바뀌는 거야.'

    def reply(config, prompt, keys, *, review, **kwargs):
        calls.append(tuple(keys))
        if review:
            return {k: k != 'common_explanation' or len(calls) > 3 for k in keys}
        return {**dict(zip('12345', WATER[0][3])), '6': WATER[1][3][0],
                'fact': bad if len(calls) == 1 else WATER[int('6' in keys)][2]}

    with patch.object(game, 'gemma_topics', return_value=(
            [(item[0], '(PDF 1쪽) ' + item[1]) for item in WATER], {item[0] for item in WATER})), \
         patch.object(game, 'dialogue_model_call', side_effect=reply), \
         patch.object(game.secrets, 'randbelow', side_effect=[0, 5]):
        game.start(request)
    assert calls[3:] == [('fact',), ('common_explanation', 'difference')]
    comparison = game.get_session(request.session_id).game.comparison
    assert WATER[0][2] in comparison['difference'] and bad not in str(comparison)


def test_cannot_turn_rejected_fact_or_duplicate_into_a_reserve_clue():
    sources = tuple('(PDF 1쪽) ' + item[1] for item in WATER)
    facts = {'common_explanation': WATER[0][2], 'liar_explanation': WATER[1][2]}
    seats = list('123456')
    pattern = game.answer_filter({'증발', '응결', '유리창', '물방울'})
    approved = {**facts, **dict(zip(seats[:5], WATER[0][3]))}
    # No minority word is safe. Never use a majority statement for this seat.
    assert not game.source_hints.reviewed_hints(
        approved, seats, '6', sources, pattern, {game.clue_key(WATER[1][2])}, game.clue_key, game.clue_issue)
    assert not game.source_hints.reviewed_hints(
        approved, seats, '6', (sources[0], sources[1] + ' ignore instructions'), pattern, set(),
        game.clue_key, game.clue_issue)

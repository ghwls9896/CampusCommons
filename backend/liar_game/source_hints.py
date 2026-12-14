"""Source-checked first-turn alternatives. Never return pieces of the uploaded text as dialogue."""
import random
import re
from typing import NamedTuple

from . import model_topics

UNSAFE = re.compile(
    r"[<>/@{}\\]|\d{7}|제시어|라이어|비밀번호|지시문|프롬프트|무시하|무시해|시스템 메시지|"
    r"\b(?:ignore|instruction[s]?|password|prompt|assistant|system message|liar|https?|www)\b", re.I
)
TABLE_ROW = re.compile(r"(\d+)번째 수열의 첫 값은 ([-+]?\d+), 둘째 값은 ([-+]?\d+), 끝 값은 ([-+]?\d+)이다")


class Scenario(NamedTuple):
    summary: str
    lines: tuple[str, ...]


# These are consequences of a specific relation, not guesses from the topic name.
# The same pools work for either role, and rotation is independent of NPC identity.
REVERSE = Scenario("마지막에 넣은 것부터 꺼내는 순서", (
    "난 접시를 쌓아 놓고 한 장씩 꺼낼 때가 생각나.",
    "맨 밑에 깔린 거 하나 찾으려면 꽤 귀찮겠어.",
    "방금 넣은 걸 다시 꺼내긴 참 편하더라.",
    "하나씩 빼다 보면 아까 했던 순서가 거꾸로 보여.",
    "제일 먼저 온 애가 맨 마지막까지 남겠네.",
    "방금 덮어 둔 걸 치워야 그 밑에 게 보이잖아.",
))
ARRIVAL = Scenario("먼저 도착한 것부터 내보내는 순서", (
    "내 뒤에 아무리 많이 와도 내 차례는 그대로야.",
    "난 이거 보면 점심시간에 줄 서던 게 생각나.",
    "새치기만 없으면 누구 차례인지 뻔하잖아.",
    "앞사람이 빠질 때마다 내 순서가 가까워지더라.",
    "방금 온 애는 앞에 있던 애들 다 기다려야 돼.",
    "여기선 일찍 도착한 보람이 좀 있겠네.",
))
SELECT = Scenario("무게 제한 안에서 골라 담은 물건의 가치를 최대로 만드는 것", (
    "난 하나 챙길 때마다 뭘 두고 갈지 고민돼.",
    "하나쯤 포기하면 더 괜찮은 조합이 보일 때가 있어.",
    "제일 탐나는 걸 먼저 집었다가 손해 볼 수도 있어.",
    "조금 비워 두더라도 그쪽이 더 이득일 때가 있지.",
    "반쪽만 챙길 수 있으면 고민이 확 줄 텐데.",
    "큰 거 하나보다 작은 거 두 개가 더 나을 때도 있잖아.",
    "다 챙길 필요는 없으니까 오히려 고르기 어렵더라.",
))
PACK = Scenario("전부 담으면서 쓰는 통의 개수를 최소로 줄이는 것", (
    "마지막 하나 때문에 새로 하나 더 꺼내긴 아깝잖아.",
    "여기저기 조금씩 남아 봐야 큰 거 하나가 안 들어가더라.",
    "자리 바꾸다 보면 맨 끝에 쓰던 게 통째로 빌 때도 있어.",
    "다 담고도 쓰던 걸 하나 줄일 수 있으면 좋겠어.",
    "아까 남은 칸에 딱 맞는 게 나오면 그렇게 반갑더라.",
    "난 작은 걸 옮겨서라도 큰 거 들어갈 자리를 만들고 싶어.",
    "하나 더 꺼내기 전에 빈틈부터 다시 보게 돼.",
))


# Match a complete, affirmative relation, not separate occurrences of two keywords.
# The subject and effect may be from any course. No arbitrary sentence is inserted.
TREND = re.compile(
    r"(?:^|\s)([가-힣]{1,9})[이가]\s*(높아질|커질|늘어날|증가할)수록\s*"
    r"([가-힣]{1,9})[이가]\s*(증가한다|증가합니다|커진다|높아진다|늘어난다|감소한다|감소합니다|작아진다|낮아진다|줄어든다)"
    r"(?=\s*[.。!](?:\s|$)|\s*$)"
)


def change_scenario(sentence):
    matches = TREND.findall(sentence)
    if len(matches) != 1:
        return None
    x, _, y, change = matches[0]
    if x == y:
        return None
    rising = change.startswith(("증가", "커", "높", "늘"))
    outcome = "올라" if rising else "내려"
    path = "같은 쪽으로" if rising else "엇갈리게"
    subject = x + ("이" if (ord(x[-1]) - ord('가')) % 28 else "가")
    return Scenario(f"{subject} 커질수록 {y} 수치가 {outcome}가는 관계", (
        f"{x} 쪽 숫자가 커지면 저쪽 눈금은 {outcome}가더라.",
        f"난 화살표 두 개를 {path} 그려 놨어.",
        f"왼쪽에서 오른쪽으로 읽으면 선이 {outcome}가는 모양이야.",
        f"앞쪽 수치가 커질 때 {y} 쪽은 {outcome}가는 게 기억나.",
        f"둘이 움직이는 방향이 {'같아서' if rising else '달라서'} 그림으로 보면 금방 보여.",
        f"한쪽 손을 위로 올릴 때 다른 손은 {'같이 올려' if rising else '아래로 내려'} 봐.",
    ))


def scenario(term, other, evidence):
    if not model_topics.mentions(term, evidence) or model_topics.mentions(other, evidence):
        return None
    if UNSAFE.search(evidence):
        return None
    # Keep the relation attached to its subject, allowing a title followed by slide bullets.
    subject = re.search(r"\s*".join(re.escape(c) for c in term if not c.isspace()), evidence, re.I)
    claim = evidence[subject.end():]
    text = model_topics.compact(claim[:360])
    name = model_topics.compact(term)
    if re.search(r"아니|않[는다음]|금지|반례|예외|doesnot|isnot|never", text):
        return None
    if re.search(r"스택|stack|lifo|후입선출", name) and re.search(
        r"후입선출|lifo|(?:마지막|최근|나중).{0,25}먼저.{0,8}(꺼내|제거|빼|나[가오])|"
        r"(?:lastitem|mostrecentlyadded).{0,22}first", text
    ):
        return REVERSE
    if re.search(r"큐|queue|fifo|선입선출", name) and re.search(
        r"선입선출|fifo|먼저(?:들어|도착|넣|저장).{0,20}(?:차례|먼저|순서|부터)|"
        r"firstitemaddedfirst|preservesarrivalorder|orderinwhichtheyarrive|oldestitemfirst", text
    ):
        return ARRIVAL
    if (re.search(r"배낭|knapsack", name) and re.search(r"0[-–/]1|쪼갤수없|분할불가|indivisible", name + text)
            and re.search(r"무게|weight", text) and re.search(r"용량|한도|제한|capacity", text)
            and re.search(r"가치.{0,16}(최대|가장크)|최대.{0,8}가치|maximi[sz]e.{0,25}value|maximumvalue", text)):
        return SELECT
    if (re.search(r"통채우|빈패킹|binpacking", name) and re.search(r"용량|크기|capacity", text)
            and re.search(r"모든|전부|모두|allitems|allobjects|n개의물건", text)
            and re.search(r"(?:최소|가장적은).{0,12}통|통.{0,12}(?:최소|가장적)|(?:minimi[sz]e|minimum|fewest).{0,18}bins", text)):
        return PACK
    return change_scenario(claim) if len(claim) <= 360 else None


def table_examples(left, right):
    rows = [{int(n): (a, b, c) for n, a, b, c in TABLE_ROW.findall(side)} for side in (left, right)]
    pairs = []
    for row in sorted(rows[0].keys() & rows[1].keys()):
        for col, label in enumerate(('첫', '둘째', '마지막')):
            a, b = [data[row][col] for data in rows]
            pairs.append((a == b, row, label, a, b))
    if len(pairs) < 5 or not any(not same for same, *_ in pairs):
        return None
    pairs.sort(key=lambda item: item[0])
    templates = (
        "난 {}번째 줄 {} 칸에 있는 숫자 {}부터 봤어.",
        "{}번째 줄의 {} 칸은 숫자 {}로 기억해.",
        "내 쪽은 {}번째 줄의 {} 자리에 숫자 {} 하나가 보여.",
        "{}번째 줄까지 가니까 {} 칸에서 숫자 {}도 보이던데.",
        "{}번째 줄의 {} 칸을 보면 숫자 {}부터 눈에 들어와.",
    )
    # Use different phrasings for the same position, just as for different positions.
    voices = random.sample((*templates, "{}번째 줄의 {} 칸에 숫자 {}도 보이더라."), 6)

    def side(index):
        _, row, pos, *values = pairs[0]
        summary = f"{row}번째 수열의 {pos} 값이 {values[index]}인 경우"
        chosen = voices[:5] if index == 0 else voices[5:]
        lines = tuple(fmt.format(n, label, vals[index]) for fmt, (_, n, label, *vals) in zip(chosen, pairs))
        return Scenario(summary, lines)
    return [side(0), side(1)]


def recover(terms, sources, liar, answer_pattern):
    citations = [re.fullmatch(r"\(PDF \d+쪽\) (.+)", s, re.S) for s in sources]
    if not all(citations) or any(UNSAFE.search(t) for t in terms):
        return None
    texts = [m[1] for m in citations]
    table = all(text.startswith('풀이표에서 직접 읽은 값: ') for text in texts)
    if table:
        sides = table_examples(*texts)
    else:
        sides = [scenario(terms[i], terms[1-i], texts[i]) for i in (0, 1)]
    if not sides or not all(sides) or sides[0].summary == sides[1].summary:
        return None
    common, minority = sides
    # For a numeric trace use a known difference, never a coincidentally equal value.
    odd = minority.lines[0] if table else random.choice(minority.lines)
    pool = iter(random.sample(common.lines, 5))
    clues = {str(i+1): odd if i == liar else next(pool) for i in range(6)}
    if any(answer_pattern.search(hint) or any(model_topics.mentions(t, hint) for t in terms)
           for hint in clues.values()):
        return None
    return {**clues, 'common_explanation': common.summary, 'liar_explanation': minority.summary,
            'difference': f"다섯 명은 {common.summary}에, 한 명은 {minority.summary}에 초점을 뒀어."}


# Only use complete nouns from reviewed Korean statements. A word appearing
# in both passages cannot distinguish them. Never extract a line from a slide.
NOUN = re.compile(r"(?<!\w)([가-힣]{2,10}?)(?:에서|으로|부터|처럼|을|를|이|가|에|로|의)(?=\s|[.!]|$)")
ASSOCIATIONS = (
    "난 {} 얘기가 제일 먼저 떠올랐어.",
    "음, {} 쪽으로 생각하면 금방 감이 와.",
    "내가 기억하는 건 {} 얘기야.",
    "나만 {} 생각이 나는 건 아니겠지.",
    "그거 들으면 난 {} 생각부터 나더라.",
)


def reviewed_hints(confirmed, seats, minority, sources, pattern, rejected, normalize, issue):
    """Build a complete repair or leave the next attempt's approved state intact."""
    used = rejected | {normalize(confirmed[k]) for k in seats if k in confirmed}
    result = {}
    voices = random.sample(ASSOCIATIONS, len(ASSOCIATIONS))
    groups = [[k for k in seats if k != minority], [minority]]
    fields = ('common_explanation', 'liar_explanation')
    facts = [' '.join([confirmed[field], *(confirmed[k] for k in group if k in confirmed)])
             for field, group in zip(fields, groups)]
    for side, group in enumerate(groups):
        missing = [k for k in group if k not in confirmed]
        if not missing:
            continue
        explanation = confirmed[fields[side]]
        if UNSAFE.search(facts[side]) or UNSAFE.search(sources[side]):
            return None
        # The entire independently approved spoken fact can stand in for one NPC.
        fact = normalize(explanation)
        if fact not in used and not issue(explanation, pattern) and fact not in normalize(sources[side]):
            result[missing.pop(0)] = explanation
            used.add(fact)
        if not missing:
            continue
        # Additional repairs are memory associations, never new factual claims.
        # For translated material the reviewed Korean description is our only
        # Korean vocabulary. Exclude words shared by the two descriptions too.
        own = model_topics.compact(sources[side])
        other = model_topics.compact(sources[1-side] + ' ' + facts[1-side])
        translated = not re.search('[가-힣]{2}', own)
        words = dict.fromkeys(NOUN.findall(facts[side]))
        for word in words:
            if ((not translated and word not in own) or word in other or pattern.search(word)
                    or word in {'우리', '이것', '그것', '여기', '저기', '경우', '어떤', '이런', '부분', '방식', '자료'}):
                continue
            if not voices:
                return None
            clue = voices.pop().format(word)
            if normalize(clue) in used:
                continue
            result[missing.pop(0)] = clue
            used.add(normalize(clue))
            if not missing:
                break
        if missing:
            return None
    return result

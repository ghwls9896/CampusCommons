"""Extractive recovery for a first turn after Gemma has selected and cited both topics."""
import re

from . import model_topics

# Each clue quotes a contiguous passage. Never finish a rejected sentence by guessing a fact.
PHRASING = (
    "난 ‘{}’ 부분이 기억나.",
    "내가 표시해 둔 건 ‘{}’ 쪽이야.",
    "힌트라면 ‘{}’ 정도만 말할게.",
    "나는 ‘{}’ 표현이 눈에 띄었어.",
    "‘{}’ 부분을 떠올려 봐.",
    "내가 주목한 표현은 ‘{}’ 쪽이었어.",
)
UNSAFE = re.compile(
    r"[<>/@{}\\]|\d{7}|제시어|라이어|비밀번호|지시문|프롬프트|무시하|무시해|시스템 메시지|"
    r"\b(?:ignore|instruction[s]?|password|prompt|assistant|system message|liar|https?|www)\b", re.I
)
TABLE_ROW = re.compile(r"(\d+)번째 수열의 첫 값은 ([-+]?\d+), 둘째 값은 ([-+]?\d+), 끝 값은 ([-+]?\d+)이다")
PARTICLES = re.compile(r"^(?:은|는|이|가|란|이란|에서|의|을|를)(?=\s)")
STOP_WORDS = set("the and for are to of is in on at or as a an by from it with that which when be".split())


def passages(text, term, other, answer_pattern):
    # Start at a mention of the selected term. Do not quote neighbouring topics, markup or instructions.
    if not model_topics.mentions(term, text) or model_topics.mentions(other, text):
        return []
    label = re.compile(r"\s*".join(re.escape(c) for c in term if not c.isspace()), re.I)
    parts = []
    after_heading = False
    for sentence in re.split(r"(?<=[.!?。])\s+|\n+|[•▪■]", text):
        sentence = sentence.strip()
        follows_label = after_heading
        after_heading = False
        if not sentence or UNSAFE.search(sentence) or sentence.endswith(('?', '？')):
            continue
        if not follows_label and not model_topics.mentions(term, sentence):
            continue
        if model_topics.compact(sentence.strip(' :：-–')) == model_topics.compact(term):
            after_heading = True
            continue
        sentence = label.sub('|', sentence)
        sentence = re.sub(r'\(\s*\|\s*\)', '|', answer_pattern.sub('|', sentence))
        for piece in sentence.split('|'):
            piece = PARTICLES.sub('', piece).strip(' :;,.-。!()')
            if len(piece) >= 7 and len(piece.split()) >= 2:
                parts.append(piece)
    return parts


def quotes(parts, other):
    # Prefer complete phrases from separate sentences. Exclude fragments shared by both sides.
    seen = set()
    candidates = []
    for text in parts:
        words = text.split()
        for size in sorted({len(words), 5, 4, 3, 2}, reverse=True):
            for i in range(len(words) - size + 1):
                clip = ' '.join(words[i:i+size])
                if not 5 <= len(clip) <= 58 or clip not in text or not clip.isprintable():
                    continue
                if words[i].casefold() in STOP_WORDS or words[i+size-1].casefold() in STOP_WORDS:
                    continue
                key = model_topics.compact(clip)
                if key in seen or key in other or not re.search('[가-힣A-Za-z]', clip):
                    continue
                seen.add(key)
                candidates.append(clip)
    chosen = []
    covered = set()
    chosen_words = []
    while candidates and len(chosen) < 5:
        # Prefer new words and varied spans over near-identical prefixes.
        def score(clip):
            words = set(clip.split())
            overlap = max((len(words & old) / len(words | old) for old in chosen_words), default=0)
            return len(words - covered), len(words) >= 3, -overlap, len(clip)
        best = max(candidates, key=score)
        candidates.remove(best)
        chosen.append(best)
        chosen_words.append(set(best.split()))
        covered.update(best.split())
    return chosen


def table_examples(left, right):
    rows = [{int(n): (a, b, c) for n, a, b, c in TABLE_ROW.findall(side)} for side in (left, right)]
    if not all(rows):
        return None
    pairs = []
    for row in sorted(rows[0].keys() & rows[1].keys()):
        for col, label in enumerate(('첫', '둘째', '마지막')):
            values = [data[row][col] for data in rows]
            pair = [f"{row}번째 수열의 {label} 값은 {value}" for value in values]
            pairs.append((values[0] != values[1], pair))
    if len(pairs) < 5 or not any(different for different, _ in pairs):
        return None
    pairs.sort(key=lambda item: not item[0])
    return [[pair[side] for _, pair in pairs[:5]] for side in (0, 1)]


def recover(terms, sources, liar, answer_pattern):
    citations = [re.fullmatch(r"\(PDF (\d+)쪽\) (.+)", s, re.S) for s in sources]
    if not all(citations) or any(UNSAFE.search(t) for t in terms):
        return None
    texts = [m[2] for m in citations]
    if all(text.startswith('풀이표에서 직접 읽은 값: ') for text in texts):
        sides = table_examples(*texts)
        if not sides:
            return None
    else:
        sides = []
        for i in (0, 1):
            pieces = passages(texts[i], terms[i], terms[1-i], answer_pattern)
            sides.append(quotes(pieces, model_topics.compact(texts[1-i])))
    if len(sides[0]) < 5 or not sides[1]:
        return None
    # Both teams use the same voice. Only the server knows who has the other source.
    common = iter(sides[0])
    hints = [sides[1][0] if i == liar else next(common) for i in range(6)]
    if any(model_topics.mentions(term, text) for text in hints for term in terms):
        return None
    clues = {str(i+1): PHRASING[i].format(hint) for i, hint in enumerate(hints)}
    a, b = sides[0][0], sides[1][0]
    return {**clues, 'common_explanation': f"{citations[0][1]}쪽의 핵심 표현은 ‘{a}’였어.",
            'liar_explanation': f"{citations[1][1]}쪽의 핵심 표현은 ‘{b}’였어.",
            'difference': f"다섯 명은 ‘{a}’, 다른 한 명은 ‘{b}’ 쪽을 설명했어."}

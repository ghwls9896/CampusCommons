# 운영 라이어룸

라이어룸 입장 시 서버가 방 코드를 미리 발급한다. NPC는 01~06번, 플레이어는 07~10번을 쓴다. 다른 사람이 앉은 의자로 참가하면 빈 의자 번호를 안내한다. 방장 포함 최대 4명이 같은 코드를 사용한다. 옷과 머리 모양은 각 클라이언트가 로비와 같은 형식으로 전송하며, 장착 효과는 서버가 확인한 계정 정보로 표시한다.

방장이 PDF와 범위를 선택하고 게임을 시작하면 전원에게 ‘준비중’이 표시된다. Gemma는 선택한 본문에서 두 제시어와 쪽수·근거를 고른다. 서버가 원문과 대사를 검토한다. 발언 6개는 방장이 클릭해 진행하며 발언 중에도 채팅할 수 있다. 여섯 번째 발언을 마치면 서버가 60초를 센다. 방장만 지목을 확정할 수 있고 팀 전체에 같은 결과가 표시된다. 시간이 지나면 미지목으로 정답을 공개하고 보상은 지급하지 않는다.

첫 토론을 시작할 때 같은 역할과 제시어로 두 번째 발언을 미리 준비한다. 방장은 첫 토론에서 ‘한번 더’를 한 번만 선택할 수 있다. 대사가 준비되면 바로 시작하고, 준비 중 선택하면 팀 전체가 기다린다. 준비 실패 시 지목할 수 있도록 토론으로 돌아온다. 두 번째 발언이 모두 끝나면 다시 60초 동안 토론한다. 먼저 지목하거나 시간이 끝나면 이미 전송한 모델 요청이 돌아온 뒤 남은 생성을 생략한다.

기존 로비 서버의 /v1/liar/api 아래에서 계정 인증을 확인한다. 새 클라이언트는 /team-room, /join의 team=true, /seats의 appearance와 looks, /state의 turn·progress·remaining_ms·result, /again, 방장 전용 /vote를 사용한다. 기존 /room 방은 개인별 투표 규칙을 유지하고 서로 다른 버전의 혼합 입장은 거부한다. 서버를 먼저 적용한 뒤 모든 참가자가 새 앱으로 같은 방에 들어온다.

원본 PDF는 파싱 후 닫고 발췌문·방 상태는 단일 워커 메모리에 최대 1시간 보관한다. 서버 재시작 시 방이 사라진다. 한 번에 한 방씩 생성한다. 최근 24시간 동안 서버 전체 60회, 방장 계정당 20회까지 생성을 시작할 수 있다. 참가자의 한도는 소모하지 않는다. 각 시도는 24시간 뒤에 집계에서 빠지며 서버 프로세스를 재시작하면 횟수가 초기화된다. 최초 생성과 추가 발언 사전 생성은 각각 1회로 계산하므로 한 판에 최대 2회가 차감된다. ‘한번 더’를 누르지 않아도 사전 생성을 시작하면 집계한다. 생성 실패와 취소도 한도에 포함한다. 한 번의 생성은 여러 모델 호출을 포함한다. 남은 무료 생성 한도가 없으면 추가 발언 없이 지목만 할 수 있다.

Modal 1.7.0으로 Tools/liar_game/modal_gemma.py를 배포한다. 매달 워크스페이스에서 무료 컴퓨팅 크레딧 30달러, 월 사용 상한 25달러, 실제 지출 상한 0달러를 확인하고 LIAR_FREE_UNTIL에 같은 월의 만료일(UTC)을 지정한다. L4 0~1대, 유휴 종료 10초, Volume 없음. Render에만 LIAR_FREE_UNTIL, LIAR_LLM_MODEL=gemma-4-E4B-it, LIAR_LLM_API_URL, LIAR_LLM_API_KEY를 설정한다. 인증값은 전용 프록시 ID와 비밀값을 콜론으로 연결한다. URL은 코드의 GEMMA_ENDPOINT와 정확히 일치해야 한다. 다른 모델로 자동 전환하지 않는다. 앱의 날짜·횟수 제한은 Modal의 청구 한도를 대체하지 않는다.

Unity는 업로드 시 model_select=true를 보내고 /start에는 session_id만 보낸다. 긴 자료는 선택 범위에 걸쳐 발췌해 요청하고, 원문 검증 실패 시 한 번 더 시도한다. 스캔 이미지 OCR은 지원하지 않는다. 기존 클라이언트의 두 제시어 지정 요청도 지원한다.

한 턴에서 같은 근거를 쓰는 NPC 5명의 발언을 한 요청으로 묶고, 다른 근거의 1명은 따로 생성한다. 해설 생성과 사실 검토에는 두 근거를 함께 사용한다. 자동 출제에서 재시도가 없을 때 첫 턴은 제시어 선정, 발언 두 묶음, 해설, 사실 검토로 모델 요청이 5회다. 추가 턴은 발언 두 묶음과 검토로 3회다. 실패 시 승인된 문장은 두고 빠지거나 반려된 문장만 다시 작성한다. 매 턴 하나의 HTTP 클라이언트를 쓰고 턴이 끝나면 닫는다. GPU 예열 요청은 보내지 않는다.

친구가 참가하면 방장 화면에서 다른 방 참가 입력란과 버튼을 숨긴다. 마지막 친구가 떠나면 좌석 갱신 때 다시 표시한다. 말풍선과 발언 기록, 결과 화면에서는 같은 대사와 간투사를 표시한다. 결과에서 팀 지목과 실제 라이어를 맨 위에 표시하고, 여섯 명이 말한 내용을 턴별로 정리한 다음 핵심 차이를 보여 준다. 생성 결과에 사실 오류와 유사 발언이 생길 수 있다. 아래는 원본 개발 서버 설명이며 운영 Unity는 로비 주소만 사용한다.

# Unity 라이어 게임 API

마피아 룸 Unity 클라이언트가 업로드한 PDF에서 제시어 후보를 찾습니다. 서버가 서로 다른 두 제시어의 역할을 무작위로 배정하고 Qwen으로 검증한 대사 6개를 세션에 저장합니다. Unity가 발언 표시, 투표 UI와 시네마틱을 담당합니다.

## 독립 Qwen 서버 개발용 실행

저장소 루트에서 라이어 게임 전용 Python 환경을 사용합니다. 아래는 PowerShell 예시입니다.

    python -m pip install -r backend/liar_game/requirements.txt
    $env:LIAR_LLM_API_URL = 'http://127.0.0.1:9931/v1/chat/completions'
    $env:LIAR_LLM_MODEL = '<로컬 서버의 모델 ID>'
    python -m uvicorn backend.liar_game.app:app --host 127.0.0.1 --port 8000 --workers 1

인증을 요구하는 모델 서버에서는 LIAR_LLM_API_KEY를 실행 환경에서 설정합니다. 키를 설정하면 Bearer 헤더로 보냅니다.

원본 PR #84의 MafiaSession 프리팹에서 LiarGameBackend의 Base Url은 API 접두사 없이 서비스 주소를 사용합니다. 로컬 기본값은 http://127.0.0.1:8000입니다. 팀 API가 8000을 점유한 환경에서는 다른 포트로 실행하고 Base Url도 그 포트에 맞춥니다.

## 요청과 응답

| POST 경로 | 요청 | 성공 응답 |
|---|---|---|
| /api/upload | multipart 파일 필드 pdf | session_id, filename, pages, concepts, excerpt |
| /api/start | session_id (이전 클라이언트는 first_concept와 second_concept도 지정) | round_id, names, total_turns, progress=1, lines |
| /api/next | session_id, round_id, progress | progress, done |
| /api/vote | session_id, round_id, candidate | correct, chosen, chosen_name, liar, liar_name, concept, liar_concept, common_explanation, liar_explanation, difference |

- PDF는 최대 10 MiB·선택 범위 1,000쪽입니다. 추출 가능한 텍스트가 있어야 제시어의 근거를 찾을 수 있습니다.
- /api/start 응답의 lines에는 speaker, round, text만 들어갑니다. 이름 배열과 배열 순서는 Unity의 NPC 6명과 일치합니다. 제시어 역할과 라이어 이름은 성공한 투표 응답에서 처음 공개합니다.
- progress는 2부터 7까지 순서대로 보내며, 7에서 대화가 끝납니다. 저장된 진행만 확인하므로 추가 AI 생성 요청은 발생하지 않습니다.
- 이전 round_id, 턴 건너뛰기, 대화 종료 전 투표에는 409가 반환됩니다. 같은 선택의 투표를 재시도하면 같은 결과를 반환합니다. Qwen 연결 설정이 없거나 대사·해설 검증에 실패하면 라운드를 생성하지 않습니다.
- 세션과 라운드는 한 서버 프로세스의 메모리에 저장합니다. 서버 재시작 후에는 PDF를 다시 업로드해야 합니다. 다중 워커나 공용 서버 배포에 필요한 세션 공유 및 접근 정책은 별도 적용 대상입니다.

## 발언 생성 진단

- 게임 시작 시 PDF 정의와 설명을 근거로 대사와 해설을 생성합니다. 모델 서버의 OpenAI 호환 채팅 경로는 JSON Schema 응답 제한을 지원해야 합니다. 대사는 반말 종결을 지정하고, 사실·말투 검증을 통과한 항목은 보존합니다.
- 서버 로그에서 같은 dialogue 식별자의 phase, reason, fields를 확인합니다. 숫자 키는 NPC 발언, 이름이 있는 키는 개념 해설 항목입니다.
- reason 값은 accuracy(사실), tone(말투), term_leak(제시어 또는 역할 노출), json_format(응답 형식), comparison_validation(해설의 사실), response_length(모델 응답 잘림), field_length(개별 항목 길이)로 구분합니다. PDF 본문과 발언 원문은 진단 로그에 남기지 않습니다.

## 계약 검사

    python -m pip install -r backend/liar_game/requirements-test.txt
    python -m unittest backend.liar_game.check_api -v

검사는 합성 PDF와 제어한 모델 응답으로 네 경로와 라운드 상태를 확인합니다. 실행한 Unity·Qwen 검증 범위는 작업 문서에서 확인할 수 있습니다. [CC-85 검증 기록](../../docs/tasks/cc-85.md)
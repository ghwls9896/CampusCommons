# STYLE SHOP 코인

코인은 계정별로 적립하고 스타일 상점에서 쓰는 재화다. 시작 잔액은 0코인이다. 15레벨(4,200 XP)에 도달한 뒤에도 같은 기준으로 코인을 얻을 수 있다. 계정 XP와 레벨별 외형 보상은 [계정 경험치와 레벨 보상](GAME_PROGRESSION.md)을 따른다.

## 어디에서 얼마나 버나요?

| 활동 | 개인별 지급 기준 | 예시 |
|---|---|---|
| 로비 공부 | 서버가 인정한 공부 시간 60초당 1코인. 60초 미만의 시간은 다음 공부 구간으로 이월한다. 코인 도입 시각 이후 구간부터 집계한다. | 35초 공부 후 쉬었다가 40초 공부하면 1코인과 잔여 15초 |
| 2인 퀴즈 | 서버가 계산한 개인 경기 XP 합계를 10으로 나눈 뒤 정수로 반올림한다. 0.5는 올림하며 한 경기 최대 10코인이다. | 경기 XP 44는 4코인, 45는 5코인 |
| 일반 탈출 | 문제별 첫 답이 정답이면 쉬움 1, 보통 2, 어려움 2코인. 정답이 하나 이상이고 필수 문제를 모두 제출한 뒤 탈출에 성공하면 각각 3, 4, 6코인을 추가한다. | 보통에서 첫 답 정답 3개로 탈출하면 10코인. 중도 종료하면 6코인 |
| 탈출 타임어택 | 밝음은 첫 답 정답당 1코인, 어두움은 2코인. 출제 세트의 처음 10문제까지 보상 라운드 1회로 정산한다. 같은 세트를 다시 풀면 연습이다. | 어두움에서 10문제를 모두 맞히면 20코인 |
| 라이어룸 | 결과가 공개된 라운드에서 기한 내 투표한 개인에게 2코인. 라이어를 맞히면 3코인을 더한다. 미투표·지각 투표는 0코인이다. | 유효한 오답 투표 2코인, 정답 투표 5코인 |

로비에서만 공부하면 첫 블라우스까지 누적 30분, 이펙트 하나까지 1시간 40분이다. 여러 공간에서 번 코인은 한 잔액에 합산한다. 같은 계정의 같은 경기 결과나 공부 구간을 서버에 재전송해도 지급은 한 번이다.

## 무엇을 살 수 있나요?

상의 3개, 하의 2개, 모자 2개, 안경 4개, 신발 2개, 이펙트 4개로 유료 상품은 17개다. 전부 구매하는 데 975코인이 든다. 아래 가격은 [상점 기획 이슈 #75](https://github.com/ghwls9896/CampusCommons/issues/75)의 합의와 [DB 상품 목록](../../supabase/migrations/20261207052918_shop_coins.sql)을 따른다.

| 분류 | 상품 ID | 가격(코인) |
|---|---|---:|
| 상의 | `clothing:Top:Blouse` | 30 |
| 상의 | `clothing:Top:Dress Sleeveless` | 60 |
| 상의 | `clothing:Top:Shirt` | 45 |
| 하의 | `clothing:Bottom:Long Skirt` | 40 |
| 하의 | `clothing:Bottom:Tracksuit Pants` | 40 |
| 모자 | `clothing:Hat:Baseball cap` | 40 |
| 모자 | `clothing:Hat:Beanie` | 40 |
| 안경 | `clothing:Glasses:Classic Round Glasses Clear` | 50 |
| 안경 | `clothing:Glasses:Classic Round Glasses Tinted` | 50 |
| 안경 | `clothing:Glasses:Classic Square Glasses Clear` | 50 |
| 안경 | `clothing:Glasses:Classic Square Glasses Tinted` | 50 |
| 신발 | `clothing:Shoes:Flats` | 40 |
| 신발 | `clothing:Shoes:Suit Shoes` | 40 |
| 별빛 파티클 | `fx:cyan_orbits` | 100 |
| 하트·반짝이 | `fx:violet_stars` | 100 |
| 발자국·잔광 | `fx:golden_halo` | 100 |
| 비눗방울 | `fx:silver_sparks` | 100 |

기본 상의(`starter:Top`), 하의(`starter:Bottom`), 신발(`starter:Shoes`)은 처음부터 무료로 장착한다. 기본 프리팹에서 각각 TShirt, Pants, Basketball Shoes로 해석된다. 상점에서는 기본 의상과 중복되는 예전 ID `clothing:Top:TShirt`, `clothing:Bottom:Pants`, `clothing:Bottom:Cargo Shorts`, `clothing:Shoes:Basketball Shoes`를 숨긴다. 설치 에셋 중 Pilot Glasses Clear와 Pilot Glasses Tinted는 안경 목록의 네 자리 밖에 있다.

## 구매와 확인

구매 요청에는 상품 ID 하나만 보낸다. DB는 로그인한 계정의 잔액과 상품 가격을 확인한 뒤 차감과 소유권 등록을 한 번에 처리한다. 이미 소유한 상품은 다시 차감하지 않는다. 과거 테스트에서 무료로 받은 로컬 기록은 보존하며, 현재 유료 상품 소유 여부는 서버의 계정별 구매 기록에서 읽는다.

1. Sunbox가 설치된 Unity 6000.4.5f1에서 `CAMPUS_SUNBOX_AVATAR`를 켜고 로비에 로그인한다. 상점 NPC 옆에서 **F**를 눌러 여섯 분류별 상품 수와 가격을 위 표와 대조한다. 남성·여성 아바타 모두 같은 17개를 표시해야 한다.
2. **I**로 인벤토리를 열어 무료 기본 의상 3개를 확인한다. 잔액이 0인 계정에서 블라우스(30코인)를 구매할 수 없는지 확인한다.
3. 30코인 이상 보유한 테스트 계정으로 블라우스를 구매한다. 잔액이 정확히 30코인 줄고 인벤토리에 1개 생기는지 확인한다. 구매를 재시도한 뒤 재로그인해 잔액과 소유 개수가 유지되는지 확인한다. 다른 계정으로 로그인해 각 계정의 잔액과 인벤토리를 확인한다.

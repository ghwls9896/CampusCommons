# CampusCommons — 3D 아바타 설치 및 사용 가이드

## 팀원용 빠른 설정

Unity **6000.4.5f1**에서 **Package Manager → My Assets**를 열고 **Stylized Customizable Avatars FREE**를 프로젝트에 Import합니다. 목록에 없으면 아래 Asset Store 페이지에서 자신의 Unity 계정에 먼저 추가합니다. 임포트와 컴파일이 끝나면 **CampusCommons → Setup → Prepare Sunbox Avatar**를 누릅니다.

이 메뉴는 로컬 원본에서 `LibraryAvatar.prefab`과 `LibraryMovement.controller`를 준비하고 Standalone에 `CAMPUS_SUNBOX_AVATAR`를 추가합니다. 이미 준비된 파일과 다른 심볼은 유지합니다. 원본과 생성된 리소스는 Git에서 제외합니다. 심볼을 추가하면서 생긴 `ProjectSettings/ProjectSettings.asset`의 해당 변경은 빌드 PC에만 둡니다. 컴파일 후 로비에서 **V**로 3인칭을 선택하면 캐릭터를 볼 수 있습니다. 공부 판정까지 실행하는 순서는 [팀원용 실행 안내](distribution/DESKTOP.md#unity-편집기에서-공부-인식-준비)에 있습니다.

## 1. 작업 개요

기존 CampusCommons 도서관의 기본 도형 캐릭터를 Unity Asset Store의 **Stylized Customizable Avatars FREE** 기반 캐릭터로 교체하고 커스터마이징 기능을 개발했습니다.

- 담당자: GongBeak
- Issue: #19
- Draft PR: #20
- 작업 브랜치: `feat/cc-19-avatar-customization`
- 개발 Unity 버전: `6000.4.5f1`

### 구현 기능

- 남성·여성 캐릭터 선택
- 헤어스타일 및 머리색 변경
- 피부색 변경
- 상의·하의·신발·모자·안경 변경
- 걷기·달리기 애니메이션
- R키 손 흔들기
- E키 착석 자세 및 위치 보정
- C키 커스터마이징 메뉴
- 실시간 캐릭터 미리보기 기능 코드

## 2. 사용 에셋 및 필수 환경

**Stylized Customizable Avatars FREE**

https://assetstore.unity.com/packages/3d/characters/humanoids/stylized-customizable-avatars-free-230391

Unity에서 다음 항목을 준비해야 합니다.

1. `Window → Package Manager → My Assets`에서 해당 에셋을 Import합니다.
2. Unity UI(uGUI) 패키지 `com.unity.ugui`가 설치되어 있는지 확인합니다.
3. `Window → Package Manager → Built-in → Animation` 모듈이 활성화되어 있는지 확인합니다.

Sunbox를 설치하지 않았을 때는 `CAMPUS_SUNBOX_AVATAR` 심볼을 설정하지 않습니다. 각 아바타 스크립트의 대체 구현으로 컴파일되며, 프리팹이 없으면 기본 캐릭터를 사용합니다. 설치 후에는 아래 선택적 활성화 절차를 따릅니다.

## 3. 파일 구조

팀에서 직접 개발한 스크립트는 다음 위치에 있습니다.

```text
Assets/
└── TeamAvatar/
    ├── LibraryAvatarMotion.cs
    ├── LibraryAvatarCustomizerUI.cs
    ├── LibraryAvatarSitPose.cs
    └── LibraryAvatarPreview.cs
```

각 파일의 `.meta` 파일도 함께 유지해야 합니다.

별도로 필요한 아바타 프리팹과 Animator Controller의 경로는 다음과 같습니다.

```text
Assets/
└── Resources/
    └── TeamAvatar/
        ├── LibraryAvatar.prefab
        └── LibraryMovement.controller
```

이 두 파일은 Sunbox 에셋에서 파생된 파일이므로 라이선스 확인 없이 공개 저장소에 재배포하지 않습니다.

## 4. LibraryAvatar 프리팹 준비

1. Project 창에서 `t:Prefab Avatar`로 검색합니다.
2. Sunbox 에셋의 Avatar 프리팹을 찾습니다.
3. `AvatarCustomization` 컴포넌트가 연결되어 있는지 확인합니다.
4. 프리팹을 복제하고 이름을 `LibraryAvatar`로 변경합니다.
5. `Assets/Resources/TeamAvatar/` 폴더에 복제본을 넣습니다.

런타임에서는 다음 경로로 프리팹을 불러옵니다.

`Resources.Load<GameObject>("TeamAvatar/LibraryAvatar")`

프리팹을 준비한 후 아바타에 남성·여성 모델과 의상 참조가 정상적으로 연결되어 있는지 확인해야 합니다.

## 5. LibraryMovement 컨트롤러 준비

1. `Assets/SunboxGames/Avatars/Animations` 폴더를 엽니다.
2. `AvatarAnimator_Locomotion.controller`를 찾습니다.
3. `Ctrl + D`로 복제합니다.
4. 이름을 `LibraryMovement`로 변경합니다.
5. `Assets/Resources/TeamAvatar/` 폴더에 넣습니다.

사용하는 Animator 파라미터:

| 파라미터 | 기능 |
|---|---|
| MoveX | 좌우 이동 |
| MoveY | 앞뒤 이동 |
| Wave | 손 흔들기 |
| IsSitting | 착석 상태 |
| Blend | 기존 블렌드 트리 구성 요소 |

현재 달리기는 별도 Run 애니메이션 대신 이동 애니메이션 재생 속도 증가 방식으로 구현했습니다.

## 6. Unity Input Manager 설정

`Edit → Project Settings → Input Manager → Axes`

다음 입력 이름이 존재하는지 확인합니다.

| Name | 키 |
|---|---|
| Submit | return |
| Cancel | escape |
| Horizontal | a/d, 좌우 방향키 |
| Vertical | w/s, 상하 방향키 |
| Mouse X | 기존 설정 유지 |
| Mouse Y | 기존 설정 유지 |

필요한 입력만 추가하고 기존 팀 프로젝트의 입력 설정은 임의로 초기화하지 않습니다.

## 7. 남성 캐릭터 오류 해결

Sunbox 에셋 테스트 중 남성 캐릭터를 변경하면 다음 오류가 발생했습니다.

`NullReferenceException — AvatarCustomization.UpdateHair_Internal()`

수정 대상:

`Assets/SunboxGames/Avatars/Scripts/AvatarCustomization.cs`

기존 588행 부근의 모자 검색 코드를 다음과 같이 수정했습니다.

```csharp
UClothingItem hatClothingInstance = CurrentBase
    .GetComponentsInChildren<UClothingItem>()
    .FirstOrDefault(item =>
        item != null &&
        item.ClothingItem != null &&
        item.ClothingItem.SlotType == SlotType.Hat);
```

의상 정보가 비어 있는 항목에 접근하는 것을 방지하는 수정입니다.

이 수정은 공개 GitHub에 Sunbox 원본 파일을 업로드하는 대신, 에셋 설치 후 필요한 경우 직접 적용하도록 안내합니다.

## 8. 착석 위치 보정

기존 `Player.cs`의 착석 기능은 유지하고, 새 아바타의 관절을 조절해 앉는 자세를 구현했습니다.

수정 파일: `LibraryAvatarSitPose.cs`

최종 착석 보정값:

```csharp
[Header("의자 위치 보정")]
public Vector3 sitOffset =
    new Vector3(0f, -0.24f, -0.05f);
```

이 값은 테스트한 도서관 의자에 맞춘 값입니다. 다른 의자 모델에서는 추가 보정이 필요할 수 있습니다.

## 9. Player.cs 연동

현재 아바타 관련 스크립트들은 기존 CampusCommons 플레이어와 연동하도록 개발되었습니다.

Player.cs에서 사용하는 주요 연결 기능:

- `LibraryAvatarMotion` — 걷기, 달리기, 손 흔들기
- `LibraryAvatarCustomizerUI` — 커스터마이징 메뉴
- `LibraryAvatarSitPose` — 앉기 자세 및 위치
- `LibraryAvatarPreview` — 실시간 캐릭터 미리보기

`Player.cs`는 팀 공통 파일이므로 다른 작업자의 변경 사항을 덮어쓰지 않고, 담당자와 조율한 후 최신 버전에 연결 코드를 병합해야 합니다.

Player.cs 연결 코드는 PR #20에 포함되어 있습니다. PR #20 → #18 순서로 통합하며 #4의 퀴즈 입력 연동은 이후 별도로 검증합니다.

## 10. 게임 조작 방법

| 키 | 기능 |
|---|---|
| WASD | 이동 |
| Shift + WASD | 빠른 이동 |
| E | 앉기 / 일어나기 |
| R | 손 흔들기 |
| C | 커스터마이징 열기·닫기 |
| V | 1인칭 / 3인칭 전환 |
| ESC | 커스터마이징 메뉴 닫기 |

커스터마이징 메뉴에서는 성별, 헤어, 머리색, 피부색, 의상 변경을 지원합니다.

외형 동기화를 지원하는 서버에서는 같은 Sunbox 카탈로그를 사용하는 상대에게 몸체·헤어·피부와 의상 및 색상이 로비와 퀴즈룸에서 실시간으로 표시됩니다. 외형을 변경하면 로그인한 계정에 자동 저장되며, 같은 계정으로 다시 로그인하거나 다른 기기에서 같은 Sunbox 카탈로그로 실행하면 복원됩니다. 저장이 실패했을 때는 커스터마이징 메뉴에서 다시 시도하거나 이 기기에서 같은 계정으로 다시 로그인합니다. [로비 통신 규격](multiplayer/LOBBY.md#외형-동기화)

계정 저장에는 Supabase 인증의 기존 `PUT /auth/v1/user`를 사용합니다. `data.campus_avatar_v1`에는 커스터마이징 외형만 담습니다. 로비 표시용 외형과 같은 형식이며, 진척도·소지품·권한 검증에는 사용하지 않습니다.

## 11. 테스트 현황

**기존 개발 프로젝트에서 확인된 기능**

- Sunbox 남녀 캐릭터 정상 표시
- C키 커스터마이징
- 헤어·의상 변경
- 걷기 및 손 흔들기
- E키 착석과 위치 보정
- 기존 플레이어 이동 기능

**추가 검증이 필요한 항목**

- 실시간 3D 미리보기 최종 동작 확인
- 최신 팀 브랜치와 Player.cs 병합 후 실행
- 새로운 팀원 PC에서 Sunbox 설치 및 실행
- 여러 의자 모델에서의 착석 위치 검증
- 기존 포털·퀴즈·마피아 기능과 충돌 여부

## 12. 팀 협업 및 라이선스 주의사항

- 본 작업은 Issue #19 및 Draft PR #20에서 관리합니다.
- `Player.cs`는 공유 파일이므로 담당자 협의 후 병합합니다.
- Unity `.meta` 파일은 삭제하거나 GUID를 임의 변경하지 않습니다.
- Sunbox 외부 에셋은 각 사용자가 라이선스 조건에 따라 설치해야 합니다.
- 검증이 완료되면 PR에 테스트 결과를 기록하고 Ready for review로 변경합니다.
- 담당자 승인 없이 main 브랜치에 직접 병합하지 않습니다.

## Sunbox 선택적 활성화 및 테스트 결과

캐릭터 시스템은 `CAMPUS_SUNBOX_AVATAR` 조건부 컴파일을 사용합니다.

### Sunbox 에셋을 설치하지 않은 경우

- Scripting Define Symbols에 `CAMPUS_SUNBOX_AVATAR`를 등록하지 않습니다.
- 아바타 관련 스크립트는 대체 구현으로 컴파일됩니다.
- `LibraryAvatar.prefab`이 없으면 기존 기본 캐릭터를 사용합니다.

### Sunbox 에셋을 설치한 경우

1. Stylized Customizable Avatars FREE를 Unity Asset Store에서 Import합니다.
2. Unity UI(uGUI)와 Animation 모듈을 확인합니다.
3. **CampusCommons → Setup → Prepare Sunbox Avatar**를 실행하고 Unity의 컴파일이 끝나면 로비에서 캐릭터를 확인합니다. 수동 준비 경로는 위의 4절과 5절에 있습니다.
4. 남성 캐릭터를 변경할 때 모자 검색 오류가 발생하면 위의 7절을 확인합니다.

Sunbox 원본 에셋과 파생 프리팹은 라이선스 확인 없이 공개 GitHub 저장소에 업로드하지 않습니다.

### 검증 결과 — 2026-11-11

테스트 환경: Unity 6000.4.5f1

**Sunbox 미설치 환경**
- 컴파일 오류 없음
- 도서관 정상 실행
- 기본 캐릭터 정상 표시

**Sunbox 설치 환경**
- 남녀 캐릭터 및 커스터마이징 정상
- 걷기·달리기·손 흔들기 정상
- 착석·일어서기 정상
- 실시간 미리보기 정상
- 1인칭·3인칭 전환 정상

미검증 항목: 퀴즈 답변 입력 중 캐릭터 단축키 차단, 최신 main과의 통합, GitHub CI 최종 통과.

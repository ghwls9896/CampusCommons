> 현재 실행본과 검증 범위는 [STATUS.md](STATUS.md)를 먼저 확인하세요. 아래는 재현 가능한 빌드 절차입니다.

# 데스크톱 게임 배포

플레이어는 운영체제에 맞는 **완성 게임 배포본**을 받아 실행합니다. GitHub의 Source code ZIP은 개발 소스이며 완성 게임이 아닙니다.

- macOS: **15.0 이상, Apple Silicon(ARM64)**, Windows: Intel/AMD 64비트(x64).
- 첫 실행에 게임에 동봉된 Python 3.12.11·QEV 모델·라이브러리를 사용자 전용 폴더에 자동 준비합니다. 시스템 Python, PATH, 관리자 권한, pip 명령은 필요 없습니다. Mac 패키지는 압축 약 1.6 GB, 준비 후 약 2.4 GB이며 게임 파일과 별도로 저장 공간이 필요합니다.
- 준비 진행률과 실패 시 재시도를 표시합니다. 준비 중에도 로그인·퀴즈 화면을 쓸 수 있습니다. 다음 실행은 준비된 환경을 재사용합니다.
- 공부 좌석에 앉으면 카메라 미리보기가 켜지고 로컬 QEV 판정이 자동으로 시작됩니다. **일어나기**를 누르면 카메라·모델·모니터 우측 상단 표시가 종료됩니다.
- 운영체제 권한을 확인한 뒤 활성 창에서 현재 화면에 보이는 부분을 확인합니다. macOS는 화면 기록 권한과 ScreenCaptureKit·Vision을 사용합니다. Windows는 Win32의 모니터 좌표와 동봉된 MSS를 사용합니다. 권한과 집계 규칙은 [공부 기록 사용법](../study/RECORDS.md)을 참고하세요.
- 로그인/회원가입·PDF 퀴즈는 인터넷과 운영 중인 서버가 필요합니다. 모델은 설치 및 실행 시 인터넷이 필요 없습니다. 회원가입 이메일 확인 정책은 현재 서버 설정을 따릅니다.
- 배포본에는 계정 프로젝트의 공개 `AccountConnection.json`을 포함합니다. 공용 로비와 2인 퀴즈는 고정 서비스 주소로 접속합니다.

Windows 팀원은 [검토·실행 순서](WINDOWS_TEAM.md)를 먼저 확인하세요.

## Unity 편집기에서 공부 인식 준비

완성 게임을 전달받았다면 macOS에서는 `CampusCommons.app`, Windows에서는 배포 폴더 안의 `CampusCommons.exe`를 실행하세요. 해당 플랫폼의 배포본에는 Sunbox 캐릭터와 QEV 런타임이 들어 있습니다. 아래 절차는 팀원이 프로젝트를 Unity에서 직접 열어 볼 때 사용합니다.

1. 병합 전 #108을 확인하려면 새 폴더에 `git clone --branch feat/cc-66-study-recognition https://github.com/ghwls9896/CampusCommons.git CampusCommons-study`로 받습니다. 병합 후에는 최신 `main`을 받습니다. Unity Hub에서 받은 폴더를 **6000.4.5f1**로 엽니다.
2. 이 프로젝트의 **Package Manager → My Assets**에서 **Stylized Customizable Avatars FREE**를 Import합니다. 컴파일이 끝나면 **CampusCommons → Setup → Prepare Sunbox Avatar**를 누릅니다. 이미 이 프로젝트에서 Sunbox와 활동별 자세를 쓰고 있다면 기존 설정을 재사용합니다. 메뉴를 다시 실행해도 기존 프리팹과 컨트롤러를 유지합니다. [아바타 설정](../AVATAR_SETUP.md)
3. Git과 Python 3.12를 준비한 뒤 저장소 루트에서 **Windows**는 `py -3.12 Tools/webcam/install_runtime.py`, **Apple Silicon Mac**은 `python3.12 Tools/webcam/install_runtime.py`를 실행합니다. 첫 설치는 인터넷을 사용하며 Mac에서는 화면·카메라 도구를 컴파일할 Xcode Command Line Tools도 필요합니다. 이미 이 버전의 개발용 QEV를 준비했다면 재사용할 수 있습니다. [런타임 설치 안내](../../Tools/webcam/README.md)
4. `Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity`를 열고 Play → 로그인 → 로비 좌석 근처에서 **E**를 누릅니다. 요청되는 카메라 권한을 허용하고, macOS에서는 Unity의 화면 기록 권한도 허용합니다. **V**로 3인칭을 선택하고 휴대폰을 들면 머리 위 상태와 손 자세·소품을 함께 확인할 수 있습니다. 화면을 보면서 논문 창과 유튜브 창 사이를 전환하면 모니터 우측 상단에 판정이 표시됩니다. [판정 및 시간 집계](../study/RECORDS.md)

### 라이어룸 NPC

프로젝트를 처음 열 때 Unity 캐시에서 **Lovely Animals PACK**의 검증된 버전을 찾아 자동으로 가져옵니다. 원본 폴더가 있으면 덮어쓰지 않습니다. 처음 사용하는 PC에서는 본인 계정으로 [패키지](https://assetstore.unity.com/packages/3d/characters/animals/lovely-animals-pack-92629)를 **Package Manager → My Assets**에서 한 번 내려받고 **CampusCommons → Setup → Prepare Liar NPCs**를 실행하세요. 다른 버전이거나 일부 파일만 있다면 Package Manager에서 직접 Import한 뒤 확인하세요.

배포 빌드는 캐릭터 6명의 프리팹과 메시가 준비되면 진행합니다. 완성된 게임에는 모델이 포함되며 플레이어는 따로 내려받을 필요가 없습니다.

## 배포자 빌드

각 운영체제에서 해당 배포본을 만듭니다. 빌드 PC만 Unity **6000.4.5f1** 및 해당 Standalone Build Support, [uv](https://docs.astral.sh/uv/getting-started/installation/), Git과 인터넷이 필요합니다. 게임에는 빌드 도구가 필요 없습니다.

Mac 빌드 PC는 macOS 15 이상을 지원하는 Apple Swift 도구 모음이 필요합니다. 기존 에디터 개발용 QEV 설치는 `python3.12 Tools/webcam/install_runtime.py --app-only`로 앱과 캡처 도구를 갱신할 수 있습니다.

처음 설치하거나 빌드할 때 PyTorch 공식 저장소에서 TorchVision의 Faster R-CNN MobileNetV3 Large FPN 가중치(약 74 MiB)를 받아 SHA-256을 확인합니다. 게임은 이 파일을 내장해 오프라인으로 실행합니다. 기존 Unity 편집기용 설치는 위 명령으로 갱신해야 새 탐지기를 사용할 수 있습니다.

1. 빌드할 프로젝트에서 위의 Sunbox Import와 **Prepare Sunbox Avatar**를 마칩니다. 빌드 스크립트가 배포용 QEV 패키지를 준비합니다.
2. `Assets/Account/Resources/AccountConnection.json`의 공개 계정 설정을 확인합니다. Gemini API 키는 서버에서 관리합니다.
3. 해당 OS에서 실행합니다. Unity에서 이 프로젝트가 열려 있으면 먼저 저장하고 닫습니다.

macOS 터미널:
```sh
bash Tools/distribution/build-macos.sh
```
Windows PowerShell:
```powershell
powershell -ExecutionPolicy Bypass -File Tools/distribution/build-windows.ps1
```

기존 모델 캐시를 재사용하려면 Mac은 `--model-source /path/to/qev`, Windows는 `-ModelSource C:\path\to\qev`를 추가합니다. `--reuse-prepared`는 소스/의존성 변경이 없는 패키지 재검사에만 씁니다.

스크립트는 uv 관리 Python을 복사한 **전용 빌드 폴더**에 고정 버전 의존성을 설치하고 모델을 포함합니다. Python/모델 라이선스와 의존성 목록을 동봉합니다. 경로를 한글·공백 포함 경로로 옮겨 오프라인 실제 추론을 통과한 경우에만 ZIP/해시를 생성합니다. Mac/Windows 패키지는 서로 다르며 빌드 전 플랫폼·해시·연결 설정을 검사합니다.

- Mac 결과: `Builds/CampusCommons-macos-arm64/CampusCommons.app`
- Windows 결과: `Builds/CampusCommons-windows-x64/` **폴더 전체**. exe만 배포하지 않습니다.
- 자동 생성 모델/런타임, 빌드 결과는 Git에서 제외합니다. 완성 배포본은 GitHub Release 등의 다운로드 첨부 파일로 배포합니다. 일반 Git 커밋에 수 GB 파일을 올리지 않습니다.
- 공개 배포 전 macOS Developer ID 서명·공증과 Windows 서명/깨끗한 PC 실행 검사를 별도로 수행합니다. 이 저장소에 서명 인증서나 계정 암호를 넣지 않습니다. 현재 Mac에서 만든 로컬 검증본은 공증된 공개 배포본이 아닙니다.

## 준비·복구

런타임은 OS의 LocalApplicationData 아래 `CampusCommons/StudyRuntime/<패키지 SHA256>`에 저장합니다. 임시 폴더 추출이 성공한 뒤 준비 완료 표시를 만듭니다. 동시 실행은 파일 잠금으로 보호하고, 취소·손상 시 다음 실행에 재시도합니다. 웹캠 패널의 **공부 인식 다시 준비**는 현재 추론을 종료하고 동봉 패키지에서 복구합니다. 원본 게임 파일이 손상됐다면 게임 배포본을 다시 받습니다. 다른 게임 창이 추론 중이면 복구를 차단하고 해당 창을 종료하도록 안내합니다.

Intel Mac 및 Windows ARM은 현재 지원 대상으로 검증하지 않았습니다. Windows 네이티브 빌드/실행 결과와 macOS 검증 결과를 혼동하지 않도록 아래 기록을 확인합니다.

## 검증 기록

구현 및 실제 테스트 결과는 작업 인계 문서 `docs/tasks/cc-2.md`에 기록합니다.


## Windows CPU 패키지를 GitHub에서 준비하기

`.github/workflows/windows-runtime.yml`은 Windows runner에서 기존 `prepare_runtime.py`를 실행하고, 경로를 옮긴 뒤 네트워크 없이 모델을 실제 실행해 통과한 패키지만 artifact로 올립니다. QEV의 고정 소스가 CUDA index를 지정하므로, 같은 버전의 `torch/torchvision +cpu` wheel을 공식 CPU index에서 명시적으로 설치한 뒤 CUDA 미포함과 오프라인 추론을 다시 확인합니다. 게임·계정 설정·사용자 영상은 이 workflow에 올리지 않습니다. artifact 보관 기간은 3일입니다.

workflow가 main에 통합된 뒤 Actions → Windows study runtime → Run workflow로 실행합니다. 산출물은 런타임 패키지이며 게임 실행 파일 자체가 아닙니다. `manifest.json`과 `payload.zip`을 `Assets/StreamingAssets/StudyRuntime/`에 놓고 Unity Windows 빌드 메뉴를 실행합니다. `DistributionBuild`가 플랫폼·길이·SHA256을 검사합니다. Mac에서 Windows Mono 모듈로 빌드할 수 있지만 Windows의 GUI·카메라 검증을 대신하지 않습니다.

일반 빌드 스크립트는 QEV의 기본 의존성을 사용합니다. CPU 전용 배포를 재현할 때는 위 workflow의 검증된 artifact를 사용하거나 같은 wheel 교체·동결 목록 갱신·재검증 단계를 수행합니다. GPU 가속 배포와 CPU 배포의 용량·실행 성능을 구분합니다.

Mac 개발 빌드는 환경 변수 `CAMPUS_MAC_SIGN_SHA1`로 로컬 서명 인증서 지문을 지정할 수 있습니다. 서명 검증이 성공하면 이 Mac의 Unity EditorPrefs에 지문을 보관해 다음 빌드에 재사용합니다. 인증서가 지정되지 않은 임시 서명 빌드는 업데이트 시 macOS에서 화면 기록 권한을 다시 요구할 수 있습니다.

using System;
using System.Collections;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace CampusCommons.Webcam
{
    public sealed class LobbyStudyWebcam : MonoBehaviour
    {
        public static LobbyStudyWebcam Instance { get; private set; }

        readonly StudySession session=new StudySession();
        readonly WebcamFrameEncoder encoder = new WebcamFrameEncoder();
        Seat[] seats=Array.Empty<Seat>(); Player player; Seat activeSeat;
        LocalStudyProcess local; WebCamTexture cameraTexture; UnityWebRequest request, windowRequest;
        DesktopStudyStatus desktopStatus;
        bool openingPreview, focused = true;
        string message = "", failure;
        float scanAt;
        StudyStartupDiagnostics startup;
        string failedStartupReport;
        bool repairRuntime;
        LocalStudyProcess warmModel;
        bool warmedThisVisit;
        double seatedAt;
        int focusRevision;
        int? windowRevision;
        double screenEngagedAt = double.NegativeInfinity;
        double presentAt = double.NegativeInfinity;
        const double WebcamEvidenceLifetime = 4;
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        bool screenPromptAttempted, screenPermissionMissing, hostScreenReady;
        const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [System.Runtime.InteropServices.DllImport(CoreGraphics)]
        static extern byte CGPreflightScreenCaptureAccess();
        [System.Runtime.InteropServices.DllImport(CoreGraphics)]
        static extern byte CGRequestScreenCaptureAccess();
#endif
        GUIStyle timerText, noticeText, button;
        public bool IsAvailable {get;private set;}
        public bool IsRunning=>session.Running;
        internal Seat MeasuredSeat => IsRunning && activeSeat && player && activeSeat.occupant == player ? activeSeat : null;
        internal string StudyActivity => MeasuredSeat ? session.Activity : null;
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        MacStudyCamera nativeCamera;
        bool CameraPlaying => nativeCamera?.Playing == true;
        public bool PreviewReady => CameraPlaying && nativeCamera.Jpeg != null;
#else
        bool CameraPlaying => cameraTexture && cameraTexture.isPlaying;
        public bool PreviewReady => CameraPlaying && cameraTexture.width > 16;
#endif
        public string Status=>failure ?? (message.Length>0?message:session.Label);
        internal bool ShowsSeatHud => IsAvailable && !AccountGate.LobbyOverlayOwnsInput;
        bool CanStartFromSeat => IsAvailable && focused && !IsRunning && !openingPreview;

        internal string StatusFor(Player character) =>
            IsAvailable && IsRunning && character && character == player ? Status : null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetInstance() { Instance = null; }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if(FindAnyObjectByType<LobbyStudyWebcam>())return;
            var go=new GameObject("Local study webcam");DontDestroyOnLoad(go);go.AddComponent<LobbyStudyWebcam>();
        }
        void Awake()
        {
            Instance = this;
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            Debug.Log("STUDY_SCREEN_PREFLIGHT granted=" + (CGPreflightScreenCaptureAccess() != 0));
#endif
            Application.runInBackground=true;focused=Application.isFocused;SceneManager.sceneLoaded+=SceneLoaded;Scan();
        }
        void SceneLoaded(Scene scene,LoadSceneMode mode){StopStudy();Scan();}
        void Scan(){player=FindAnyObjectByType<Player>();seats=FindObjectsByType<Seat>(FindObjectsSortMode.None);}
        void Update()
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            if (nativeCamera != null && nativeCamera.Poll(focused, Time.realtimeSinceStartupAsDouble, out double captured))
                session.FrameSeen(captured);
#else
            if (cameraTexture && cameraTexture.isPlaying && cameraTexture.width > 16 && cameraTexture.didUpdateThisFrame)
                session.FrameSeen(Time.realtimeSinceStartupAsDouble);
#endif
            if(Time.unscaledTime>=scanAt){scanAt=Time.unscaledTime+1;Scan();}
            Seat seated=null;
            if(player && player.isActiveAndEnabled && player.currentSpace==Portal.Space.Library)
                foreach(var seat in seats)if(seat && seat.occupant==player){seated=seat;break;}
            if(seated!=activeSeat)
            {
                // Account revocation disables Player before this scan. Release its old seat too.
                if(activeSeat && activeSeat.occupant==player && !seated)ReleaseSeat();
                StopMeasurement(seated && !activeSeat);
                activeSeat=seated;
            }
            IsAvailable=seated;
            MaintainWarmModel();
            if (CanStartFromSeat && failure == null) StartFromSeat();
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            if (IsRunning && focused && !screenPromptAttempted) CheckScreenAccess();
#endif
            if(IsAvailable && focused && !AccountGate.LobbyOverlayOwnsInput && Input.GetKeyDown(KeyCode.F8))ToggleStudy();
            desktopStatus?.Show(Status);
        }
        void MaintainWarmModel()
        {
            var gate = AccountGate.Instance;
            bool inLobby = player && player.isActiveAndEnabled && player.currentSpace == Portal.Space.Library &&
                gate && gate.Ready && gate.Session.IsAuthenticated;
            // Load only local weights during login. Capture still requires a seated,
            // authenticated user and an explicit OS grant.
            bool atLogin = false;
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            atLogin = gate && !gate.Ready && StudyRuntimeBootstrap.Packaged;
#endif
            if (!inLobby && !atLogin)
            {
                ReleaseWarmModel();
                warmedThisVisit = false;
                return;
            }
            if (!warmedThisVisit && !IsRunning && StudyRuntimeBootstrap.Ready && focused)
                PreloadModel();
        }

        void PreloadModel()
        {
            if (warmModel != null && !warmModel.Alive) ReleaseWarmModel();
            if (warmModel != null || !StudyRuntimeBootstrap.Ready) return;
            warmedThisVisit = true;
            warmModel = new LocalStudyProcess();
            try { warmModel.Start(true, 0, primeCamera: !IsAvailable); }
            catch (Exception ex)
            {
                ReleaseWarmModel();
                Debug.LogWarning("STUDY_PRELOAD unavailable=" + ex.GetType().Name);
                return;
            }
            Debug.Log("STUDY_PRELOAD started");
        }

        void ReleaseWarmModel()
        {
            warmModel?.Dispose();
            warmModel = null;
        }

        public void ToggleStudy()
        {
            if (IsRunning || openingPreview) EndStudy();
            else RetryFromSeat();
        }
        void StartFromSeat()
        {
            if (!CanStartFromSeat) return;
            seatedAt = Time.realtimeSinceStartupAsDouble;
            PreloadModel();
            openingPreview = true;
            failedStartupReport = null;
            repairRuntime = false;
            failure = null;
            StartCoroutine(PreparePreview());
        }

        public void StartStudy() => BeginStudy(focused);

        void BeginStudy(bool requestedWhileFocused)
        {
            if(!StudyRuntimeBootstrap.Ready){failure="공부 인식 준비가 끝나면 시작할 수 있습니다.";return;}
            if(!PreviewReady || session.Running || !IsAvailable || !requestedWhileFocused)return;
            var gate = AccountGate.Instance;
            if (!gate || !gate.Ready || !gate.Session.IsAuthenticated) { failure="공부를 시작하려면 로그인해 주세요."; return; }
            var records = StudyRecordService.Instance;
            if (!records || !records.Begin()) { failure=records ? records.SyncStatus : "공부 기록을 준비하고 있습니다. 다시 시도해 주세요."; return; }
            if(!session.Begin(IsAvailable,requestedWhileFocused)){StudyRecordService.Instance.Finish();return;}
            failure = null;
            desktopStatus = new DesktopStudyStatus();
            try { desktopStatus.Start(); }
            catch (Exception e) {
                Debug.LogWarning("Study overlay startup failed: " + e.GetType().Name);
                desktopStatus = null;
            }
            message="모델 준비 중";StartCoroutine(Run(session.Epoch));
        }
        void ReleaseSeat()
        {
            if(!player || !activeSeat || activeSeat.occupant!=player)return;
            bool blocked=!player.isActiveAndEnabled;
            player.Stand();
            if(blocked){var body=player.GetComponent<CharacterController>();if(body)body.enabled=false;}
        }
        public void EndStudy()
        {
            StopStudy();ReleaseSeat();activeSeat=null;IsAvailable=false;
        }
        public void StopStudy() => StopMeasurement(false);

        void StopMeasurement(bool keepWarmModel)
        {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            screenPermissionMissing = false;
#endif
            if (!keepWarmModel) ReleaseWarmModel();
            if (startup != null) startup.Record("stopped");
            startup = null;
            windowRevision = null;
            screenEngagedAt = double.NegativeInfinity;
            presentAt = double.NegativeInfinity;
            session.Stop();StudyRecordService.Instance?.Finish();StopAllCoroutines();
            desktopStatus?.Dispose();
            desktopStatus = null;
            openingPreview = false;
            if(windowRequest!=null){windowRequest.Abort();windowRequest.Dispose();windowRequest=null;}
            if(request!=null){request.Abort();request.Dispose();request=null;}
            if(cameraTexture){cameraTexture.Stop();Destroy(cameraTexture);cameraTexture=null;}
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            nativeCamera?.Dispose();
            nativeCamera = null;
#endif
            encoder.Dispose();
            local?.Dispose();local=null;message="";failure=null;
        }
        void Fail(string value){StopStudy();failure=value;}
        IEnumerator PreparePreview()
        {
            message="카메라 권한 확인 중";
            // Let Update finish the seat transition before opening any device.
            yield return null;
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
                yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
            if(!Application.HasUserAuthorization(UserAuthorization.WebCam)){Fail("카메라 권한이 필요합니다. 시스템 설정에서 허용해 주세요.");yield break;}
            while (!StudyRuntimeBootstrap.Ready)
            {
                var runtime = StudyRuntimeBootstrap.Instance;
                if (!runtime || runtime.Failed)
                {
                    Fail(runtime ? runtime.Status : "공부 인식을 준비할 수 없습니다.");
                    yield break;
                }
                message = runtime.Status;
                yield return null;
            }
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            nativeCamera = new MacStudyCamera();
            try { nativeCamera.Start(); }
            catch (Exception e)
            {
                Debug.LogWarning("STUDY_CAMERA native startup=" + e.GetType().Name);
                Fail("카메라를 열 수 없습니다. 기기 연결과 카메라 권한을 확인한 후 재시도해 주세요.");
                yield break;
            }
#else
            if(WebCamTexture.devices.Length==0){Fail("사용할 수 있는 카메라가 없습니다.");yield break;}
            try{cameraTexture=new WebCamTexture(WebCamTexture.devices[0].name,1280,720,15);cameraTexture.Play();}
            catch(Exception){Fail("카메라를 켤 수 없습니다. 다른 앱의 카메라 사용을 확인해 주세요.");yield break;}
#endif
            float deadline=Time.realtimeSinceStartup+15;message="카메라 준비 중";
            while(!PreviewReady || !session.HasFreshFrame(-1, Time.realtimeSinceStartupAsDouble)){
                if(Time.realtimeSinceStartup>deadline){Fail("카메라 영상을 받지 못했습니다.");yield break;}
                yield return null;
            }
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            if (focused) CheckScreenAccess();
#endif
            Debug.Log("STUDY_CAMERA first_frame seat_ms=" + (int)((Time.realtimeSinceStartupAsDouble - seatedAt) * 1000));
            openingPreview = false;
            message = "";
            // Seating began in focus. An OS sheet or switching apps may have taken focus.
            BeginStudy(true);
        }
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        void CheckScreenAccess()
        {
            // A previous launch (or another game window) cannot grant this process access.
            screenPermissionMissing = CGPreflightScreenCaptureAccess() == 0;
            bool request = screenPermissionMissing && !screenPromptAttempted;
            screenPromptAttempted = true;
            if (request) screenPermissionMissing = CGRequestScreenCaptureAccess() == 0;
            hostScreenReady = !screenPermissionMissing;
            Debug.Log("STUDY_SCREEN_HOST ready=" + hostScreenReady + " requested=" + request);
        }
#endif
        IEnumerator Run(int epoch)
        {
            startup = new StudyStartupDiagnostics($"platform={Application.platform} unity={Application.unityVersion} " +
                $"packaged={StudyRuntimeBootstrap.Packaged} protocol={RuntimePackageManifest.CurrentStudyProtocol} utc={DateTime.UtcNow:O}", line => Debug.Log(line));
            try
            {
                local = warmModel;
                warmModel = null;
                if (local == null)
                {
                    local = new LocalStudyProcess();
                    local.Start(true, desktopStatus?.ProcessId ?? 0);
                }
            }
            catch (Exception e)
            {
                string reason = e is System.IO.FileNotFoundException ? "실행 파일이 없습니다." :
                    e is System.Net.Sockets.SocketException ? "로컬 통신 포트를 예약하지 못했습니다." :
                    e is UnauthorizedAccessException ? "실행 권한이 없습니다." : "로컬 모델 프로세스를 시작하지 못했습니다.";
                repairRuntime = e is System.IO.FileNotFoundException;
                string native = e is System.ComponentModel.Win32Exception systemError ? " os_error=" + systemError.NativeErrorCode : "";
                StartupFailed("launch", reason, "type=" + e.GetType().Name + native);
                yield break;
            }
            const int timeout = 90;
            bool ready = false;
            int configIntervalMs = 250;
            string lastHttp = "not_attempted";
            while (startup.Seconds < timeout)
            {
                UpdateStartupProgress();
                if (!local.Alive)
                {
                    // Give redirected stdout a moment to deliver the final structured error.
                    yield return new WaitForSecondsRealtime(.15f);
                    UpdateStartupProgress();
                    StartupFailed("exit", "모델 프로세스가 종료됐습니다.", "exit=" + local.ExitCode + " http=" + lastHttp);
                    yield break;
                }
                UnityWebRequestAsyncOperation operation;
                try
                {
                    request = UnityWebRequest.Get(local.Origin + "/api/config");
                    request.timeout = 2;
                    operation = request.SendWebRequest();
                }
                catch (Exception e)
                {
                    StartupFailed("http_start", "Unity에서 로컬 연결 요청을 시작하지 못했습니다.", "type=" + e.GetType().Name);
                    yield break;
                }
                while (!operation.isDone && startup.Seconds < timeout)
                {
                    UpdateStartupProgress();
                    yield return null;
                }
                if (!operation.isDone) { lastHttp = "pending"; break; }
                lastHttp = request.result + "/" + request.responseCode;
                if (request.responseCode >= 400)
                {
                    UpdateStartupProgress();
                    StartupFailed("http_response", $"로컬 모델이 준비 요청에 HTTP {request.responseCode} 오류로 응답했습니다.", "http=" + lastHttp);
                    yield break;
                }
                if (request.result == UnityWebRequest.Result.Success)
                {
                    Config config = null;
                    try { config = JsonUtility.FromJson<Config>(request.downloadHandler.text); }
                    catch (ArgumentException) { }
                    if (config == null || config.mode != "fast" || config.interval_ms != 250 ||
                        config.study_protocol != RuntimePackageManifest.CurrentStudyProtocol)
                    {
                        UpdateStartupProgress();
                        StartupFailed("config", "게임과 모델 실행 파일의 설정 또는 버전이 맞지 않습니다.",
                            "http=" + lastHttp + " received_protocol=" + (config?.study_protocol.ToString() ?? "invalid"));
                        yield break;
                    }
                    configIntervalMs = config.interval_ms;
                    ready = true;
                    UpdateStartupProgress();
                    startup.Record("ready http=" + lastHttp + " screen_enabled=" + config.screen_enabled);
                    Debug.Log("STUDY_AUTO_START screenReady=" + config.screen_enabled);
                }
                request.Dispose(); request = null;
                if (ready) break;
                yield return new WaitForSecondsRealtime(.3f);
            }
            if (!ready)
            {
                UpdateStartupProgress();
                StartupFailed("timeout", "90초 안에 준비 응답이 오지 않았습니다.", "http=" + lastHttp);
                yield break;
            }
            startup = null;
            message="분석 중";
            StartCoroutine(WatchForeground(epoch));
            int failedFrames = 0, cameraRestarts = 0;
            long submitted = -1;
            int loggedFocus = -1;
            while(session.Running && session.Epoch==epoch)
            {
                // Waiting starts after the last model request. Inference time is never camera downtime.
                double waitingSince = Time.realtimeSinceStartupAsDouble;
                while (!CameraPlaying || !session.HasFreshFrame(submitted, Time.realtimeSinceStartupAsDouble))
                {
                    double waitSeconds = Time.realtimeSinceStartupAsDouble - waitingSince;
                    if (waitSeconds >= (cameraRestarts == 0 ? 4 : 8))
                    {
                        StudyRecordService.Instance?.BreakObservation();
                        session.ClearCameraActivity();
                        screenEngagedAt = double.NegativeInfinity;
                        if (cameraRestarts >= 2)
                        {
                            Debug.LogWarning("STUDY_CAMERA unavailable after two reconnections");
                            Fail("카메라를 다시 연결해도 영상이 없습니다. 카메라 연결과 권한을 확인한 후 재시도해 주세요.");
                            yield break;
                        }
                        cameraRestarts++;
                        Debug.LogWarning("STUDY_CAMERA reconnect attempt=" + cameraRestarts + " focused=" + focused);
                        message = PendingMessage("카메라 다시 연결 중");
                        submitted = session.FrameNumber;
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
                        nativeCamera.Stop();
                        yield return null;
                        try { nativeCamera.Start(); }
#else
                        cameraTexture.Stop();
                        yield return null;
                        try { cameraTexture.Play(); }
#endif
                        catch (Exception e) { Debug.LogWarning("STUDY_CAMERA reconnect=" + e.GetType().Name); }
                        waitingSince = Time.realtimeSinceStartupAsDouble;
                    }
                    yield return null;
                }
                cameraRestarts = 0;
                submitted = session.FrameNumber;
                double captured=session.FrameTime;float began=Time.realtimeSinceStartup;byte[] bytes;
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
                bytes = nativeCamera.Jpeg;
#else
                try{bytes=encoder.Encode(cameraTexture);}
                catch(Exception){Fail("카메라 프레임을 읽지 못했습니다.");yield break;}
#endif
                request=new UnityWebRequest(local.Origin+"/api/study-frame","POST");
                request.uploadHandler=new UploadHandlerRaw(bytes);request.downloadHandler=new DownloadHandlerBuffer();request.timeout=30;
                request.SetRequestHeader("Content-Type","image/jpeg");request.SetRequestHeader("Origin",local.Origin);
                int frameFocus = focusRevision;
                request.SetRequestHeader("X-Study-Overlay", (desktopStatus?.ProcessId ?? 0).ToString());
                request.SetRequestHeader("X-Unity-Focused", focused ? "1" : "0");
                request.SetRequestHeader("X-Session-Token",local.Token);
                yield return request.SendWebRequest();
                string reply = request.result == UnityWebRequest.Result.Success ? request.downloadHandler.text : null;
                long responseCode = request.responseCode;
                bool transient = request.result == UnityWebRequest.Result.ConnectionError ||
                    request.responseCode == 429 || request.responseCode >= 500;
                request.Dispose();request=null;
                if (frameFocus != focusRevision)
                {
                    // The screen may already be different. Its paired camera evidence is still useful.
                    if (reply != null)
                    {
                        Decision previous = null;
                        try { previous = JsonUtility.FromJson<Decision>(reply); } catch (ArgumentException) { }
                        if (previous != null && previous.ok && previous.mode == "fast")
                            ApplyCameraAcrossWindow(previous, captured, epoch);
                    }
                    continue;
                }
                var records = StudyRecordService.Instance;
                if (transient && local.Alive && ++failedFrames < 3)
                {
                    records.BreakObservation();
                    session.ClearCameraActivity();
                    message = PendingMessage("분석 재시도 중");
                    screenEngagedAt = double.NegativeInfinity;
                    yield return new WaitForSecondsRealtime(1);
                    continue;
                }
                failedFrames = 0;
                if (!ApplyFrame(reply, captured, epoch))
                {
                    Debug.LogWarning("Study frame rejected (HTTP " + responseCode + ").");
                    Fail("분석 응답을 읽지 못했습니다. 재시도를 눌러 주세요.");
                    yield break;
                }
                if (loggedFocus != frameFocus)
                {
                    loggedFocus = frameFocus;
                    Debug.Log("STUDY_CAMERA frame processed focused=" + focused);
                }
                float wait=.001f * configIntervalMs-(Time.realtimeSinceStartup-began);
                if(wait>0)yield return new WaitForSecondsRealtime(wait);
            }
        }
        IEnumerator WatchForeground(int epoch)
        {
            int checkedFocus = -1;
            while (session.Running && session.Epoch == epoch)
            {
                int focus = focusRevision;
                windowRequest = new UnityWebRequest(local.Origin + "/api/study-window", "POST");
                windowRequest.downloadHandler = new DownloadHandlerBuffer();
                windowRequest.timeout = 2;
                if (focus != checkedFocus) windowRequest.SetRequestHeader("X-Check-Screen-Permission", "1");
                windowRequest.SetRequestHeader("X-Study-Overlay", (desktopStatus?.ProcessId ?? 0).ToString());
                windowRequest.SetRequestHeader("Origin", local.Origin);
                windowRequest.SetRequestHeader("X-Session-Token", local.Token);
                yield return windowRequest.SendWebRequest();
                if (focus == focusRevision && windowRequest.result == UnityWebRequest.Result.Success)
                {
                    WindowEvidence evidence = null;
                    try { evidence = JsonUtility.FromJson<WindowEvidence>(windowRequest.downloadHandler.text); }
                    catch (ArgumentException) { }
                    if (evidence != null && evidence.ok)
                    {
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
                        bool previous = screenPermissionMissing;
                        screenPermissionMissing = evidence.screen_capture && !evidence.screen_enabled;
                        if (previous != screenPermissionMissing || checkedFocus != focus)
                        {
                            hostScreenReady = CGPreflightScreenCaptureAccess() != 0;
                            Debug.Log("STUDY_SCREEN_CHECK host=" + hostScreenReady + " capture=" +
                                evidence.screen_capture + " helper=" + evidence.screen_enabled);
                        }
                        if (evidence.screen_enabled && message == "화면 분석 권한 필요")
                            message = "새 화면 분석 중";
#endif
                        checkedFocus = focus;
                        ApplyWindowPreview(evidence.window_revision, evidence.screen, evidence.document, epoch);
                    }
                }
                windowRequest.Dispose();
                windowRequest = null;
                double nextPoll = Time.realtimeSinceStartupAsDouble + (focused ? .35 : .12);
                while (focus == focusRevision && Time.realtimeSinceStartupAsDouble < nextPoll) yield return null;
            }
        }

        bool AcceptWindowRevision(int revision)
        {
            if (windowRevision.HasValue && revision < windowRevision.Value) return false;
            if (windowRevision.HasValue && revision != windowRevision.Value)
            {
                session.WindowChanged();
                message = "";
                StudyRecordService.Instance?.Tracker?.WindowChanged();
            }
            windowRevision = revision;
            return true;
        }

        void ApplyWindowPreview(int revision, string evidence, bool document, int epoch)
        {
            double lastEvidence = document ? presentAt : screenEngagedAt;
            if (!AcceptWindowRevision(revision) ||
                Time.realtimeSinceStartupAsDouble - lastEvidence > WebcamEvidenceLifetime) return;
            string state = evidence == "other" ? "other" : evidence == "study" ? "studying" : null;
            // Only a fresh paired webcam frame may advance the record.
            if (state != null && Present(epoch, state)) message = "";
        }

        bool Present(int epoch, string state)
        {
            bool first = !session.HasPresented;
            if (!session.Apply(epoch, state)) return false;
            if (first)
                Debug.Log("STUDY_FIRST_DECISION seat_ms=" + (int)((Time.realtimeSinceStartupAsDouble - seatedAt) * 1000));
            return true;
        }

        void ApplyCameraAcrossWindow(Decision observation, double captured, int epoch)
        {
            // A recent, independently verified device remains valid across an app
            // switch. Never carry an unverified pose guess to the new window.
            if (observation.state == "phone" && (!observation.camera_confirmed ||
                Time.realtimeSinceStartupAsDouble - captured > 1.5)) return;
            if (observation.screen_engaged) screenEngagedAt = captured;
            else if (observation.camera_only || observation.reason == "camera_unreadable")
                screenEngagedAt = double.NegativeInfinity;
            if (!observation.observed || !observation.camera_only ||
                Time.realtimeSinceStartupAsDouble - captured > WebcamEvidenceLifetime ||
                ValidatedState(observation) == null) return;
            var p = observation.probabilities;
            if ((observation.state == "phone" && p.phone >= .80f) ||
                (observation.state == "away" && p.away >= .75f) ||
                (observation.state == "studying" && p.studying >= .85f) ||
                (observation.state == "other" && p.other >= .85f))
                if (Present(epoch, observation.state)) message = "";
        }

        void UpdateStartupProgress()
        {
            while (local.TryReadStartupEvent(out string line)) startup.Accept(line);
            message = startup.Stage + " · " + startup.Seconds + "초";
        }

        void StartupFailed(string code, string explanation, string detail)
        {
            string notice = startup.Failure(code, explanation, detail);
            failedStartupReport = startup.Report;
            repairRuntime |= startup.MissingComponent || code == "config";
            startup = null;
            Fail(notice);
        }

        void RetryFromSeat()
        {
            StopStudy();
            if (StudyRuntimeBootstrap.Instance && (StudyRuntimeBootstrap.Instance.Failed ||
                (StudyRuntimeBootstrap.Packaged && repairRuntime)))
                StudyRuntimeBootstrap.Instance.Retry();
            StartFromSeat();
        }

        bool ApplyFrame(string json, double captured, int epoch)
        {
            if (string.IsNullOrEmpty(json) || !session.Running || session.Epoch != epoch) return false;
            Decision decision;
            try { decision = JsonUtility.FromJson<Decision>(json); }
            catch (ArgumentException) { return false; }
            if (decision == null || !decision.ok || decision.mode != "fast") return false;

            var records = StudyRecordService.Instance;
            if (!AcceptWindowRevision(decision.window_revision))
            {
                ApplyCameraAcrossWindow(decision, captured, epoch);
                return true;
            }
            screenEngagedAt = decision.screen_engaged ? captured : double.NegativeInfinity;
            presentAt = decision.observed && (decision.state == "other" || decision.state == "studying")
                ? captured : double.NegativeInfinity;
            if (!decision.observed)
            {
                // Unity can instantiate missing nested JSON objects. Use the wire status fields.
                if (decision.screen != "unknown" || !string.IsNullOrEmpty(decision.state)) return false;
                records.BreakObservation();
                session.ClearCameraActivity();
                switch (decision.reason)
                {
                    case "model_warming": message = "카메라로 자세 확인 중"; break;
                    case "camera_unreadable": message = "카메라 영상 확인 필요"; break;
                    case "screen_unsupported": message = "화면 캡처를 사용할 수 없음"; break;
                    case "screen_permission": message = "화면 분석 권한 필요"; break;
                    case "screen_no_window": message = PendingMessage("사용 중인 창을 찾는 중"); break;
                    case "screen_model_failed": message = "화면 분석 재시도 중"; break;
                    case "screen_capture_failed": message = "화면 캡처 실패 · 권한 확인"; break;
                    case "screen_private": message = "개인정보 화면 · 측정 대기"; break;
                    case "screen_delayed":
                    case "screen_analyzing": message = PendingMessage("새 화면 분석 중"); break;
                    default: message = PendingMessage("화면 내용 구분 중"); break;
                }
                return true;
            }
            if (ValidatedState(decision) == null) return false;
            if (decision.provisional)
            {
                // Early presence is useful for the overlay. Uncertain frames must
                // not add to the study record before the full camera model is ready.
                records.BreakObservation();
                if (!Present(epoch, decision.state)) return false;
                message = "";
                return true;
            }
            var p = decision.probabilities;
            bool screenAgrees = (decision.screen == "study" && decision.state == "studying") ||
                (decision.screen == "other" && decision.state == "other");
            bool verified = decision.camera_only && decision.camera_confirmed &&
                (decision.state == "phone" || decision.state == "away");
            records.Observe(captured, new double[] { p.studying, p.phone, p.other, p.away, p.drowsy }, screenAgrees, verified);
            var stable = records.Tracker?.Label;
            if (stable != "phone" && stable != "away") session.ClearCameraActivity();
            // The first strong, valid observation can be displayed before the timer confirms a study interval.
            if (stable == null && !session.HasDecision &&
                ((decision.state == "studying" && p.studying >= .65f) ||
                 (decision.state == "other" && p.other >= .65f)))
                stable = decision.state;
            if (stable != null && !Present(epoch, stable)) return false;
            message = stable == null ? PendingMessage("분석 중") : "";
            return true;
        }

        public static string DecisionState(string json) => ValidatedState(JsonUtility.FromJson<Decision>(json));

        static string ValidatedState(Decision r)
        {
            if(r==null||!r.ok||r.mode!="fast"||r.probabilities==null||StudySession.LabelFor(r.state)==null)return null;
            var p=r.probabilities;float[] values={p.studying,p.phone,p.other,p.away,p.drowsy};
            float sum=0,max=0;foreach(float v in values){if(float.IsNaN(v)||float.IsInfinity(v)||v<0||v>1)return null;sum+=v;max=Mathf.Max(max,v);}
            int index=Array.IndexOf(new[]{"studying","phone","other","away","drowsy"},r.state);
            if(Mathf.Abs(sum-1)>.001f||values[index]<max)return null;
            return r.state;
        }
        [Serializable] class Config{public string mode;public int interval_ms, study_protocol;public bool screen_enabled;}
        [Serializable] class Scores{public float studying,phone,other,away,drowsy;}
        [Serializable] class WindowEvidence{public bool ok,screen_capture,screen_enabled,document; public int window_revision; public string screen;}
        [Serializable] class Decision{public bool ok,observed,screen_engaged,camera_only,camera_confirmed,provisional;public int window_revision;public string state,mode,screen,reason;public Scores probabilities;}
        string PendingMessage(string initialMessage) =>
            session.HasDecision ? "" : initialMessage;

        void OnApplicationFocus(bool value)
        {
            if (focused == value) return;
            focused = value;
            focusRevision++;
            session.DiscardFrame();
            if (session.Running)
            {
                session.WindowChanged();
                StudyRecordService.Instance?.Tracker?.WindowChanged();
                message = PendingMessage(value ? "웹캠 분석 중" : "새 화면 분석 중");
            }
        }
        void OnApplicationPause(bool value){if(value)StopStudy();}
        void OnDisable(){EndStudy();}
        void OnDestroy()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            StopStudy();
            if (Instance == this) Instance = null;
        }
        void OnApplicationQuit(){StopStudy();}
        void OnGUI()
        {
            if (!ShowsSeatHud) return;
            if (player && player.TryGetComponent<LibraryInventoryUI>(out var inventory) && inventory.OwnsInput) return;
            if (button == null)
            {
                var font = Resources.Load<Font>("KIT/NotoSansKR");
                timerText = new GUIStyle(GUI.skin.label)
                {
                    font = font, fontSize = 17, fontStyle = FontStyle.Bold, wordWrap = true,
                    alignment = TextAnchor.MiddleCenter, padding = new RectOffset(10, 10, 4, 4)
                };
                noticeText = new GUIStyle(timerText) { fontSize = 15, fontStyle = FontStyle.Normal };
                button = new GUIStyle(GUI.skin.button) { font = font, fontSize = 17 };
            }

            var matrix = GUI.matrix;
            GUI.matrix = Matrix4x4.identity;
            DrawStudyTimers();
            DrawSeatControls();
            GUI.matrix = matrix;
        }

        void DrawStudyTimers()
        {
            var records = StudyRecordService.Instance;
            long elapsed = IsRunning ? records?.SessionMilliseconds ?? 0 : 0;
            string current = "이번 공부  " + StudyTime.Clock(elapsed);
            string today = "오늘 누적  " + StudyTime.Clock(records?.TodayMilliseconds ?? 0);
            var content = new GUIContent(current + "     " + today);
            float space = Screen.width - 24;
            if (timerText.CalcSize(content).x > space) content.text = current + "\n" + today;
            float width = Mathf.Min(Mathf.Ceil(timerText.CalcSize(content).x) + 10, space);
            float height = Mathf.Max(38, Mathf.Ceil(timerText.CalcHeight(content, width)) + 4);
            var rect = new Rect((Screen.width - width) / 2, 12, width, height);
            GUI.Box(rect, GUIContent.none);
            GUI.Label(rect, content, timerText);

            string notice = failure ?? (openingPreview ? "웹캠 · 활성 창의 보이는 영역 자동 분석\n" + message : player && player.IsFirstPerson ? StatusFor(player) : null);
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            if (screenPermissionMissing && IsRunning && session.Activity != "phone" && session.Activity != "away")
                notice = hostScreenReady
                    ? "화면 기록이 허용됐습니다. 화면 분석을 시작하려면 게임을 다시 열어 주세요."
                    : "화면 기록 설정에서 현재 게임을 허용해 주세요.\n이미 허용했다면 게임을 완전히 종료한 뒤 다시 열어 주세요.";
#endif
            if (notice == null) return;
            content.text = notice;
            width = Mathf.Min(460, space);
            height = Mathf.Max(28, Mathf.Ceil(noticeText.CalcHeight(content, width)));
            var note = new Rect((Screen.width - width) / 2, rect.yMax + 6, width, height);
            GUI.Box(note, GUIContent.none);
            GUI.Label(note, content, noticeText);
        }

        void DrawSeatControls()
        {
            const float margin = 12, gap = 8, buttonHeight = 36;
            float width = Mathf.Min(288, Screen.width - margin * 2);
            float height = Mathf.Min(width * 9 / 16, Screen.height * .35f);
            float x = Screen.width - width - margin;
            float buttonY = Screen.height - margin - buttonHeight;
            var preview = new Rect(x, buttonY - gap - height, width, height);
            GUI.DrawTexture(preview, Texture2D.blackTexture);
            if (PreviewReady) DrawPreview(preview);

            bool waiting = startup != null && startup.Seconds >= 15;
            if (failure != null || waiting)
            {
                string report = waiting ? startup.Report : failedStartupReport;
                bool hasReport = !string.IsNullOrEmpty(report);
                int count = hasReport ? 3 : 2;
                width = (width - gap * (count - 1)) / count;
                if (GUI.Button(new Rect(x, buttonY, width, buttonHeight), "재시도", button))
                    RetryFromSeat();
                x += width + gap;
                if (hasReport)
                {
                    if (GUI.Button(new Rect(x, buttonY, width, buttonHeight), "진단 복사", button))
                        GUIUtility.systemCopyBuffer = report;
                    x += width + gap;
                }
            }
#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            if (IsRunning && screenPermissionMissing && !waiting && failure == null)
            {
                width = (width - gap) * .5f;
                if (GUI.Button(new Rect(x, buttonY, width, buttonHeight), "화면 기록 설정", button))
                    Application.OpenURL("x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture");
                x += width + gap;
            }
#endif
            if (GUI.Button(new Rect(x, buttonY, width, buttonHeight), "일어나기", button))
                EndStudy();
        }

        void DrawPreview(Rect bounds)
        {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            if (nativeCamera?.Preview) GUI.DrawTexture(bounds, nativeCamera.Preview, ScaleMode.ScaleToFit);
#else
            GUI.BeginGroup(bounds);
            var matrix = GUI.matrix;
            var rect = new Rect(0, 0, bounds.width, bounds.height);
            int angle = cameraTexture.videoRotationAngle;
            GUIUtility.RotateAroundPivot(-angle, rect.center);
            if (cameraTexture.videoVerticallyMirrored)
                GUIUtility.ScaleAroundPivot(new Vector2(1, -1), rect.center);
            if (angle % 180 != 0)
            {
                Vector2 center = rect.center;
                rect.size = new Vector2(bounds.height, bounds.width);
                rect.center = center;
            }
            GUI.DrawTexture(rect, cameraTexture, ScaleMode.ScaleToFit);
            GUI.matrix = matrix;
            GUI.EndGroup();
#endif
        }
    }
}

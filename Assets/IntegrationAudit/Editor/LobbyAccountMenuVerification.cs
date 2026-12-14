using System.Collections.Generic;
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CampusCommons.Account;
using CampusCommons.GrandLibrary;
using CampusCommons.Multiplayer;
using CampusCommons.Webcam;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class LobbyAccountMenuVerification
{
    const string Key = "LobbyAccountMenuVerification";
    const string FixtureUser = "00000000-0000-4000-8000-000000000034";
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static AccountGate gate;
    static Fixture transport;
    static Task login;
    static double deadline;

    sealed class Fixture : IAccountTransport
    {
        public int LogoutCount;

        public Task<T> SendAsync<T>(string method, string path, object body, string bearer, CancellationToken cancellation)
            where T : class
        {
            object result = null;
            if (typeof(T) == typeof(AuthResponse))
                result = new AuthResponse
                {
                    user = new AuthUser {
                        id = FixtureUser, email_confirmed_at = "fixture",
                        user_metadata = new AvatarUserMetadata {
                            campus_avatar_v1 = new LobbyAppearance { items = new string[5], colors = new int[5] }
                        }
                    },
                    access_token = "fixture", refresh_token = "fixture", expires_in = 3600
                };
            else if (typeof(T) == typeof(AccountProfile))
                result = new AccountProfile { user_id = FixtureUser, nickname = "로비메뉴테스트", level = 15 };
            else if (typeof(T) == typeof(StudyReply))
                result = new StudyReply
                {
                    user_id = FixtureUser,
                    day_ms = StudyTime.DayStart(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                    today_ms = 65000
                };
            else if (path.StartsWith("/auth/v1/logout", StringComparison.Ordinal) && bearer == "fixture")
                LogoutCount++;
            return Task.FromResult((T)result);
        }
    }

    public static void Run()
    {
        SessionState.SetBool(Key, true);
        EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    static void Resume()
    {
        if (!SessionState.GetBool(Key, false)) return;
        deadline = EditorApplication.timeSinceStartup + 45;
        EditorApplication.update += Tick;
    }

    static async Task Enter()
    {
        await gate.LoginAsync("lobby@example.test", "fixture-password");
    }

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    static void Tick()
    {
        try
        {
            Check(EditorApplication.timeSinceStartup < deadline, "Lobby menu test timed out");
            if (!EditorApplication.isPlaying) return;
            if (login == null)
            {
                gate = AccountGate.Instance;
                if (!gate) return;
                transport = new Fixture();
                gate.Configure(transport);
                login = Enter();
                return;
            }
            if (!login.IsCompleted) return;
            login.GetAwaiter().GetResult();
            var player = UnityEngine.Object.FindAnyObjectByType<Player>();
            if (!player || !player.TryGetComponent(out LibraryInventoryUI inventory) || !Camera.main) return;

            var view = gate.GetComponent<AccountView>();
            var escape = typeof(AccountView).GetMethod("HandleLobbyEscape", Private);
            var logout = typeof(AccountView).GetMethod("LogoutFromLobbyMenu", Private);
            var my = typeof(AccountView).GetMethod("ToggleMy", Private);
            var menu = typeof(AccountGate).GetProperty("LobbyOverlayOwnsInput");
            Check(escape != null && logout != null && menu != null && my != null, "Lobby menu or MY is missing");
            bool PressEscape() => (bool)escape.Invoke(view, null);
            bool OwnsInput() => (bool)menu.GetValue(null);
            bool ToggleMy() => (bool)my.Invoke(view, null);

            inventory.SetOpen(true);
            Check(inventory.OwnsInput, "Inventory did not acquire lobby input");
            Check(!PressEscape() && !ToggleMy() && !OwnsInput(), "The open inventory must keep its input");
            inventory.SetOpen(false);

            var records = StudyRecordService.Instance;
            typeof(StudyRecordService).GetMethod("ToggleHistory",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(records, null);
            Check(PressEscape() && !OwnsInput(), "Esc must close history before opening the lobby menu");

#if CAMPUS_SUNBOX_AVATAR
            var customizer = player.GetComponent<LibraryAvatarCustomizerUI>();
            Check(customizer, "Sunbox customizer missing");
            customizer.Toggle();
            Check(customizer.IsOpen && !PressEscape() && !OwnsInput(), "Esc should be left to the customizer");
            customizer.Close();
#endif

            foreach (var room in new[] { Portal.Space.Quiz, Portal.Space.Mafia, Portal.Space.Escape })
            {
                player.currentSpace = room;
                Check(!PressEscape() && !OwnsInput(), "Lobby menu opened outside the library");
            }
            player.currentSpace = Portal.Space.Library;
            player.SetFirstPerson(false);
            Check(player.TryGetNameplateScreenPoint(out Vector2 nameplate), "Third-person nameplate must follow the avatar");
            Vector3 chest = Camera.main.WorldToScreenPoint(player.transform.position + Vector3.up * 1.35f);
            Check(nameplate.y < Screen.height - chest.y, "Nameplate should appear above the avatar");
            CheckSeatedStudy(player);
            player.SetFirstPerson(true);
            Check(!player.TryGetNameplateScreenPoint(out _), "First-person view should hide its own nameplate");

            Check(ToggleMy() && OwnsInput() && Cursor.visible && records.TodayMilliseconds >= 65000,
                "MY did not open with the account's study summary");
            Check(!player.CanUseInventory, "MY must block other lobby inputs while editing");
            Check(PressEscape() && !OwnsInput(), "Esc must close MY before opening the logout menu");

            Check(PressEscape() && OwnsInput() && gate.Ready, "Esc must open a menu before logout");
            Check(!player.CanUseInventory && Cursor.visible && Cursor.lockState == CursorLockMode.None,
                "The menu must own lobby input and make its pointer usable");
            Check(PressEscape() && !OwnsInput() && player.CanUseInventory && player.IsFirstPerson,
                "Esc must close the menu and restore lobby input");
            Check(PressEscape() && OwnsInput(), "Esc must reopen the menu");
            logout.Invoke(view, null);
            Check(!gate.Ready && !gate.Session.IsAuthenticated && gate.Page == AccountGate.Screen.Login,
                "Logout must clear the account and show the sign-in form");
            Check(!player.enabled && !OwnsInput() && transport.LogoutCount == 1,
                "Logout did not release the menu and block world input");
            Debug.Log("LOBBY_ACCOUNT_MENU_PASS: nameplate, seated activity and timers, MY records, overlay input priority, logout to login");
            Finish(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Finish(1);
        }
    }

    static void CheckSeatedStudy(Player player)
    {
        var study = LobbyStudyWebcam.Instance;
        Check(study, "Lobby study component is missing");
        study.SendMessage("OnApplicationFocus", false);

        var seat = UnityEngine.Object.FindObjectsByType<Seat>().First(item =>
            !item.occupant && item.name.StartsWith("Sofa Seat ", StringComparison.Ordinal));
        var body = player.GetComponent<CharacterController>();
        body.enabled = false;
        player.transform.position = seat.transform.position - Vector3.up * .6f;
        body.enabled = true;
        Check(player.TrySit(seat), "Could not sit in the actual lobby");
        typeof(LobbyStudyWebcam).GetMethod("Update", Private).Invoke(study, null);
        player.RefreshView();
        Check(study.IsAvailable && player.TryGetNameplateScreenPoint(out _),
            "The seat should show study controls and project the seated avatar's nameplate");

        var statusFor = typeof(LobbyStudyWebcam).GetMethod("StatusFor", Private);
        string Status() => (string)statusFor.Invoke(study, new object[] { player });
        Check(!study.IsRunning && Status() == null, "Background seating must wait for focus");
        study.SendMessage("OnApplicationFocus", true);
        typeof(LobbyStudyWebcam).GetMethod("Update", Private).Invoke(study, null);
        Check((bool)typeof(LobbyStudyWebcam).GetField("openingPreview", Private).GetValue(study),
            "Focused seating should start preparing the camera without a button");
        // Cancel before the first device request. The remainder uses deterministic model replies.
        study.StopStudy();

        var diagnostics = typeof(LobbyStudyWebcam).GetField("startup", Private);
        var diagnosticLines = new List<string>();
        var attempt = Activator.CreateInstance(diagnostics.FieldType, "fixture", (Action<string>)diagnosticLines.Add);
        diagnostics.SetValue(study, attempt);
        var accept = diagnostics.FieldType.GetMethod("Accept");
        accept.Invoke(attempt, new object[] { "STUDY_STAGE weights_cpu" });
        accept.Invoke(attempt, new object[] { "STUDY_ERROR memory MemoryError" });
        typeof(LobbyStudyWebcam).GetMethod("StartupFailed", Private).Invoke(study,
            new object[] { "exit", "모델 프로세스가 종료됐습니다.", "exit=1" });
        Check(study.IsAvailable && !study.IsRunning && study.Status.Contains("메모리") &&
            study.Status.Contains("CPU") && diagnosticLines.Last().Contains("stage=weights_cpu"), "Missing startup failure diagnosis");
        typeof(LobbyStudyWebcam).GetMethod("RetryFromSeat", Private).Invoke(study, null);
        Check(seat.occupant == player &&
            (bool)typeof(LobbyStudyWebcam).GetField("openingPreview", Private).GetValue(study),
            "Retry should restart preparation without losing the seat");
        study.StopStudy();

        var records = StudyRecordService.Instance;
        var session = (StudySession)typeof(LobbyStudyWebcam).GetField("session", Private).GetValue(study);
        Check(records.Begin() && session.Begin(true, true), "The fixture session could not start");
        // An active study session must leave the mouse free for UI clicks between drags.
        player.SetFirstPerson(true);
        var input = typeof(Player).GetMethod("UpdateInput", Private);
        var yaw = typeof(Player).GetField("yaw", Private);
        float Heading() => (float)yaw.GetValue(player);
        void MoveMouse(bool held) => input.Invoke(player, new object[] { held, 2f, 0f });
        float start = Heading();
        MoveMouse(false);
        Check(Heading() == start, "Mouse movement rotated the study view without a drag");
        Check(player.IsFirstPerson && seat.occupant == player && Cursor.visible && Cursor.lockState == CursorLockMode.None,
            "Seated first-person study captured the pointer without a right-button drag");
        MoveMouse(true);
        Check(Heading() == start + 6 && !Cursor.visible, "Study drag did not hide the cursor and rotate");
        MoveMouse(false);
        Check(Heading() == start + 6 && Cursor.visible && Cursor.lockState == CursorLockMode.None,
            "Releasing the study drag must free the pointer and stop rotation");
        player.SetFirstPerson(false);

        double captured = Time.realtimeSinceStartupAsDouble;
        var applyFrame = typeof(LobbyStudyWebcam).GetMethod("ApplyFrame", Private);
        bool Apply(string json, double at) => (bool)applyFrame.Invoke(study, new object[] { json, at, session.Epoch });
        const string unreadable = "{\"ok\":true,\"mode\":\"fast\",\"observed\":false,\"screen\":\"unknown\",\"reason\":\"camera_unreadable\"}";
        const string noScreen = "{\"ok\":true,\"mode\":\"fast\",\"observed\":false,\"screen\":\"unknown\"}";
        const string reading = "{\"ok\":true,\"mode\":\"fast\",\"observed\":true,\"state\":\"studying\",\"probabilities\":{\"studying\":1}}";
        Check(Apply(unreadable, captured) && study.Status == "카메라 영상 확인 필요", "Unreadable first frame ended analysis");
        Check(Apply(noScreen, captured + 1) && study.IsRunning && records.SessionMilliseconds == 0,
            "Waiting for screen evidence should preserve the session without credit");
        foreach (var notice in new[] {
            ("screen_analyzing", "새 화면 분석 중"), ("screen_permission", "화면 분석 권한 필요"),
            ("screen_ambiguous", "화면 내용 구분 중"), ("screen_model_failed", "화면 분석 재시도 중") })
        {
            Check(Apply(unreadable.Replace("camera_unreadable", notice.Item1), captured + 1)
                && Status() == notice.Item2, "Unexpected screen status for " + notice.Item1);
        }
        string early = reading.Replace("\"ok\":", "\"provisional\":true,\"ok\":");
        Check(Apply(early, captured + 1.25) && Status() == "공부 확인 중" && records.SessionMilliseconds == 0,
            "Early preview should not promise a running timer");
        Check(Apply(reading, captured + 1.5) && Status() == "공부중" && records.SessionMilliseconds == 0,
            "First confident webcam result should be visible before study time confirmation");
        long baseline = records.TodayMilliseconds;
        for (int i = 4; i <= 12; i++)
        {
            Check(Apply(reading, captured + .5 * i), "Valid frame after observation gap was lost");
            long elapsed = (i - 3) * 500L;
            Check(records.SessionMilliseconds == elapsed && records.TodayMilliseconds == baseline + elapsed,
                "Both timers must advance together on each observation at " + elapsed + "ms");
        }
        long beforeSwitch = records.SessionMilliseconds;
        study.SendMessage("OnApplicationFocus", false);
        Check(Status() == "새 화면 분석 중" && study.Status == Status(), "Focus loss kept a stale decision");
        Check(Apply(unreadable.Replace("camera_unreadable", "screen_analyzing"), captured + 7)
            && Status() == "새 화면 분석 중" && records.SessionMilliseconds == beforeSwitch, "Waiting window counted or flickered");
        string external = reading.Replace("\"ok\":", "\"window_revision\":2,\"ok\":");
        Check(Apply(external, captured + 8) && !session.HasDecision && records.SessionMilliseconds == beforeSwitch,
            "Uncorroborated window frame started the clock");
        string nextWindow = external.Replace("studying", "other").Replace("revision\":2", "revision\":3")
            .Replace("\"ok\":", "\"screen\":\"other\",\"ok\":");
        Check(Apply(nextWindow, captured + 9) && Status() == "다른활동중" && records.SessionMilliseconds == beforeSwitch,
            "A second external window must publish its own result and exclude the pending interval");
        var peek = typeof(LobbyStudyWebcam).GetMethod("ApplyWindowPreview", Private);
        void Preview(int revision, string evidence) => peek.Invoke(study, new object[] { revision, evidence, false, session.Epoch });
        Check(Apply(nextWindow.Replace("\"ok\":", "\"screen_engaged\":true,\"ok\":"), captured + 9.1), "External webcam sample missing");
        Preview(4, "study");
        Check(Status() == "공부 확인 중" && records.SessionMilliseconds == beforeSwitch && records.Tracker.WaitingForWindowDecision,
            "Paper preview must wait for a paired camera result");
        Preview(3, "other");
        Check(Apply(nextWindow, captured + 9.2) && Status() == "공부 확인 중", "Late video evidence replaced the paper");
        Preview(5, "other");
        Check(Status() == "다른활동중" && records.SessionMilliseconds == beforeSwitch, "Video did not switch promptly");
        string pending = unreadable.Replace("camera_unreadable", "screen_ambiguous")
            .Replace("\"ok\":", "\"window_revision\":5,\"ok\":");
        Check(Apply(pending, captured + 9.4) && Status() == "다른활동중", "Transient screen status obscured the activity");
        study.SendMessage("OnApplicationFocus", true);
        Check(Status() == "웹캠 분석 중" && !session.HasDecision, "Returning to Unity retained a stale label");
        string focusedFrame = reading.Replace("\"ok\":", "\"window_revision\":6,\"ok\":");
        double next = captured + 10;
        foreach (var activity in new[] { "drowsy", "phone", "away" })
        {
            if (activity == "drowsy" || activity == "phone")
                Check(Apply(focusedFrame.Replace("studying", activity), next++) && Status() != StudySession.LabelFor(activity),
                    "A single ambiguous frame must not confirm " + activity);
            Check(Apply(focusedFrame.Replace("studying", activity), next++)
                && Status() == StudySession.LabelFor(activity), "Confirmed observation was delayed for " + activity);
        }
        foreach (var state in new[] { "studying", "drowsy", "away", "phone", "other" })
        {
            Check(session.Apply(session.Epoch, state) && Status() == StudySession.LabelFor(state),
                "The seated nameplate must show the current classification " + state);
        }

        study.EndStudy();
        player.SetFirstPerson(true);
        float standing = Heading();
        MoveMouse(false);
        Check(Heading() == standing + 6 && !Cursor.visible, "Standing did not restore automatic first-person look");
        player.SetFirstPerson(false);
        MoveMouse(false);
        Check(Heading() == standing + 6 && Cursor.visible, "Third-person view should still require a drag");
        Check(!seat.occupant && !study.IsAvailable && !study.IsRunning && !study.PreviewReady && Status() == null,
            "Standing must hide the seat HUD and clear its study state");
    }

    static void Finish(int code)
    {
        SessionState.SetBool(Key, false);
        EditorApplication.update -= Tick;
        EditorApplication.Exit(code);
    }
}

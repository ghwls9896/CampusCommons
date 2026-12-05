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
            !item.occupant && item.GetComponentInParent<StudySeatGroup>());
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

        var records = StudyRecordService.Instance;
        var session = (StudySession)typeof(LobbyStudyWebcam).GetField("session", Private).GetValue(study);
        Check(records.Begin() && session.Begin(true, true), "The fixture session could not start");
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
        for (int i = 2; i < 7; i++) Check(Apply(reading, captured + i), "Valid frame after observation gap was lost");
        Check(records.SessionMilliseconds > 0 && records.TodayMilliseconds > 65000,
            "The session and daily timers should include classified study time");
        double next = captured + 7;
        foreach (var activity in new[] { "drowsy", "phone", "away" })
        {
            if (activity == "drowsy")
                Check(Apply(reading.Replace("studying", activity), next++) && Status() != "자는중",
                    "A single resting frame must not confirm sleep");
            Check(Apply(reading.Replace("studying", activity), next++)
                && Status() == StudySession.LabelFor(activity), "Confirmed observation was delayed for " + activity);
        }
        foreach (var state in new[] { "studying", "drowsy", "away", "phone", "other" })
        {
            Check(session.Apply(session.Epoch, state) && Status() == StudySession.LabelFor(state),
                "The seated nameplate must show the current classification " + state);
        }

        study.EndStudy();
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

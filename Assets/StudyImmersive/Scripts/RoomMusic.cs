using CampusCommons.GrandLibrary;
using CampusCommons.StudyImmersive;
using CampusCommons.Webcam;
using UnityEngine;

namespace CampusCommons.Account
{
    public sealed partial class AccountView
    {
        internal bool MusicMenuOpen => LobbyOverlayOpen && lobbyPanel == LobbyPanel.Menu;
        internal Player MusicPlayer => localPlayer;
        void Start()
        {
            if (!TryGetComponent<RoomMusic>(out _)) gameObject.AddComponent<RoomMusic>();
        }
    }
}

namespace CampusCommons
{
    // The account view persists across room changes. ESC stays owned by the existing menus.
    public sealed class RoomMusic : MonoBehaviour
    {
        const string Key = "CampusCommons.Music.Percent";
        static int percent = -1;
        static bool dirty;
        public static float Gain => Percent / 100f;
        internal static int Percent
        {
            get
            {
                if (percent < 0) percent = Mathf.Clamp(PlayerPrefs.GetInt(Key, 100), 0, 100);
                return percent;
            }
            set
            {
                int next = Mathf.Clamp(value, 0, 100);
                if (next == Percent) return;
                percent = next;
                PlayerPrefs.SetInt(Key, next);
                dirty = true;
            }
        }

        static void Save()
        {
            if (!dirty) return;
            PlayerPrefs.Save();
            dirty = false;
        }

        Account.AccountView account;
        EscapeGame escape;
        AudioSource speaker;
        string requested, playing;
        float level;
        GUIStyle label;
        bool menuVisible;

        void Awake()
        {
            account = GetComponent<Account.AccountView>();
            var child = new GameObject("Room background music");
            child.transform.SetParent(transform, false);
            speaker = child.AddComponent<AudioSource>();
            speaker.playOnAwake = false;
            speaker.loop = true;
            speaker.spatialBlend = 0;
            speaker.volume = 0;
        }

        LocalTimeLighting clock;
        Quiz.QuizRoom quiz;

        string Track(Portal.Space room)
        {
            switch (room)
            {
                case Portal.Space.Library:
                    float hour = clock && !clock.useLocalClock ? clock.previewHour :
                        (float)System.DateTime.Now.TimeOfDay.TotalHours;
                    return hour >= 6.5f && hour < 18f ? "Lobby" : "LobbyNight";
                case Portal.Space.Mafia: return "Liar";
                case Portal.Space.Quiz:
                    var match = quiz ? quiz.Match : null;
                    return match == null || match.phase == "waiting" ? "Quiz" : null;
                case Portal.Space.Escape:
                    if (!escape || !escape.IsRunning || escape.IsEnded || escape.IsDark || escape.ReadyToExit)
                        return null;
                    if (escape.CurrentMode == EscapeGame.Mode.Easy) return "EscapeEasy";
                    if (escape.CurrentMode == EscapeGame.Mode.Medium) return "EscapeMedium";
                    return null;
                default: return null;
            }
        }

        // Evaluate after both the quiz and the lighting have applied this frame's changes.
        void LateUpdate()
        {
            var player = account.MusicPlayer;
            bool ready = player && Account.AccountGate.Instance && Account.AccountGate.Instance.Ready;
            if (ready && player.currentSpace == Portal.Space.Escape && !escape)
                escape = FindAnyObjectByType<EscapeGame>();
            if (ready && !clock) clock = FindAnyObjectByType<LocalTimeLighting>();
            if (ready && player.currentSpace == Portal.Space.Quiz && !quiz)
                quiz = player.GetComponent<Quiz.QuizRoom>();
            menuVisible = ready && (account.MusicMenuOpen || player.IsExitConfirmOpen ||
                (player.currentSpace == Portal.Space.Escape && escape && escape.IsExitConfirmOpen));
            if (!menuVisible || Input.GetMouseButtonUp(0)) Save();

            requested = ready ? Track(player.currentSpace) : null;
            if (requested == null)
            {
                if (playing != null) { speaker.Stop(); speaker.clip = null; playing = null; }
                level = speaker.volume = 0f;
                return;
            }
            float target = requested != playing ? 0f :
                player.currentSpace == Portal.Space.Library && LobbyStudyWebcam.Instance && LobbyStudyWebcam.Instance.IsRunning ? .16f : .55f;
            level = Mathf.MoveTowards(level, target, Time.unscaledDeltaTime * .75f);
            if (playing != requested && level == 0)
            {
                playing = requested;
                speaker.Stop();
                speaker.clip = Resources.Load<AudioClip>("RoomMusic/" + playing);
                if (speaker.clip) speaker.Play();
            }
            speaker.volume = level * Gain;
        }

        void OnDisable() { Save(); if (speaker) speaker.Stop(); playing = null; level = 0; }
        void OnApplicationPause(bool paused) { if (paused) Save(); }
        void OnApplicationQuit() => Save();

        void OnGUI()
        {
            if (!menuVisible || !account) return;
            bool lobby = account.MusicMenuOpen;
            float scale = lobby ? 1f : Mathf.Min(Screen.width / 1280f, Screen.height / 720f);
            float w = Mathf.Min(lobby ? 348 : 560, Screen.width / scale - 32);
            float y = Screen.height / scale / 2 + (lobby ? (string.IsNullOrEmpty(Account.AccountGate.Instance.Message) ? 106 : 131) :
                escape && escape.IsExitConfirmOpen ? 130 : 105);
            var rect = new Rect((Screen.width / scale - w) / 2, Mathf.Min(y, Screen.height / scale - 78), w, 68);
            var matrix = GUI.matrix;
            int depth = GUI.depth;
            var color = GUI.color;
            try
            {
                GUI.depth = -10010;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
                if (label == null) label = new GUIStyle(GUI.skin.label) {
                    font = Resources.Load<Font>("KIT/NotoSansKR"), fontSize = 16,
                    alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(1,.94f,.81f) }
                };
                GUI.color = new Color(.10f,.08f,.065f,.97f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(rect.x+18,rect.y+5,w-105,26),label.font ? "배경음악" : "Music",label);
                label.alignment = TextAnchor.MiddleRight;
                GUI.Label(new Rect(rect.xMax-90,rect.y+5,72,26),Percent+"%",label);
                label.alignment = TextAnchor.MiddleLeft;
                Percent = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(rect.x+20,rect.y+39,w-40,22),Percent,0,100));
            }
            finally { GUI.matrix = matrix; GUI.depth = depth; GUI.color = color; }
        }
    }
}

using System;
using System.Linq;
using System.Reflection;
using CampusCommons.GrandLibrary;
using CampusCommons.Webcam;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BoardgameSeatVerification
{
    const string Key = "BoardgameSeatVerification.Pending";

    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");
        SessionState.SetBool("CodexLocalQuizFixture", true);
        SessionState.SetBool(Key, true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    static void Resume()
    {
        EditorApplication.delayCall += () => { if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick; };
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static bool InGroup(Seat seat, string name)
    {
        for (var t = seat.transform; t; t = t.parent)
            if (t.name == name) return true;
        return false;
    }

    static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.timeSinceLevelLoad < 3) return;
        try
        {
            var player = UnityEngine.Object.FindAnyObjectByType<Player>();
            var study = LobbyStudyWebcam.Instance;
            Check(player && player.isActiveAndEnabled && study, "Lobby player or webcam is unavailable");
            var all = UnityEngine.Object.FindObjectsByType<Seat>(FindObjectsSortMode.None);
            var boards = all.Where(s => InGroup(s, "Boardgame seating")).ToArray();
            var lounge = all.Where(s => InGroup(s, "Lounge Seating")).ToArray();
            var desks = all.Where(s => s.GetComponentInParent<StudySeatGroup>()).ToArray();
            Check(boards.Length == 18 && lounge.Length == 20 && desks.Length == 24, "Unexpected lobby seating layout");
            var body = player.GetComponent<CharacterController>();
            var preparing = typeof(LobbyStudyWebcam).GetField("openingPreview", BindingFlags.Instance | BindingFlags.NonPublic);
            study.SendMessage("OnApplicationFocus", true);
            foreach (var seat in boards.Concat(lounge).Concat(desks))
            {
                body.enabled = false;
                player.transform.position = seat.transform.position - Vector3.up * .6f;
                body.enabled = true;
                Check(player.TrySit(seat), "Cannot sit on " + seat.name);
                study.SendMessage("Update");
                Check(study.IsAvailable && (bool)preparing.GetValue(study), "Preview did not start on " + seat.name);
                // Stand within this frame, before the preview coroutine requests a physical camera.
                player.Stand();
                study.SendMessage("Update");
                Check(!seat.occupant && !study.IsAvailable && !study.IsRunning && !study.PreviewReady &&
                    !(bool)preparing.GetValue(study), "Standing did not release study on " + seat.name);
            }
            Debug.Log($"BOARDGAME_SEAT_PLAY_PASS board={boards.Length} lounge={lounge.Length} desk={desks.Length}");
            Finish(0);
        }
        catch (Exception error) { Debug.LogException(error); Finish(1); }
    }

    static void Finish(int code)
    {
        EditorApplication.update -= Tick;
        SessionState.SetBool(Key, false);
        EditorApplication.Exit(code);
    }
}

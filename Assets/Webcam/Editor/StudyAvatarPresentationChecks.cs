using System;
using System.Reflection;
using CampusCommons.GrandLibrary;
using CampusCommons.Webcam;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Exercises the real tracker-to-presentation path without enabling a camera or model.
public static class StudyAvatarPresentationChecks
{
    const string Pending = "StudyAvatarPresentationChecks.Pending";
    static readonly string[] States = { "studying", "drowsy", "phone", "away", "other" };
    static readonly int[] ScoreIndices = { 0, 4, 1, 3, 2 };

    static FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        SessionState.SetBool(Pending, true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    static void Resume()
    {
        EditorApplication.delayCall += () =>
        {
            if (SessionState.GetBool(Pending, false)) EditorApplication.update += Verify;
        };
    }

    static void Verify()
    {
        if (!EditorApplication.isPlaying) return;
        try
        {
            var webcam = LobbyStudyWebcam.Instance;
            var records = StudyRecordService.Instance;
            var presentation = UnityEngine.Object.FindAnyObjectByType<StudyAvatarPresentation>();
            Check(webcam && records && presentation, "Runtime components were not installed");
            webcam.enabled = false;
            presentation.enabled = false;
            typeof(LobbyStudyWebcam).GetProperty("IsAvailable").GetSetMethod(true).Invoke(webcam, new object[] { true });
            var session = (StudySession)Field(typeof(LobbyStudyWebcam), "session").GetValue(webcam);
            Check(session.Begin(true, true), "Session did not start");
            var tracker = new StudyTracker();
            typeof(StudyRecordService).GetProperty("Tracker").GetSetMethod(true).Invoke(records, new object[] { tracker });

            var playerObject = new GameObject("Test student");
            playerObject.AddComponent<CharacterController>();
            var player = playerObject.AddComponent<Player>();
            player.enabled = false;
#if CAMPUS_SUNBOX_AVATAR
            typeof(Player).GetMethod("BuildAvatar", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(player, null);
            var avatar = player.GetComponentInChildren<Sunbox.Avatars.AvatarCustomization>(true);
            Check(avatar, "Player failed to instantiate the Sunbox prefab");
            avatar.UpdateCustomization();
            Check(avatar.CurrentBase && avatar.CurrentGenderSkinnedRenderer && avatar.CurrentGenderSkinnedRenderer.sharedMesh,
                "Sunbox body mesh missing");
            var previousPoses = new System.Collections.Generic.List<Quaternion[]>();
#endif
            var group = new GameObject("Test study seats").AddComponent<StudySeatGroup>();
            var seat = new GameObject("Test seat").AddComponent<Seat>();
            seat.transform.SetParent(group.transform);
            seat.occupant = player;
            Field(typeof(LobbyStudyWebcam), "player").SetValue(webcam, player);
            Field(typeof(LobbyStudyWebcam), "activeSeat").SetValue(webcam, seat);
            var update = typeof(StudyAvatarPresentation).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance);
            update.Invoke(presentation, null);
            Check(Field(typeof(StudyAvatarPresentation), "props").GetValue(presentation) == null, "Props appeared before a confirmed state");
            Check(Resources.Load<GameObject>("StudyAvatarProps/Notebook/source/note"), "Notebook missing");
            Check(Resources.Load<GameObject>("StudyAvatarProps/Pen/source/pen_texture"), "Pen missing");
            Check(Resources.Load<GameObject>("StudyAvatarProps/Phone/source/shouji1"), "Phone missing");
            Check(typeof(StudyAvatarPresentation).GetMethod("OnGUI", BindingFlags.NonPublic | BindingFlags.Instance) == null, "Manual controls remain");

            // A remote participant receives only a seat and a public activity, without a local camera.
            var peer = new GameObject("Late participant");
            var remote = peer.AddComponent<StudyAvatarPresentation>();
            var bind = typeof(StudyAvatarPresentation).GetMethod("BindRemote", BindingFlags.NonPublic | BindingFlags.Instance);
            var present = typeof(StudyAvatarPresentation).GetMethod("Present", BindingFlags.NonPublic | BindingFlags.Instance);
            bind.Invoke(remote, new object[] { peer.transform });

            for (int stateIndex = 0; stateIndex < States.Length; stateIndex++)
            {
                tracker.Break();
                var scores = new double[5];
                scores[ScoreIndices[stateIndex]] = 1;
                for (int sample = 0; sample <= 18; sample++) tracker.Observe(sample * .5, scores);
                Check(tracker.Label == States[stateIndex], "Tracker did not confirm " + States[stateIndex]);
                Check(session.Apply(session.Epoch, tracker.Label), "Session discarded the confirmed state");
                update.Invoke(presentation, null);
                Check((string)Field(typeof(StudyAvatarPresentation), "selected").GetValue(presentation) == States[stateIndex], "Wrong presentation for " + States[stateIndex]);
                present.Invoke(remote, new object[] { seat, tracker.Label });
                foreach (string prop in new[] { "phone", "pen", "laptop", "notebook" })
                {
                    var field = Field(typeof(StudyAvatarPresentation), prop);
                    Check(((GameObject)field.GetValue(remote)).activeSelf == ((GameObject)field.GetValue(presentation)).activeSelf,
                        "Remote prop mismatch: " + prop + " / " + tracker.Label);
                }
                var notebook = (GameObject)Field(typeof(StudyAvatarPresentation), "notebook").GetValue(presentation);
                var pen = (GameObject)Field(typeof(StudyAvatarPresentation), "pen").GetValue(presentation);
                var phone = (GameObject)Field(typeof(StudyAvatarPresentation), "phone").GetValue(presentation);
                var laptop = (GameObject)Field(typeof(StudyAvatarPresentation), "laptop").GetValue(presentation);
                Check(notebook.activeSelf == (stateIndex == 0) && pen.activeSelf == (stateIndex == 0), "Study props mismatch");
                Check(phone.activeSelf == (stateIndex == 2), "Phone visibility mismatch");
                if (stateIndex == 2)
                    Check(Quaternion.Angle(phone.transform.localRotation, Quaternion.Euler(12, 180, 0)) < .01f, "Phone orientation mismatch");
                Check(laptop.activeSelf == (stateIndex == 0 || stateIndex == 4), "Laptop visibility mismatch");
                if (stateIndex == 0 || stateIndex == 4)
                {
                    var material = (Material)Field(typeof(StudyAvatarPresentation), "screenMaterial").GetValue(presentation);
                    Check(material.mainTexture && material.mainTexture.name == (stateIndex == 0 ? "StudyScreen" : "OtherScreen"), "Laptop screen mismatch");
                    Check(Mathf.Abs(laptop.transform.localPosition.x - (stateIndex == 4 ? 0 : -.18f)) < .001f, "Laptop position mismatch");
                }
#if CAMPUS_SUNBOX_AVATAR
                typeof(StudyAvatarPresentation).GetMethod("LateUpdate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(presentation, null);
                var bones = (Transform[])Field(typeof(StudyAvatarPresentation), "bones").GetValue(presentation);
                Check(bones != null && Array.TrueForAll(bones, bone => bone), "Sunbox study pose missing a bone");
                var pose = Array.ConvertAll(bones, bone => bone.localRotation);
                foreach (var previous in previousPoses)
                {
                    bool changed = false;
                    for (int i = 0; i < pose.Length; i++)
                        changed |= Quaternion.Angle(pose[i], previous[i]) > .5f;
                    Check(changed, "Sunbox pose duplicated a previous activity: " + States[stateIndex]);
                }
                previousPoses.Add(pose);
#endif
            }
#if CAMPUS_SUNBOX_AVATAR
            Debug.Log("STUDY_SUNBOX_POSES_PASS player prefab, rendered body and five distinct skeletal poses");
#endif
            present.Invoke(remote, new object[] { null, null });
            Check(Field(typeof(StudyAvatarPresentation), "props").GetValue(remote) == null, "Remote props remained after standing");
            seat.occupant = null;
            update.Invoke(presentation, null);
            Check(Field(typeof(StudyAvatarPresentation), "props").GetValue(presentation) == null, "Props remained after leaving the seat");
            seat.occupant = player;
            tracker.Break();
            update.Invoke(presentation, null);
            Check(Field(typeof(StudyAvatarPresentation), "props").GetValue(presentation) != null, "A pending observation hid the last presented activity");
            session.Stop();
            update.Invoke(presentation, null);
            Check(Field(typeof(StudyAvatarPresentation), "selected").GetValue(presentation) == null, "Stopped session retained a state");
            Debug.Log("STUDY_AVATAR_PRESENTATION_PASS five confirmed states, assets, screen, stop, reset; camera disabled");
            Finish(0);
        }
        catch (Exception error) { Debug.LogException(error); Finish(1); }
    }

    static void Finish(int code)
    {
        SessionState.SetBool(Pending, false);
        EditorApplication.update -= Verify;
        EditorApplication.Exit(code);
    }
}

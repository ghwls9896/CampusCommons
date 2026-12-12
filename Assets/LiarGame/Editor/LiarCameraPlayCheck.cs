using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CampusCommons.GrandLibrary;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CampusCommons.LiarGame.Editor
{
    // Exercise the actual seating prefab in the library without logging in or sending a PDF.
    public static class LiarCameraPlayCheck
    {
        private const string Key = "CampusCommons.LiarCameraCheck";
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly string[] Names = { "지민", "서준", "하린", "도윤", "수아", "민재" };
        private static LiarGameScreen screen;
        private static LiarGame3DStage stage;
        private static Camera camera;
        private static IEnumerator checks;
        private static double timeout;
        private static int lastFrame;
        private static int mask;
        private static Pose wide;
        private static float fov;
        private static Dictionary<Renderer, int> originalLayers;

        public static void Run()
        {
            EditorSceneManager.OpenScene("Assets/StudyImmersive/Scenes/GrandLibrary_Living.unity");
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Resume()
        {
            if (!SessionState.GetBool(Key, false)) return;
            timeout = EditorApplication.timeSinceStartup + 65;
            checks = Play();
            EditorApplication.update += Tick;
        }

        private static void Tick()
        {
            int code = 0;
            try
            {
                Check(EditorApplication.timeSinceStartup < timeout, "Play Mode check timed out");
                if (!EditorApplication.isPlaying || Time.timeSinceLevelLoad < 1 || lastFrame == Time.frameCount) return;
                lastFrame = Time.frameCount;
                if (checks.MoveNext()) return;
                Debug.Log("[LiarCamera] PASS");
            }
            catch (Exception error)
            {
                Debug.LogError("[LiarCamera] " + error);
                code = 1;
            }
            EditorApplication.update -= Tick;
            SessionState.EraseBool(Key);
            EditorApplication.Exit(code);
        }

        private static void Check(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        private static void Send(string method, params object[] args)
        {
            typeof(LiarGameScreen).GetMethod(method, Private).Invoke(screen, args);
            typeof(LiarGameScreen).GetField("nextPoll", Private).SetValue(screen, float.MaxValue);
        }

        private static void CheckSolo(int index)
        {
            var actors = stage.GetComponentsInChildren<LiarNpcIdentity>(true);
            Check(actors.Length == 6, "Missing NPCs");
            foreach (var actor in actors)
            {
                bool visible = actor.GetComponentsInChildren<Renderer>().Any(r =>
                    r.enabled && !r.forceRenderingOff && (camera.cullingMask & (1 << r.gameObject.layer)) != 0);
                Check(visible == (actor.Index == index), $"Expected only NPC {index}, checked {actor.Index}");
            }
        }

        private static void CheckWide()
        {
            Check(camera.cullingMask == mask && Vector3.Distance(camera.transform.position, wide.position) < .01f
                && Quaternion.Angle(camera.transform.rotation, wide.rotation) < .1f && Mathf.Abs(camera.fieldOfView - fov) < .1f,
                "Table camera was not restored");
            Check(originalLayers.All(pair => pair.Key && pair.Key.gameObject.layer == pair.Value),
                "An NPC was left on the portrait layer");
        }

        private static IEnumerator Play()
        {
            var seats = Object.FindObjectsByType<Seat>().Where(s => s.name.StartsWith("Mafia Seat ", StringComparison.Ordinal))
                .OrderBy(s => s.name, StringComparer.Ordinal).Select(s => s.transform).ToArray();
            Check(seats.Length == 10, "Missing room seats");
            var center = seats[0].parent.parent.position;
            var facing = Quaternion.LookRotation(Vector3.ProjectOnPlane((seats[1].position + seats[4].position) * .5f - center, Vector3.up));
            var parent = new GameObject("Camera test");
            parent.SetActive(false);
            screen = Object.Instantiate(Resources.Load<LiarGameScreen>("LiarGame/MafiaSession"), center, facing, parent.transform);
            stage = screen.GetComponent<LiarGame3DStage>();
            typeof(LiarGame3DStage).GetMethod("UseRoomSeats", Private).Invoke(stage, new object[] { seats.Take(6).ToArray() });
            parent.SetActive(true);
            stage.SetSetupLayout(false);
            camera = stage.GetComponentInChildren<Camera>();
            yield return null;
            wide = new Pose(camera.transform.position, camera.transform.rotation);
            fov = camera.fieldOfView;
            mask = camera.cullingMask;
            originalLayers = stage.GetComponentsInChildren<LiarNpcIdentity>(true)
                .SelectMany(npc => npc.GetComponentsInChildren<Renderer>(true))
                .ToDictionary(renderer => renderer, renderer => renderer.gameObject.layer);

            foreach (bool guest in new[] { false, true })
            {
                typeof(LiarGameBackend).GetProperty("Guest").SetValue(screen.GetComponent<LiarGameBackend>(), guest);
                int turn = guest ? 2 : 1;
                Send("BeginRound", new LiarGameBackend.StartResponse {
                    round_id = "fixture", names = Names, turn = turn, progress = 1, guest = guest,
                    lines = Enumerable.Range(0, 6).Select(i => new LiarGameBackend.NpcMessage {
                        speaker = i, round = turn, text = "처음 들어온 항목부터 차례로 꺼낼 수 있어."
                    }).ToArray()
                });
                for (int i = 0; i < 6; i++)
                {
                    if (i > 0) Send("ApplyState", new LiarGameBackend.NextResponse { turn = turn, progress = i + 1 });
                    var start = camera.transform.position;
                    double until = Time.unscaledTimeAsDouble + .65;
                    while (Time.unscaledTimeAsDouble < until) yield return null;
                    CheckSolo(i);
                    Check(Vector3.Distance(start, camera.transform.position) > .05f, "No camera movement");
                    var anchor = (Vector2)typeof(LiarGame3DStage).GetMethod("GetSpeechAnchor", Private).Invoke(stage, new object[] { i });
                    Check(Mathf.Abs(anchor.x - .5f) < .16f && anchor.y > .5f && anchor.y < .8f, "Speaker cropped");
                    Check(screen.GetComponentsInChildren<TMP_InputField>().Any(x => x.interactable), "Chat hidden");
                }
                Send("ApplyState", new LiarGameBackend.NextResponse { progress = 7, turn = turn, remaining_ms = 60000 });
                yield return null;
                CheckWide();
                int liar = guest ? 4 : 1;
                Send("ShowTeamResult", new LiarGameBackend.VoteResponse {
                    correct = !guest, chosen = 1, chosen_name = Names[1], liar = liar, liar_name = Names[liar],
                    concept = "큐", liar_concept = "스택", difference = "꺼내는 순서가 달라."
                });
                yield return null;
                CheckSolo(1);
                Send("OnStageClick", Vector2.zero, true);
                var title = (TMP_Text)typeof(LiarGameScreen).GetField("verdictTitle", Private).GetValue(screen);
                var beats = new List<string>();
                double end = Time.unscaledTimeAsDouble + 8;
                while (!screen.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "클릭해서 결과 확인"))
                {
                    Check(Time.unscaledTimeAsDouble < end, "No result prompt");
                    if (beats.LastOrDefault() != title.text) beats.Add(title.text);
                    if (title.text == "결백") CheckSolo(1);
                    yield return null;
                }
                CheckSolo(liar);
                string verdict = guest ? "검거 실패" : "검거 성공";
                var expected = new List<string> { "최종 지목", "3", "2", "1" };
                if (guest) expected.Add("결백");
                expected.Add(verdict);
                Check(beats.SequenceEqual(expected), "Unexpected beats " + string.Join(", ", beats));
                var labels = screen.GetComponentsInChildren<TMP_Text>();
                Check(labels.Any(t => t.text.Contains(verdict)) && labels.Any(t => t.text.Contains(Names[liar])), "Wrong verdict or identity");
                // A pointer pressed during the animation must not skip the verdict on release.
                Send("OnStageClick", Vector2.zero, false);
                CheckSolo(liar);
                Send("OnStageClick", Vector2.zero, true);
                yield return null;
                CheckWide();
                Debug.Log($"[LiarCamera] turn={turn}, guest={guest}, {verdict} and return verified");
            }
            Send("BeginRound", new LiarGameBackend.StartResponse {
                round_id = "leave", names = Names, turn = 1, progress = 1,
                lines = new[] { new LiarGameBackend.NpcMessage { speaker = 0, round = 1, text = "테스트" } }
            });
            CheckSolo(0);
            parent.SetActive(false);
            CheckWide();
        }
    }
}

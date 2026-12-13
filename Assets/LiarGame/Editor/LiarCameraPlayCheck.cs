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
using UnityEngine.EventSystems;
using UnityEngine.UI;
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

        private static T Field<T>(string key) => (T)typeof(LiarGameScreen).GetField(key, Private).GetValue(screen);

        private static void CheckRoom()
        {
            Check(camera.cullingMask == mask && originalLayers.All(pair => pair.Key && pair.Key.gameObject.layer == pair.Value),
                "The shot hid the room or moved an NPC to an isolated layer");
        }

        private sealed class KoreanInput : BaseInput
        {
            public override string compositionString => "ㅁ";
        }

        private static void CheckKoreanInput(TMP_InputField field)
        {
            var module = EventSystem.current.currentInputModule;
            var previous = module.inputOverride;
            var korean = module.gameObject.AddComponent<KoreanInput>();
            try
            {
                module.inputOverride = korean;
                field.ForceLabelUpdate();
                string rendered = field.textComponent.text;
                Check(rendered.Contains("ㅁ") && !rendered.Contains("<u>") && !rendered.Contains("</u>"),
                    "Korean composition showed markup");
            }
            finally
            {
                module.inputOverride = previous;
                Object.Destroy(korean);
                field.ForceLabelUpdate();
            }
        }

        private static void CheckDrag()
        {
            var surface = screen.GetComponentsInChildren<Image>().First(i => i.name == "Discussion click surface");
            var pointer = new PointerEventData(EventSystem.current) {
                button = PointerEventData.InputButton.Left, delta = new Vector2(120, 28), eligibleForClick = true
            };
            Quaternion before = camera.transform.rotation;
            ExecuteEvents.Execute(surface.gameObject, pointer, ExecuteEvents.beginDragHandler);
            ExecuteEvents.Execute(surface.gameObject, pointer, ExecuteEvents.dragHandler);
            Check(!pointer.eligibleForClick && Quaternion.Angle(before, camera.transform.rotation) > 1, "Drag did not orbit");
            pointer.delta = -pointer.delta;
            ExecuteEvents.Execute(surface.gameObject, pointer, ExecuteEvents.dragHandler);
            ExecuteEvents.Execute(surface.gameObject, pointer, ExecuteEvents.endDragHandler);
        }

        private static void CheckWide()
        {
            Check(camera.cullingMask == mask && Vector3.Distance(camera.transform.position, wide.position) < .01f
                && Quaternion.Angle(camera.transform.rotation, wide.rotation) < .1f && Mathf.Abs(camera.fieldOfView - fov) < .1f,
                "Table camera was not restored");
            CheckRoom();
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

            Check(!screen.GetComponentsInChildren<TMP_Text>().Any(t => t.text.Contains("Modal")), "Old startup message");
            var entry = Field<TMP_InputField>("chatEntry");
            Check(!entry.richText && !entry.textComponent.richText, "IME underline tags would be printed as text");
            CheckDrag();
            CheckWide();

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
                Send("UpdateChat", "지민 · 첫 줄\n하린 · 둘째 줄\n서준 · 셋째 줄\n민재 · 넷째 줄", turn);
                yield return null;
                CheckKoreanInput(entry);
                var chat = Field<ScrollRect>("chatScroll");
                Check(chat.content.rect.height <= chat.viewport.rect.height + 1 && Field<TMP_Text>("chatLog").textInfo.lineCount == 4,
                    $"Four lines clipped. Content {chat.content.rect.height}, viewport {chat.viewport.rect.height}");
                for (int i = 0; i < 6; i++)
                {
                    if (i > 0) Send("ApplyState", new LiarGameBackend.NextResponse { turn = turn, progress = i + 1 });
                    var start = camera.transform.position;
                    double until = Time.unscaledTimeAsDouble + .88;
                    while (Time.unscaledTimeAsDouble < until) yield return null;
                    CheckRoom();
                    Check(camera.fieldOfView < fov, "Speaker not zoomed");
                    Check(screen.GetComponentsInChildren<TMP_Text>().Any(t => t.text == Names[i]), "Missing speaker name");
                    Check(Vector3.Distance(start, camera.transform.position) > .05f, "No camera movement");
                    var args = new object[] { i, Vector2.zero };
                    Check((bool)typeof(LiarGame3DStage).GetMethod("TryGetViewportHead", Private).Invoke(stage, args),
                        "Speaker not visible");
                    var anchor = (Vector2)args[1];
                    Check(Mathf.Abs(anchor.x - .5f) < .16f && anchor.y > .5f && anchor.y < .8f, "Speaker cropped");
                    Check(screen.GetComponentsInChildren<TMP_InputField>().Any(x => x.interactable), "Chat hidden");
                }
                Send("ApplyState", new LiarGameBackend.NextResponse { progress = 7, turn = turn, remaining_ms = 60000 });
                yield return null;
                CheckWide();
                var names = screen.GetComponentsInChildren<TMP_Text>();
                Check(Names.All(name => names.Any(label => label.text == name)), "Missing NPC names at the table");
                CheckDrag();
                CheckWide();
                int liar = guest ? 4 : 1;
                Send("ShowTeamResult", new LiarGameBackend.VoteResponse {
                    correct = !guest, chosen = 1, chosen_name = Names[1], liar = liar, liar_name = Names[liar],
                    concept = "큐", liar_concept = "스택", difference = "꺼내는 순서가 달라."
                });
                yield return null;
                CheckRoom();
                Send("OnStageClick", Vector2.zero, true);
                var movie = screen.GetComponent<LiarGameResultCinematic>();
                var shot = movie.GetType().GetField("beat", Private);
                var beats = new List<string>();
                double end = Time.unscaledTimeAsDouble + 12;
                while (!screen.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "클릭해서 결과 확인"))
                {
                    Check(Time.unscaledTimeAsDouble < end, "No result prompt");
                    string current = shot.GetValue(movie).ToString();
                    if (beats.LastOrDefault() != current) beats.Add(current);
                    CheckRoom();
                    yield return null;
                }
                CheckRoom();
                string verdict = guest ? "검거 실패" : "검거 성공";
                var expected = new[] { "LowAngle", "Left", "Right", "Rear", "Front" };
                Check(beats.SequenceEqual(expected), "Unexpected beats " + string.Join(", ", beats));
                Check(Field<TMP_Text>("verdictTitle").text == verdict &&
                    Field<TMP_Text>("subtitle").text.Contains(guest ? "아니야" : "맞아"), "Wrong verdict");
                // A pointer pressed during the animation must not skip the verdict on release.
                Send("OnStageClick", Vector2.zero, false);
                CheckRoom();
                Send("OnStageClick", Vector2.zero, true);
                yield return null;
                CheckWide();
                Debug.Log($"[LiarCamera] turn={turn}, guest={guest}, {verdict} and return verified");
            }
            Send("BeginRound", new LiarGameBackend.StartResponse {
                round_id = "leave", names = Names, turn = 1, progress = 1,
                lines = new[] { new LiarGameBackend.NpcMessage { speaker = 0, round = 1, text = "테스트" } }
            });
            CheckRoom();
            parent.SetActive(false);
            CheckWide();
        }
    }
}

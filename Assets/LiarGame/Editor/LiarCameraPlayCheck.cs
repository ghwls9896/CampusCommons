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
        private static readonly string[] ServerNames = { "지민", "서준", "하린", "도윤", "수아", "민재" };
        private static readonly string[] Names = { "핑키", "오리리", "펭구", "몽실이", "두두", "꽃콩이" };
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

        public static void Run() => LiarNpcSetup.WhenReady(StartCheck);

        private static void StartCheck()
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

        private static bool PlayerLabels =>
            (bool)typeof(LiarGameScreen).GetProperty("ShowPlayerLabels", Private).GetValue(screen);

        private static void CheckRoom()
        {
            Check(camera.cullingMask == mask && originalLayers.All(pair => pair.Key && pair.Key.gameObject.layer == pair.Value),
                "The shot hid the room or moved an NPC to an isolated layer");
        }

        private sealed class KoreanInput : BaseInput
        {
            public string composing = "";
            public override string compositionString => composing;
        }

        private static void CheckKoreanInput(TMP_InputField field)
        {
            var module = EventSystem.current.currentInputModule;
            var previous = module.inputOverride;
            var korean = module.gameObject.AddComponent<KoreanInput>();
            var post = typeof(LiarGameScreen).GetField("postChat", Private);
            var original = post.GetValue(screen);
            var button = Field<GameObject>("chatPanel").GetComponentsInChildren<Button>()
                .Single(b => b.name == "Button - 보내기");
            var sent = new List<string>();
            Action<LiarGameBackend.NextResponse> ack = null;
            Action<string, Action<LiarGameBackend.NextResponse>, Action<string>> capture =
                (message, success, failure) => { sent.Add(message); ack = success; };
            try
            {
                module.inputOverride = korean;
                post.SetValue(screen, capture);
                void Compose(string committed, string composing, int caret)
                {
                    field.text = committed;
                    field.stringPosition = caret;
                    korean.composing = composing;
                    field.ForceLabelUpdate();
                    string visible = field.textComponent.text;
                    Check(visible.Contains(committed.Insert(caret, composing)) &&
                        !visible.Contains("<u>") && !visible.Contains("</u>"), "Unexpected preview " + visible);
                }
                void Submit(bool enter, string expected, string next = "")
                {
                    sent.Clear();
                    if (enter) field.onSubmit.Invoke(field.text);
                    // TMP loses focus on mouse down, before the send button receives a click.
                    field.onEndEdit.Invoke(field.text);
                    korean.composing = "";
                    field.ForceLabelUpdate();
                    if (!enter) button.onClick.Invoke();
                    Check(sent.Count == 1 && sent[0] == expected,
                        $"Chat expected '{expected}', got '{string.Join("/", sent)}' (enter={enter})");
                    if (next.Length > 0) field.text = next;
                    ack(new LiarGameBackend.NextResponse());
                    Check(field.text == next, "Chat acknowledgement cleared another draft or left the old one");
                }
                Compose("안녕하세", "요", 4);
                Submit(true, "안녕하세요");
                Compose("", "응", 0);
                Submit(false, "응");
                Compose("ㅋ", "ㅋ", 1);
                Submit(false, "ㅋㅋ", "다음 메시지");
                Compose("안해", "녕", 1);
                Submit(true, "안녕해");
                Compose("완료", "", 2);
                Submit(true, "완료");
                Compose(new string('가', 119), "끝", 119);
                Submit(false, new string('가', 119) + "끝");
                Compose("확", "인", 1);
                field.onEndEdit.Invoke(field.text);
                korean.composing = "";
                field.ForceLabelUpdate();
                field.onSelect.Invoke(field.text);
                Check(field.text == "확인", "Refocusing dropped the final syllable");
                Submit(true, "확인");
                Debug.Log("[LiarCamera] Korean chat submit, blur, repeat and delayed receipt PASS");
            }
            finally
            {
                post.SetValue(screen, original);
                module.inputOverride = previous;
                Object.Destroy(korean);
                field.text = "";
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

        private static void CheckInvitation()
        {
            var backend = screen.GetComponent<LiarGameBackend>();
            var mapType = typeof(LiarGameBackend).GetNestedType("SeatMap", BindingFlags.NonPublic);
            var seated = (Delegate)typeof(LiarGameBackend).GetField("SeatsChanged", Private).GetValue(backend);
            Check(seated != null, "The setup screen is not watching the room");
            typeof(LiarGameScreen).GetField("hostCode", Private).SetValue(screen, "TEST123456");
            Send("Render");
            var panel = Field<ScrollRect>("setupScroll").content;
            void Visit(string first, string second, bool visible)
            {
                var map = JsonUtility.FromJson("{\"own_seat\":10,\"host_seat\":10,\"names\":[\"" +
                    first + "\",\"\",\"" + second + "\",\"방장\"]}", mapType);
                seated.DynamicInvoke(map);
                var labels = panel.GetComponentsInChildren<TMP_Text>().Select(t => t.text).ToArray();
                Check(labels.Any(t => t.Contains("TEST123456")), "Host lost the copy button");
                Check(labels.Contains("친구 방에 참가") == visible && labels.Contains("친구의 방 코드") == visible,
                    "Incorrect invitation visibility");
            }
            Visit("", "", true);
            Visit("친구", "", false);
            Visit("친구", "동료", false);
            Visit("", "동료", false);
            Visit("", "", true);
        }

        private static LiarGameBackend.NpcMessage[] Clues(int turn) =>
            Enumerable.Range(0, 6).Select(i => new LiarGameBackend.NpcMessage {
                speaker = i, round = turn, text = $"{turn}번째 단서는 {i + 1}번 줄을 먼저 살펴보면 돼."
            }).ToArray();

        private static void CheckReview(int turn, int liar, int chosen)
        {
            Check(!PlayerLabels, "Player labels cover the result");
            var panel = Field<ScrollRect>("detailScroll").content;
            var text = panel.GetComponentsInChildren<TMP_Text>();
            var pick = text.Single(x => x.text == "우리 팀의 지목");
            var actual = text.Single(x => x.text == "실제 라이어");
            Check(pick.color != actual.color, "Indistinguishable roles");
            Check(pick.transform.parent.GetComponentsInChildren<TMP_Text>().Any(t =>
                t.text == (chosen < 0 ? "미지목" : Names[chosen])), "Wrong team choice");
            Check(actual.transform.parent.GetComponentsInChildren<TMP_Text>().Any(t =>
                t.text == Names[liar]), "Wrong liar");
            int difference = Array.FindIndex(text, x => x.text == "핵심 차이");
            for (int j = 1; j <= turn; j++)
                foreach (var line in Clues(j))
                {
                    var rows = text.Where(x => x.text.Contains(line.text)).ToArray();
                    Check(rows.Length == 1 && Array.IndexOf(text, rows[0]) < difference, "Missing or duplicated line");
                    if (j == turn)
                        Check(rows[0].text == spoken[line.speaker], "Review changed a spoken line");
                }
        }

        private static readonly string[] spoken = new string[6];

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
            var actors = stage.GetComponentsInChildren<LiarNpcIdentity>(true).OrderBy(npc => npc.Index).ToArray();
            Check(actors.Length == 6, "Expected six NPC seats");
            string[] models = { "Cat", "LOVEDUCK", "penguin", "sheep", "mole_attack", "FLOWER" };
            var prefabs = new SerializedObject(stage).FindProperty("npcPrefabs");
            for (int i = 0; i < actors.Length; i++)
            {
                var source = prefabs.GetArrayElementAtIndex(i).objectReferenceValue;
                var model = actors[i].transform.Find("Character Model");
                Check(source && source.name == models[i] && model, "Missing or misplaced Lovely Animals NPC " + Names[i]);
                Check(model.GetComponentsInChildren<Renderer>(true).Any(r => r.enabled && r.sharedMaterial &&
                    (r is SkinnedMeshRenderer skinned ? skinned.sharedMesh :
                        r.TryGetComponent<MeshFilter>(out var mesh) ? mesh.sharedMesh : null)),
                    "NPC has no renderable mesh " + Names[i]);
            }
            CheckInvitation();
            Check(!PlayerLabels, "Player labels cover setup");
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
                var pageField = typeof(LiarGameScreen).GetField("page", Private);
                pageField.SetValue(screen, Enum.Parse(pageField.FieldType, guest ? "Waiting" : "Loading"));
                typeof(LiarGameScreen).GetField("preparing", Private).SetValue(screen, guest);
                typeof(LiarGameScreen).GetField("busy", Private).SetValue(screen, !guest);
                Send("Render");
                Check(Field<GameObject>("loading").activeInHierarchy && entry.isActiveAndEnabled && entry.interactable,
                    "Preparation must allow team chat for " + (guest ? "guest" : "host"));
                Check(Field<GameObject>("chatPanel").transform.GetSiblingIndex() >
                      Field<GameObject>("loading").transform.GetSiblingIndex(), "Loading overlay covers chat");
                CheckKoreanInput(entry);
                entry.text = "입력하던 문장";
                string early = "방장 · 준비 중에 보낸 메시지";
                Send("UpdateChat", early, 1);
                int turn = guest ? 2 : 1;
                Send("BeginRound", new LiarGameBackend.StartResponse {
                    round_id = "fixture", names = ServerNames, turn = turn, progress = 1, guest = guest,
                    previous_lines = guest ? Clues(1) : null, lines = Clues(turn), chat = early, chat_revision = 1
                });
                Check(entry.text == "입력하던 문장" && Field<TMP_Text>("chatLog").text == early,
                    "Opening the first clue lost the draft or chat history");
                entry.text = "";
                Send("UpdateChat", "지민 · 첫 줄\n하린 · 둘째 줄\n서준 · 셋째 줄\n민재 · 넷째 줄", turn);
                yield return null;
                Check(!PlayerLabels, "Player labels cover a speaker");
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
                    spoken[i] = Field<TMP_Text>("speechText").text;
                    Check(spoken[i].EndsWith(Clues(turn)[i].text), "Changed the verified clue");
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
                int fillers = spoken.Where((t, i) => t != Clues(turn)[i].text).Count();
                Check(fillers >= 2 && fillers <= 3, "Unnatural number of discourse markers");
                Send("ApplyState", new LiarGameBackend.NextResponse { progress = 7, turn = turn, remaining_ms = 60000 });
                yield return null;
                CheckWide();
                var names = screen.GetComponentsInChildren<TMP_Text>();
                Check(Names.All(name => names.Any(label => label.text == name)), "Missing NPC names at the table");
                Check(PlayerLabels, "Missing discussion player labels");
                Send("ApplyState", new LiarGameBackend.NextResponse {
                    progress = 7, turn = turn, preparing = true, remaining_ms = 60000
                });
                Check(!PlayerLabels, "Player labels cover the wait for the next turn");
                Check(entry.isActiveAndEnabled, "Extra turn preparation hid the chat");
                CheckKoreanInput(entry);
                Send("ApplyState", new LiarGameBackend.NextResponse { progress = 7, turn = turn, remaining_ms = 60000 });
                Check(PlayerLabels, "Discussion player labels did not return");
                CheckDrag();
                CheckWide();
                int liar = guest ? 4 : 1;
                Send("ShowTeamResult", new LiarGameBackend.VoteResponse {
                    correct = !guest, chosen = 1, chosen_name = ServerNames[1], liar = liar, liar_name = ServerNames[liar],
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
                    Field<TMP_Text>("subtitle").text.StartsWith(Names[1], StringComparison.Ordinal) &&
                    Field<TMP_Text>("subtitle").text.Contains(guest ? "아니야" : "맞아"), "Wrong verdict");
                // A pointer pressed during the animation must not skip the verdict on release.
                Send("OnStageClick", Vector2.zero, false);
                CheckRoom();
                Send("OnStageClick", Vector2.zero, true);
                yield return null;
                CheckWide();
                CheckReview(turn, liar, 1);
                Debug.Log($"[LiarCamera] turn={turn}, guest={guest}, {verdict} and return verified");
            }
            Send("BeginRound", new LiarGameBackend.StartResponse {
                round_id = "fixture", names = ServerNames, turn = 1, progress = 1, lines = Clues(1)
            });
            Send("ApplyState", new LiarGameBackend.NextResponse {
                turn = 2, progress = 7, lines = Clues(2),
                result = new LiarGameBackend.VoteResponse { timed_out = true, chosen = -1, liar = 2,
                    liar_name = ServerNames[2], concept = "큐", liar_concept = "스택", difference = "꺼내는 순서가 달라." }
            });
            yield return null;
            CheckReview(2, 2, -1);
            Send("BeginRound", new LiarGameBackend.StartResponse {
                round_id = "leave", names = ServerNames, turn = 1, progress = 1,
                lines = new[] { new LiarGameBackend.NpcMessage { speaker = 0, round = 1, text = "테스트" } }
            });
            CheckRoom();
            parent.SetActive(false);
            CheckWide();
        }
    }
}

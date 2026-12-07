using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    /// <summary>
    /// Self-contained uGUI/TMP frontend. Attach to a GameObject in an empty test scene.
    /// </summary>
    [RequireComponent(typeof(LiarGameBackend))]
    [RequireComponent(typeof(LiarGame3DStage))]
    public sealed partial class LiarGameScreen : MonoBehaviour
    {
        [Header("Korean font")]
        [Tooltip("Assign a TMP font asset containing Korean glyphs. Otherwise Korean text can appear as boxes.")]
        [SerializeField] private TMP_FontAsset koreanFont;

        private enum Page { Upload, Waiting, Concepts, Loading, Talk, Discussion, History, Vote, VotePending, Reveal, AwaitResult, Result }

        private Page page = Page.Upload;
        private LiarGameBackend backend;
        private LiarGame3DStage stage;
        private LiarGameResultCinematic resultCinematic;
        private RectTransform content;
        private RectTransform setupPanel;
        private RectTransform detailPanel;
        private ScrollRect setupScroll;
        private ScrollRect detailScroll;

        private TMP_Text dialogueStatus;
        private GameObject dialogueHud;
        private GameObject loading;
        private TMP_Text loadingTitle;
        private TMP_Text loadingMessage;
        private CanvasGroup subtitleGroup;
        private TMP_Text subtitle;
        private TMP_Text resultPrompt;
        private double resultClickAfter;
        private CanvasGroup detailGroup;
        private double resultFadeStarted = -1;
        private const float ResultFadeSeconds = .35f;
        private GameObject discussionActions;
        private Action seatExit;
        private Sprite roundedCorners;
        private Texture2D cornerTexture;
        private bool busy;
        private bool acknowledging;
        private double nextClickAt;
        private string error = "";
        private string firstPage = "", lastPage = "";
        private bool selectingPdf, showRange, openingRoom;
        private readonly Quiz.QuizDocument pdf = new Quiz.QuizDocument();
        private string hostCode = "";
        private string selectedFirstConcept = "";
        private string selectedSecondConcept = "";
        private bool pickingSecondConcept;
        private string[] concepts = Array.Empty<string>();
        private string[] names = { "지민", "서준", "하린", "도윤", "수아", "민재" };
        private LiarGameBackend.NpcMessage[] lines = Array.Empty<LiarGameBackend.NpcMessage>();
        private LiarGameBackend.VoteResponse result;
        private int progress;
        private int chosenCandidate = -1;

        private void Awake()
        {
            backend = GetComponent<LiarGameBackend>();
            stage = GetComponent<LiarGame3DStage>();
            resultCinematic = GetComponent<LiarGameResultCinematic>();
            if (!resultCinematic) resultCinematic = gameObject.AddComponent<LiarGameResultCinematic>();
            stage.Initialize(koreanFont);
            if (!koreanFont) koreanFont = stage.KoreanFont;
            CreateRoundedCorners();
            BuildRoot();
            Render();
        }

        private void OnDestroy()
        {
            if (roundedCorners) Destroy(roundedCorners);
            if (cornerTexture) Destroy(cornerTexture);
        }

        private void CreateRoundedCorners()
        {
            const int side = 48;
            const int radius = 14;
            const float center = (side - 1) * .5f;
            var pixels = new Color32[side * side];
            for (int y = 0; y < side; y++)
            {
                for (int x = 0; x < side; x++)
                {
                    float dx = Mathf.Max(0, Mathf.Abs(x - center) - (center - radius));
                    float dy = Mathf.Max(0, Mathf.Abs(y - center) - (center - radius));
                    float alpha = Mathf.Clamp01(radius + .5f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * side + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
                }
            }
            cornerTexture = new Texture2D(side, side, TextureFormat.RGBA32, false)
            {
                name = "LiarGame rounded corner",
                wrapMode = TextureWrapMode.Clamp
            };
            cornerTexture.SetPixels32(pixels);
            cornerTexture.Apply(false, true);
            roundedCorners = Sprite.Create(cornerTexture, new Rect(0, 0, side, side), Vector2.one * .5f,
                100, 0, SpriteMeshType.FullRect, Vector4.one * radius);
        }

        private Image RoundedImage(GameObject go, Color color)
        {
            var image = go.AddComponent<Image>();
            image.sprite = roundedCorners;
            image.type = Image.Type.Sliced;
            image.color = color;
            return image;
        }

        private static RectTransform Rect(GameObject go) => go.GetComponent<RectTransform>();

        private GameObject NewUI(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private void SetFont(TMP_Text text)
        {
            if (koreanFont != null) text.font = koreanFont;
        }

        private TMP_Text Label(Transform parent, string value, int size = 30, Color? tint = null,
            FontStyles style = FontStyles.Normal, float preferredHeight = 0)
        {
            var go = NewUI("Text", parent);
            var text = go.AddComponent<TextMeshProUGUI>();
            SetFont(text);
            text.text = value;
            text.fontSize = size;
            text.color = tint ?? TextColor;
            text.raycastTarget = false;
            text.richText = false;
            text.fontStyle = style;
            text.textWrappingMode = TMPro.TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Overflow;
            text.alignment = TextAlignmentOptions.TopLeft;
            text.margin = new Vector4(4, 3, 4, 3);
            var layout = go.AddComponent<LayoutElement>();
            layout.minHeight = preferredHeight > 0 ? preferredHeight : size + 12;
            if (preferredHeight > 0) layout.preferredHeight = preferredHeight;
            return text;
        }

        private static void Vertical(GameObject go, float spacing = 14)
        {
            var group = go.AddComponent<VerticalLayoutGroup>();
            group.padding = new RectOffset(22, 22, 22, 22);
            group.spacing = spacing;
            group.childAlignment = TextAnchor.UpperLeft;
            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
        }

        private GameObject CardPanel(Transform parent)
        {
            var go = NewUI("Card", parent);
            RoundedImage(go, Card).raycastTarget = false;
            Vertical(go, 8);
            go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return go;
        }

        private Transform ButtonRow(Transform parent)
        {
            var row = NewUI("Button row", parent);
            var layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 10;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            return row.transform;
        }

        private Button ActionButton(Transform parent, string caption, Action onClick, Color? background = null,
            bool ignoreBusy = false)
        {
            var go = NewUI("Button - " + caption, parent);
            Color fill = background ?? Color.Lerp(ButtonWood, Accent, .53f);
            var image = RoundedImage(go, Color.white);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = new ColorBlock
            {
                normalColor = fill,
                highlightedColor = Color.Lerp(fill, Selected, .27f),
                pressedColor = Color.Lerp(fill, Panel, .26f),
                selectedColor = fill,
                disabledColor = Card,
                fadeDuration = .12f,
                colorMultiplier = 1
            };
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.interactable = ignoreBusy || !busy;
            button.onClick.AddListener(() => { if (ignoreBusy || !busy) onClick?.Invoke(); });
            var layout = go.AddComponent<LayoutElement>();
            layout.minHeight = 55;
            layout.preferredHeight = 55;
            var text = Label(go.transform, caption, 22, fill == Selected ? Panel : Title,
                FontStyles.Bold, 55);
            var rt = Rect(text.gameObject);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(12, 0);
            rt.offsetMax = new Vector2(-12, 0);
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return button;
        }

        private TMP_InputField Input(Transform parent, string initial, string hint,
            Action<string> changed, int height = 58)
        {
            var root = NewUI("Input", parent);
            var image = RoundedImage(root, Field);
            var outline = root.AddComponent<Outline>();
            outline.effectColor = Line;
            outline.effectDistance = Vector2.one;
            var layout = root.AddComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;

            var viewport = NewUI("Viewport", root.transform);
            var vpRect = Rect(viewport);
            vpRect.anchorMin = Vector2.zero;
            vpRect.anchorMax = Vector2.one;
            vpRect.offsetMin = new Vector2(16, 4);
            vpRect.offsetMax = new Vector2(-16, -4);
            viewport.AddComponent<RectMask2D>();

            var text = Label(viewport.transform, initial, 22, TextColor, FontStyles.Normal, height - 8);
            var textRect = Rect(text.gameObject);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;
            text.alignment = TextAlignmentOptions.MidlineLeft;

            var placeholder = Label(viewport.transform, hint, 19, Muted, FontStyles.Normal, height - 8);
            var placeholderRect = Rect(placeholder.gameObject);
            placeholderRect.anchorMin = Vector2.zero;
            placeholderRect.anchorMax = Vector2.one;
            placeholderRect.offsetMin = Vector2.zero;
            placeholderRect.offsetMax = Vector2.zero;
            placeholder.alignment = TextAlignmentOptions.MidlineLeft;

            var field = root.AddComponent<TMP_InputField>();
            field.targetGraphic = image;
            field.textViewport = vpRect;
            field.textComponent = text;
            field.placeholder = placeholder;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.text = initial;
            field.onValueChanged.AddListener(value => changed?.Invoke(value));
            return field;
        }

        private void BuildRoot()
        {
            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var eventGo = new GameObject("EventSystem", typeof(EventSystem));
                eventGo.transform.SetParent(transform, false);
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
                eventGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
                eventGo.AddComponent<LiarGamePointerInputModule>();
#endif
            }

            var canvasGo = new GameObject("LiarGame Canvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1440, 900);
            scaler.matchWidthOrHeight = 0.5f;

            var target = NewUI("Discussion click surface", canvasGo.transform);
            SetBounds(Rect(target), Vector2.zero, Vector2.one);
            var clickSurface = target.AddComponent<Image>();
            clickSurface.color = Color.clear;
            clickSurface.canvasRenderer.cullTransparentMesh = false;
            var clickTarget = target.AddComponent<LiarStageClickTarget>();
            clickTarget.Clicked = OnStageClick;
            clickTarget.CanConfirmResult = CanConfirmResult;
            BuildSpeechBubble(canvasGo.transform);

            setupPanel = Rect(NewUI("Game setup", canvasGo.transform));
            SetBounds(setupPanel, Vector2.zero, new Vector2(LiarGame3DStage.PanelWidth, 1));
            setupPanel.gameObject.AddComponent<Image>().color = PanelOverlay;
            var title = Label(setupPanel, "라이어룸", 46, Title, FontStyles.Bold);
            PlaceHeader(Rect(title.gameObject), 24, 62);
            setupScroll = CreateScroll(setupPanel, 103, 25);

            dialogueHud = NewUI("Dialogue progress", canvasGo.transform);
            var hudRect = Rect(dialogueHud);
            SetBounds(hudRect, new Vector2(.5f, 1), new Vector2(.5f, 1));
            hudRect.sizeDelta = new Vector2(590, 50);
            hudRect.anchoredPosition = new Vector2(0, -38);
            RoundedImage(dialogueHud, Card).raycastTarget = false;
            dialogueStatus = Label(dialogueHud.transform, "", 21, TextColor, FontStyles.Bold);
            SetBounds(Rect(dialogueStatus.gameObject), Vector2.zero, Vector2.one);
            dialogueStatus.alignment = TextAlignmentOptions.Center;

            discussionActions = NewUI("After discussion actions", canvasGo.transform);
            SetBounds(Rect(discussionActions), new Vector2(.32f, .035f), new Vector2(.68f, .11f));
            var commands = ButtonRow(discussionActions.transform);
            SetBounds(Rect(commands.gameObject), Vector2.zero, Vector2.one);
            ActionButton(commands, "라이어 지목하기", () => OpenPage(Page.Vote));
            ActionButton(commands, "기록 · 채팅", () => OpenPage(Page.History), Card);

            detailPanel = Rect(NewUI("Discussion panel", canvasGo.transform));
            RoundedImage(detailPanel.gameObject, PanelOverlay);
            detailGroup = detailPanel.gameObject.AddComponent<CanvasGroup>();
            detailScroll = CreateScroll(detailPanel, 13, 12);

            loading = NewUI("Loading dialogue", canvasGo.transform);
            SetBounds(Rect(loading), Vector2.zero, Vector2.one);
            loading.AddComponent<Image>().color = Scrim;
            var loadingCard = CardPanel(loading.transform);
            SetBounds(Rect(loadingCard), new Vector2(.31f, .5f), new Vector2(.69f, .5f));
            loadingTitle = Label(loadingCard.transform, "", 33, Gold, FontStyles.Bold);
            loadingMessage = Label(loadingCard.transform, "", 22, Muted);

            var subtitleObject = NewUI("Cinematic subtitle", canvasGo.transform);
            var subtitleRect = Rect(subtitleObject);
            SetBounds(subtitleRect, new Vector2(.07f, 0), new Vector2(.93f, 0));
            subtitleRect.pivot = new Vector2(.5f, 0);
            subtitleRect.anchoredPosition = new Vector2(0, 58);
            subtitleRect.sizeDelta = new Vector2(0, 88);
            RoundedImage(subtitleObject, PanelOverlay).raycastTarget = false;
            subtitleGroup = subtitleObject.AddComponent<CanvasGroup>();
            subtitleGroup.alpha = 0;
            subtitleGroup.blocksRaycasts = false;
            subtitleGroup.interactable = false;
            subtitle = Label(subtitleObject.transform, "", 37, Title, FontStyles.Bold);
            SetBounds(Rect(subtitle.gameObject), Vector2.zero, Vector2.one);
            subtitle.margin = new Vector4(16, 8, 16, 8);
            subtitle.alignment = TextAlignmentOptions.Center;
            subtitle.enableAutoSizing = true;
            subtitle.fontSizeMin = 22;
            subtitle.fontSizeMax = 37;

            var prompt = NewUI("Result confirmation prompt", canvasGo.transform);
            var promptRect = Rect(prompt);
            SetBounds(promptRect, new Vector2(.5f, 0), new Vector2(.5f, 0));
            promptRect.pivot = new Vector2(.5f, 0);
            promptRect.anchoredPosition = new Vector2(0, 16);
            promptRect.sizeDelta = new Vector2(245, 34);
            RoundedImage(prompt, PanelOverlay).raycastTarget = false;
            resultPrompt = Label(prompt.transform, "클릭해서 결과 확인", 21, Title, FontStyles.Bold);
            SetBounds(Rect(resultPrompt.gameObject), Vector2.zero, Vector2.one);
            resultPrompt.alignment = TextAlignmentOptions.Center;
        }

        private ScrollRect CreateScroll(RectTransform parent, float top, float bottom)
        {
            var scrollGo = NewUI("Scroll View", parent);
            var scrollRect = Rect(scrollGo);
            SetBounds(scrollRect, Vector2.zero, Vector2.one);
            scrollRect.offsetMin = new Vector2(23, bottom);
            scrollRect.offsetMax = new Vector2(-25, -top);
            var scroll = scrollGo.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32;

            var viewport = NewUI("Viewport", scrollGo.transform);
            SetBounds(Rect(viewport), Vector2.zero, Vector2.one);
            viewport.AddComponent<Image>().color = Color.clear;
            viewport.AddComponent<RectMask2D>();

            var stack = NewUI("Content", viewport.transform);
            var stackRect = Rect(stack);
            SetBounds(stackRect, Vector2.up, Vector2.one);
            stackRect.pivot = new Vector2(.5f, 1);
            stackRect.anchoredPosition = Vector2.zero;
            Vertical(stack, 11);
            stack.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(0, 0, 3, 8);
            stack.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = Rect(viewport);
            scroll.content = stackRect;

            var bar = NewUI("Scroll bar", scrollGo.transform);
            var barRect = Rect(bar);
            SetBounds(barRect, Vector2.right, Vector2.one);
            barRect.offsetMin = new Vector2(7, 0);
            barRect.offsetMax = new Vector2(12, 0);
            bar.AddComponent<Image>().color = Line;
            var handle = NewUI("Handle", bar.transform);
            SetBounds(Rect(handle), Vector2.zero, Vector2.one);
            var scrollbar = bar.AddComponent<Scrollbar>();
            scrollbar.handleRect = Rect(handle);
            scrollbar.targetGraphic = handle.AddComponent<Image>();
            scrollbar.targetGraphic.color = Gold;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return scroll;
        }

        private static void SetBounds(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static void PlaceHeader(RectTransform rect, float top, float height)
        {
            SetBounds(rect, Vector2.up, Vector2.one);
            rect.pivot = new Vector2(.5f, 1);
            rect.anchoredPosition = new Vector2(0, -top);
            rect.sizeDelta = new Vector2(-54, height);
        }

        internal void BindSeatExit(Action stand)
        {
            seatExit = stand;
            OpenHostRoom();
            var button = ActionButton(setupPanel, "자리에서 일어나기", stand, ButtonWood, ignoreBusy: true);
            var rect = Rect(button.gameObject);
            SetBounds(rect, Vector2.zero, Vector2.right);
            rect.offsetMin = new Vector2(25, 16);
            rect.offsetMax = new Vector2(-25, 63);
            Rect(setupScroll.gameObject).offsetMin = new Vector2(23, 76);
        }

        private void OpenPage(Page target)
        {
            if (busy) return;
            page = target;
            error = "";
            Render();
        }

        private void Render()
        {
            bool setup = page == Page.Upload || page == Page.Waiting || page == Page.Concepts || page == Page.Loading;
            bool showDetails = page == Page.History || page == Page.Vote || page == Page.Result;
            setupPanel.gameObject.SetActive(setup);
            detailPanel.gameObject.SetActive(showDetails);
            dialogueHud.SetActive(page == Page.Talk);
            bool votePending = page == Page.VotePending;
            loading.SetActive(page == Page.Loading || votePending);
            loadingTitle.text = votePending ? "투표를 확인하고 있어요" : "대사를 준비하고 있어요";
            loadingMessage.text = votePending ? "다른 참가자의 투표를 기다립니다. 최대 60초 후 공개됩니다." : "NPC 6명의 발언을 만들고 정확성을 확인 중이에요.";
            subtitleGroup.gameObject.SetActive(page is Page.Reveal or Page.AwaitResult);
            resultPrompt.transform.parent.gameObject.SetActive(CanConfirmResult());
            if (page != Page.Result) ApplyResultOpacity(1);
            discussionActions.SetActive(page == Page.Discussion);
            stage.SetSetupLayout(setup);
            if (page != Page.Talk) HideSpeechBubble();
            stage.MarkNpc(page == Page.Result ? result.liar : page == Page.Vote ? chosenCandidate : -1,
                page == Page.Result);

            if (page == Page.Loading || (!setup && !showDetails)) return;
            ScrollRect scroll = setup ? setupScroll : detailScroll;
            content = scroll.content;
            for (int i = content.childCount - 1; i >= 0; i--)
            {
                var child = content.GetChild(i).gameObject;
                child.SetActive(false);
                Destroy(child);
            }

            if (setup && (busy || !string.IsNullOrEmpty(error)))
            {
                var notice = Label(content, busy ? "연결 중…" : error, 21, busy ? Muted : Negative);
                notice.GetComponent<LayoutElement>().preferredHeight =
                    Mathf.Max(42, notice.GetPreferredValues(notice.text, Mathf.Max(180, setupScroll.viewport.rect.width - 30), 0).y + 14);
            }
            if (showDetails)
            {
                if (page == Page.Vote)
                    SetBounds(detailPanel, new Vector2(.10f, .025f), new Vector2(.90f, .355f));
                else
                    SetBounds(detailPanel, new Vector2(.56f, .09f), new Vector2(.975f, .91f));
                if (!string.IsNullOrEmpty(error)) Label(content, error, 20, Negative);
            }

            switch (page)
            {
                case Page.Upload: RenderUpload(); break;
                case Page.Concepts: RenderRoomCode(hostCode); RenderConcepts(); break;
                case Page.Waiting:
                    Label(content, "친구 방 · " + backend.Code, 28, Title, FontStyles.Bold);
                    Label(content, "방장이 게임을 시작하면 첫 발언이 표시됩니다.", 22, Muted, preferredHeight: 66);
                    break;
                case Page.History: RenderHistory(); break;
                case Page.Vote: RenderVote(); break;
                case Page.Result: RenderResult(); break;
            }
            scroll.StopMovement();
            content.anchoredPosition = Vector2.zero;
        }

        private void RenderUpload()
        {
            Label(content, "학습 PDF", 27, Title, FontStyles.Bold);
            ActionButton(content, pdf.Path.Length == 0 ? "PDF 파일 선택" : "PDF 변경", SelectPdf);
            if (pdf.Path.Length > 0)
            {
                Label(content, pdf.Name + " · " + pdf.SizeLabel, 20, TextColor, preferredHeight: 54);
                var range = ButtonRow(content);
                ActionButton(range, "전체 페이지", () => { showRange = false; Render(); }, showRange ? Card : Selected);
                ActionButton(range, "원하는 페이지", () => { showRange = true; Render(); }, showRange ? Selected : Card);
                if (showRange)
                {
                    var fields = ButtonRow(content);
                    Input(fields, firstPage, "시작 쪽", v => firstPage = v).contentType = TMP_InputField.ContentType.IntegerNumber;
                    Input(fields, lastPage, "끝 쪽", v => lastPage = v).contentType = TMP_InputField.ContentType.IntegerNumber;
                }
                ActionButton(content, "단어 생성", GenerateWords).interactable = !busy && !openingRoom && hostCode.Length > 0;
            }
            Label(content, "텍스트 PDF · 최대 10 MB. 발언 생성 시 관련 발췌문이 Modal로 전송됩니다.", 18, Muted, preferredHeight: 56);
            RenderRoomCode(hostCode);
            Input(content, invite, "친구의 방 코드", value => invite = value);
            ActionButton(content, "친구 방에 참가", () => {
                if (invite.Trim().Length != 10) { Fail("10자리 방 코드를 입력해 주세요."); return; }
                RunRequest(() => backend.Join(invite, Joined, Fail));
            }, ButtonWood).interactable = !busy && !openingRoom;
        }

        private void RenderRoomCode(string code)
        {
            if (string.IsNullOrEmpty(code))
            {
                if (openingRoom) Label(content, "내 방 코드 발급 중…", 20, Muted);
                else ActionButton(content, "내 방 코드 받기", OpenHostRoom, Card);
                return;
            }
            ActionButton(content, "내 방 코드  " + code + "  · 복사", () => GUIUtility.systemCopyBuffer = code, ButtonWood);
        }

        private void OpenHostRoom()
        {
            if (openingRoom) return;
            openingRoom = true;
            hostCode = "";
            error = "";
            Render();
            backend.OpenRoom(room => {
                openingRoom = false;
                hostCode = room.code;
                Render();
            }, message => { openingRoom = false; Fail(message); });
        }

        private async void SelectPdf()
        {
            if (selectingPdf || busy) return;
            selectingPdf = true;
            try
            {
#if UNITY_EDITOR
                string path = UnityEditor.EditorUtility.OpenFilePanel("라이어룸 학습 PDF 선택", "", "pdf");
                await System.Threading.Tasks.Task.CompletedTask;
#else
                string path = await Quiz.QuizPdfPicker.OpenAsync("", destroyCancellationToken);
#endif
                if (this && page == Page.Upload && !busy && !string.IsNullOrEmpty(path)) SetPdf(path);
            }
            catch (Exception) { if (this) Fail("PDF 파일을 열지 못했습니다. 파일을 다시 선택해 주세요."); }
            finally { selectingPdf = false; }
        }

        private void SetPdf(string path)
        {
            pdf.Select(path, new FileInfo(path).Length);
            showRange = false;
            firstPage = "1";
            lastPage = "";
            error = pdf.Warning;
            Render();
        }

        private void GenerateWords()
        {
            if (!pdf.CanInspect) { Fail(pdf.Warning); return; }
            int first = 0, last = 0;
            if (showRange && (!int.TryParse(firstPage, out first) || !int.TryParse(lastPage, out last) ||
                first < 1 || last < first || (long)last - first + 1 > Quiz.QuizDocument.MaxPages))
            {
                Fail("시작·끝 쪽을 확인해 주세요. 범위는 최대 1,000쪽입니다.");
                return;
            }
            RunRequest(() => backend.UploadPdf(pdf.Path, OnUploadSuccess, Fail, first, last));
        }

        private void Joined(LiarGameBackend.StartResponse room)
        {
            if (!room.waiting) { BeginRound(room); return; }
            busy = false;
            error = "";
            if (!room.guest) { page = Page.Upload; hostCode = room.code; }
            else { page = Page.Waiting; nextPoll = Time.unscaledTime + 2; }
            Render();
        }

        private void OnUploadSuccess(LiarGameBackend.UploadResponse response)
        {
            hostCode = response.code ?? hostCode;
            concepts = response.concepts ?? Array.Empty<string>();
            selectedFirstConcept = concepts.Length > 0 ? concepts[0] : "";
            selectedSecondConcept = Array.Find(concepts,
                term => !string.Equals(term, selectedFirstConcept, StringComparison.OrdinalIgnoreCase)) ?? "";
            pickingSecondConcept = false;
            busy = false;
            error = "";
            page = Page.Concepts;
            Render();
        }

        private void RenderConcepts()
        {
            Label(content, "제시어 두 개 선택", 33, TextColor, FontStyles.Bold);
            if (concepts.Length < 2) Label(content, "PDF 본문에 나온 서로 다른 용어 두 개를 입력하세요.", 21, Muted, preferredHeight: 58);
            Label(content, "제시어 1", 21, Gold, FontStyles.Bold);
            Input(content, selectedFirstConcept, "PDF에 나오는 개념", value => selectedFirstConcept = value).onSelect.AddListener(_ => pickingSecondConcept = false);
            Label(content, "제시어 2", 21, Gold, FontStyles.Bold);
            Input(content, selectedSecondConcept, "PDF에 나오는 다른 개념", value => selectedSecondConcept = value).onSelect.AddListener(_ => pickingSecondConcept = true);
            ActionButton(content, "게임 시작", () =>
            {
                string firstConcept = selectedFirstConcept.Trim();
                string secondConcept = selectedSecondConcept.Trim();
                if (firstConcept.Length < 2 || secondConcept.Length < 2)
                {
                    error = "각 제시어를 두 글자 이상 입력하세요.";
                    Render();
                    return;
                }
                if (string.Equals(firstConcept, secondConcept, StringComparison.OrdinalIgnoreCase))
                {
                    error = "서로 다른 두 제시어를 입력하세요.";
                    Render();
                    return;
                }
                page = Page.Loading;
                RunRequest(() => backend.StartGame(firstConcept, secondConcept, BeginRound, Fail));
            });
            if (concepts.Length > 0)
            {
                Label(content, "PDF 추천 제시어", 22, Gold, FontStyles.Bold);
            }

            Transform row = null;
            for (int index = 0; index < concepts.Length; index++)
            {
                if (index % 2 == 0) row = ButtonRow(content);
                string picked = concepts[index];
                string slot = selectedFirstConcept == picked ? "1 · " : selectedSecondConcept == picked ? "2 · " : "";
                ActionButton(row, slot + picked, () =>
                {
                    if (pickingSecondConcept) selectedSecondConcept = picked;
                    else selectedFirstConcept = picked;
                    pickingSecondConcept = !pickingSecondConcept;
                    Render();
                }, slot.Length > 0 ? Selected : ButtonWood);
            }
            ActionButton(content, "다른 PDF 선택", () => ResetGame(false), Card);
        }

        private bool CanConfirmResult() => page == Page.AwaitResult
            && Time.unscaledTimeAsDouble >= resultClickAfter;

        private void OnStageClick(Vector2 pointer, bool pressedAfterReveal)
        {
            if (busy) return;
            if (page == Page.AwaitResult)
            {
                if (pressedAfterReveal && CanConfirmResult() && resultCinematic.ConfirmResult())
                    RevealResult();
                return;
            }
            if (page == Page.Vote)
            {
                if (stage.TryPickNpc(pointer, out int index)) SelectNpc(index);
                return;
            }
            if (backend.Guest || page != Page.Talk || acknowledging || Time.unscaledTimeAsDouble < nextClickAt) return;

            nextClickAt = Time.unscaledTimeAsDouble + .34;
            int target = progress + 1;
            acknowledging = true;
            error = "";
            if (target <= lines.Length) ShowProgress(target);
            backend.AcknowledgeTurn(target, response =>
            {
                acknowledging = false;
                progress = response.progress;
                if (!response.done) return;
                page = Page.Discussion;
                Render();
            }, message =>
            {
                acknowledging = false;
                error = message;
                ShowProgress(progress);
            });
        }

        private string invite = "";
        private bool polling;
        private float nextPoll;

        private void BeginRound(LiarGameBackend.StartResponse response)
        {
            voteRoundId = response.round_id;
            voteCoinLabel = null;
            names = response.names;
            lines = response.lines;
            progress = response.progress;
            chosenCandidate = -1;
            result = null;
            busy = false;
            error = "";
            page = progress == 7 ? Page.Discussion : Page.Talk;
            nextClickAt = Time.unscaledTimeAsDouble + .34;
            Render();
            if (page == Page.Talk) ShowProgress(progress);
        }

        private void PollGuest()
        {
            if (polling || Time.unscaledTime < nextPoll) return;
            if (page == Page.Result && result?.reward_status == "pending")
            {
                var current = result;
                polling = true;
                nextPoll = Time.unscaledTime + 5;
                backend.Vote(current.chosen, latest => {
                    polling = false;
                    if (page != Page.Result || result != current || latest.reward_status == current.reward_status) return;
                    AcceptVoteResult(latest);
                    Render();
                }, _ => polling = false);
                return;
            }
            if (page == Page.Waiting)
            {
                polling = true;
                nextPoll = Time.unscaledTime + 3;
                backend.Join(backend.Code, room => {
                    polling = false;
                    if (!room.waiting) BeginRound(room);
                    else if (error.Length > 0) { error = ""; Render(); }
                }, message => {
                    polling = false;
                    if (error != message) Fail(message);
                });
                return;
            }
            if (page == Page.History)
            {
                polling = true;
                nextPoll = Time.unscaledTime + 1;
                backend.Poll(state => { polling = false; UpdateChat(state.chat); },
                    message => { polling = false; UpdateChat(message); });
                return;
            }
            if (page != Page.Talk || !backend.Guest) return;
            polling = true;
            nextPoll = Time.unscaledTime + 1;
            backend.Poll(state => {
                polling = false;
                if (page != Page.Talk || state == null || state.progress <= progress) return;
                progress = state.progress;
                if (state.done) { page = Page.Discussion; Render(); }
                else ShowProgress(progress);
            }, message => { polling = false; ResetGame(false); Fail(message); });
        }

        private void ShowProgress(int position)
        {
            var line = lines[position - 1];
            ShowSpeechBubble(line.speaker, names[line.speaker], line.text);
            dialogueStatus.text = string.IsNullOrEmpty(error)
                ? backend.Guest ? $"{position}/6 · 방장 진행 중" : $"방 {backend.Code} · {position}/6 · 클릭하여 {(position == lines.Length ? "대화 끝내기" : "다음 발언")}"
                : "진행을 확인하지 못했어요. 다시 클릭해 주세요.";
        }

        private TMP_Text chatLog;
        private void RenderHistory()
        {
            ActionButton(content, "대화 기록 닫기", () => OpenPage(Page.Discussion), ButtonWood);
            var entry = Input(content, "", "같은 방의 참가자에게 메시지 보내기", _ => {});
            entry.characterLimit = 120;
            ActionButton(content, "보내기", () => {
                string text = entry.text.Trim();
                if (text.Length == 0) return;
                backend.Chat(text, data => {
                    if (!entry || page != Page.History) return;
                    if (entry.text.Trim() == text) entry.text = "";
                    UpdateChat(data.chat);
                }, message => UpdateChat(message));
            });
            chatLog = Label(content, "", 20);
            chatLog.richText = false;
            foreach (var line in lines)
            {
                var card = CardPanel(content);
                Label(card.transform, names[line.speaker], 21, Gold, FontStyles.Bold);
                Label(card.transform, line.text, 22);
            }
        }

        private void UpdateChat(string text)
        {
            if (page != Page.History || !chatLog) return;
            chatLog.text = text ?? "";
            var layout = chatLog.GetComponent<LayoutElement>();
            if (layout) layout.preferredHeight = chatLog.preferredHeight + 12;
        }

        private void SelectNpc(int index)
        {
            if (index < 0 || index >= names.Length) return;
            chosenCandidate = index;
            Render();
        }

        private void RenderVote()
        {
            Label(content, "첫 투표 후 60초 안에 선택하세요. 모두 투표하면 결과가 공개됩니다.", 20);
            Label(content, chosenCandidate < 0 ? "라이어를 지목해 주세요" : "선택한 NPC · " + names[chosenCandidate],
                29, Gold, FontStyles.Bold);
            Transform choices = ButtonRow(content);
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                ActionButton(choices, names[index], () => SelectNpc(index), index == chosenCandidate ? Selected : ButtonWood);
            }
            var actions = ButtonRow(content);
            ActionButton(actions, "돌아가기", () => OpenPage(Page.Discussion), Card);
            var confirm = ActionButton(actions, "투표 확정", () => SubmitVote(chosenCandidate));
            confirm.interactable = !busy && chosenCandidate >= 0;
        }

        private string votingUser;
        private string voteRoundId;
        private string voteCoinLabel;
        private void AcceptVoteResult(LiarGameBackend.VoteResponse response)
        {
            result = response;
            if (response.reward_status == "confirmed")
            {
                _ = Account.AccountGate.Instance?.Session?.RefreshRewardProfileAsync(votingUser);
                _ = ReadVoteCoins(response, votingUser, voteRoundId);
            }
        }

        private async System.Threading.Tasks.Task ReadVoteCoins(LiarGameBackend.VoteResponse vote, string owner, string round)
        {
            var session = Account.AccountGate.Instance?.Session;
            if (session == null) return;
            int? amount = await session.ReadRoundCoinsAsync(owner, "liar", round);
            if (!this || result != vote || voteRoundId != round || session.UserId != owner) return;
            voteCoinLabel = amount.HasValue ? $"코인 +{amount.Value}" : "코인은 상점 잔액에서 확인";
            if (page == Page.Result) Render();
        }

        private void SubmitVote(int index)
        {
            if (page != Page.Vote || busy || index < 0 || index >= names.Length) return;
            page = Page.VotePending;
            votingUser = Account.AccountGate.Instance?.Session?.UserId;
            RunRequest(() => backend.Vote(index, response =>
            {
                if (page != Page.VotePending || !isActiveAndEnabled) return;
                AcceptVoteResult(response);
                busy = false;
                error = "";
                page = Page.Reveal;
                Render();
                SetSubtitle("");
                subtitle.fontSizeMin = 22;
                subtitle.fontSizeMax = 37;
                resultCinematic.Begin(stage, response.chosen, response.correct, SetSubtitle, WaitForResultClick);
            }, Fail));
        }

        private void SetSubtitle(string text)
        {
            subtitle.text = text;
            subtitleGroup.alpha = string.IsNullOrEmpty(text) ? 0 : 1;
        }

        private void WaitForResultClick()
        {
            if (!isActiveAndEnabled || page != Page.Reveal) return;
            subtitle.fontSizeMin = 28;
            subtitle.fontSizeMax = 51;
            resultClickAfter = Time.unscaledTimeAsDouble + .23;
            page = Page.AwaitResult;
            Render();
        }

        private void RevealResult()
        {
            SetSubtitle("");
            resultFadeStarted = Time.unscaledTimeAsDouble;
            ApplyResultOpacity(0);
            page = Page.Result;
            Render();
        }

        private void Update()
        {
            PollGuest();
            if (page == Page.AwaitResult)
            {
                var prompt = resultPrompt.transform.parent.gameObject;
                if (!prompt.activeSelf && CanConfirmResult()) prompt.SetActive(true);
                return;
            }
            if (page != Page.Result || resultFadeStarted < 0) return;
            float progress = (float)((Time.unscaledTimeAsDouble - resultFadeStarted) / ResultFadeSeconds);
            ApplyResultOpacity(Mathf.SmoothStep(0, 1, progress));
            if (progress >= 1) resultFadeStarted = -1;
        }

        private void ApplyResultOpacity(float opacity)
        {
            detailGroup.alpha = opacity;
            detailGroup.interactable = opacity >= 1;
            detailGroup.blocksRaycasts = opacity >= 1;
        }

        private void RenderResult()
        {
            Label(content, result.correct ? "정답입니다!" : "오답입니다!",
                31, result.correct ? Gold : Negative, FontStyles.Bold);
            Label(content, $"내 선택 · {result.chosen_name}    실제 라이어 · {result.liar_name}", 21, Muted);
            if (result.reward_status == "confirmed")
                Label(content, $"계정 경험치 +{result.account_xp} XP · {voteCoinLabel ?? "코인 확인 중…"}", 22, Gold);
            else if (result.reward_status == "pending") Label(content, "계정 경험치 지급 확인 중…", 20, Muted);
            else if (result.reward_status == "unconfirmed") Label(content, "계정 경험치 지급 여부를 확인하지 못했습니다.", 20, Muted);
            var comparison = CardPanel(content);
            Label(comparison.transform, "공통 제시어 · " + result.concept, 23, Gold, FontStyles.Bold);
            Label(comparison.transform, "라이어 제시어 · " + result.liar_concept, 23, Gold, FontStyles.Bold);
            Label(comparison.transform, "핵심 차이", 23, Gold, FontStyles.Bold);
            Label(comparison.transform, result.difference, 21);
            if (result.late) Label(comparison.transform, "투표가 마감되어 내 선택은 집계에서 제외됐어요.", 20);
            if (result.counts?.Length == 6)
                for (int i = 0; i < 6; i++)
                    if (result.counts[i] > 0) Label(comparison.transform, $"{names[i]} · {result.counts[i]}표", 21);
            var actions = ButtonRow(content);
            ActionButton(actions, "다시 플레이", () => ResetGame(true));
            if (seatExit != null) ActionButton(actions, "나가기", seatExit, ButtonWood);
        }

        private void RunRequest(Action action)
        {
            if (busy) return;
            busy = true; error = ""; Render();
            try { action(); }
            catch (Exception e) { Fail(e.Message); }
        }

        private void Fail(string message)
        {
            busy = false;
            error = message;
            if (page == Page.Loading) page = Page.Concepts;
            else if (page == Page.VotePending) page = Page.Vote;
            Debug.LogWarning("[LiarGame] " + message);
            Render();
        }

        private void ResetGame(bool reusePdf)
        {
            reusePdf &= !backend.Guest;
            busy = false;
            acknowledging = false;
            error = "";
            if (!reusePdf)
            {
                selectedFirstConcept = "";
                selectedSecondConcept = "";
                concepts = Array.Empty<string>();
                pickingSecondConcept = false;
            }
            lines = Array.Empty<LiarGameBackend.NpcMessage>();
            result = null;
            progress = 0;
            chosenCandidate = -1;
            page = reusePdf ? Page.Concepts : Page.Upload;
            if (reusePdf) Render();
            else { pdf.Reset(); OpenHostRoom(); }
        }
    }

    internal sealed class LiarStageClickTarget : MonoBehaviour, IPointerDownHandler, IPointerClickHandler
    {
        internal Action<Vector2, bool> Clicked;
        internal Func<bool> CanConfirmResult;
        private int? resultPointerId;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            // A press from a previous shot must stay ineligible even if it is released on the final shot.
            resultPointerId = CanConfirmResult?.Invoke() == true ? eventData.pointerId : null;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            bool pressedAfterReveal = resultPointerId == eventData.pointerId;
            resultPointerId = null;
            Clicked?.Invoke(eventData.position, pressedAfterReveal);
        }
    }
}

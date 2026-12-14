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

        private enum Page { Upload, Waiting, Loading, Talk, Discussion, History, Vote, VotePending, Reveal, AwaitResult, Result }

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
        private bool preparing;
        private Button againButton, selectButton;
        private RectTransform timerFill;
        private double deadline;
        private int secondsShown = -1;
        private string extra;
        private int requestVersion;
        private LiarGameBackend.NpcMessage[] previousLines = Array.Empty<LiarGameBackend.NpcMessage>();
        private GameObject subtitleObject;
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
        private bool hostingFriends;
        private GameObject joinArea;
        private static readonly string[] names = LiarGame3DStage.MonsterNames;

        // IMGUI labels must not cover the setup, replay loading, or result overlays.
        internal bool ShowPlayerLabels => page == Page.Discussion && !preparing && !(stage && stage.InPortrait);
        private LiarGameBackend.NpcMessage[] lines = Array.Empty<LiarGameBackend.NpcMessage>();
        private LiarGameBackend.VoteResponse result;
        private int progress;
        private int chosenCandidate = -1;

        private void Awake()
        {
            backend = GetComponent<LiarGameBackend>();
            backend.SeatsChanged += UpdateInvitation;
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
            if (backend) backend.SeatsChanged -= UpdateInvitation;
            if (verdictEffects) Destroy(verdictEffects);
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
            // TMP otherwise inserts literal underline tags around uncommitted IME characters.
            field.richText = false;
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
            clickTarget.Orbit = stage.Orbit;
            clickTarget.CanConfirmResult = CanConfirmResult;
            BuildNpcLabels(canvasGo.transform);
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

            var timer = NewUI("Discussion time remaining", dialogueHud.transform);
            timerFill = Rect(timer);
            SetBounds(timerFill, Vector2.zero, Vector2.right);
            timerFill.pivot = new Vector2(0, 0);
            timerFill.sizeDelta = new Vector2(0, 4);
            timer.AddComponent<Image>().color = Gold;
            discussionActions = NewUI("Team decision", canvasGo.transform);
            PlaceAboveChat(Rect(discussionActions), 56);
            var commands = ButtonRow(discussionActions.transform);
            SetBounds(Rect(commands.gameObject), Vector2.zero, Vector2.one);
            ActionButton(commands, "발언 기록", () => OpenPage(Page.History), Card);
            againButton = ActionButton(commands, "한번 더", AskAgain, ButtonWood);
            selectButton = ActionButton(commands, "라이어 지목", () => OpenPage(Page.Vote));

            detailPanel = Rect(NewUI("Discussion panel", canvasGo.transform));
            RoundedImage(detailPanel.gameObject, PanelOverlay);
            detailGroup = detailPanel.gameObject.AddComponent<CanvasGroup>();
            detailScroll = CreateScroll(detailPanel, 13, 12);

            loading = NewUI("Loading dialogue", canvasGo.transform);
            SetBounds(Rect(loading), Vector2.zero, Vector2.one);
            var scrim = loading.AddComponent<Image>();
            scrim.color = Scrim;
            scrim.raycastTarget = false;
            var loadingCard = CardPanel(loading.transform);
            SetBounds(Rect(loadingCard), new Vector2(.31f, .5f), new Vector2(.69f, .5f));
            loadingTitle = Label(loadingCard.transform, "", 33, Gold, FontStyles.Bold);
            loadingTitle.alignment = TextAlignmentOptions.Center;
            // Keep the input above the loading scrim on both desktop platforms.
            BuildChat(canvasGo.transform);

            BuildVerdictEffects(canvasGo.transform);
            subtitleObject = NewUI("Cinematic subtitle", canvasGo.transform);
            var subtitleRect = Rect(subtitleObject);
            SetBounds(subtitleRect, new Vector2(.5f, 0), new Vector2(.5f, 0));
            subtitleRect.pivot = new Vector2(.5f, 0);
            subtitleRect.anchoredPosition = new Vector2(0, 58);
            subtitleRect.sizeDelta = new Vector2(550, 68);
            RoundedImage(subtitleObject, PanelOverlay).raycastTarget = false;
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
            BuildVerdictHeader(canvasGo.transform);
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

        internal void BindSeatExit(Action stand, string reservedCode)
        {
            seatExit = stand;
            OpenHostRoom(reservedCode);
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
            bool setup = page is Page.Upload or Page.Waiting;
            bool showDetails = page is Page.History or Page.Vote or Page.Result;
            bool discussing = page is Page.Discussion or Page.Vote or Page.History;
            bool live = page == Page.Talk || discussing;
            setupPanel.gameObject.SetActive(setup && !preparing);
            detailPanel.gameObject.SetActive(showDetails && !preparing);
            dialogueHud.SetActive(live && !preparing);
            timerFill.gameObject.SetActive(discussing);
            backend.PreparingChat = page == Page.Loading;
            chatPanel.SetActive(live || page == Page.Loading || (page == Page.Waiting && preparing));
            loading.SetActive(page is Page.Loading or Page.VotePending || preparing);
            loadingTitle.text = page == Page.VotePending ? "지목 확인 중" : "준비중";
            discussionActions.SetActive(page == Page.Discussion && !preparing);
            selectButton.gameObject.SetActive(!backend.Guest);
            againButton.gameObject.SetActive(!backend.Guest && backend.Turn == 1);
            againButton.interactable = extra is "ready" or "loading";
            secondsShown = -1;
            if (discussing) RefreshTimer();
            subtitleObject.SetActive(page is Page.Reveal or Page.AwaitResult);
            if (effectOverlay) effectOverlay.gameObject.SetActive(subtitleObject.activeSelf);
            if (!subtitleObject.activeSelf) verdictHeader.gameObject.SetActive(false);
            resultPrompt.transform.parent.gameObject.SetActive(CanConfirmResult());
            if (page != Page.Result) ApplyResultOpacity(1);
            stage.SetSetupLayout(setup, page == Page.Vote);
            if (page != Page.Talk) HideSpeechBubble();
            stage.MarkNpc(page == Page.Result ? result.liar : page == Page.Vote ? chosenCandidate : -1,
                page == Page.Result);

            if (preparing || (!setup && !showDetails)) return;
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
                    PlaceAboveChat(detailPanel, 223);
                else if (page == Page.History)
                {
                    SetBounds(detailPanel, new Vector2(.20f, 0), new Vector2(.80f, 1));
                    detailPanel.offsetMin = new Vector2(0, AboveChat);
                    detailPanel.offsetMax = new Vector2(0, -82);
                }
                else
                    SetBounds(detailPanel, new Vector2(.15f, .045f), new Vector2(.85f, .955f));
                if (!string.IsNullOrEmpty(error)) Label(content, error, 20, Negative);
            }

            switch (page)
            {
                case Page.Upload: RenderUpload(); break;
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
            RenderRoomCode(hostCode);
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
                ActionButton(content, "게임 시작", StartFromPdf).interactable = !busy && !openingRoom && hostCode.Length > 0;
            }
            joinArea = NewUI("Join a friend's room", content);
            Vertical(joinArea, 11);
            joinArea.GetComponent<VerticalLayoutGroup>().padding = new RectOffset();
            Input(joinArea.transform, invite, "친구의 방 코드", value => invite = value);
            ActionButton(joinArea.transform, "친구 방에 참가", () => {
                if (hostingFriends) return;
                if (invite.Trim().Length != 10) { Fail("10자리 방 코드를 입력해 주세요."); return; }
                RunRequest(() => backend.Join(invite, Joined, Fail));
            }, ButtonWood).interactable = !busy && !openingRoom;
            joinArea.SetActive(!hostingFriends);
        }

        private void UpdateInvitation(LiarGameBackend.SeatMap map)
        {
            if (page == Page.Loading && map.chat != null) UpdateChat(map.chat, map.chat_revision);
            if (openingRoom || page != Page.Upload) return;
            bool hasGuest = false;
            for (int i = 0; i < map.names.Length; i++)
                hasGuest |= i + 7 != map.own_seat && !string.IsNullOrEmpty(map.names[i]);

            // Keep the current PDF, range input focus and copy button intact.
            hostingFriends = map.host_seat == map.own_seat && hasGuest;
            if (joinArea) joinArea.SetActive(!hostingFriends);
        }

        private void RenderRoomCode(string code)
        {
            if (string.IsNullOrEmpty(code))
            {
                if (openingRoom) Label(content, "내 방 코드 발급 중…", 20, Muted);
                else ActionButton(content, "내 방 코드 받기", () => OpenHostRoom(), Card);
                return;
            }
            ActionButton(content, "내 방 코드  " + code + "  · 복사", () => GUIUtility.systemCopyBuffer = code, ButtonWood);
        }

        private void OpenHostRoom(string preview = null)
        {
            if (openingRoom) return;
            openingRoom = true;
            hostingFriends = false;
            hostCode = preview ?? "";
            error = "";
            Render();
            backend.OpenRoom(room => {
                openingRoom = false;
                hostCode = room.code;
                Render();
            }, message => { openingRoom = false; hostCode = ""; Fail(message); });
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

        private void StartFromPdf()
        {
            if (busy || openingRoom || page != Page.Upload) return;
            if (!pdf.CanInspect) { Fail(pdf.Warning); return; }
            int first = 0, last = 0;
            if (showRange && (!int.TryParse(firstPage, out first) || !int.TryParse(lastPage, out last) ||
                first < 1 || last < first || (long)last - first + 1 > Quiz.QuizDocument.MaxPages))
            {
                Fail("시작·끝 쪽을 확인해 주세요. 범위는 최대 1,000쪽입니다.");
                return;
            }
            page = Page.Loading;
            RunRequest(() => backend.UploadPdf(pdf.Path, StartFromUploadedPages, Fail, first, last));
        }

        private void Joined(LiarGameBackend.StartResponse room)
        {
            ResetChat();
            if (!room.waiting) { BeginRound(room); return; }
            UpdateChat(room.chat, room.chat_revision);
            busy = false;
            error = "";
            if (!room.guest) { page = Page.Upload; hostCode = room.code; }
            else { page = Page.Waiting; preparing = room.preparing; nextPoll = Time.unscaledTime + .6f; }
            Render();
        }

        private void StartFromUploadedPages(LiarGameBackend.UploadResponse response)
        {
            hostCode = response.code ?? hostCode;
            backend.StartGame(BeginRound, Fail);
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
            if (page == Page.Vote && !backend.Guest)
            {
                if (stage.TryPickNpc(pointer, out int index)) SelectNpc(index);
                return;
            }
            if (backend.Guest || page != Page.Talk || acknowledging || Time.unscaledTimeAsDouble < nextClickAt) return;

            nextClickAt = Time.unscaledTimeAsDouble + .34;
            int target = progress + 1;
            acknowledging = true;
            error = "";
            requestVersion++;
            backend.AcknowledgeTurn(target, response =>
            {
                acknowledging = false;
                ApplyState(response);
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
            requestVersion++;
            voteRoundId = response.round_id;
            votingUser = Account.AccountGate.Instance?.Session?.UserId;
            voteCoinLabel = null;
            // Server names may still be human names. Speaker and verdict indices identify each NPC.
            lines = response.lines;
            previousLines = response.previous_lines ?? Array.Empty<LiarGameBackend.NpcMessage>();
            backend.Turn = response.turn;
            progress = 0;
            chosenCandidate = -1;
            result = null;
            busy = preparing = false;
            error = "";
            nextPoll = 0;
            ApplyState(response);
        }

        private void AskAgain()
        {
            if (backend.Guest || page != Page.Discussion || backend.Turn != 1 || busy || preparing) return;
            requestVersion++;
            busy = true;
            preparing = true;
            Render();
            backend.Again(state => {
                busy = false;
                ApplyState(state);
            }, message => {
                busy = preparing = false;
                nextPoll = 0;
                ShowChatError(message);
                Render();
            });
        }

        private void PollRoom()
        {
            if (polling || acknowledging || busy || Time.unscaledTime < nextPoll) return;
            if (page == Page.Waiting)
            {
                polling = true;
                nextPoll = Time.unscaledTime + .6f;
                backend.Join(backend.Code, room => {
                    polling = false;
                    if (!room.waiting) { BeginRound(room); return; }
                    UpdateChat(room.chat, room.chat_revision);
                    if (preparing != room.preparing || error.Length > 0)
                    {
                        preparing = room.preparing;
                        error = "";
                        Render();
                    }
                }, message => {
                    polling = false;
                    preparing = false;
                    if (error != message) Fail(message);
                });
                return;
            }
            bool receipt = page == Page.Result && result?.reward_status == "pending";
            if (!receipt && page is not (Page.Talk or Page.Discussion or Page.Vote or Page.History)) return;
            int version = requestVersion;
            polling = true;
            nextPoll = Time.unscaledTime + (receipt ? 4f : .65f);
            backend.Poll(state => {
                polling = false;
                if (version != requestVersion || !isActiveAndEnabled) return;
                if (receipt)
                {
                    if (state.result != null && state.result.reward_status != result.reward_status)
                    {
                        AcceptVoteResult(state.result);
                        RefreshReviewReward();
                    }
                    return;
                }
                ApplyState(state);
            }, message => {
                polling = false;
                if (version == requestVersion && !receipt) ShowChatError(message);
            });
        }

        private void ApplyState(LiarGameBackend.NextResponse state)
        {
            if (state.turn < backend.Turn || result != null) return;
            // A returning guest can receive the second turn and its verdict together.
            if (state.turn > backend.Turn)
            {
                if (state.lines?.Length != 6) return;
                previousLines = lines;
                lines = state.lines;
                backend.Turn = state.turn;
                progress = 0;
                chosenCandidate = -1;
            }
            if (!string.IsNullOrEmpty(state.result?.liar_name))
            {
                ShowTeamResult(state.result);
                return;
            }
            UpdateChat(state.chat, state.chat_revision);
            if (state.progress < progress) return;
            bool changed = progress != state.progress || preparing != state.preparing;
            if (extra != state.extra)
            {
                secondsShown = -1;
                againButton.interactable = state.extra is "ready" or "loading";
            }
            bool resuming = preparing && !state.preparing;
            preparing = state.preparing;
            extra = state.extra;
            if (state.progress == 7)
            {
                double end = Time.unscaledTimeAsDouble + state.remaining_ms * .001;
                deadline = progress != 7 || resuming || deadline <= 0 ? end : Math.Min(deadline, end);
                if (progress != 7) page = Page.Discussion;
            }
            else if (changed)
            {
                page = Page.Talk;
                nextClickAt = Time.unscaledTimeAsDouble + .34;
            }
            progress = state.progress;
            if (!changed) return;
            Render();
            if (page == Page.Talk) ShowProgress(progress);
        }

        private void RefreshTimer()
        {
            if (preparing || page is not (Page.Discussion or Page.History or Page.Vote)) return;
            float remaining = Mathf.Clamp((float)(deadline - Time.unscaledTimeAsDouble), 0, 60);
            timerFill.anchorMax = new Vector2(remaining / 60f, 0);
            int seconds = Mathf.CeilToInt(remaining);
            if (seconds == secondsShown) return;
            secondsShown = seconds;
            string hint = backend.Guest ? "방장이 지목합니다" : "라이어를 지목하세요";
            if (extra == "limited") hint = "추가 발언 한도 도달";
            if (extra == "failed") hint = "추가 발언을 준비하지 못했습니다";
            dialogueStatus.color = seconds <= 10 ? Negative : Title;
            dialogueStatus.text = $"토론   {seconds:00}초    ·    {hint}";
            if (seconds == 0) nextPoll = 0;
        }

        private void ShowProgress(int position)
        {
            var line = lines[position - 1];
            ShowSpeechBubble(line.speaker, SpokenLine(line));
            dialogueStatus.color = TextColor;
            dialogueStatus.text = string.IsNullOrEmpty(error)
                ? backend.Guest ? $"{backend.Turn}턴 · {position}/6 · 방장 진행 중" : $"{backend.Turn}턴 · {position}/6 · 클릭하여 {(position == lines.Length ? "대화 끝내기" : "다음 발언")}"
                : "진행을 확인하지 못했어요. 다시 클릭해 주세요.";
        }

        private void RenderHistory()
        {
            ActionButton(content, "발언 기록 닫기", () => OpenPage(Page.Discussion), ButtonWood);
            void AddLines(LiarGameBackend.NpcMessage[] entries)
            {
                foreach (var line in entries)
                {
                    var card = CardPanel(content);
                    Label(card.transform, $"{line.round}턴 · {names[line.speaker]}", 21, Gold, FontStyles.Bold);
                    Label(card.transform, SpokenLine(line), 22);
                }
            }
            AddLines(previousLines);
            AddLines(lines);
        }

        private void SelectNpc(int index)
        {
            if (backend.Guest || index < 0 || index >= names.Length) return;
            chosenCandidate = index;
            Render();
        }

        private void RenderVote()
        {
            if (backend.Guest) return;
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
            var confirm = ActionButton(actions, "지목 확정", () => SubmitVote(chosenCandidate));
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
            if (page == Page.Result) RefreshReviewReward();
        }

        private void SubmitVote(int index)
        {
            if (backend.Guest || page != Page.Vote || busy || index < 0 || index >= names.Length) return;
            requestVersion++;
            page = Page.VotePending;
            RunRequest(() => backend.Vote(index, ShowTeamResult, Fail));
        }

        private void ShowTeamResult(LiarGameBackend.VoteResponse response)
        {
            if (result != null || !isActiveAndEnabled) return;
            requestVersion++;
            AcceptVoteResult(response);
            busy = preparing = false;
            error = "";
            page = response.timed_out ? Page.Result : Page.Reveal;
            Render();
            if (response.timed_out) return;
            resultCinematic.Begin(stage, this, response);
        }

        internal void WaitForResultClick()
        {
            if (!isActiveAndEnabled || page != Page.Reveal) return;
            resultClickAfter = Time.unscaledTimeAsDouble + .23;
            page = Page.AwaitResult;
            Render();
        }

        private void RevealResult()
        {
            resultFadeStarted = Time.unscaledTimeAsDouble;
            ApplyResultOpacity(0);
            page = Page.Result;
            Render();
        }

        private void Update()
        {
            PollRoom();
            RefreshTimer();
            if (verdictHeader.gameObject.activeSelf) TickVerdict();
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
            if (page == Page.Loading) page = Page.Upload;
            else if (page == Page.VotePending) page = Page.Vote;
            Debug.LogWarning("[LiarGame] " + message);
            Render();
        }

        private void ResetGame(bool reusePdf)
        {
            requestVersion++;
            preparing = false;
            extra = null;
            previousLines = Array.Empty<LiarGameBackend.NpcMessage>();
            ResetChat();
            voteRoundId = null;
            reusePdf &= !backend.Guest;
            busy = false;
            acknowledging = false;
            error = "";
            if (!reusePdf) pdf.Reset();
            lines = Array.Empty<LiarGameBackend.NpcMessage>();
            result = null;
            progress = 0;
            chosenCandidate = -1;
            page = Page.Upload;
            OpenHostRoom();
        }
    }

    internal sealed class LiarStageClickTarget : MonoBehaviour, IPointerDownHandler, IPointerClickHandler, IBeginDragHandler, IDragHandler
    {
        internal Action<Vector2, bool> Clicked;
        internal Action<Vector2> Orbit;

        public void OnBeginDrag(PointerEventData eventData)
        {
            eventData.eligibleForClick = false;
            resultPointerId = null;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData.button is PointerEventData.InputButton.Left or PointerEventData.InputButton.Right)
                Orbit?.Invoke(eventData.delta);
        }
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

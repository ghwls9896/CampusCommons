using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGameScreen
    {
        private const float SpeechEdge = 16f;
        private const float SpeechTopInset = 74f;
        private const float SpeechBottomPadding = 13f;
        private const float SpeechScrollFooter = 26f;
        private RectTransform speechPanel;
        private RectTransform speechCanvas;
        private ScrollRect speechScroll;
        private LiarSpeechTail speechTail;
        private readonly TMP_Text[] npcLabels = new TMP_Text[6];
        private CanvasGroup speechVisibility;
        private TMP_Text speechText;
        private TMP_Text speechScrollHint;
        private Vector2 speechCanvasSize;
        private int speechSpeaker = -1;
        private double speechStart;

        // A shared round ID keeps the delivery identical for guests, replays and the review.
        // Keep the original clue intact for fact checking and second-turn duplicate checks.
        private static readonly string[] Openers = { "음… ", "", "있잖아, ", "", "", "아, " };
        private static readonly string[] MoreOpeners = { "", "어… ", "", "그러니까, ", "참, ", "" };
        private static readonly System.Text.RegularExpressions.Regex SpokenOpener =
            new System.Text.RegularExpressions.Regex(@"^(?:음+|어+|아+|흠+|있잖아|그러니까|참|저기|글쎄|그니까|근데|뭐)(?:[\s,.…!]|$)");

        private string SpokenLine(LiarGameBackend.NpcMessage line)
        {
            if (SpokenOpener.IsMatch(line.text)) return line.text;
            var openers = line.round == 2 ? MoreOpeners : Openers;
            int offset = 0;
            foreach (char c in voteRoundId ?? "") offset = (offset * 31 + c) % openers.Length;
            return openers[(line.speaker + offset) % openers.Length] + line.text;
        }

        private void BuildNpcLabels(Transform canvas)
        {
            for (int i = 0; i < npcLabels.Length; i++)
            {
                var plate = NewUI("NPC name " + (i + 1), canvas);
                RoundedImage(plate, PanelOverlay).raycastTarget = false;
                var rect = Rect(plate);
                SetBounds(rect, Vector2.one * .5f, Vector2.one * .5f);
                rect.pivot = new Vector2(.5f, 0);
                rect.sizeDelta = new Vector2(82, 33);
                var label = Label(rect, names[i], 21, Title, FontStyles.Bold);
                label.margin = Vector4.zero;
                label.alignment = TextAlignmentOptions.Center;
                SetBounds(label.rectTransform, Vector2.zero, Vector2.one);
                npcLabels[i] = label;
            }
        }

        private void PositionNames()
        {
            Rect area = speechCanvas.rect;
            for (int i = 0; i < npcLabels.Length; i++)
            {
                var label = npcLabels[i];
                var plate = (RectTransform)label.transform.parent;
                bool featured = i == speechSpeaker;
                bool visible = (!stage.InPortrait || speechSpeaker >= 0) && page is not (Page.Loading or Page.Result) && !preparing;
                if (visible && stage.TryGetViewportHead(i, out var head))
                {
                    string name = names[i];
                    if (label.text != name) label.text = name;
                    label.color = featured ? Gold : Title;
                    float width = Mathf.Max(82, label.preferredWidth + 26);
                    plate.sizeDelta = new Vector2(width, 33);
                    plate.anchoredPosition = area.min + Vector2.Scale(head, area.size) + Vector2.up * 7;
                    visible = plate.anchoredPosition.y + 33 < area.yMax &&
                        Mathf.Abs(plate.anchoredPosition.x) + width * .5f < area.width * .5f;
                }
                else visible = false;
                if (plate.gameObject.activeSelf != visible) plate.gameObject.SetActive(visible);
            }
        }

        private void BuildSpeechBubble(Transform canvas)
        {
            speechCanvas = Rect(canvas.gameObject);
            speechPanel = Rect(NewUI("NPC speech bubble", canvas));
            SetBounds(speechPanel, Vector2.one * .5f, Vector2.one * .5f);
            speechPanel.pivot = new Vector2(.5f, 0);
            RoundedImage(speechPanel.gameObject, Card).raycastTarget = false;
            var border = speechPanel.gameObject.AddComponent<Outline>();
            border.effectColor = Line;
            border.effectDistance = new Vector2(2f, -2f);

            var tail = NewUI("Speaker pointer", speechPanel);
            speechTail = tail.AddComponent<LiarSpeechTail>();
            speechTail.color = Gold;
            speechTail.raycastTarget = false;
            SetBounds(Rect(tail), Vector2.right * .5f, Vector2.right * .5f);
            Rect(tail).pivot = new Vector2(.5f, 1);

            speechVisibility = speechPanel.gameObject.AddComponent<CanvasGroup>();
            speechScroll = CreateScroll(speechPanel, 13f, SpeechBottomPadding);
            speechScroll.viewport.GetComponent<Image>().color = Card;
            speechText = Label(speechScroll.content, "", 25, Title);
            speechText.margin = Vector4.zero;
            speechText.alignment = TextAlignmentOptions.TopLeft;
            speechText.textWrappingMode = TextWrappingModes.Normal;
            speechText.overflowMode = TextOverflowModes.Overflow;
            speechText.enableAutoSizing = false;
            speechText.characterSpacing = 0;
            speechText.wordSpacing = 0;
            speechText.lineSpacing = 2f;
            speechText.parseCtrlCharacters = false;

            speechScrollHint = Label(speechPanel, "스크롤하여 계속 읽기", 16, Muted);
            SetBounds(speechScrollHint.rectTransform, Vector2.zero, Vector2.right);
            speechScrollHint.rectTransform.offsetMin = new Vector2(23f, 6f);
            speechScrollHint.rectTransform.offsetMax = new Vector2(-25f, 34f);

            speechPanel.gameObject.SetActive(false);
        }

        private void ShowSpeechBubble(int speaker, string text)
        {
            if (speechSpeaker != speaker) speechStart = Time.unscaledTimeAsDouble;
            speechSpeaker = speaker;
            speechText.text = text;
            speechPanel.gameObject.SetActive(true);
            ResizeSpeechBubble(speechCanvas.rect.size);
            PositionSpeechBubble();
        }

        private void HideSpeechBubble()
        {
            if (speechSpeaker >= 0) stage.EndPortrait();
            speechSpeaker = -1;
            speechPanel.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (speechSpeaker >= 0)
            {
                Vector2 canvasSize = speechCanvas.rect.size;
                if (canvasSize != speechCanvasSize) ResizeSpeechBubble(canvasSize);
                PositionSpeechBubble();
            }
            PositionNames();
        }

        private void ResizeSpeechBubble(Vector2 canvasSize)
        {
            speechCanvasSize = canvasSize;
            float maxWidth = Mathf.Min(Mathf.Clamp(canvasSize.x * .54f, 370f, 760f), canvasSize.x - 2f * SpeechEdge);
            float width = Mathf.Min(maxWidth, Mathf.Max(300, speechText.GetPreferredValues(speechText.text).x + 68));
            speechPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);

            var scrollRect = Rect(speechScroll.gameObject);
            float textWidth = Mathf.Max(1f, scrollRect.rect.width);
            float preferredHeight = Mathf.Ceil(speechText.GetPreferredValues(speechText.text, textWidth, Mathf.Infinity).y) + 4f;
            var layout = speechText.GetComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = preferredHeight;
            float stackPadding = speechScroll.content.GetComponent<VerticalLayoutGroup>().padding.vertical;
            float topPadding = -scrollRect.offsetMax.y;
            float fullHeight = topPadding + preferredHeight + stackPadding + SpeechBottomPadding;
            float space = canvasSize.y * .45f - SpeechTopInset - 80f;
            float maximumHeight = Mathf.Clamp(space, 110f, 240f);
            bool overflow = fullHeight > maximumHeight;

            speechPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Min(fullHeight, maximumHeight));
            scrollRect.offsetMin = new Vector2(scrollRect.offsetMin.x, SpeechBottomPadding + (overflow ? SpeechScrollFooter : 0f));
            speechScroll.viewport.GetComponent<RectMask2D>().enabled = overflow;
            speechScroll.viewport.GetComponent<Image>().raycastTarget = overflow;
            speechScroll.verticalScrollbar.gameObject.SetActive(overflow);
            speechScrollHint.gameObject.SetActive(overflow);
            speechScroll.StopMovement();
            speechScroll.enabled = overflow;
            speechScroll.content.anchoredPosition = Vector2.zero;
            LayoutRebuilder.ForceRebuildLayoutImmediate(speechScroll.content);
        }

        private void PositionSpeechBubble()
        {
            Rect bounds = speechCanvas.rect;
            if (bounds.height < 1) return;
            float crown = Mathf.Min(.71f, 1 - (SpeechTopInset + speechPanel.rect.height + 80) / bounds.height);
            float floor = (AboveChat + 18) / bounds.height;
            float elapsed = (float)(Time.unscaledTimeAsDouble - speechStart);
            stage.Speak(speechSpeaker, backend.Turn, elapsed, crown, floor);
            bool visible = stage.TryGetViewportHead(speechSpeaker, out Vector2 anchor);
            speechVisibility.alpha = visible ? Mathf.SmoothStep(0, 1, elapsed / .24f) : 0;
            float halfWidth = speechPanel.rect.width * .5f;
            float headX = bounds.xMin + anchor.x * bounds.width;
            float headY = bounds.yMin + anchor.y * bounds.height;
            float x = Mathf.Clamp(headX, bounds.xMin + SpeechEdge + halfWidth, bounds.xMax - SpeechEdge - halfWidth);
            float y = Mathf.Min(headY + 74f, bounds.yMax - SpeechTopInset - speechPanel.rect.height);
            speechPanel.anchoredPosition = new Vector2(x, y);
            float baseX = Mathf.Clamp(headX - x, -halfWidth + 30, halfWidth - 30);
            speechTail.gameObject.SetActive(y > headY + 43);
            speechTail.Point(baseX, headX - x - baseX, Mathf.Max(0, y - headY - 42));
        }
    }

    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class LiarSpeechTail : MaskableGraphic
    {
        private float offset;

        public LiarSpeechTail() => useLegacyMeshGeneration = false;

        internal void Point(float origin, float end, float height)
        {
            rectTransform.anchoredPosition = new Vector2(origin, 1);
            rectTransform.sizeDelta = new Vector2(34, height);
            if (Mathf.Approximately(end, offset)) return;
            offset = end;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            mesh.AddVert(new Vector3(-17, 0), color, Vector2.zero);
            mesh.AddVert(new Vector3(17, 0), color, Vector2.zero);
            mesh.AddVert(new Vector3(offset, -rectTransform.rect.height), color, Vector2.zero);
            mesh.AddTriangle(0, 1, 2);
        }
    }
}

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
        private TMP_Text speechName;
        private TMP_Text speechText;
        private TMP_Text speechScrollHint;
        private Vector2 speechCanvasSize;
        private int speechSpeaker = -1;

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

            speechName = Label(speechPanel, "", 23, Gold, FontStyles.Bold);
            speechName.margin = Vector4.zero;
            PlaceHeader(speechName.rectTransform, 13f, 34f);

            speechScroll = CreateScroll(speechPanel, 48f, SpeechBottomPadding);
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

        private void ShowSpeechBubble(int speaker, string name, string text)
        {
            speechSpeaker = speaker;
            stage.MarkNpc(speaker);
            speechName.text = name;
            speechText.text = text;
            speechPanel.gameObject.SetActive(true);
            ResizeSpeechBubble(speechCanvas.rect.size);
            PositionSpeechBubble();
        }

        private void HideSpeechBubble()
        {
            speechSpeaker = -1;
            speechPanel.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (speechSpeaker < 0) return;
            Vector2 canvasSize = speechCanvas.rect.size;
            if (canvasSize != speechCanvasSize) ResizeSpeechBubble(canvasSize);
            PositionSpeechBubble();
        }

        private void ResizeSpeechBubble(Vector2 canvasSize)
        {
            speechCanvasSize = canvasSize;
            float width = Mathf.Min(Mathf.Clamp(canvasSize.x * .40f, 330f, 560f), canvasSize.x - 2f * SpeechEdge);
            speechPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);

            var scrollRect = Rect(speechScroll.gameObject);
            float textWidth = Mathf.Max(1f, scrollRect.rect.width);
            float preferredHeight = Mathf.Ceil(speechText.GetPreferredValues(speechText.text, textWidth, Mathf.Infinity).y) + 4f;
            var layout = speechText.GetComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = preferredHeight;
            float stackPadding = speechScroll.content.GetComponent<VerticalLayoutGroup>().padding.vertical;
            float topPadding = -scrollRect.offsetMax.y;
            float fullHeight = topPadding + preferredHeight + stackPadding + SpeechBottomPadding;
            float space = canvasSize.y * (1f - stage.GetSpeechAnchor(speechSpeaker).y) - SpeechTopInset - 34f;
            float maximumHeight = Mathf.Clamp(space, 142f, 260f);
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
            Vector2 anchor = stage.GetSpeechAnchor(speechSpeaker);
            Rect bounds = speechCanvas.rect;
            float halfWidth = speechPanel.rect.width * .5f;
            float x = Mathf.Clamp(bounds.xMin + anchor.x * bounds.width,
                bounds.xMin + SpeechEdge + halfWidth, bounds.xMax - SpeechEdge - halfWidth);
            float headX = bounds.xMin + anchor.x * bounds.width;
            float headY = bounds.yMin + anchor.y * bounds.height;
            // Keep the card clear of other heads when the speaker is close to the camera.
            float above = headY + 34;
            for (int i = 0; i < 6; i++)
            {
                if (i == speechSpeaker) continue;
                Vector2 other = stage.GetSpeechAnchor(i);
                if (Mathf.Abs(bounds.xMin + other.x * bounds.width - x) < halfWidth + 48)
                    above = Mathf.Max(above, bounds.yMin + other.y * bounds.height + 14);
            }
            float y = Mathf.Max(headY + 18, Mathf.Min(above, bounds.yMax - SpeechTopInset - speechPanel.rect.height));
            speechPanel.anchoredPosition = new Vector2(x, y);
            float baseX = Mathf.Clamp(headX - x, -halfWidth + 30, halfWidth - 30);
            speechTail.Point(baseX, headX - x - baseX, y - headY - 4);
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

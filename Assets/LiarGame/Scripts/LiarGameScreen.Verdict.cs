using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGameScreen
    {
        private RectTransform verdictHeader;
        private TMP_Text verdictTitle, verdictShadow;
        private readonly Image[] ornaments = new Image[4];
        private double verdictStarted;

        private void BuildVerdictHeader(Transform canvas)
        {
            verdictHeader = Rect(NewUI("Verdict", canvas));
            SetBounds(verdictHeader, new Vector2(0, .79f), Vector2.one);
            verdictShadow = Headline(new Color(.03f, .04f, .055f, .85f));
            verdictShadow.rectTransform.anchoredPosition = new Vector2(0, -6);
            verdictTitle = Headline(Color.white);
            verdictTitle.enableVertexGradient = true;
            for (int i = 0; i < ornaments.Length; i++)
            {
                var image = NewUI("Accent", verdictHeader).AddComponent<Image>();
                image.raycastTarget = false;
                bool diamond = i % 2 == 0;
                image.rectTransform.sizeDelta = diamond ? new Vector2(13, 13) : new Vector2(75, 3);
                if (diamond) image.rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
                ornaments[i] = image;
            }

            TMP_Text Headline(Color color)
            {
                var label = Label(verdictHeader, "", 84, color, FontStyles.Bold);
                SetBounds(label.rectTransform, Vector2.zero, Vector2.one);
                label.alignment = TextAlignmentOptions.Center;
                label.margin = Vector4.zero;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                return label;
            }
        }

        internal void ShowVerdictBeat(string title, string line, Color color, bool final)
        {
            verdictStarted = Time.unscaledTimeAsDouble;
            subtitle.text = line;
            verdictShadow.text = verdictTitle.text = title;
            verdictShadow.fontSize = verdictTitle.fontSize = title.Length == 1 ? 124 : final ? 94 : 72;
            var top = Color.Lerp(Color.white, color, .13f);
            verdictTitle.colorGradient = new VertexGradient(top, top, color, color);
            float edge = verdictTitle.preferredWidth * .5f;
            for (int i = 0; i < ornaments.Length; i++)
            {
                var image = ornaments[i];
                image.color = color;
                float x = edge + (i % 2 == 0 ? 34 : 92);
                image.rectTransform.anchoredPosition = new Vector2(i < 2 ? -x : x, 0);
            }
            TickVerdict();
        }

        private void TickVerdict()
        {
            float age = (float)(Time.unscaledTimeAsDouble - verdictStarted);
            float stamp = age < .5f ? Mathf.Exp(-age * 12) * Mathf.Cos(age * 21) : 0;
            Rect area = verdictHeader.rect;
            float fit = Mathf.Min(Mathf.Min(1, area.height / (verdictTitle.fontSize * 1.32f)),
                area.width / (verdictTitle.preferredWidth + 300));
            verdictHeader.localScale = Vector3.one * (fit * (1 + .32f * stamp));
            verdictHeader.localRotation = Quaternion.Euler(0, 0, -4 * stamp);
        }
    }
}

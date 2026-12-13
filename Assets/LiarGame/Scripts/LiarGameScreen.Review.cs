using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGameScreen
    {
        private static readonly Color PickColor = new Color32(124, 221, 218, 255);
        private static readonly Color LiarColor = new Color32(255, 154, 127, 255);
        private TMP_Text reviewReward;

        private void RenderResult()
        {
            var heading = ButtonRow(content);
            Label(heading, result.timed_out ? "시간 종료" : result.correct ? "검거 성공" : "검거 실패",
                32, result.correct ? Gold : Negative, FontStyles.Bold).alignment = TextAlignmentOptions.MidlineLeft;
            reviewReward = Label(heading, "", 19, Gold);
            reviewReward.alignment = TextAlignmentOptions.MidlineRight;
            RefreshReviewReward();

            var pair = ButtonRow(content);
            int choice = result.timed_out ? -1 : result.chosen;
            RoleCard(pair, "우리 팀의 지목", choice < 0 ? "미지목" : names[choice], PickColor);
            RoleCard(pair, "실제 라이어", names[result.liar], LiarColor);

            var list = NewUI("Statements", content);
            Vertical(list, 5);
            list.GetComponent<VerticalLayoutGroup>().padding = new RectOffset();
            // Put the two relevant witnesses first. A correct choice gets one transcript.
            if (choice >= 0) Statement(list.transform, choice, choice == result.liar ? Gold : PickColor);
            if (choice != result.liar) Statement(list.transform, result.liar, LiarColor);
            for (int i = 0; i < names.Length; i++)
                if (i != choice && i != result.liar) Statement(list.transform, i, TextColor);

            var comparison = NewUI("Concepts", content);
            RoundedImage(comparison, Field).raycastTarget = false;
            Vertical(comparison, 5);
            comparison.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(16, 16, 9, 11);
            Label(comparison.transform, "핵심 차이", 22, Gold, FontStyles.Bold);
            var terms = ButtonRow(comparison.transform);
            Label(terms, "공통 제시어   " + result.concept, 20, Title, FontStyles.Bold);
            Label(terms, "라이어 제시어   " + result.liar_concept, 20, LiarColor, FontStyles.Bold);
            Label(comparison.transform, result.difference, 21, Title);

            var actions = ButtonRow(content);
            ActionButton(actions, "다시 플레이", () => ResetGame(true));
            if (seatExit != null) ActionButton(actions, "나가기", seatExit, ButtonWood);
        }

        private void RefreshReviewReward()
        {
            if (!reviewReward) return;
            reviewReward.text = result.reward_status switch
            {
                "confirmed" => $"계정 경험치 +{result.account_xp} XP · {voteCoinLabel ?? "코인 확인 중…"}",
                "pending" => "계정 경험치 지급 확인 중…",
                "unconfirmed" => "계정 경험치 지급 여부를 확인하지 못했습니다.",
                _ => ""
            };
        }

        private void RoleCard(Transform pair, string role, string person, Color tint)
        {
            var card = ButtonRow(pair);
            card.name = role;
            RoundedImage(card.gameObject, Color.Lerp(Panel, tint, .18f)).raycastTarget = false;
            var size = card.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = 0;
            size.flexibleWidth = 1;
            card.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(17, 17, 8, 8);
            Label(card, role, 20, tint, FontStyles.Bold).alignment = TextAlignmentOptions.MidlineLeft;
            Label(card, person, 28, tint, FontStyles.Bold).alignment = TextAlignmentOptions.MidlineRight;
        }

        private void Statement(Transform parent, int speaker, Color tint)
        {
            var row = ButtonRow(parent);
            row.name = "Statement " + speaker;
            var background = tint == TextColor ? Card : Color.Lerp(Panel, tint, .085f);
            RoundedImage(row.gameObject, background).raycastTarget = false;
            var group = row.GetComponent<HorizontalLayoutGroup>();
            group.padding = new RectOffset(16, 16, 5, 5);
            group.childForceExpandWidth = false;
            var name = Label(row, names[speaker], 21, tint, FontStyles.Bold);
            name.alignment = TextAlignmentOptions.MidlineLeft;
            name.GetComponent<LayoutElement>().preferredWidth = 76;
            var words = NewUI("Clues", row);
            Vertical(words, 2);
            words.GetComponent<VerticalLayoutGroup>().padding = new RectOffset();
            var size = words.AddComponent<LayoutElement>();
            size.preferredWidth = 0;
            size.flexibleWidth = 1;
            bool twoTurns = previousLines.Length > 0;

            void Show(LiarGameBackend.NpcMessage[] turn)
            {
                foreach (var line in turn)
                {
                    if (line.speaker != speaker) continue;
                    var parentLine = words.transform;
                    if (twoTurns)
                    {
                        parentLine = ButtonRow(parentLine);
                        parentLine.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                        var turnLabel = Label(parentLine, line.round + "턴", 17, Muted);
                        var number = turnLabel.GetComponent<LayoutElement>();
                        number.minWidth = number.preferredWidth = 48;
                    }
                    var clue = Label(parentLine, SpokenLine(line), 20, tint == TextColor ? TextColor : Title);
                    clue.alignment = TextAlignmentOptions.MidlineLeft;
                    clue.GetComponent<LayoutElement>().flexibleWidth = 1;
                }
            }
            Show(previousLines);
            Show(lines);
        }
    }
}

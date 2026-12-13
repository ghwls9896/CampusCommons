using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    public sealed partial class LiarGameScreen
    {
        private const float ChatHeight = 206;
        private const float ChatBottom = 16;
        private const float AboveChat = ChatBottom + ChatHeight + 10;
        private GameObject chatPanel;
        private TMP_InputField chatEntry;
        private TMP_Text chatLog;
        private ScrollRect chatScroll;
        private bool sending;
        private string lastChat = "";
        private int chatRevision;
        private float chatErrorUntil;

        private static void PlaceAboveChat(RectTransform panel, float height)
        {
            SetBounds(panel, new Vector2(.17f, 0), new Vector2(.83f, 0));
            panel.pivot = new Vector2(.5f, 0);
            panel.sizeDelta = new Vector2(0, height);
            panel.anchoredPosition = new Vector2(0, AboveChat);
        }

        private void BuildChat(Transform canvas)
        {
            chatPanel = NewUI("Team chat", canvas);
            RoundedImage(chatPanel, PanelOverlay);
            var panel = Rect(chatPanel);
            SetBounds(panel, new Vector2(.17f, 0), new Vector2(.83f, 0));
            panel.pivot = new Vector2(.5f, 0);
            panel.sizeDelta = new Vector2(0, ChatHeight);
            panel.anchoredPosition = new Vector2(0, ChatBottom);

            chatScroll = CreateScroll(panel, 8, 62);
            chatLog = Label(chatScroll.content, "", 19, Title);
            chatLog.parseCtrlCharacters = false;
            chatEntry = Input(panel, "", "팀 채팅", null, 46);
            chatEntry.characterLimit = 120;
            chatEntry.onSubmit.AddListener(_ => SendChat());
            var input = Rect(chatEntry.gameObject);
            SetBounds(input, Vector2.zero, Vector2.right);
            input.offsetMin = new Vector2(12, 10);
            input.offsetMax = new Vector2(-124, 56);
            var send = ActionButton(panel, "보내기", SendChat);
            var button = Rect(send.gameObject);
            SetBounds(button, Vector2.right, Vector2.right);
            button.offsetMin = new Vector2(-112, 10);
            button.offsetMax = new Vector2(-12, 56);
        }

        private void SendChat()
        {
            string text = chatEntry.text.Trim();
            if (sending || !chatPanel.activeInHierarchy || text.Length == 0) return;
            sending = true;
            string round = voteRoundId;
            backend.Chat(text, state => {
                sending = false;
                if (round != voteRoundId) return;
                if (chatEntry.text.Trim() == text) chatEntry.text = "";
                UpdateChat(state.chat, state.chat_revision);
            }, message => {
                sending = false;
                if (round == voteRoundId) ShowChatError(message);
            });
        }

        private void ShowChatError(string message)
        {
            chatErrorUntil = Time.unscaledTime + 2f;
            chatLog.color = Negative;
            chatLog.text = message;
        }

        private void UpdateChat(string text, int revision)
        {
            if (revision < chatRevision || (revision == chatRevision && Time.unscaledTime < chatErrorUntil)) return;
            chatRevision = revision;
            text ??= "";
            if (text == lastChat && chatLog.color == Title) return;
            lastChat = text;
            var messages = text.Split('\n');
            Array.Reverse(messages);
            chatLog.color = Title;
            chatLog.text = string.Join("\n", messages);
            LayoutRebuilder.ForceRebuildLayoutImmediate(chatScroll.content);
            chatScroll.verticalNormalizedPosition = 0;
        }
    }
}

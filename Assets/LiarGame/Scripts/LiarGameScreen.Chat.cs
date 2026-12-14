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
        private Action<string, Action<LiarGameBackend.NextResponse>, Action<string>> postChat;
        private string draftOnBlur;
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
            postChat = backend.Chat;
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
            chatEntry = Input(panel, "", "팀 채팅", _ => draftOnBlur = null, 46);
            chatEntry.characterLimit = 120;
            // Mouse down ends editing before the send button's click. TMP can drop the IME preview in between.
            chatEntry.onEndEdit.AddListener(_ => draftOnBlur = chatEntry.wasCanceled ? null : VisibleChatDraft());
            chatEntry.onSelect.AddListener(_ => RestoreChatDraft());
            chatEntry.onSubmit.AddListener(_ => SendChat());
            var input = Rect(chatEntry.gameObject);
            SetBounds(input, Vector2.zero, Vector2.right);
            input.offsetMin = new Vector2(12, 10);
            input.offsetMax = new Vector2(-124, 56);
            var send = ActionButton(panel, "보내기", SendChat, ignoreBusy: true);
            var button = Rect(send.gameObject);
            SetBounds(button, Vector2.right, Vector2.right);
            button.offsetMin = new Vector2(-112, 10);
            button.offsetMax = new Vector2(-12, 56);
        }

        private string VisibleChatDraft()
        {
            // This plain-text TMP label already places the composition at the caret. Its last
            // zero-width space is a TMP caret marker. The committed .text alone omits the composition.
            string committed = chatEntry.text;
            string preview = chatEntry.textComponent.text;
            if (preview != null && preview.Length > committed.Length + 1 && preview[^1] == '\u200B')
                return preview[..^1];
            return committed;
        }

        private void RestoreChatDraft()
        {
            if (draftOnBlur == null) return;
            chatEntry.text = draftOnBlur;
            draftOnBlur = null;
        }

        private int chatSession;

        private void ResetChat()
        {
            chatSession++;
            draftOnBlur = null;
            chatEntry.text = "";
            sending = false;
            chatRevision = 0;
            chatErrorUntil = 0;
            UpdateChat("", 0);
        }

        private void SendChat()
        {
            if (sending || !chatPanel.activeInHierarchy) return;
            string draft = draftOnBlur ?? VisibleChatDraft();
            string text = draft.Trim();
            if (text.Length == 0) return;
            if (text.Length > chatEntry.characterLimit)
            {
                ShowChatError($"채팅은 {chatEntry.characterLimit}자까지 보낼 수 있어요.");
                return;
            }
            sending = true;
            // An acknowledgement from preparation is still valid after the first clue.
            int session = chatSession;
            postChat(text, state => {
                if (session != chatSession) return;
                sending = false;
                if ((draftOnBlur ?? VisibleChatDraft()) == draft)
                {
                    draftOnBlur = null;
                    chatEntry.text = "";
                }
                UpdateChat(state.chat, state.chat_revision);
            }, message => {
                if (session != chatSession) return;
                sending = false;
                RestoreChatDraft();
                ShowChatError(message);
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

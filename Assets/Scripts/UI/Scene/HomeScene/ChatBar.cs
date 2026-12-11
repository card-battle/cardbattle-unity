using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// HomeScene's bottom chat bar — the wireframe's always-visible dot/name/message
/// preview row that opens ChatPopup on tap. Owns the global.chat subscription: it's
/// always active on Home (unlike ChatPopup, which starts hidden), and
/// NetworkManager.On() keeps only one handler per event name, so only one component
/// can own a given socket event. ChatPopup reads the backlog via Messages and listens
/// to OnMessageReceived/OnChatErrorReceived instead of subscribing to global.chat itself.
/// Uses NetworkManager.RegisterSubscription rather than emitting the subscribe once in
/// OnEnable, so it automatically resubscribes after a dropped connection reconnects.
/// </summary>
public class ChatBar : MonoBehaviour
{
    [SerializeField] private Button _chatBarButton;
    [SerializeField] private TextMeshProUGUI _lastChatText;
    [SerializeField] private ScrollRect _scrollRect;
    [SerializeField] private ChatPopup _chatPopup;

    public event Action<ChatMessage> OnMessageReceived;
    public event Action<List<ChatMessage>> OnMessagesReceived;
    public event Action<string> OnChatErrorReceived; // global.chat's Type when it's neither "state" nor "message"

    private readonly List<ChatMessage> _messages = new List<ChatMessage>();
    public IReadOnlyList<ChatMessage> Messages => _messages;

    private void OnEnable()
    {
        if (_chatBarButton != null) _chatBarButton.onClick.AddListener(HandleChatBarClicked);

        if (NetworkManager.Instance == null)
        {
            GameLog.LogWarning("[ChatBar] No NetworkManager — chat unavailable.");
            return;
        }

        ChatSocketClient.OnGlobalChat(HandleGlobalChat);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.GlobalChat, ChatSocketClient.EmitGlobalChatSubscribe);
    }

    private void OnDisable()
    {
        if (_chatBarButton != null) _chatBarButton.onClick.RemoveListener(HandleChatBarClicked);

        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.UnregisterSubscription(SocketEvents.GlobalChat);
            if (NetworkManager.Instance.IsConnected) ChatSocketClient.EmitGlobalChatUnsubscribe();
            NetworkManager.Instance.Off(SocketEvents.GlobalChat);
        }
    }

    private void HandleChatBarClicked()
    {
        if (_chatPopup == null)
        {
            GameLog.LogError("[ChatBar] No ChatPopup assigned.");
            return;
        }

        _chatPopup.Show();
    }

    private void HandleGlobalChat(GlobalChatEvent chatEvent)
    {
        if (chatEvent == null) return;

        switch (chatEvent.Type)
        {
            case "state":
                List<ChatMessage> backlog;
                try
                {
                    backlog = chatEvent.Data?.ToObject<List<ChatMessage>>();
                }
                catch (Exception e)
                {
                    GameLog.LogError($"[ChatBar] Failed to parse global.chat state backlog: {e.Message}\nData: {chatEvent.Data}");
                    return; // leave the existing backlog untouched rather than clearing it on a bad parse
                }

                _messages.Clear();
                if (backlog != null) _messages.AddRange(backlog);
                OnMessagesReceived?.Invoke(backlog);
                if (_messages.Count > 0) RenderBacklog();
                break;

            case "message":
                ChatMessage message;
                try
                {
                    message = chatEvent.Data?.ToObject<ChatMessage>();
                }
                catch (Exception e)
                {
                    GameLog.LogError($"[ChatBar] Failed to parse global.chat message: {e.Message}\nData: {chatEvent.Data}");
                    return;
                }

                if (message == null) return;
                _messages.Add(message);
                AppendMessageLine(message);
                OnMessageReceived?.Invoke(message);
                break;

            default:
                OnChatErrorReceived?.Invoke(chatEvent.Type);
                break;
        }
    }

    /// <summary>
    /// Renders the full backlog as one wrapped block — only used for the one-off "state" event
    /// (initial backlog / reconnect resync). Per-message updates go through AppendMessageLine
    /// instead so a live chat room doesn't re-format and re-join the entire history on every
    /// single incoming message.
    /// </summary>
    private void RenderBacklog()
    {
        if (_lastChatText == null) return;

        _lastChatText.textWrappingMode = TextWrappingModes.Normal;

        var lines = new string[_messages.Count];
        for (int i = 0; i < _messages.Count; i++)
        {
            lines[i] = FormatLine(_messages[i]);
        }

        _lastChatText.text = string.Join("\n", lines);
        ScrollToBottom();
    }

    /// <summary>Appends one already-received message's line to the existing rendered text instead of re-rendering the whole backlog.</summary>
    private void AppendMessageLine(ChatMessage message)
    {
        if (_lastChatText == null) return;

        _lastChatText.textWrappingMode = TextWrappingModes.Normal;
        _lastChatText.text = string.IsNullOrEmpty(_lastChatText.text)
            ? FormatLine(message)
            : $"{_lastChatText.text}\n{FormatLine(message)}";
        ScrollToBottom();
    }

    private const int MaxContentPreviewLength = 35;

    private static string FormatLine(ChatMessage message)
    {
        string name = message.DisplayName;
        string content = message.Content ?? string.Empty;
        if (content.Length > MaxContentPreviewLength) content = content.Substring(0, MaxContentPreviewLength) + "...";
        // Escaped after the cut (see StringFormat.EscapeRichText): every line is appended into one
        // shared rich-text field, so an unescaped (or cut-open) tag would restyle every later line.
        return $"{StringFormat.EscapeRichText(name)}: {StringFormat.EscapeRichText(content)}";
    }

    /// <summary>
    /// Scrolls to the bottom so the newest message is visible without the user needing to
    /// scroll down themselves; the layout rebuild has to run first since the text's new
    /// (taller) height isn't reflected in the scroll content size until then, and
    /// verticalNormalizedPosition would scroll against the stale size otherwise.
    /// </summary>
    private void ScrollToBottom()
    {
        if (_scrollRect == null) return;

        Canvas.ForceUpdateCanvases();
        if (_scrollRect.content != null) LayoutRebuilder.ForceRebuildLayoutImmediate(_scrollRect.content);
        _scrollRect.verticalNormalizedPosition = 0f;
    }
}

using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Chat bottom-sheet popup — the wireframe's Popup · Chat (grab handle + header with
/// close + scrollable message list + input row with round send button). Doesn't
/// subscribe to global.chat itself — ChatBar owns that subscription (it's always active
/// on Home to show the latest-message preview, and NetworkManager.On() only keeps one
/// handler per event name). Show() reconciles against ChatBar.Messages via SyncMessages
/// instead of wiping and rebuilding every open, then listens to ChatBar.OnMessageReceived
/// for live appends and ChatBar.OnMessagesReceived for backlog resyncs (e.g. reconnect)
/// while open, plus ChatBar.OnChatErrorReceived for errors. Sending emits global.chat
/// (action: "send") and waits for the server echo (via ChatBar) rather than appending
/// locally, so the list only ever shows server-accepted messages.
///
/// Message rows are clones of one of two ChatElementUI prefabs (_myChatElementUI for the
/// local player, _chatElementUI for everyone else), populated via ChatElementUI.SetData.
/// </summary>
public class ChatPopup : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _closeButton;
    [SerializeField] private Button _sendButton;
    [SerializeField] private TMP_InputField _inputField;
    [SerializeField] private ScrollRect _scrollRect;
    [SerializeField] private RectTransform _messagesContent;
    [SerializeField] private ChatElementUI _chatElementUI;
    [SerializeField] private ChatElementUI _myChatElementUI;
    [SerializeField] private ChatBar _chatBar;
    [SerializeField] private RectTransform _safeArea;

    // TouchScreenKeyboard.area reports a zero Rect on Android API < 30 even while the keyboard
    // is visible (see ProjectSettings AndroidMinSdkVersion, currently 25) — on those devices fall
    // back to this fraction of Screen.height instead of not moving the sheet at all.
    [SerializeField] private float _fallbackKeyboardHeightFraction = 0.4f;

    // How long to hold the sheet raised after the keyboard reports hidden before retracting.
    // Tapping Send while the InputField is focused deselects it (and closes the keyboard) on
    // pointer-down, well before that same tap's pointer-up/click — retracting immediately would
    // slide the button out from under the finger mid-tap, so the click misses and nothing sends.
    [SerializeField] private float _keyboardHiddenGracePeriod = 0.3f;

    private Canvas _rootCanvas;
    private Vector2 _safeAreaRestPosition;
    private KeyboardAvoidTracker _keyboardAvoidTracker;

    // How many of ChatBar.Messages are already rendered as rows, and the last one rendered — lets
    // SyncMessages append just the tail instead of destroying/recreating every row. Only falls
    // back to a full rebuild if the backlog no longer starts with what's already on screen
    // (e.g. a reconnect's "state" resync replacing history).
    private int _renderedMessageCount;
    private ChatMessage _lastRenderedMessage;

    // True while a ReSnapToBottomNextFrame is already in flight — a burst of live messages
    // arriving within the same frame (e.g. several queued up while the socket was paused) would
    // otherwise stack one redundant next-frame re-snap per message; only the last one's result
    // ever matters, so later ScrollToBottom calls piggyback on the already-scheduled one instead.
    private bool _reSnapScheduled;

    private void Awake()
    {
        _keyboardAvoidTracker = new KeyboardAvoidTracker(_fallbackKeyboardHeightFraction, _keyboardHiddenGracePeriod);

        if (_safeArea == null) return;
        _safeAreaRestPosition = _safeArea.anchoredPosition;
        _rootCanvas = _safeArea.GetComponentInParent<Canvas>();
        if (_rootCanvas != null) _rootCanvas = _rootCanvas.rootCanvas;
    }

    private void Update()
    {
        if (_safeArea == null || _rootCanvas == null || _root == null || !_root.activeSelf || !GameManager.HasInstance) return;

        float keyboardHeight = _keyboardAvoidTracker.GetKeyboardHeightInCanvasUnits(_rootCanvas.scaleFactor);
        Vector2 target = _safeAreaRestPosition + new Vector2(0f, keyboardHeight);
        _safeArea.anchoredPosition = _keyboardAvoidTracker.SmoothTo(
            _safeArea.anchoredPosition, target, GameManager.Instance.KeyboardAvoidSmoothTime);
    }

    private void OnEnable()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_closeButton != null) _closeButton.onClick.AddListener(Hide);
        if (_sendButton != null) _sendButton.onClick.AddListener(HandleSendClicked);

        if (_chatBar != null) _chatBar.OnChatErrorReceived += HandleChatError;
    }

    private void OnDisable()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_closeButton != null) _closeButton.onClick.RemoveListener(Hide);
        if (_sendButton != null) _sendButton.onClick.RemoveListener(HandleSendClicked);

        if (_chatBar != null) _chatBar.OnChatErrorReceived -= HandleChatError;
    }

    public void Show()
    {
        if (_root != null) _root.SetActive(true);

        if (_chatBar != null)
        {
            SyncMessages();

            // Re-showing an already-open popup (ChatBar taps Show() unconditionally on every
            // bar click) must not stack a second live-append subscription that Hide() would
            // only unwind once — remove before adding so it stays single no matter how often
            // Show() runs.
            _chatBar.OnMessagesReceived -= HandleMessagesReceived;
            _chatBar.OnMessagesReceived += HandleMessagesReceived;
            _chatBar.OnMessageReceived -= HandleMessageReceived;
            _chatBar.OnMessageReceived += HandleMessageReceived;
        }

        ScrollToBottom();
    }

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
        if (_chatBar != null)
        {
            _chatBar.OnMessagesReceived -= HandleMessagesReceived;
            _chatBar.OnMessageReceived -= HandleMessageReceived;
        }

        // Discard any unsent draft on close — only closing the whole popup clears it; refocusing
        // the field while it's still open must keep the draft (that's the separate Select All On
        // Focus / Reset On Deactivation behavior, untouched here).
        if (_inputField != null) _inputField.text = string.Empty;

        // Snap back instantly rather than leaving it mid-slide — Update() stops running the
        // moment _root is inactive, so without this the sheet would reopen wherever it was left.
        if (_safeArea != null) _safeArea.anchoredPosition = _safeAreaRestPosition;
        _keyboardAvoidTracker?.Reset();
    }

    private void HandleSendClicked()
    {
        string text = _inputField != null ? _inputField.text.Trim() : null;
        if (string.IsNullOrEmpty(text)) return;

        if (!NetworkManager.HasInstance || !NetworkManager.Instance.IsConnected)
        {
            GameLog.LogWarning("[ChatPopup] Cannot send — not connected.");
            return;
        }

        GameLog.Log("[ChatPopup] Send chat message: " + text);
        ChatSocketClient.EmitGlobalChatSend(text);
        _inputField.text = string.Empty;
        _inputField.ActivateInputField();
    }

    private void HandleMessagesReceived(List<ChatMessage> messages) => SyncMessages();

    private void HandleMessageReceived(ChatMessage message)
    {
        AppendMessage(message);
        ScrollToBottom();
    }

    private void HandleChatError(string errorType)
    {
        GameLog.LogWarning($"[ChatPopup] global.chat error: {errorType}");
    }

    /// <summary>
    /// Reconciles the rendered rows with ChatBar.Messages instead of wiping and rebuilding on
    /// every Show()/backlog resync — appends only the tail that isn't on screen yet. Falls back
    /// to a full rebuild only if the backlog no longer starts with what's already rendered
    /// (global.chat's "state" event can replace history on a reconnect resync).
    /// </summary>
    private void SyncMessages()
    {
        if (_chatBar == null || _messagesContent == null) return;

        var messages = _chatBar.Messages;
        bool backlogDiverged = _renderedMessageCount > messages.Count
            || (_renderedMessageCount > 0 && !SameMessage(messages[_renderedMessageCount - 1], _lastRenderedMessage));

        if (backlogDiverged)
        {
            foreach (Transform child in _messagesContent) Destroy(child.gameObject);
            _renderedMessageCount = 0;
            _lastRenderedMessage = null;
        }

        for (int i = _renderedMessageCount; i < messages.Count; i++) AppendMessage(messages[i]);
    }

    /// <summary>
    /// Id is optional on the wire (global.chat is still "To-Do" server-side), so two Id-less
    /// messages can't be told apart by Id alone — that would make SyncMessages treat a
    /// genuinely different backlog tail as unchanged. Falls back to comparing the rest of the
    /// message's fields when either Id is missing.
    /// </summary>
    private static bool SameMessage(ChatMessage a, ChatMessage b)
    {
        if (a == null || b == null) return a == b;
        if (!string.IsNullOrEmpty(a.Id) || !string.IsNullOrEmpty(b.Id)) return a.Id == b.Id;
        return a.Content == b.Content && a.UserId == b.UserId
            && a.WalletAddress == b.WalletAddress && a.CreatedAt == b.CreatedAt;
    }

    private void AppendMessage(ChatMessage message)
    {
        if (_chatElementUI == null || _myChatElementUI == null || _messagesContent == null || message == null) return;

        string myId = GameManager.Instance != null ? GameManager.Instance.UserProfile?.Id : null;
        bool isMine = !string.IsNullOrEmpty(myId) && myId == message.UserId;

        var row = Instantiate(isMine ? _myChatElementUI : _chatElementUI, _messagesContent);
        row.SetData(message);

        _renderedMessageCount++;
        _lastRenderedMessage = message;
    }

    private void ScrollToBottom()
    {
        // Flush pending canvas updates first — TMP defers its own text regeneration, so
        // rebuilding layout immediately after SetData would size rows off stale (pre-text)
        // preferred sizes and scroll short of the real bottom. Same fix as ChatBar.ScrollToBottom.
        Canvas.ForceUpdateCanvases();
        if (_messagesContent != null) LayoutRebuilder.ForceRebuildLayoutImmediate(_messagesContent);
        if (_scrollRect != null) _scrollRect.verticalNormalizedPosition = 0f;

        // Content's own height depends on ChatElement's ContentSizeFitter, which in turn
        // depends on Bubble's — three nested self-sizing levels don't reliably finish settling
        // within this same synchronous rebuild when a row grows past its 225 floor, so re-snap
        // once more next frame after Unity's own canvas update has fully resolved it.
        if (_reSnapScheduled) return;
        _reSnapScheduled = true;
        ReSnapToBottomNextFrame().Forget();
    }

    private async UniTaskVoid ReSnapToBottomNextFrame()
    {
        await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate, destroyCancellationToken);
        _reSnapScheduled = false;
        if (_scrollRect != null) _scrollRect.verticalNormalizedPosition = 0f;
    }
}

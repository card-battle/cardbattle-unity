using Newtonsoft.Json;
using UnityEngine;
using AGame.Core;

/// <summary>
/// HomeScene's system notification toast (Assets/Prefabs/HomeScene/SystemMessage.prefab) —
/// listens for SocketEvents.SystemMessage (see CommunitySocketClient.OnSystemMessage) and shows
/// its content via MarqueeText. No subscribe/unsubscribe contract and no auth required (per the
/// sheet); OnEnable also emits system:message once to fetch whatever message is currently set
/// (type="state", Data null if none), then the same listener keeps catching every later
/// admin-posted broadcast (type="new").
///
/// Unlike BadgeNewGameUI/BadgeJoinGameUI's fixed min-display-time, an incoming message swaps in
/// immediately whenever the current one is static (idle or a short message that fit without
/// scrolling) — only a message actively mid-scroll defers the swap, and only until its
/// in-progress marquee pass completes (MarqueeText.OnPassCompleted), so a scroll never gets cut
/// off mid-pass. A message that doesn't need scrolling still auto-hides after
/// MarqueeMinLoopSeconds, the same duration a scrolling message spends looping.
/// </summary>
public class SystemMessageUI : MonoBehaviour
{
    [SerializeField] private float _marqueeMinLoopSeconds = 15f;

    [SerializeField] private GameObject _bar;
    [SerializeField] private MarqueeText _marquee;

    private bool _isShowing;
    private bool _waitingForPass;
    private SystemMessage _pendingMessage;

    private void OnEnable()
    {
        if (_marquee != null) _marquee.OnFinished += HandleMarqueeFinished;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[SystemMessageUI] No NetworkManager — system:message unavailable.");
            return;
        }

        _bar.SetActive(false);
        _isShowing = false;
        _pendingMessage = null;
        CommunitySocketClient.OnSystemMessage(HandleSystemMessage);
        CommunitySocketClient.EmitSystemMessage();
    }

    private void OnDisable()
    {
        if (NetworkManager.HasInstance) NetworkManager.Instance.Off(SocketEvents.SystemMessage);

        StopWaitingForPass();
        if (_marquee != null) _marquee.OnFinished -= HandleMarqueeFinished;
        CancelInvoke(nameof(HideBar));
        _isShowing = false;
        _pendingMessage = null;
    }

    private void HandleSystemMessage(SystemMessageEvent evt)
    {
        if (evt == null) return;

        GameLog.Log($"[SystemMessageUI] system:message received: type={evt.Type}, data={JsonConvert.SerializeObject(evt.Data)}");
        
        if (evt.Type == "state")
        {
            GameLog.Log($"[SystemMessageUI] system:message state ignore showing");
            return;
        }

        if (evt.Type == "error")
        {
            GameLog.LogWarning($"[SystemMessageUI] system:message error: {evt.Message}");
            return;
        }

        var message = evt.Data;
        if (message == null || string.IsNullOrEmpty(message.Content))
        {
            // type == "state" with no message currently set — nothing to show.
            return;
        }

        if (!_isShowing || _marquee == null || !_marquee.IsScrolling)
        {
            ShowMessage(message);
            return;
        }

        // Current message is mid-scroll — queue this one and swap once the in-progress pass
        // completes, rather than cutting the scroll off.
        _pendingMessage = message;
        if (!_waitingForPass)
        {
            _waitingForPass = true;
            _marquee.OnPassCompleted += HandlePassCompleted;
        }
    }

    private void HandlePassCompleted()
    {
        StopWaitingForPass();
        if (_pendingMessage != null) ShowMessage(_pendingMessage);
    }

    private void StopWaitingForPass()
    {
        if (!_waitingForPass) return;
        _waitingForPass = false;
        if (_marquee != null) _marquee.OnPassCompleted -= HandlePassCompleted;
    }

    private void ShowMessage(SystemMessage message)
    {
        StopWaitingForPass();

        if (_bar != null) _bar.SetActive(true);
        _isShowing = true;
        _pendingMessage = null;

        CancelInvoke(nameof(HideBar));

        bool scrolling = _marquee != null && _marquee.Play(message.Content, _marqueeMinLoopSeconds);
        if (_marquee == null || !scrolling) Invoke(nameof(HideBar), _marqueeMinLoopSeconds);
    }

    private void HandleMarqueeFinished()
    {
        if (_isShowing) HideBar();
    }

    private void HideBar()
    {
        if (_marquee != null) _marquee.Stop();
        if (_bar != null) _bar.SetActive(false);
        _isShowing = false;
    }
}

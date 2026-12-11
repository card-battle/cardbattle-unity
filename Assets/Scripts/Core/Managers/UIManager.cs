using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using AGame.Core;

public class UIManager : SingletonMono<UIManager>
{
    [Header("PopupConfirm")] [SerializeField]
    private PopupConfirm popup;

    [Header("Loading")] [SerializeField] private PopupLoading popupLoading;

    [Header("Toast")] [SerializeField] private ToastMessage toast;

    private readonly Queue<Action> _popupQueue = new();

    private bool _isShowingPopup;
    private bool _networkLostPopupShowing;
    // Whether the NETWORK_LOST popup currently up was opened by Update's reachability poll (OS
    // reports no network interface) rather than by the socket giving up. Only a reachability-opened
    // popup may be auto-closed by reachability coming back: "an interface exists" says nothing
    // about whether the server is reachable, so a socket-opened popup (backend down, captive
    // portal, dead DNS — all with Wi-Fi up) would otherwise be closed on the very next poll.
    private bool _networkLostFromReachability;
    // Set when ShowNetworkLostPopup had to skip because another popup was up. Neither trigger
    // repeats on its own — OnConnectionError fires once when the socket gives up, and the
    // reachability poll stops once HideLoading() has run — so without this the player would never
    // hear about the drop. Re-checked in OnPopupClosed once the popup queue drains (see
    // TryShowPendingNetworkLostPopup); _networkLostPendingFromReachability is the skipped call's
    // fromReachability.
    private bool _networkLostPending;
    private bool _networkLostPendingFromReachability;

    // Reachability is only polled while a loading popup is up — it's the "no network interface
    // at all" backstop for the airplane-mode/WiFi-off case NetworkManager.OnDisconnected can't
    // see (Socket.IO only notices once an actual send/receive fails, which a dead radio may not
    // trigger for a long time — see HandleNetworkDisconnected's doc comment). No point polling
    // it outside of that window since nothing is waiting on the network then anyway.
    private const float ReachabilityCheckIntervalSeconds = 3f;

    // OS-level Wi-Fi/cellular radios are often suspended while backgrounded and need a moment to
    // reassociate on resume, so Application.internetReachability can read NotReachable for a beat
    // right after foregrounding even though the network is fine. Update() doesn't run at all while
    // backgrounded, so without this grace period the very first tick after resume (whenever real
    // time has already sailed past a stale _nextReachabilityCheckAt) would poll instantly and could
    // fire a false-positive NETWORK_LOST popup.
    private const float ResumeReachabilityGraceSeconds = 5f;
    private float _nextReachabilityCheckAt;

    // OS edge-swipe gestures (Android gesture-nav "swipe up"/drag-to-multiwindow, iOS
    // home-indicator swipe) can deliver a partial touch to whatever UI sits under the gesture
    // path, which resolves into a click the instant the app regains focus. Rather than every
    // popup/button guarding itself against this, the EventSystem itself is briefly disabled here
    // so no UI element anywhere can receive a click during that window.
    private const float ResumeInputSuppressSeconds = 0.3f;

    protected override void Awake()
    {
        base.Awake();
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        if (!pauseStatus)
        {
            _nextReachabilityCheckAt = Time.realtimeSinceStartup + ResumeReachabilityGraceSeconds;
#if !UNITY_EDITOR
            SuppressInputBriefly();
#endif
        }
    }

    private void OnApplicationFocus(bool hasFocus)
    {
#if !UNITY_EDITOR
        if (hasFocus) SuppressInputBriefly();
#endif
    }

    private void SuppressInputBriefly()
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null || !eventSystem.enabled) return;

        eventSystem.enabled = false;
        ReenableInputAsync(eventSystem).Forget();
    }

    private async UniTaskVoid ReenableInputAsync(EventSystem eventSystem)
    {
        await UniTask.Delay(TimeSpan.FromSeconds(ResumeInputSuppressSeconds), DelayType.Realtime);
        if (eventSystem != null) eventSystem.enabled = true;
    }

    private void Update()
    {
        // Also keep polling while a reachability-opened NETWORK_LOST popup is up (loading is
        // already hidden by then) so it can auto-close the moment the OS reports a network
        // interface again — NetworkManager.OnConnected can't be relied on for this alone, since a
        // silent drop this poll caught may never have registered as a socket-level disconnect in
        // the first place. A socket-opened popup is left to OnConnected / the player instead (see
        // _networkLostFromReachability).
        bool reachabilityPopupShowing = _networkLostPopupShowing && _networkLostFromReachability;
        if (!IsLoadingShowing && !reachabilityPopupShowing) return;
        if (Time.realtimeSinceStartup < _nextReachabilityCheckAt) return;

        _nextReachabilityCheckAt = Time.realtimeSinceStartup + ReachabilityCheckIntervalSeconds;
        bool reachable = Application.internetReachability != NetworkReachability.NotReachable;

        if (_networkLostPopupShowing)
        {
            if (reachabilityPopupShowing && reachable)
            {
                CloseNetworkLostPopup();
                // The socket may have exhausted its own retries while the device was offline —
                // that OnConnectionError was swallowed by ShowNetworkLostPopup's already-showing
                // guard — so nudge it now. No-op if it's connected or still retrying.
                if (NetworkManager.HasInstance) NetworkManager.Instance.Reconnect();
            }
            return;
        }

        // LoginScene owns its own connect/reconnect UI (ShowLoading + its wallet-specific
        // OnConnected/OnConnectionError handlers) — showing the popup only kicks in once a real
        // session exists, from HomeScene onwards, so it doesn't fight or double up with that flow.
        if (!GameManager.HasInstance || GameManager.Instance.CurrentState == GameManager.GameState.Login) return;

        if (!reachable)
        {
            HideLoading();
            ShowNetworkLostPopup(fromReachability: true);
        }
    }

    private void Start()
    {
        if (!NetworkManager.HasInstance) return;

        NetworkManager.Instance.OnDisconnected += HandleNetworkDisconnected;
        NetworkManager.Instance.OnConnectionError += HandleNetworkConnectionError;
        NetworkManager.Instance.OnConnected += HandleNetworkReconnected;
        NetworkManager.Instance.OnEmitDropped += HandleEmitDropped;
    }

    protected override void OnDestroy()
    {
        if (NetworkManager.HasInstance)
        {
            NetworkManager.Instance.OnDisconnected -= HandleNetworkDisconnected;
            NetworkManager.Instance.OnConnectionError -= HandleNetworkConnectionError;
            NetworkManager.Instance.OnConnected -= HandleNetworkReconnected;
            NetworkManager.Instance.OnEmitDropped -= HandleEmitDropped;
        }

        base.OnDestroy();
    }

    /// <summary>
    /// NetworkManager.OnDisconnected fires the instant the socket drop is detected (server
    /// disconnect or a transport error) — well before Socket.IO's own auto-reconnect has a
    /// chance to recover it. Hides any loading popup right away instead of leaving it stuck on
    /// a request whose response will now never arrive; the blocking "connection lost" popup
    /// itself waits for OnConnectionError (or an OnEmitDropped — something actually needed the
    /// socket) below so a blip the auto-reconnect recovers from in a second or two doesn't flash
    /// a dialog at the player. Skipped for a deliberate disconnect
    /// (logout, app quit, see NetworkManager.IsIntentionalDisconnect) — that's not a network
    /// failure, so it shouldn't reach in and hide a loading popup some unrelated flow put up.
    /// </summary>
    private void HandleNetworkDisconnected(string reason)
    {
        if (NetworkManager.HasInstance && NetworkManager.Instance.IsIntentionalDisconnect) return;
        HideLoading();
    }

    /// <summary>
    /// Once a session has connected, NetworkManager.OnConnectionError fires only when Socket.IO's
    /// own reconnection attempts are exhausted (see NetworkManager._hasConnectedSinceConnect) —
    /// this is the "actually still offline" signal, not just a momentary drop. Skipped while
    /// LoginScene owns its own connection-error UI (wallet-specific Try again/Switch wallet copy)
    /// so players don't see two stacked popups for the same failure.
    /// </summary>
    private void HandleNetworkConnectionError(string error) => ShowNetworkLostPopup(fromReachability: false);

    /// <summary>
    /// NetworkManager.OnEmitDropped — something tried to reach the server while the socket was
    /// down (typically a player action during the auto-reconnect window, before OnConnectionError
    /// would fire). Surfaces NETWORK_LOST right away instead of letting the action vanish; the
    /// usual OnConnected auto-close still applies if the reconnect then succeeds. Also hides any
    /// loading popup, same as HandleNetworkDisconnected: a flow that showed loading and then
    /// emitted (e.g. HomeSceneUI's QuickPlay probe) is waiting on a response that will never come.
    /// Skipped on Login, whose own UI owns loading and connection errors there.
    /// </summary>
    private void HandleEmitDropped(string eventName)
    {
        if (GameManager.HasInstance && GameManager.Instance.CurrentState == GameManager.GameState.Login) return;
        HideLoading();
        ShowNetworkLostPopup(fromReachability: false);
    }

    /// <summary>
    /// Shared by HandleNetworkConnectionError (Socket.IO gave up reconnecting), HandleEmitDropped
    /// (something needed the socket while it was down), Update's reachability poll (OS reports no
    /// network interface at all) and TryShowPendingNetworkLostPopup (a deferred one of those) —
    /// all mean the same thing to the player, so they share one popup/guard rather than risking
    /// stacked dialogs.
    /// Skipped while LoginScene owns its own connection-error UI (wallet-specific Try again/
    /// Switch wallet copy). Dismissing it — "Try Again" or the scrim, both of which route through
    /// onClosed — asks NetworkManager to reconnect: by the time the socket
    /// path opens this popup the library's own auto-reconnect is exhausted and nothing else would
    /// retry until the app is next backgrounded/foregrounded. If that retry fails too, its own
    /// OnConnectionError reopens this popup.
    /// </summary>
    private void ShowNetworkLostPopup(bool fromReachability)
    {
        if (_networkLostPopupShowing) return;
        if (GameManager.HasInstance && GameManager.Instance.CurrentState == GameManager.GameState.Login) return;
        // Only show if it can be displayed immediately (ShowPopupConfirm shows synchronously
        // when nothing else is up — see its own !_isShowingPopup check). If some other popup is
        // already showing, defer rather than enqueue: _networkLostPopupShowing would otherwise go
        // true before this popup is actually the one on screen, so a reachability recovery in
        // that window would make CloseNetworkLostPopup force-hide whatever popup IS showing and
        // then surface this one anyway even though connectivity is already back. Deferring instead
        // re-checks connectivity once the queue drains (TryShowPendingNetworkLostPopup).
        if (_isShowingPopup)
        {
            _networkLostPending = true;
            _networkLostPendingFromReachability = fromReachability;
            return;
        }

        _networkLostPending = false;

        string title = LanguageManager.Localized(LanguageManager.StringTableId.Message, "NETWORK_LOST_TITLE",
            "Network Connection Lost");
        string message = LanguageManager.Localized(LanguageManager.StringTableId.Message, "NETWORK_LOST",
            "Check your internet connection and try again.");
        string confirmText = LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again");

        _networkLostPopupShowing = true;
        _networkLostFromReachability = fromReachability;
        // Reconnect lives in onClosed rather than onConfirm so a scrim tap (PopupConfirm.
        // OnScrimClicked → Close, which skips onConfirm) retries too. CloseNetworkLostPopup's
        // auto-close bypasses PopupConfirm entirely, so it never reaches here.
        ShowPopupConfirm(message, title: title, confirmText: confirmText,
            onClosed: () =>
            {
                _networkLostPopupShowing = false;
                if (NetworkManager.HasInstance) NetworkManager.Instance.Reconnect();
            });
    }

    /// <summary>
    /// NetworkManager.OnConnected — dismisses a still-open NETWORK_LOST popup if the socket
    /// recovers on its own (e.g. the OnApplicationFocus reconnect nudge) instead of leaving a
    /// stale "you're offline" dialog up after connectivity is actually back.
    /// </summary>
    private void HandleNetworkReconnected()
    {
        _networkLostPending = false;
        CloseNetworkLostPopup();
    }

    /// <summary>
    /// Called from OnPopupClosed once nothing else is on screen: surfaces a NETWORK_LOST popup
    /// ShowNetworkLostPopup had to defer, but only if the condition that triggered it still holds
    /// — the socket is still down (socket path) or the OS still reports no interface
    /// (reachability path) — so a drop that already recovered doesn't show a stale dialog.
    /// </summary>
    private void TryShowPendingNetworkLostPopup()
    {
        if (!_networkLostPending || _isShowingPopup) return;

        _networkLostPending = false;
        bool stillDown = _networkLostPendingFromReachability
            ? Application.internetReachability == NetworkReachability.NotReachable
            : NetworkManager.HasInstance && !NetworkManager.Instance.IsConnected;
        if (stillDown) ShowNetworkLostPopup(_networkLostPendingFromReachability);
    }

    /// <summary>
    /// Shared by HandleNetworkReconnected (socket says it's back) and Update's reachability poll
    /// (OS says a network interface is back) — whichever notices connectivity return first closes
    /// the popup.
    /// </summary>
    private void CloseNetworkLostPopup()
    {
        if (!_networkLostPopupShowing) return;

        _networkLostPopupShowing = false;
        OnPopupClosed();
    }

    public void ShowPopupConfirm(
        string message,
        string title = null,
        string confirmText = "Yes",
        Action onConfirm = null,
        string confirmText2 = null,
        Action onConfirm2 = null,
        Action onClosed = null,
        Color? titleColor = null,
        PopupConfirm.ButtonSpriteColor? confirmSpriteColor = null,
        PopupConfirm.ButtonSpriteColor? confirmSpriteColor2 = null)
    {
        _popupQueue.Enqueue(() =>
        {
            popup.gameObject.SetActive(true);

            popup.SetupConfirm(
                message,
                title,
                confirmText,
                onConfirm,
                confirmText2,
                onConfirm2,
                () =>
                {
                    OnPopupClosed();
                    onClosed?.Invoke();
                },
                titleColor,
                confirmSpriteColor,
                confirmSpriteColor2);

            _isShowingPopup = true;
        });

        if (!_isShowingPopup)
            DisplayNextPopup();
    }

    public void HideAllAndClearQueue()
    {
        _popupQueue.Clear();

        _isShowingPopup = false;
        _networkLostPopupShowing = false;
        _networkLostPending = false;

        popup.gameObject.SetActive(false);
        toast.Hide();
    }

    private void DisplayNextPopup()
    {
        if (_popupQueue.Count == 0)
        {
            _isShowingPopup = false;
            popup.gameObject.SetActive(false);
            return;
        }

        _popupQueue.Dequeue().Invoke();
    }

    private void OnPopupClosed()
    {
        popup.gameObject.SetActive(false);

        _isShowingPopup = false;

        DisplayNextPopup();
        TryShowPendingNetworkLostPopup();
    }

    /// <summary>message null (the default) shows the localized "Loading..." — see PopupLoading.Show.</summary>
    public void ShowLoading(string message = null,
        float maxShowSeconds = PopupLoading.DefaultMaxShowSeconds)
    {
        popupLoading.Show(message, maxShowSeconds);
        // Push the reachability poll's first check out by the same interval instead of letting
        // Update() run it on the very next frame — without this, a stale/default
        // _nextReachabilityCheckAt made the NETWORK_LOST popup fire instantly whenever loading
        // started while already offline, with no grace period.
        _nextReachabilityCheckAt = Time.realtimeSinceStartup + ReachabilityCheckIntervalSeconds;
    }

    public void ShowLoadingLogo(float maxShowSeconds = PopupLoading.DefaultMaxShowSeconds)
    {
        popupLoading.ShowLogo(maxShowSeconds);
        // Push the reachability poll's first check out by the same interval instead of letting
        // Update() run it on the very next frame — without this, a stale/default
        // _nextReachabilityCheckAt made the NETWORK_LOST popup fire instantly whenever loading
        // started while already offline, with no grace period.
        _nextReachabilityCheckAt = Time.realtimeSinceStartup + ReachabilityCheckIntervalSeconds;
    }

    public void HideLoading()
    {
        popupLoading.Hide();
    }


    public bool IsLoadingShowing => popupLoading.IsShowing;

    /// <summary>True while the NETWORK_LOST popup is on screen or deferred behind another popup
    /// (see _networkLostPending). Lets a caller's own "request failed, retry?" popup stand down
    /// when the failure is already explained by NETWORK_LOST, rather than stacking a second
    /// dialog for the same outage (e.g. CardDataCache.RefetchWalletAssetsAsync).</summary>
    public bool IsNetworkLostActive => _networkLostPopupShowing || _networkLostPending;

    public void ShowToast(string message, ToastMessage.ToastType type = ToastMessage.ToastType.Notice)
    {
        toast.Show(message, type);
    }

    public void HideToast(bool animate = true)
    {
        toast.Hide(animate);
    }
}
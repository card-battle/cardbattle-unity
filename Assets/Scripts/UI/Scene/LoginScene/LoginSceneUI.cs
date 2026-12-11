using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using TMPro;
using UnityEngine.UI;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Display + input for the unified LoginScene state machine (see its own class doc
/// comment) — LoginConnectView's separate wallet-ceremony panel has been folded in here,
/// so this one script now drives the whole Figma flow's "base screens" (OnLoginError already
/// routes to UIManager's generic popups as a placeholder — see HandleLoginError; OnToast
/// routes to UIManager's ToastMessage — see HandleToast).
///
/// _loginButton/_loginText double as both the call-to-action and the stage indicator —
/// one label per Stage (see HandleStageChanged's switch), visible except while
/// ConnectingNetwork is running a resumed session (see HandleStageChanged's hideForResume —
/// a fresh sign-in's own pipeline keeps them visible), and only interactable on the three
/// stages that actually need a tap (Idle -> LoginScene.Connect(),
/// ReadyToSign -> LoginScene.StartSigning(), Approved -> LoginScene.ContinueToNetwork() —
/// the last one only really reachable after a post-auth failure, see FailPostAuthStep; a
/// returning-user resume now auto-continues straight through instead of stopping there) —
/// every other label is pure status, not a button, matching the Figma's single evolving
/// CTA. A popup's own "Try again"/"Switch wallet" buttons, once built, call
/// LoginScene.Retry()/SwitchWallet() directly rather than going through this button.
/// </summary>
public class LoginSceneUI : MonoBehaviour
{
    [SerializeField] private LoginScene _loginScene;
    [SerializeField] private Button _loginButton;
    [SerializeField] private TextMeshProUGUI _loginText;
    [SerializeField] private GameObject _connectGroup;
    [SerializeField] private TextMeshProUGUI _connectInfotext;
    [SerializeField] private TextMeshProUGUI _walletInfoText;
    [SerializeField] private Button _cancelButton;
    [SerializeField] private Button _switchButton;
    [SerializeField] private TextMeshProUGUI _cancelText;
    [SerializeField] private TextMeshProUGUI _switchText;
    
    [SerializeField] private Image _titleLogo;

    // Mascot(Spine) in LoginScene.unity, configured in Transition mode as "1.comp" -> "2.idle".
    // Assigning this is the only wiring the skip needs: the rest of that component's Inspector
    // setup (Play On Enable, and _onComplete -> CallStart) is left exactly as it was, and
    // PlayIntroAsync overrides its Play On Enable from Start when the intro is to be skipped —
    // see that method for why overriding beats unchecking the box.
    [SerializeField] private SpineAnimationPlayer _mascotSpine;

    // PanelLoadAsset (LoginScene.unity) — the startup Addressables download's own progress UI,
    // deliberately separate from UIManager's shared loading overlay so the two don't stack on the
    // same wait. Baked into the scene rather than Addressable-hosted, since it has to be able to
    // draw while Addressables is exactly what's still loading (or broken).
    [SerializeField] private GameObject _loadAssetPanel;
    [SerializeField] private Slider _loadAssetSlider;
    [SerializeField] private TextMeshProUGUI _loadAssetText;

    // Sits on the slider itself (PanelLoadAsset/Slider/TextFill) and carries only the percentage,
    // leaving _loadAssetText free for the status line — which matters on the failure paths, where
    // that line has to say something other than a number.
    [SerializeField] private TextMeshProUGUI _loadAssetTextFill;

    // Added here rather than placed in the scene: it builds its own sheet until the design for
    // the wallet-picker step exists (see LoginWalletSheetView's own doc comment).
    private LoginWalletSheetView _walletSheetView;

    private void OnEnable()
    {
        if (_loginScene == null)
        {
            GameLog.LogError("[LoginSceneUI] No LoginScene assigned.");
            return;
        }

        if (_walletSheetView == null)
            _walletSheetView = gameObject.AddComponent<LoginWalletSheetView>();
        _walletSheetView.Bind(_loginScene);

        _loginScene.OnStageChanged += HandleStageChanged;
        _loginScene.OnAddressablePreloadProgress += HandleAddressablePreloadProgress;
        _loginScene.OnAddressablePreloadFailed += HandleAddressablePreloadFailed;
        _loginScene.OnWalletChooserSelected += HandleWalletChooserSelected;
        _loginScene.OnWalletAddressChanged += HandleWalletAddressChanged;
        _loginScene.OnLoginError += HandleLoginError;
        _loginScene.OnToast += HandleToast;
        _loginScene.OnLoginFinished += HandleLoginFinished;

        if (_loginButton != null) _loginButton.onClick.AddListener(HandleLoginButtonClicked);
        if (_cancelButton != null) _cancelButton.onClick.AddListener(HandleCancelClicked);
        if (_switchButton != null) _switchButton.onClick.AddListener(HandleSwitchClicked);

        if (_cancelText != null)
            _cancelText.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "CANCEL", "Cancel");
        if (_switchText != null)
            _switchText.text = LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                "SWITCH_WALLET_BUTTON", "Switch Wallet");
    }

    // Start, not OnEnable, and once per scene load: the mascot's own Play On Enable has already
    // started "1.comp" by the time any Start runs, and OnEnable order between two GameObjects is
    // not defined — from here the skip reliably wins, without the scene having to uncheck that box
    // (and without depending on whoever wires the scene next remembering that it must stay off).
    // Nothing has rendered yet at this point, so the frame the entrance clip technically spends
    // playing is never seen.
    private void Start()
    {
        PlayIntroAsync().Forget();
    }

    /// <summary>Beat the title logo waits on the mascot's "1.comp" entrance before revealing itself — eyeballed against that clip, not read off it.</summary>
    private const int TitleLogoDelayMs = 3000;

    private const float TitleLogoFadeSeconds = 0.3f;

    /// <summary>
    /// The login screen's opening beat: the mascot plays its "1.comp" entrance and settles into
    /// "2.idle", with the title logo revealing partway through (TitleLogoDelayMs), and CallStart
    /// fires off the mascot's own _onComplete once the entrance ends.
    ///
    /// Only the first launch gets that. Once GameManager.LoginIntroSeen is set (by CallStart at the
    /// end of a completed intro), the mascot is cut straight over to its idle loop and the logo is
    /// up with no delay — a returning player is looking at the same resting screen either way, so
    /// there's nothing to watch a second time, and BeginStartupFlow starts ~3s sooner for it.
    ///
    /// The skip overrides the entrance clip rather than preventing it: SetAnimation over a running
    /// transition interrupts it, and an interrupted TrackEntry never raises Complete, so the
    /// mascot's Inspector-wired _onComplete -> CallStart doesn't fire twice — PlaySkipTransition
    /// raises it once itself.
    /// </summary>
    private async UniTaskVoid PlayIntroAsync()
    {
        // Missing only if LoginScene is opened directly in the Editor without Bootstrap having run;
        // treating that as "not seen" keeps the full intro as the fallback rather than skipping it.
        bool introSeen = GameManager.HasInstance && GameManager.Instance.LoginIntroSeen;

        if (introSeen)
        {
            ShowTitleLogo();
            // Fires the same _onComplete -> CallStart the entrance clip would have, immediately —
            // so the startup flow now begins in this first frame, possibly ahead of
            // LoginScene.Start (Start order between the two is undefined). Safe rather than merely
            // lucky: BeginStartupFlowAsync's first act is to park on the preload task, which
            // LoginScene.Start is what kicks off, so nothing past that await can run before Start
            // has. What it does mean is that PanelLoadAsset is now on screen for however long the
            // preload takes, instead of hidden behind the intro — on a warm cache, a brief flash
            // where there used to be none.
            if (_mascotSpine != null) _mascotSpine.PlaySkipTransition();
            return;
        }

        // Redundant while the mascot's Play On Enable is checked (this just restarts the same clip
        // in the same frame, before anything has rendered) — kept so the first-run intro works
        // either way, the same as the skip above does.
        if (_mascotSpine != null) _mascotSpine.Play();

        await UniTask.Delay(TitleLogoDelayMs, cancellationToken: this.GetCancellationTokenOnDestroy());
        ShowTitleLogo();
    }

    // SetLink kills the tween if the scene unloads mid-fade.
    private void ShowTitleLogo()
    {
        _titleLogo.gameObject.SetActive(true);
        _titleLogo.color = new Color(1f, 1f, 1f, 0f);
        _titleLogo.DOFade(1f, TitleLogoFadeSeconds).SetLink(gameObject);
    }

    // Guards the one-shot below against a second CallStart: BeginStartupFlow is not idempotent
    // (a second run would re-enter HandleSavedSession mid-resume), and CallStart is fired from a
    // Spine completion callback wired in the Inspector, which is easy to end up invoking twice.
    private bool _startupFlowBegun;

    public void CallStart() //Calling after done animation preview
    {
        // Sync to whatever state the machine is already in (e.g. this view re-enabling
        // mid-flow), rather than assuming a fresh Idle state.
        HandleStageChanged(_loginScene.CurrentStage);

        if (_startupFlowBegun) return;
        _startupFlowBegun = true;

        // Set here, not when the intro starts: a launch killed halfway through the entrance clip
        // should still get the full intro next time.
        if (GameManager.HasInstance) GameManager.Instance.MarkLoginIntroSeen();

        // Not HandleSavedSession directly: BeginStartupFlow runs Stage.LoadAddressable first and
        // calls HandleSavedSession itself once that settles, so a resumed session's post-auth
        // pipeline can't start while content is still downloading.
        _loginScene.BeginStartupFlow();
    }

    private void OnDisable()
    {
        if (_loginButton != null) _loginButton.onClick.RemoveListener(HandleLoginButtonClicked);
        if (_cancelButton != null) _cancelButton.onClick.RemoveListener(HandleCancelClicked);
        if (_switchButton != null) _switchButton.onClick.RemoveListener(HandleSwitchClicked);

        if (_loginScene == null) return;
        _loginScene.OnStageChanged -= HandleStageChanged;
        _loginScene.OnAddressablePreloadProgress -= HandleAddressablePreloadProgress;
        _loginScene.OnAddressablePreloadFailed -= HandleAddressablePreloadFailed;
        _loginScene.OnWalletChooserSelected -= HandleWalletChooserSelected;
        _loginScene.OnWalletAddressChanged -= HandleWalletAddressChanged;
        _loginScene.OnLoginError -= HandleLoginError;
        _loginScene.OnToast -= HandleToast;
        _loginScene.OnLoginFinished -= HandleLoginFinished;
    }

    private void HandleStageChanged(LoginScene.Stage stage)
    {
        // Hidden (not just non-interactable) while ConnectingNetwork runs, but only for a
        // resumed session (ResumeFromAccessToken skips the connect screen entirely, so there's
        // nothing behind the loading overlay worth showing) — a fresh sign-in keeps its own
        // "Connecting..." button/group visible through its post-auth pipeline, same as before.
        bool hideForResume = stage == LoginScene.Stage.ConnectingNetwork && _loginScene.WasResumedFromAccessToken;
        // LoadAddressable is excluded alongside Idle: it runs before anything interactive, so the
        // connect panel must not sit behind PanelLoadAsset's progress bar.
        if (_loadAssetPanel != null) _loadAssetPanel.SetActive(stage == LoginScene.Stage.LoadAddressable);
        // Re-applied from _preloadMessage rather than left to the failure handler alone: the
        // preload starts in LoginScene.Start and can fail before CallStart ever runs this, so
        // whatever it last reported has to survive until the panel is actually shown.
        if (_loadAssetText != null && _preloadMessage != null) _loadAssetText.text = _preloadMessage;

        bool showConnectUi = stage is not (LoginScene.Stage.Idle or LoginScene.Stage.LoadAddressable)
                             && !hideForResume;
        if (_connectGroup != null) _connectGroup.SetActive(showConnectUi);

        // The login button is its own toggle, not part of _connectGroup: it is the "Connect
        // wallet" call to action and so stays visible through Idle, which _connectGroup is hidden
        // for. That makes LoadAddressable a separate exclusion here rather than something
        // showConnectUi already covers — nothing interactive belongs on screen while the startup
        // download is still running behind PanelLoadAsset.
        bool showLoginButton = !hideForResume && stage != LoginScene.Stage.LoadAddressable;
        if (_loginButton != null) _loginButton.gameObject.SetActive(showLoginButton);

        // Cancel only makes sense while still waiting on the wallet (selecting which one,
        // resolving to a known one, or waiting on its Authorize response); once connected,
        // backing out means picking a different wallet instead (Switch), which stays available
        // all the way through the post-auth steps.
        // ChoosingWallet is deliberately excluded: the wallet sheet owns its own dismissal (dim
        // tap / Back), and nothing has been opened yet for this Cancel to back out of.
        bool isConnectingWait = stage is LoginScene.Stage.SelectingWallet or LoginScene.Stage.ReadyToConnect
            or LoginScene.Stage.ConnectingWallet;
        if (_cancelButton != null) _cancelButton.gameObject.SetActive(isConnectingWait);
        if (_switchButton != null) _switchButton.gameObject.SetActive(stage >= LoginScene.Stage.ReadyToSign);

        // Approved is just a one-frame flash for both a fresh sign-in (HandleAuthenticated) and a
        // resumed session (ResumeFromAccessToken) — both auto-continue into ConnectingNetwork
        // before this button could ever be tapped. It only actually stays interactable long
        // enough to matter after a post-auth failure drops back here for a manual retry (see
        // FailPostAuthStep).
        bool interactable = stage == LoginScene.Stage.Idle || stage == LoginScene.Stage.ReadyToSign
                                                           || stage == LoginScene.Stage.Approved;
        if (_loginButton != null) _loginButton.interactable = interactable;

        if (_loginText != null)
            _loginText.text = stage switch
            {
                LoginScene.Stage.Idle => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "CONNECT_WALLET", "Connect wallet"),
                LoginScene.Stage.ChoosingWallet => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "CONNECT_WALLET", "Connect wallet"),
                LoginScene.Stage.SelectingWallet => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "CONNECTING", "Connecting..."),
                LoginScene.Stage.ReadyToConnect => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "CONNECTING", "Connecting..."),
                LoginScene.Stage.ConnectingWallet => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "WAITING_TO_CONNECT", "Waiting to connect..."),
                LoginScene.Stage.ReadyToSign => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "SIGN_MESSAGE", "Sign Message"),
                LoginScene.Stage.SigningMessage => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "WAITING_TO_SIGN", "Waiting to sign..."),
                LoginScene.Stage.Approved => LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "LOG_IN", "Log In"),
                LoginScene.Stage.ConnectingNetwork => LanguageManager.Localized(
                    LanguageManager.StringTableId.LoginScene, "CONNECTING", "Connecting..."),
                _ => _loginText.text,
            };
    }

    /// <summary>Last status line the preload reported, kept so HandleStageChanged can restore it
    /// whenever PanelLoadAsset becomes visible — the preload starts in LoginScene.Start and can
    /// fail while the intro animation is still playing, before the panel is ever shown.</summary>
    private string _preloadMessage;

    /// <summary>
    /// A failed attempt. While retries remain this is the between-attempts status line and the
    /// slider resets, ready for the next attempt's progress. isFinal means the retries are spent:
    /// the message becomes terminal and the player stays here — there is no retry button and no
    /// way into the game, by design (see LoginScene.RunStartupPreloadAsync).
    /// </summary>
    private void HandleAddressablePreloadFailed(string message, bool isFinal)
    {
        _preloadMessage = message;
        if (_loadAssetText != null) _loadAssetText.text = message;
        if (_loadAssetSlider != null) _loadAssetSlider.value = 0f;
        if (_loadAssetTextFill != null) _loadAssetTextFill.text = "0%";
        if (isFinal) GameLog.LogError($"[LoginSceneUI] Startup content unavailable: {message}");
    }

    /// <summary>Drives PanelLoadAsset's slider (and its percentage label) off LoginScene's
    /// Stage.LoadAddressable download — see LoginScene.BeginStartupFlow. The percentage goes on the
    /// slider's own label; _loadAssetText carries Common's LOADING status line.</summary>
    private void HandleAddressablePreloadProgress(float progress)
    {
        if (_loadAssetSlider != null) _loadAssetSlider.value = progress;

        // The percentage stays a bare number: it reads the same in every language this ships in.
        if (_loadAssetTextFill != null) _loadAssetTextFill.text = $"{progress * 100f:F0}%";

        // Safe to look up even though the String Tables are Remote content that may not have
        // downloaded yet: LanguageManager returns the literal fallback for a table that isn't
        // resident, rather than blocking on it (see LanguageManager.GetLocalizedString).
        _preloadMessage = LanguageManager.Localized(LanguageManager.StringTableId.Common,
            "LOADING", "Loading...");
        if (_loadAssetText != null) _loadAssetText.text = _preloadMessage;
    }

    /// <summary>Fires the moment the wallet is decided, before anything is opened — updates the
    /// connect panel's status line with which wallet it is about to talk to. An empty/unmapped
    /// name falls back to a generic ellipsis rather than an awkward "Connecting to ...".</summary>
    private void HandleWalletChooserSelected(string walletName)
    {
        if (_connectInfotext == null) return;
        _connectInfotext.text = string.IsNullOrEmpty(walletName)
            ? LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "CONNECTING", "Connecting...")
            : LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "CONNECTING_TO_WALLET",
                $"Connecting to {walletName}", walletName);
    }

    /// <summary>address is the full (untruncated) address — LoginScene.OnWalletAddressChanged's
    /// own doc comment — and null right when SwitchWallet() disconnects (see
    /// LoginScene.SwitchWalletAsync), clearing the stale address instead of showing "Wallet: "
    /// until the new one connects.</summary>
    private void HandleWalletAddressChanged(string address)
    {
        if (_walletInfoText == null) return;
        if (string.IsNullOrEmpty(address))
        {
            _walletInfoText.text = "";
            return;
        }

        var shortAddress = FormatShortAddress(address);
        _walletInfoText.text = LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
            "WALLET_ADDRESS_LABEL", $"Wallet: {shortAddress}", shortAddress);
    }

    /// <summary>Same "Abcd…wxyz" truncation ChatSocketModels.DisplayName uses, for the wallet-address readout.</summary>
    private static string FormatShortAddress(string address)
    {
        if (string.IsNullOrEmpty(address)) return address;
        return address.Length <= 8 ? address : $"{address.Substring(0, 4)}…{address.Substring(address.Length - 4)}";
    }

    /// <summary>Maps each wallet-ceremony ErrorKind to its Message ID in the Failed Message Pool (see MessageData/Docs' designer spec) — PostAuthFailed has no dedicated entry yet, so it keeps falling back to LoginScene's own raw message/kind name below.</summary>
    private static readonly Dictionary<LoginScene.ErrorKind, string> MessageIdByErrorKind = new()
    {
        { LoginScene.ErrorKind.ConnectCancelled, "LOGIN_CONNECT_CANCELLED" },
        { LoginScene.ErrorKind.ConnectFailed, "LOGIN_CONNECT_FAILED" },
        { LoginScene.ErrorKind.SignCancelled, "LOGIN_SIGN_CANCELLED" },
        { LoginScene.ErrorKind.SignFailed, "LOGIN_VERIFY_FAILED" },
        { LoginScene.ErrorKind.ConnectWalletUnresponsive, "LOGIN_WALLET_UNRESPONSIVE" },
        { LoginScene.ErrorKind.ConnectWalletUnsupported, "LOGIN_WALLET_UNSUPPORTED" },
        // Title only — its message is runtime (RuntimeMessageKinds). Reuses the sign-failure
        // title rather than inventing a catalogue entry for a case the copy deck has no design for.
        { LoginScene.ErrorKind.SignWrongWallet, "LOGIN_VERIFY_FAILED" },
    };

    // LOCAL PATCH (see PATCHES.md P17). The kinds whose RUNTIME message names the wallet, listed
    // by name: letting the runtime message win in general would rewrite the copy of every login
    // error. It decides the MESSAGE only — the title always comes from the catalogue.
    private static readonly HashSet<LoginScene.ErrorKind> RuntimeMessageKinds = new()
    {
        LoginScene.ErrorKind.ConnectWalletUnresponsive,
        LoginScene.ErrorKind.ConnectWalletUnsupported,
        // Its message names the OTHER wallet and the action that clears it — see
        // WalletConnect.WrongSignerMessage. Catalogue copy could not say either.
        LoginScene.ErrorKind.SignWrongWallet,
    };

    /// <summary>Which MessageData entry a kind's popup TITLE comes from — every kind bar
    /// PostAuthFailed, which has no designed entry yet. LOCAL PATCH (see PATCHES.md P17): P16
    /// answered "which title" and "which message" with this one map, so the kinds that keep a
    /// runtime message showed their ENUM NAME as the title.</summary>
    internal static string MessageIdFor(LoginScene.ErrorKind kind)
        => MessageIdByErrorKind.TryGetValue(kind, out var messageId) ? messageId : null;

    /// <summary>Whether this kind's popup MESSAGE comes from the runtime error instead of the
    /// catalogue — true only for the kinds whose message names the wallet.</summary>
    internal static bool UsesRuntimeMessage(LoginScene.ErrorKind kind)
        => RuntimeMessageKinds.Contains(kind);

    /// <summary>Whether the popup offers "Switch wallet" beside "Try again". Every Connect-phase
    /// failure whose wallet was actually reached does — an unsupported wallet was refused before
    /// anything was announced, so it gets a close-only popup (see <see cref="RetryIsPointless"/>).</summary>
    internal static bool CanSwitchWallet(LoginScene.ErrorKind kind)
        => kind == LoginScene.ErrorKind.ConnectFailed
           || kind == LoginScene.ErrorKind.ConnectCancelled
           || kind == LoginScene.ErrorKind.ConnectWalletUnresponsive
           // The one Sign-phase kind that offers it: when another extension keeps answering for
           // the picked wallet, connecting that OTHER wallet outright is a working way out.
           || kind == LoginScene.ErrorKind.SignWrongWallet;

    /// <summary>LOCAL PATCH (see PATCHES.md P17). Whether the popup is a plain notice: retrying
    /// cannot work, and there is nothing to switch AWAY from either — the wallet was refused
    /// before the announce, so no wallet was ever connected. One button, and it only closes.</summary>
    internal static bool RetryIsPointless(LoginScene.ErrorKind kind)
        => kind == LoginScene.ErrorKind.ConnectWalletUnsupported;

    /// <summary>
    /// PLACEHOLDER until the Figma's real 4 popup variants exist — uses UIManager's generic
    /// popups so a failure/cancellation is never silently invisible in the meantime, but title/
    /// message now come from LanguageManager's Message_Strings table when this kind has a mapped
    /// Message ID. Per the Figma, only the two Connect* kinds get a Switch-wallet button
    /// alongside Try again (both buttons on ShowPopupConfirm); Sign*/PostAuthFailed just get
    /// Try again (ShowPopupConfirm with no second button).
    /// </summary>
    private void HandleLoginError(LoginScene.ErrorKind kind, string message)
    {
        string title = kind.ToString();
        string popupMessage = message;

        var messageId = MessageIdFor(kind);
        if (messageId != null)
        {
            title = LanguageManager.Localized(LanguageManager.StringTableId.Message, $"{messageId}_TITLE", title);
            // UsesRuntimeMessage is what keeps a wallet-naming message from being replaced by the
            // catalogue's generic copy — the title always comes from the catalogue either way.
            // An EMPTY runtime message is not a message: the catalogue entry is the floor there,
            // or the popup would open with an empty body.
            if (!UsesRuntimeMessage(kind) || string.IsNullOrEmpty(popupMessage))
                popupMessage = LanguageManager.Localized(LanguageManager.StringTableId.Message, messageId, popupMessage);
        }
        else if (kind == LoginScene.ErrorKind.PostAuthFailed)
        {
            // PostAuthFailed covers several distinct failure reasons (see LoginScene.FailPostAuthStep's
            // call sites) with no single fixed Message ID of its own — message is already localized at
            // its source, this just replaces the raw "PostAuthFailed" enum-name title with real copy,
            // reusing the same generic title the other unmapped server-failure cases use.
            title = LanguageManager.Localized(LanguageManager.StringTableId.Message, "GENERIC_SERVER_FAILED_TITLE",
                "Something Went Wrong");
        }

        if (RetryIsPointless(kind))
        {
            // Deliberately no handler: SwitchWallet would toast "Wallet disconnected" and clear the
            // saved session for a wallet that was never connected. Closing lands on Idle, and the
            // blocked package is already forgotten, so tapping Connect brings the sheet back.
            UIManager.Instance.ShowPopupConfirm(popupMessage, title: title,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "CLOSE", "Close"),
                onConfirm: null);
        }
        else if (CanSwitchWallet(kind))
        {
            UIManager.Instance.ShowPopupConfirm(popupMessage, title: title,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
                onConfirm: _loginScene.Retry,
                confirmText2: LanguageManager.Localized(LanguageManager.StringTableId.LoginScene,
                    "SWITCH_WALLET_CONFIRM", "Switch wallet"), onConfirm2: _loginScene.SwitchWallet);
        }
        else
        {
            UIManager.Instance.ShowPopupConfirm(popupMessage, title: title,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
                onConfirm: _loginScene.Retry);
        }
    }

    private void HandleToast(string message, ToastMessage.ToastType type)
    {
        UIManager.Instance.ShowToast(message, type);
    }

    private void HandleLoginButtonClicked()
    {
        switch (_loginScene.CurrentStage)
        {
            case LoginScene.Stage.Idle:
                _loginScene.Connect();
                break;
            case LoginScene.Stage.ReadyToSign:
                _loginScene.StartSigning();
                break;
            case LoginScene.Stage.Approved:
                _loginScene.ContinueToNetwork();
                break;
        }
    }

    /// <summary>Tells LoginScene to drop back to Idle and disregard whatever connect call is still in flight (see LoginScene.CancelPending's own doc comment) — the wallet-adapter call itself can't be aborted, but its eventual result is now ignored instead of resurrecting this flow. HandleStageChanged reacts to the Idle stage change to hide the connect panel, so nothing needs doing here directly.</summary>
    private void HandleCancelClicked()
    {
        _loginScene?.CancelPending();
    }

    private void HandleSwitchClicked()
    {
        _loginScene.SwitchWallet();
    }

    private void HandleLoginFinished(bool success)
    {
        if (_loginButton != null) _loginButton.interactable = !success;
    }
}
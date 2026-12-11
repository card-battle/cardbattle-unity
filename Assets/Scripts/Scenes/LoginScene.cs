using System;
using System.Threading;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Solana.Unity.SDK;
using Solana.Unity.Wallet;
using UnityEngine;
using AGame.ContentPipeline;
using AGame.Core;

/// <summary>
/// Unified login-flow state machine, replacing LoginScene + LoginConnectView's split
/// ownership (wallet ceremony vs post-auth steps) with a single resumable machine that
/// matches the Figma "Login.ConnectWallet" / "Login.SignMessage" flow handed off
/// 2026-08-13 (Group 5.png): connect wallet -> selecting wallet -> ready to connect ->
/// waiting to connect -> [fail/cancel popup, both "Try again" -> waiting to connect] ->
/// sign message -> waiting to sign -> [backend-fail popup, "Try again" -> waiting to
/// sign] / [cancel popup, "Try again" -> sign message] -> approved -> connecting to
/// network (loading bar; Socket/Profile/Config/WalletAssets) -> Home. "Switch wallet" is
/// available both from the connect-stage popups and from the sign screens themselves
/// (not gated on an error), and always routes back through a fresh connect.
///
/// A returning user (a previously successful sign-in saved a session — see
/// GameManager.SaveSession) skips the entire wallet-connect/SIWS-sign ceremony: Start()
/// checks for a saved session as soon as the scene loads and, if found, jumps straight
/// from Idle to Approved (see ResumeFromAccessToken) without any tap — reusing the saved
/// backend JWT instead of redoing the ceremony — and immediately auto-continues into
/// ConnectingNetwork (ContinueToNetwork) to run the post-auth pipeline, same as a fresh
/// sign-in's HandleAuthenticated, rather than parking the user on a connect screen they
/// don't need. SIWS itself can never be skipped this way (the backend requires a fresh
/// nonce-signed message every time) — only the JWT it already produced is reused, and a
/// 401 during the resumed post-auth steps drops back to a fresh Idle sign-in same as any
/// other session doing so. A non-401 post-auth failure drops back to a real, tappable
/// Stage.Approved instead (see FailPostAuthStep) for a manual retry.
///
/// The rework cutover (wiring this script into LoginScene.unity in place of the old
/// LoginSceneOld/LoginConnectView split) is complete — both of those files are gone.
/// </summary>
public class LoginScene : BaseScene
{
    /// <summary>The "base" screen behind whatever popup/toast is currently showing.</summary>
    public enum Stage
    {
        // ORDERED, not appended (unlike ErrorKind below): LoginSceneUI compares
        // `stage >= Stage.ReadyToSign` ordinally to show the Switch-wallet button, so a new
        // pre-login stage belongs here at the top. Appending it would sort it after ReadyToSign
        // and surface that button during startup.
        LoadAddressable, // Startup Addressables wait — PanelLoadAsset's slider, before anything interactive.
        Idle, // Login screen — Connect wallet button.
        SelectingWallet, // Deciding which wallet, without opening anything: scanning, or reading the remembered one.
        ChoosingWallet, // Several wallets installed and none remembered — the wallet sheet (or, on the back road, Android's picker) is showing. Nothing is open yet.
        ReadyToConnect, // Brief auto pass-through: the wallet is decided and announced.
        ConnectingWallet, // Waiting on the wallet app's own Authorize/Reauthorize response (may resolve silently via MWA's own auth_token cache).
        ReadyToSign, // Wallet connected — "Sign message" screen showing the address.
        SigningMessage, // "Waiting to sign..."
        Approved, // Brief "Approved!" confirmation right after SignMessage succeeds.
        ConnectingNetwork, // Loading bar; post-auth steps (Socket/Profile/Config/WalletAssets/LoadHome) run here.
    }

    /// <summary>Which of the Figma's 4 wallet-ceremony popups (plus a generic post-auth one) to show.</summary>
    public enum ErrorKind
    {
        ConnectFailed,
        ConnectCancelled,
        SignFailed,
        SignCancelled,
        PostAuthFailed, // Socket/Profile/Config/WalletAssets/LoadHome — outside the Figma's scope, no dedicated popup design yet; UI can fall back to a generic alert.

        // LOCAL PATCH (see PATCHES.md P16). Its own kind ONLY so the popup keeps the runtime
        // message: that message names the wallet, and every catalog-mapped kind has its text
        // overwritten from MessageData. Otherwise it behaves exactly like ConnectFailed.
        ConnectWalletUnresponsive,

        // LOCAL PATCH (see PATCHES.md P17). Appended, never reordered — the values above are
        // logged and compared. Its popup answers instead of opening a wallet, so it is the one
        // Connect-phase kind for which "Try again" would be a lie.
        ConnectWalletUnsupported,

        // Appended, never reordered. Its own kind ONLY so the popup keeps the runtime message
        // (see ConnectWalletUnresponsive's note): a second wallet extension answered the
        // signature request, and the remedy named in that message is the whole point of it.
        // Otherwise it behaves exactly like SignFailed.
        SignWrongWallet,
    }

    // Post-auth resumable steps — same phases LoginScene.cs already used, just running
    // under Stage.ConnectingNetwork instead of behind their own scene/button. WalletAdapter
    // runs first (see StartWalletAdapterStep's own comment) so a wallet reconnect that isn't
    // actually silent (the SDK's wallet-side cache can go stale independent of the JWT) fails
    // fast, before Socket/Profile/Config/WalletAssets do any work that'd otherwise be wasted.
    // It's the odd one out: it only actually does anything for a JWT-resumed session — a
    // fresh sign-in already has Web3.Wallet set from StartConnecting's own
    // LoginWalletAdapter() call and skips straight through.
    private enum PostAuthStep
    {
        WalletAdapter,
        Socket,
        Profile,
        Config,
        WalletAssets,
        LoadHome
    }

    public event Action<Stage> OnStageChanged;

    /// <summary>0-1 download progress for Stage.LoadAddressable, driving PanelLoadAsset's slider.</summary>
    public event Action<float> OnAddressablePreloadProgress;

    /// <summary>Status line for a failed attempt — the between-retries message while attempts
    /// remain, then the terminal error once they're exhausted. isFinal marks the latter: at that
    /// point nothing further will be attempted and the player cannot continue.</summary>
    public event Action<string, bool> OnAddressablePreloadFailed;
    public event Action<string> OnStatusMessage;

    /// <summary>Pass-through of WalletConnect.OnWalletChooserSelected, for the "Connecting to Phantom..." style status text.</summary>
    public event Action<string> OnWalletChooserSelected;

    /// <summary>Fires once a wallet is connected, with the full (untruncated) address —
    /// LoginSceneUI truncates ("Abc...xyz") for the Sign message/Sign waiting screens' display.</summary>
    public event Action<string> OnWalletAddressChanged;

    /// <summary>Drives the 4 (+1) popup variants — kind decides title/copy and whether a Switch-wallet button applies (Connect* kinds only, per the Figma).</summary>
    public event Action<ErrorKind, string> OnLoginError;

    /// <summary>Toast copy + ToastType — fired on SwitchWallet() (the Figma's "Wallet disconnected.
    /// Please select another wallet."), on a successful wallet connect, and on a successful sign.</summary>
    public event Action<string, ToastMessage.ToastType> OnToast;

    /// <summary>Fires once, true, only after HomeScene has actually loaded.</summary>
    public event Action<bool> OnLoginFinished;

    private Stage _stage = Stage.LoadAddressable;
    public Stage CurrentStage => _stage;

    /// <summary>Set once by ResumeFromAccessToken and never cleared for the rest of this scene's
    /// lifetime — lets LoginSceneUI hide the connect screen while ConnectingNetwork runs only for
    /// this shortcut (which never showed a connect ceremony to begin with), without also hiding
    /// a fresh sign-in's own "Connecting..." status text through its post-auth pipeline.</summary>
    public bool WasResumedFromAccessToken { get; private set; }

    // Set right before firing OnWalletConnectError, so the shared handler can tell which
    // half of the ceremony an error/cancellation belongs to (WalletConnect fires one event
    // for both, per its own doc comment).
    private enum Phase
    {
        Connect,
        Sign
    }

    private Phase _phase = Phase.Connect;

    // The account from the most recent successful ConnectWalletForSignIn — cached so a
    // sign-only retry (ErrorKind.SignFailed) can call SignMessage() again directly without
    // re-running the wallet's connect approval.
    private Account _connectedAccount;

    // What "Try again" (OnLoginError's implicit retry action) should do next — set
    // alongside every OnLoginError so Retry() doesn't need its own kind-based switch.
    private Action _pendingRetry;

    // Bumped by SwitchWallet/CancelPending to invalidate whatever ConnectWalletForSignIn/
    // SignMessage call is currently in flight. WalletConnect has no CancellationToken support
    // and may be waiting on an external wallet app that can't be force-aborted, so this can't
    // stop that call — it only lets a pending attempt (see StartConnecting/StartSigningAsync,
    // which each capture the value as a true per-attempt *local* the moment they start, never
    // written back into a shared field — an earlier shared `_attemptGeneration` field here let
    // a second attempt's snapshot silently clobber the first's, defeating the whole check)
    // recognize a result that arrives after the user has since switched/cancelled away from the
    // attempt that requested it, and drop it instead of misapplying it to whatever the user has
    // moved on to.
    private int _generation;

    private PostAuthStep _resumePostAuthStep = PostAuthStep.WalletAdapter;

    // Carries the pick's raw answer in SystemWalletPicker's vocabulary — from our bottom sheet or
    // from Android's picker, one parser either way — or null when the login abandons the pick.
    // Every path that abandons the attempt MUST complete it, or the connect flow waits forever.
    private UniTaskCompletionSource<string> _walletPickTcs;

    // The in-app bottom sheet, registered by the login UI (P14). Null — no login UI on screen —
    // means the wallet question falls back to Android's own picker.
    private IWalletPickSheet _walletPickSheet;

    // Wallet display name for whichever is currently active — a fresh ceremony (set by
    // HandleWalletChooserSelected once OnWalletChooserSelected fires, which the pick step
    // always raises) or a resumed session (set by whichever ResumeFrom* tier ran). Threaded
    // into FetchAndCacheProfile, and persisted via GameManager.SaveSession the moment it's
    // learned (Stage.ReadyToConnect) rather than waiting for the whole ceremony to finish.
    private string _walletName;

    // Full (untruncated) wallet address for whichever is currently active — same dual
    // provenance as _walletName (a fresh ConnectWalletForSignIn, or a resumed session) —
    // persisted via GameManager.SaveSession the moment it's learned (Stage.ReadyToSign) so
    // ResumeFromAccessToken/ResumeFromSignMessage can re-fire OnWalletAddressChanged for
    // LoginSceneUI's _walletInfoText without waiting on the post-auth Profile step to
    // (re)populate GameManager.UserProfile.
    private string _walletAddress;

    private void Awake()
    {
        // OnWalletConnectError/OnAuthenticated are deliberately NOT subscribed here — each
        // connect/sign attempt subscribes its own generation-filtered closure for just its
        // own duration instead (see StartConnecting/StartSigningAsync's own comments).
        if (WalletConnect.HasInstance)
            WalletConnect.Instance.OnWalletChooserSelected += HandleWalletChooserSelected;
    }

    private void OnDestroy()
    {
        if (!WalletConnect.HasInstance) return;
        WalletConnect.Instance.OnWalletChooserSelected -= HandleWalletChooserSelected;
    }

    /// <summary>Resumes from whichever saved fields are actually complete — each tier requires
    /// exactly the fields the ceremony would have saved by the stage it resumes into: accessToken
    /// (Stage.Approved, see ResumeFromAccessToken) requires all 3 fields, since HandleAuthenticated
    /// only ever runs after both walletName and walletAddress were already saved earlier in the
    /// same successful ceremony; sign message (Stage.ReadyToSign, see ResumeFromSignMessage)
    /// requires the 2 wallet fields without a token. A wallet name with no address (a wallet was
    /// picked last session but connecting never finished) isn't its own resume tier — there's
    /// no live connect in flight to resume into, and Stage.ReadyToConnect has no interactive
    /// affordance of its own (see the Stage enum's doc comment) — so this, like any other
    /// partial/inconsistent save, falls through to no resume at all rather than parking the user
    /// on a screen that looks like it's still connecting when nothing is, leaving Stage.Idle's
    /// plain "Connect wallet" screen; a fresh connect from there re-runs the wallet pick and
    /// re-fires OnWalletChooserSelected for real once a wallet is decided again.
    ///
    /// In the Editor specifically, a saved accessToken/walletAddress pair only resumes if it
    /// still matches EditorLoginTestConfig's current values (see IsStaleEditorSession) — the
    /// config asset is shared/committed, so whichever token a teammate last pasted into it can
    /// differ from whatever this machine's PlayerPrefs saved on a previous run against an older
    /// token. Resuming with a mismatched token would silently authenticate as the wrong test
    /// account instead of the one the config now points at, so a mismatch clears the stale save
    /// and falls through to Stage.Idle for a fresh RunEditorBypass run instead.</summary>
    private void Start()
    {
        GameManager.Instance.ClearData();
        GameManager.Instance.SetState(GameManager.GameState.Login);

        // Kicked off here, not in BeginStartupFlow, so the download overlaps the intro animation
        // instead of following it — see RunStartupPreloadAsync's own doc comment.
        RunStartupPreloadAsync().Forget();
    }

    /// <summary>
    /// Ceiling for the Stage.LoadAddressable wait. PreloadAssetsAsync has its own internal stall
    /// timeouts (30s init + 15s size + 60s dependencies) which can stack past anything a player
    /// will sit through, so this caps the whole stage instead. Overrunning it is not fatal: the
    /// flow continues into Idle, and every later scene transition re-runs its own preload, which
    /// is the retry.
    /// </summary>
    private const int AddressablePreloadTimeoutSeconds = 60;

    /// <summary>Ceiling for pulling the startup String Tables into memory once their bytes are
    /// down — moved here from BootstrapScene along with the download itself. Short, because
    /// losing it only costs text pop-in: LocalizeStringEvent still resolves on demand, and every
    /// LanguageManager.Localized call site carries a hardcoded fallback.</summary>
    private const int StartupTablesPreloadTimeoutSeconds = 5;

    /// <summary>
    /// Waits between consecutive failed attempts — one entry per retry, so its length is also the
    /// retry count. Increasing, because the overwhelmingly likely cause is no connectivity and a
    /// tight loop there burns battery and radio for nothing; short overall, because the player is
    /// staring at a screen they cannot leave.
    /// </summary>
    private static readonly int[] RetryDelaysSeconds = { 1, 3, 5 };

    /// <summary>
    /// Gap between attempts once RetryDelaysSeconds is spent. The fast burst is tuned for a blip;
    /// past that the assumption is the network is genuinely down, so this backs off to a quiet
    /// poll. Cut short the moment the OS reports an interface again (see WaitForRetryAsync), so a
    /// player who reconnects doesn't wait out the remainder.
    /// </summary>
    private const int ReconnectPollSeconds = 10;

    // Completes only once the content is downloaded AND verified. A permanent failure leaves this
    // pending forever on purpose: BeginStartupFlowAsync's await parks on it, so there is no path
    // into the game on content that never arrived.
    private readonly UniTaskCompletionSource _startupPreload = new();
    private bool _startupPreloadDone;
    private bool _startupPreloadRunning;

    /// <summary>
    /// Downloads Constant.StartupPreloadLabel — every label the scene transitions use, so the
    /// rest of the session never waits on content again — verifies it, then pulls the startup
    /// String Tables into memory. Started from Start() rather than from BeginStartupFlow so it
    /// runs underneath the intro animation (BeginStartupFlow only fires once that animation
    /// completes, via LoginSceneUI.CallStart) instead of after it.
    ///
    /// Retries automatically on RetryDelaysSeconds. Once that burst is spent it reports the
    /// terminal error — the player is told to check their connection and restart, and is held
    /// here with no manual retry and no way on, because the flow may not continue on missing
    /// content. It does keep retrying quietly on ReconnectPollSeconds underneath that message,
    /// short-circuited by the OS reporting an interface again, so an outage that ends on its own
    /// resolves without a force-quit. That recovery is deliberately unadvertised: promising it in
    /// the UI would undercut the instruction to restart, which is still the right advice when the
    /// connection does not come back.
    ///
    /// Nothing already downloaded is thrown away between attempts. Every Addressables group sets
    /// UseAssetBundleCache, so a completed bundle stays on disk, and GetDownloadSizeAsync (which
    /// gates PreloadAssetsAsync's own work) only counts what is still missing — so each retry
    /// fetches just the bundles that failed, never the whole set again.
    ///
    /// The String Table load is the one part that stays non-fatal — its bytes are already down by
    /// then, LocalizeStringEvent still resolves on demand, and every LanguageManager.Localized
    /// call site carries a hardcoded fallback, so blocking the player over text that renders
    /// acceptably anyway would be the wrong trade.
    /// </summary>
    private async UniTaskVoid RunStartupPreloadAsync()
    {
        if (_startupPreloadRunning || _startupPreloadDone) return;
        _startupPreloadRunning = true;

        bool reportedTerminal = false;

        // This loop only ends on success, so it needs an exit for teardown: without one, a scene
        // destroyed mid-wait (Play Mode stopped, app quit) leaves it calling PreloadAssetsAsync —
        // an instance method on a destroyed MonoBehaviour — forever.
        var cancelOnDestroy = this.GetCancellationTokenOnDestroy();

        for (int attempt = 0; !cancelOnDestroy.IsCancellationRequested; attempt++)
        {
            string failure = null;
            try
            {
                bool ok = await PreloadAssetsAsync(Constant.StartupPreloadLabel, reportProgress: false,
                        onProgressValue: p => OnAddressablePreloadProgress?.Invoke(p))
                    .Timeout(TimeSpan.FromSeconds(AddressablePreloadTimeoutSeconds), DelayType.Realtime);

                if (!ok) failure = "preload reported failure";
                else if (!await IsStartupContentPresentAsync()) failure = "content still missing after download";
            }
            catch (Exception e)
            {
                failure = e.Message;
            }

            if (failure == null)
            {
                await PreloadStartupTablesAsync();

                // Constant.StartupPreloadLabel includes "Audio", so every Addressables bundle a
                // SoundManager clip lives in is now guaranteed downloaded and cached locally —
                // retry anything SoundManager's own eager Load() (fired from BootstrapScene.Boot,
                // deliberately not awaited, well before this preload even starts) couldn't get on
                // its first, unretried attempt. Not awaited: nothing here needs the pool warm to
                // let the player proceed, and PlaySFX/PlayBGM's own lazy per-key retry (see
                // SoundManager) still covers anything this misses.
                if (SoundManager.HasInstance) SoundManager.Instance.RetryFailedClips().Forget();

                _startupPreloadDone = true;
                _startupPreloadRunning = false;
                _startupPreload.TrySetResult();
                return;
            }

            bool burstSpent = attempt >= RetryDelaysSeconds.Length;
            GameLog.LogError($"[LoginScene] Startup content attempt {attempt + 1} failed: {failure}");

            int delay;
            if (!burstSpent)
            {
                delay = RetryDelaysSeconds[attempt];
                OnAddressablePreloadFailed?.Invoke(LanguageManager.Localized(
                    LanguageManager.StringTableId.Message, "CONTENT_LOAD_RETRYING",
                    $"Download failed. Retrying... ({attempt + 1}/{RetryDelaysSeconds.Length})",
                    (attempt + 1).ToString(), RetryDelaysSeconds.Length.ToString()), false);
            }
            else
            {
                delay = ReconnectPollSeconds;

                // Reported once, then left alone. The player is told the truth — this needs their
                // connection back — and is held here with no way on, exactly as specified. The
                // quiet retrying underneath is not advertised, because from here it is only ever
                // good news: if the network returns the game simply carries on, instead of
                // demanding a force-quit for an outage that already ended.
                if (!reportedTerminal)
                {
                    reportedTerminal = true;
                    OnAddressablePreloadFailed?.Invoke(LanguageManager.Localized(
                        LanguageManager.StringTableId.Message, "CONTENT_LOAD_FAILED",
                        "Please check your internet connection and restart the game."), true);
                }
            }

            try
            {
                await WaitForRetryAsync(delay, cancelOnDestroy);
            }
            catch (OperationCanceledException)
            {
                return; // scene torn down mid-wait
            }
        }

        _startupPreloadRunning = false;
    }

    /// <summary>
    /// Waits between attempts, returning early if the OS starts reporting a network interface
    /// when it previously reported none — that transition is the one strong signal available that
    /// a retry is now worth making (airplane mode off, Wi-Fi reconnected).
    ///
    /// It is only a hint, not a guarantee: Application.internetReachability reports whether an
    /// interface exists, not whether anything is reachable through it, so a captive portal or
    /// dead DNS still reads Reachable and no transition ever fires. That is exactly why the wait
    /// still expires on its own rather than blocking on connectivity — the poll is the floor, the
    /// transition is the fast path.
    /// </summary>
    private async UniTask WaitForRetryAsync(int seconds, CancellationToken cancellationToken)
    {
        bool startedOffline = Application.internetReachability == NetworkReachability.NotReachable;
        float endAt = Time.realtimeSinceStartup + seconds;

        while (Time.realtimeSinceStartup < endAt)
        {
            if (startedOffline && Application.internetReachability != NetworkReachability.NotReachable)
            {
                GameLog.Log("[LoginScene] Network interface came back — retrying startup content now.");
                return;
            }

            await UniTask.Delay(TimeSpan.FromMilliseconds(250), DelayType.Realtime,
                PlayerLoopTiming.Update, cancellationToken);
        }
    }

    /// <summary>
    /// Verification step: asks Addressables how much of Constant.StartupPreloadLabel is still
    /// missing and requires the answer to be zero. PreloadAssetsAsync returning true only says
    /// its own calls didn't fault; this confirms the bytes are actually on disk before the player
    /// is let through. Treats a failed query as "not verified" rather than assuming the best.
    ///
    /// Skipped entirely on WebGL: Addressables.GetDownloadSizeAsync is a long-standing, unfixed
    /// Unity bug there (reported since 2022.2.8, still present in 6000.3.17f1) — it keeps
    /// reporting the full size as still-needed even after every bundle is verifiably sitting in
    /// the browser's IndexedDB cache (confirmed 2026-09-15 via UnityCache's own "successfully
    /// downloaded and stored in the browser cache" logs for every StartupPreloadLabel bundle,
    /// while this check still returned non-zero). There is no known workaround — Unity staff
    /// acknowledged the caching behavior without fixing it. So on WebGL this trusts
    /// PreloadAssetsAsync's own result instead, same as the !AGAME_ADDRESSABLES fallback below.
    /// Scoped to actual player builds (!UNITY_EDITOR): the Editor has a working Caching backend
    /// even while the build target is WebGL, so there the real check still runs rather than
    /// silently reporting success — matching every other UNITY_WEBGL carve-out in the codebase.
    /// </summary>
    private async UniTask<bool> IsStartupContentPresentAsync()
    {
#if (UNITY_WEBGL && !UNITY_EDITOR) || !AGAME_ADDRESSABLES
        await UniTask.CompletedTask;
        return true;
#else
        if (!AddressableManager.HasInstance) return false;

        try
        {
            return await AddressableManager.Instance.GetDownloadSizeAsync(Constant.StartupPreloadLabel) <= 0;
        }
        catch (Exception e)
        {
            GameLog.LogError($"[LoginScene] Could not verify startup content: {e.Message}");
            return false;
        }
#endif
    }

    /// <summary>Pulls the startup String Tables into memory once their bytes are down. Non-fatal
    /// by design — see RunStartupPreloadAsync's own doc comment.</summary>
    private async UniTask PreloadStartupTablesAsync()
    {
        if (!LanguageManager.HasInstance) return;

        try
        {
            // LanguageManager.Awake reaches for the Locales bundle before any of this ran, and
            // that bundle is Remote — so on an offline launch its initialization has already
            // failed by now, and Localization caches the failed operation. Give it a second go
            // now that the content is verified on disk, or the whole session stays on hardcoded
            // fallbacks despite the download having succeeded.
            await LanguageManager.Instance.EnsureInitializedAsync()
                .Timeout(TimeSpan.FromSeconds(StartupTablesPreloadTimeoutSeconds), DelayType.Realtime);

            await LanguageManager.Instance.PreloadStartupTablesAsync()
                .Timeout(TimeSpan.FromSeconds(StartupTablesPreloadTimeoutSeconds), DelayType.Realtime);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[LoginScene] Failed to preload startup tables, continuing: {e.Message}");
        }
    }

    /// <summary>
    /// Entry point for the login flow, called by LoginSceneUI.CallStart once the intro animation
    /// finishes. Waits out whatever of RunStartupPreloadAsync is still outstanding — showing
    /// Stage.LoadAddressable and PanelLoadAsset only if it hasn't already finished under the
    /// animation — then hands off to HandleSavedSession, so a resumed session's post-auth
    /// pipeline can't start racing while content is still downloading.
    ///
    /// The await below is deliberately unbounded: _startupPreload completes only on success, so a
    /// failed preload parks here on PanelLoadAsset's terminal message instead of falling through
    /// to Idle. There is no path past this point on missing content.
    ///
    /// Note that Stage.LoadAddressable does not use UIManager's shared loading overlay
    /// (PanelLoadAsset is its own UI), and UIManager only polls reachability while that overlay is
    /// up — so no NETWORK_LOST popup fires during this stage. There is no manual retry either:
    /// RunStartupPreloadAsync's own automatic retrying is the only recovery here.
    /// </summary>
    public void BeginStartupFlow()
    {
        BeginStartupFlowAsync().Forget();
    }

    private async UniTaskVoid BeginStartupFlowAsync()
    {
        // Already finished under the intro animation (the common case, and always so on a warm
        // cache) — skip the stage rather than flashing the panel up for a frame every launch.
        if (!_startupPreloadDone)
        {
            SetStage(Stage.LoadAddressable);
            await _startupPreload.Task;
        }

        SetStage(Stage.Idle);
        HandleSavedSession();
    }

    public void HandleSavedSession()
    {
        GameManager.Instance.TryGetSavedSession(out var savedToken, out var savedWalletName,
            out var savedWalletAddress);

        GameLog.Log($"[LoginScene] HandleSavedSession: savedToken={savedToken} " +
                    $"savedWalletName={savedWalletName} savedWalletAddress={savedWalletAddress}");

        bool hasToken = !string.IsNullOrEmpty(savedToken);
        bool hasAddress = !string.IsNullOrEmpty(savedWalletAddress);
        bool hasName = !string.IsNullOrEmpty(savedWalletName);

        if (hasToken && hasAddress && hasName)
        {
#if UNITY_EDITOR
            if (IsStaleEditorSession(savedToken, savedWalletAddress))
            {
                GameLog.LogWarning(
                    "[LoginScene] Saved session doesn't match EditorLoginTestConfig's current Access Token/Wallet Address — starting fresh instead of resuming.");
                GameManager.Instance.ClearSavedSession();
                return;
            }
#endif
            ResumeFromAccessToken(savedToken, savedWalletName, savedWalletAddress);
        }
        else if (hasAddress && hasName)
        {
            ResumeFromSignMessage(savedWalletName, savedWalletAddress);
        }
    }

#if UNITY_EDITOR
    /// <summary>True if EditorLoginTestConfig is assigned and its current AccessToken/
    /// WalletAddress differ from what was saved — WalletAddress falls back to the same
    /// "Editor Test Wallet" placeholder RunEditorBypass itself saves when the config's own
    /// field is left blank, so a config with no WalletAddress filled in doesn't spuriously
    /// count as a mismatch against a placeholder-address save.</summary>
    private static bool IsStaleEditorSession(string savedToken, string savedWalletAddress)
    {
        var editorLoginTestConfig = GameManager.Instance.EditorLoginTestConfig;
        if (editorLoginTestConfig == null) return false;

        string expectedWalletAddress = string.IsNullOrEmpty(editorLoginTestConfig.WalletAddress)
            ? "Editor Test Wallet"
            : editorLoginTestConfig.WalletAddress;

        return savedToken != editorLoginTestConfig.AccessToken
            || savedWalletAddress != expectedWalletAddress;
    }
#endif

    /// <summary>Wipes all locally-persisted PlayerPrefs data. Not run automatically — see LoginScene.ClearData's own doc comment.</summary>
    public void ClearData()
    {
        SaveManager.DeleteAll();
        GameLog.Log("[LoginScene] Cleared all PlayerPrefs.");
    }

    // ---------------- Idle -> Connect wallet ----------------

    /// <summary>Called by the "Connect wallet" button on the login screen. Only reachable
    /// while Stage.Idle, which itself is only reached when Start() found no saved session (see
    /// its own doc comment) — so this always means a genuinely fresh wallet ceremony.</summary>
    public void Connect()
    {
        // The only entry point allowed to run the one-time Phantom upgrade: it is a genuine tap
        // on "Connect wallet", so the second Connect prompt the upgrade may show is something the
        // user asked for. No resume path may pass true here (see StartConnecting's own comment).
        StartConnecting(allowPhantomUpgrade: true).Forget();
    }

    /// <summary>Strongest resume tier: a saved access token means a full sign-in already
    /// completed last session. Bypasses the wallet-connect/sign ceremony entirely — SIWS
    /// itself can never be skipped (the backend requires a fresh nonce-signed message every
    /// time), but the backend JWT it produced can be reused, so this only bypasses the
    /// wallet-approval UI, not re-authentication with the server. Mirrors what
    /// WalletConnect.SignMessage normally does (SetAuthToken) right before firing OnAuthenticated.
    /// Same as a fresh sign-in's HandleAuthenticated, this flashes Approved and immediately
    /// auto-continues into ContinueToNetwork rather than waiting for a tap on the Login button —
    /// a returning user shouldn't see the connect screen at all. A post-auth failure still drops
    /// back to a real, tappable Stage.Approved (see FailPostAuthStep) for a manual retry.</summary>
    private void ResumeFromAccessToken(string accessToken, string walletName, string walletAddress)
    {
        WasResumedFromAccessToken = true;
        _walletName = walletName;
        GameManager.Instance.SetAccessToken(accessToken);
        NetworkManager.Instance.SetAuthToken(accessToken);
        OnWalletChooserSelected?.Invoke(walletName);
        OnWalletAddressChanged?.Invoke(walletAddress);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WELCOME_BACK", "Welcome back!"));

        SetStage(Stage.Approved);
        ContinueToNetwork();
    }

    /// <summary>Middle resume tier: the wallet connected successfully last session (we know its
    /// address) but sign-in never completed — shows the Sign message screen with that address
    /// immediately instead of making the user redo "Connect wallet". There's no live Account
    /// object to actually sign with (that's never persisted — only its public address is), so
    /// tapping "Sign Message" here still falls back to a fresh StartConnecting() via
    /// StartSigningAsync's existing null-_connectedAccount guard; this tier only spares the
    /// user the connect step's screen, not the connect step itself.</summary>
    private void ResumeFromSignMessage(string walletName, string walletAddress)
    {
        _walletName = walletName;
        _walletAddress = walletAddress;
        OnWalletChooserSelected?.Invoke(walletName);
        OnWalletAddressChanged?.Invoke(walletAddress);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WELCOME_BACK_SIGN_IN", "Welcome back! Sign in to continue."));

        SetStage(Stage.ReadyToSign);
    }

    /// <summary>Called by the Login button while Stage.Approved is showing — reachable both via
    /// ResumeFromAccessToken's returning-user shortcut (fresh resume, _resumePostAuthStep is
    /// still its default Socket) and via FailPostAuthStep reverting here after a post-auth
    /// failure (_resumePostAuthStep is whichever step actually failed) — advances into
    /// Stage.ConnectingNetwork and resumes the post-auth pipeline from _resumePostAuthStep
    /// rather than hardcoding Socket, so tapping this button behaves the same as the error
    /// popup's own "Try again" instead of silently discarding already-completed steps.</summary>
    public void ContinueToNetwork()
    {
        SetStage(Stage.ConnectingNetwork);
        RunPostAuthStep(_resumePostAuthStep);
    }

    /// <summary>Step 1+2 of the sequential flow: work out WHICH wallet and WHICH protocol,
    /// without opening anything. Returns null when the user backed out — the caller must then
    /// open no wallet at all. See PATCHES.md, "P12".</summary>
    private async UniTask<MobileWalletRoute?> DecideWalletRouteAsync()
    {
#if UNITY_WEBGL
        // None of this preflight applies in a browser: there is no Android installed-app scan, no
        // system wallet-picker sheet, and no MWA/deeplink routing to choose between — the SDK's
        // WebGL wallet adapter always bridges into the page's injected extension (Phantom/Solflare/
        // Backpack) regardless of the route value it's handed. Skip straight to the one route the
        // WebGL adapter actually looks at.
        GameLog.Log($"{WalletLog.Pick} skipped on WebGL — no Android wallet-picker in a browser; " +
                    "route=Auto (SDK ignores the value on this platform anyway).");
        await UniTask.CompletedTask;
        return MobileWalletRoute.Auto;
#else
        // A live deeplink session already answers "which wallet", and asking again would cost a
        // tap the returning user should never spend. Any wallet's session counts, not just Phantom's.
        if (WalletConnect.HasAnyDeepLinkSession())
        {
            var resumeRoute = ResolveRoute();
            GameLog.Log($"{WalletLog.Pick} not asked — a deeplink session already exists; " +
                        $"route={resumeRoute}");
            return resumeRoute;
        }

        var plan = WalletConnect.PlanWalletPick(out var installed);
        var package = plan.Package;

        if (plan.Action == WalletPickAction.NoWallet)
        {
            // Fail-soft, and the ONLY path that can still reach an OS dialog: with nothing to
            // target we hand the association intent to Android and let it resolve.
            GameLog.LogWarning($"{WalletLog.Pick} no wallet to target — falling back to an " +
                               "untargeted Mobile Wallet Adapter association.");
            return MobileWalletRoute.Auto;
        }

        if (plan.Action == WalletPickAction.AskUser)
        {
            var pick = await AskWhichWalletAsync(installed);
            var outcome = SystemWalletPicker.OutcomeFor(pick.Status);
            GameLog.Log($"{WalletLog.Pick} answered {pick} → {outcome}");

            if (outcome == SystemWalletPickOutcome.NothingOpened)
            {
                GameLog.Log($"{WalletLog.Pick} cancelled by the user — no wallet was opened.");
                return null;
            }

            if (outcome == SystemWalletPickOutcome.UntargetedFallback)
            {
                // No system picker (or an unreadable answer). Android resolves the association
                // itself: the wallet still opens once, but this session gets no Phantom deeplink
                // session, so a later transaction costs two taps instead of one.
                GameLog.LogWarning($"{WalletLog.Pick} FALLBACK — neither our sheet nor the " +
                                   "system activity picker gave a usable answer, so the Mobile " +
                                   "Wallet Adapter association goes out UNTARGETED and Android " +
                                   "shows its own sheet. The wallet still opens once; this " +
                                   "session gets no Phantom deeplink session, so a transaction " +
                                   "costs 2 taps.");
                SetStage(Stage.SelectingWallet); // no wallet was chosen, so "Choose a wallet" is a lie
                return MobileWalletRoute.Auto;
            }

            package = pick.Package;
            GameLog.Log($"{WalletLog.Pick} chosen={package} why=system-picker");

            // The picker is built by Settings, which sees every package; this app only sees what
            // its <queries> element allows. A wallet in one list but not the other means the
            // targeted intent may not resolve, so say so before it silently falls back.
            if (!MwaInstalledWallets.Contains(installed, package))
            {
                GameLog.LogWarning($"{WalletLog.Pick} the system picker offered {package}, which " +
                                   "this app's own scan did not list — the targeted intent may " +
                                   "not resolve it.");
            }
        }
        else
        {
            GameLog.Log($"{WalletLog.Pick} chosen={package} why=" +
                        (plan.Action == WalletPickAction.UseRemembered ? "remembered" : "only-one"));
        }

        // LOCAL PATCH (see PATCHES.md P17). Blocked HERE, before the announce: announcing would
        // remember a wallet the next login re-targets, and opening it can only end in the 10s
        // fail-fast. Delete this block the day the wallet answers a connect.
        if (WalletConnect.IsConnectUnsupported(package))
        {
            var blockedName = WalletConnect.DisplayNameFor(package);
            GameLog.LogWarning($"{WalletLog.Route} package={package} BLOCKED — {blockedName} " +
                               "answers no connect protocol on Android (Mobile Wallet Adapter, " +
                               "its own deeplink and WalletConnect all measured silent), so " +
                               "nothing is announced and nothing is opened.");
            WalletConnect.ForgetBlockedWallet(package);
            SetStage(Stage.Idle);
            OnLoginError?.Invoke(ErrorKind.ConnectWalletUnsupported,
                WalletConnect.UnsupportedWalletMessage(blockedName));
            return null;
        }

        // Announced before anything opens: this is what remembers the package for the targeted
        // intent, records the identity, and moves the UI off Stage.SelectingWallet.
        WalletConnect.Instance.AnnounceChosenWallet(package);

        var route = WalletConnect.RouteForPickedWallet(package);
        GameLog.Log($"{WalletLog.Route} package={package} → route={route} " +
                    $"protocol={DescribeProtocol(route)}");
        return route;
#endif
    }

    // Names the protocol in the log by ROUTE, so a wallet added later cannot silently be
    // described as "Mobile Wallet Adapter" while it actually went out over its own deeplink.
    private static string DescribeProtocol(MobileWalletRoute route) => route switch
    {
        MobileWalletRoute.PhantomDeepLink => "Phantom deeplink",
        MobileWalletRoute.BackpackDeepLink => "Backpack deeplink",
        _ => "Mobile Wallet Adapter (targeted intent)"
    };

    /// <summary>Registered by the login UI's sheet view (see LoginWalletSheetView). One sheet at
    /// a time; a later registration replaces an earlier one.</summary>
    public void RegisterWalletPickSheet(IWalletPickSheet sheet) => _walletPickSheet = sheet;

    /// <summary>Asks WHICH wallet — our own bottom sheet when it is on screen, Android's picker
    /// when it is not (P14). Both answer with a package and open nothing.</summary>
    private async UniTask<SystemWalletPick> AskWhichWalletAsync(IReadOnlyList<InstalledWallet> installed)
    {
        var hasSheet = _walletPickSheet != null;
        var shown = ShowWalletSheet(installed);
        var source = WalletPickSourceChoice.Decide(hasSheet, shown);
        var why = WalletPickSourceChoice.Explain(hasSheet, shown);
        GameLog.Log($"{WalletLog.Pick} asking via {source} — {why}; {installed.Count} wallet(s).");

        if (source == WalletPickSource.SystemPicker)
        {
            if (hasSheet)
                GameLog.LogWarning($"{WalletLog.Pick} BACK ROAD — {why}, so the question goes to " +
                                   "Android's own activity picker (P13). The pick still opens " +
                                   "exactly one wallet; only the look is the vendor's.");
            return await AskSystemPickerAsync(installed.Count);
        }

        try
        {
            return SystemWalletPicker.ParseResult(await _walletPickTcs.Task);
        }
        finally
        {
            _walletPickSheet.Hide();
            _walletPickTcs = null;
        }
    }

    /// <summary>Puts the sheet on screen. The pending answer is created FIRST, because the sheet
    /// answers by calling back. False means the caller must fall back rather than wait.</summary>
    private bool ShowWalletSheet(IReadOnlyList<InstalledWallet> installed)
    {
        if (_walletPickSheet == null) return false;

        _walletPickTcs = new UniTaskCompletionSource<string>();
        SetStage(Stage.ChoosingWallet);
        ReportStatus("Choose a wallet to connect with...");

        if (_walletPickSheet.TryShow(installed)) return true;

        _walletPickTcs = null; // nobody is awaiting it; the system picker makes its own
        return false;
    }

    /// <summary>The sheet's answer: the package the user tapped. Nothing has opened yet, so this
    /// is the first moment a wallet is committed to.</summary>
    public void ChooseWallet(string walletPackage)
    {
        if (_walletPickTcs == null)
        {
            GameLog.LogWarning($"{WalletLog.Pick} ChooseWallet({walletPackage}) arrived with no " +
                               "pick in flight — ignored.");
            return;
        }

        _walletPickTcs.TrySetResult(SystemWalletPicker.PickedAnswer(walletPackage));
    }

    /// <summary>The sheet's dim tap or Back. Drops to Idle with no wallet opened and nothing
    /// forgotten — nothing has happened yet.</summary>
    public void CancelWalletPick()
    {
        if (_walletPickTcs == null)
        {
            GameLog.LogWarning($"{WalletLog.Pick} CancelWalletPick arrived with no pick in " +
                               "flight — ignored.");
            return;
        }

        _walletPickTcs.TrySetResult(SystemWalletPicker.CancelledAnswer);
        SetStage(Stage.Idle);
    }

    /// <summary>Shows Android's OWN picker and waits for its answer. Opens no wallet whatever the
    /// answer is: ACTION_PICK_ACTIVITY reports a ComponentName instead of launching. See
    /// PATCHES.md, "P13".</summary>
    private async UniTask<SystemWalletPick> AskSystemPickerAsync(int walletCount)
    {
        _walletPickTcs = new UniTaskCompletionSource<string>();
        SetStage(Stage.ChoosingWallet);
        ReportStatus("Choose a wallet to connect with...");
        GameLog.Log($"{WalletLog.Pick} asking Android's own activity picker — {walletCount} " +
                    "wallet(s) can answer the association intent.");

        // Subscribed BEFORE the picker is started, so the resume that carries the answer cannot
        // land before anyone is listening. Both signals, because a translucent picker can take
        // focus without pausing the player; a spurious one reads "pending" and is ignored.
        AppPauseBridge.Ensure();
        void OnPauseChanged(bool paused) { if (!paused) DrainSystemWalletPick(); }
        void OnFocusChanged(bool focused) { if (focused) DrainSystemWalletPick(); }
        AppPauseBridge.PauseChanged += OnPauseChanged;
        Application.focusChanged += OnFocusChanged;

        try
        {
            // The caller's UntargetedFallback branch owns the stage and the log for this.
            if (!SystemWalletPicker.Launch())
                return new SystemWalletPick(SystemWalletPickStatus.Unavailable);

            return SystemWalletPicker.ParseResult(await _walletPickTcs.Task);
        }
        finally
        {
            AppPauseBridge.PauseChanged -= OnPauseChanged;
            Application.focusChanged -= OnFocusChanged;
            _walletPickTcs = null;
        }
    }

    /// <summary>Reads the picker's answer now that the app is back in front. There is no timer and
    /// no poll: WalletPickActivity records the answer in onActivityResult, which Android runs
    /// before this app can be resumed, so the answer is always already there.</summary>
    private void DrainSystemWalletPick()
    {
        if (_walletPickTcs == null) return;

        var raw = SystemWalletPicker.ReadRawResult();
        if (SystemWalletPicker.IsPending(raw)) return; // the picker is still up — nothing to do

        _walletPickTcs.TrySetResult(raw);
    }

    /// <summary>Called directly by Connect()/a Connect-error popup's "Try again" (stops at
    /// ReadyToSign so the user can review the connected address before signing, per the Figma
    /// flow), and awaited by StartSigningAsync's own no-live-account fallback (a resumed
    /// ReadyToSign session reconnecting in the background) — that caller checks
    /// _connectedAccount itself afterward to tell whether this actually succeeded, rather than
    /// this method needing to know anything about what happens next.</summary>
    /// <param name="allowPhantomUpgrade">Whether the one-time Phantom-deeplink upgrade may run
    /// after a successful Mobile Wallet Adapter connect (see the ★ block below). True only from
    /// the connect ceremony: it costs an extra Connect prompt, so no resume path may spend it.</param>
    private async UniTask StartConnecting(bool allowPhantomUpgrade = false)
    {
        int myGeneration = _generation;
        _phase = Phase.Connect;
        SetStage(Stage.SelectingWallet);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "CONNECTING_WALLET_STATUS", "Connecting wallet..."));
        UIManager.Instance.HideToast();

#if UNITY_EDITOR
        RunEditorBypass();
#else
        if (!WalletConnect.HasInstance)
        {
            GameLog.LogError("[LoginScene] No WalletConnect instance in the scene.");
            return;
        }

        // Which wallet, and which protocol — decided first, opening nothing. A null answer
        // means the user backed out of the picker, so no wallet may be opened at all.
        var decidedRoute = await DecideWalletRouteAsync();
        if (myGeneration != _generation) return; // stale — user switched/cancelled meanwhile
        if (decidedRoute == null)
        {
            SetStage(Stage.Idle);
            return;
        }

        // Subscribed for just this attempt (not persistently in Awake) so the staleness check
        // closes over this call's own myGeneration local — a shared field here would let a
        // later attempt's snapshot overwrite this one's before this one's event fires.
        void OnError(Exception e) { if (myGeneration == _generation) HandleWalletConnectError(e); }
        WalletConnect.Instance.OnWalletConnectError += OnError;
        Account account;
        try
        {
            account = await WalletConnect.Instance.ConnectWalletForSignIn(decidedRoute.Value);
        }
        finally
        {
            WalletConnect.Instance.OnWalletConnectError -= OnError;
        }
        if (myGeneration != _generation) return; // stale — user switched/cancelled meanwhile
        if (account == null) return; // HandleWalletConnectError already fired the popup.

        // ★ ONE-TIME PHANTOM UPGRADE. Spend one extra Connect now for a Phantom deeplink session,
        // because Phantom has no silent reauthorize and would otherwise re-prompt forever. Guarded
        // four ways (connect ceremony, Phantom, no session yet, not WebGL) and fail-soft. PATCHES.md #7/#13/#26.
        bool isPhantom = WalletConnect.Instance.IsConnectedWalletPhantom();
        bool hasDeepLinkSession = WalletConnect.HasPhantomDeepLinkSession();
#if UNITY_WEBGL
        // Fourth guard, WebGL-only: deeplinks (and the wallet_uri_base/package-cache identity
        // signals IsConnectedWalletPhantom relies on) are an Android/iOS-only concept —
        // SolanaWalletAdapter's WebGL branch ignores the `route` param entirely and always
        // reconnects via the browser extension regardless of what's passed, so this "upgrade"
        // would at best do nothing and at worst pop a confusing second wallet prompt right after
        // a successful connect (e.g. if isPhantom is stale-true from a package-cache PlayerPrefs
        // value left over from testing a mobile build in the same browser profile).
        bool willUpgrade = false;
#else
        bool willUpgrade = allowPhantomUpgrade && isPhantom && !hasDeepLinkSession;
#endif
        GameLog.Log($"[PhantomRoute] upgrade {(willUpgrade ? "RUNS" : "SKIPPED")} — " +
                    $"allowPhantomUpgrade={allowPhantomUpgrade} isPhantom={isPhantom} " +
                    $"hasDeepLinkSession={hasDeepLinkSession}");
        if (willUpgrade)
        {
            ReportStatus("Setting up your wallet...");
            var upgradedAccount = await WalletConnect.Instance.TryUpgradeToPhantomDeepLink();
            if (myGeneration != _generation) return; // stale — user switched/cancelled meanwhile
            // Prefer the deeplink account when the upgrade took: Web3.WalletBase is the deeplink
            // wallet now, and the user could have approved a different account inside Phantom
            // than the one MWA authorized.
            if (upgradedAccount != null) account = upgradedAccount;
        }

        _connectedAccount = account;
        _walletAddress = account.PublicKey.ToString();
        GameManager.Instance.SaveSession(walletAddress: _walletAddress);
#if UNITY_WEBGL
        // WebGL skips the wallet-picker step entirely (see DecideWalletRouteAsync's own comment),
        // so HandleWalletChooserSelected/AnnounceChosenWallet — the only other place walletName is
        // saved — never runs here. Without this, PrefSavedWalletName is never written on WebGL and
        // HandleSavedSession's resume checks (which all require hasName) can never succeed.
        _walletName = SolanaWalletAdapterWebGL.CurrentWalletName ?? WalletConnect.UnknownWalletName;
        GameManager.Instance.SaveSession(walletName: _walletName);
#endif
        OnWalletAddressChanged?.Invoke(_walletAddress);
        SetStage(Stage.ReadyToSign);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WALLET_CONNECTED_SIGN_PROMPT", "Wallet connected. Sign the message to continue..."));
        OnToast?.Invoke(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WALLET_CONNECTED_SUCCESS", "Wallet connected successfully."), ToastMessage.ToastType.Success);
#endif
    }

    // ---------------- Sign message ----------------

    /// <summary>Called by the "Sign message" button on the Sign message screen.</summary>
    public void StartSigning()
    {
        StartSigningAsync().Forget();
    }

    private async UniTaskVoid StartSigningAsync()
    {
        int myGeneration = _generation;

        if (_connectedAccount == null)
        {
            // A resumed ReadyToSign session (ResumeFromSignMessage) has no live Account to
            // sign with — reconnect first, before touching this method's own phase/stage/status
            // at all (StartConnecting sets its own Phase.Connect/stage for the reconnect's
            // duration, so a failure there is correctly reported as a connect error, not a sign
            // error, and handles/reports that failure itself via HandleWalletConnectError).
            // _connectedAccount stays null if that happened, or if the user switched/cancelled
            // meanwhile (myGeneration below still catches the latter).
            GameLog.LogError("[LoginScene] StartSigning called with no connected account — reconnecting first.");
            // No allowPhantomUpgrade here, even though this path does open the wallet: it is a
            // resume-reconnect, and only the connect ceremony itself may spend the extra Connect
            // prompt the upgrade costs.
            await StartConnecting();
            if (myGeneration != _generation) return; // stale — user switched/cancelled meanwhile
            if (_connectedAccount == null) return; // StartConnecting's own error handling already fired.
        }

        _phase = Phase.Sign;
        SetStage(Stage.SigningMessage);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WAITING_FOR_SIGNATURE", "Waiting for signature..."));
        UIManager.Instance.HideToast();

        // Same per-attempt local-closure pattern as StartConnecting (see its own comment) —
        // both events this call can terminate through are guarded by this attempt's own
        // myGeneration, not a shared field a later attempt could clobber.
        void OnError(Exception e)
        {
            if (myGeneration == _generation) HandleWalletConnectError(e);
        }

        void OnSuccess(string accessToken)
        {
            GameLog.Log(
                $"[LoginScene] SignMessage succeeded, received access token {accessToken}).");
            if (myGeneration == _generation) HandleAuthenticated(accessToken);
        }

        WalletConnect.Instance.OnWalletConnectError += OnError;
        WalletConnect.Instance.OnAuthenticated += OnSuccess;
        try
        {
            await WalletConnect.Instance.SignMessage(_connectedAccount);
        }
        finally
        {
            WalletConnect.Instance.OnWalletConnectError -= OnError;
            WalletConnect.Instance.OnAuthenticated -= OnSuccess;
        }
        // Success continues via HandleAuthenticated (WalletConnect.OnAuthenticated);
        // failure/cancellation continues via HandleWalletConnectError.
    }

    /// <summary>
    /// Available from the Sign message/Sign waiting screens' own persistent "Switch wallet"
    /// affordance, and as the second button on the two Connect-stage popups — disconnects
    /// (clearing the remembered wallet package, so the next connect asks again) and drops back
    /// to Idle. Unlike a plain CancelPending, this also tears down the wallet connection itself;
    /// it does not re-open the picker on its own, so the user has to tap "Connect wallet" again
    /// to redo the whole ceremony.
    /// </summary>
    public void SwitchWallet()
    {
        SwitchWalletAsync().Forget();
    }

    private async UniTaskVoid SwitchWalletAsync()
    {
        _generation++; // invalidate whatever ConnectWalletForSignIn/SignMessage call is in flight
        _walletPickTcs?.TrySetResult(null); // a picker left open would wait forever otherwise
        _walletPickSheet?.Hide(); // and a sheet left up would answer for a dead attempt
        OnToast?.Invoke(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "WALLET_DISCONNECTED", "Wallet disconnected. Please select another wallet."), ToastMessage.ToastType.Notice);
        _connectedAccount = null;
        _walletName = null;
        _walletAddress = null;
        // Forget the saved session too — picking a different wallet must not silently resume
        // whichever session the previous wallet had saved.
        GameManager.Instance.ClearSavedSession();

        OnWalletAddressChanged?.Invoke(null);
        OnWalletChooserSelected?.Invoke(null);
        SetStage(Stage.Idle);

#if UNITY_WEBGL
        // The adapter clears this itself on Logout(), but only if the teardown below actually
        // reaches it (no WalletConnect, or no Web3 instance, and it never runs) — and a wallet
        // name left behind here would silently retarget the very wallet the user just left,
        // skipping the wallet-select screen on the next Connect. See SetCurrentWallet.
        SolanaWalletAdapterWebGL.PreferredWalletName = null;
#endif

        if (WalletConnect.HasInstance)
        {
            try
            {
                await WalletConnect.Instance.DisconnectWallet();
            }
            catch (Exception e)
            {
                // .Forget() swallowed this silently. The UI has already said "disconnected", so
                // the only thing left to do with a teardown failure is make it visible.
                GameLog.LogError($"[LoginScene] Disconnecting the wallet failed: {e}");
            }
        }
    }

    /// <summary>Which mobile wallet protocol this attempt should talk. Delegates to
    /// WalletConnect, so the storage detail cannot leak into the UI layer. Derived fresh each
    /// attempt, which makes it self-correcting: no session means today's MWA behavior.</summary>
    private MobileWalletRoute ResolveRoute(
        MobileWalletRouteContext context = MobileWalletRouteContext.ConnectCeremony)
        => WalletConnect.ResolveMobileWalletRoute(context);

    /// <summary>Called by every popup's "Try again" button — what it actually does depends on which error it's responding to (see OnLoginError's own doc comment).</summary>
    public void Retry()
    {
        _pendingRetry?.Invoke();
    }

    /// <summary>
    /// Called by the connect screen's Cancel affordance (only shown during
    /// Stage.ConnectingWallet — see LoginSceneUI). Invalidates whatever ConnectWalletForSignIn
    /// call is currently in flight (see _generation's own doc comment) so a late WalletConnect
    /// event can't resurrect a flow the user has backed out of, then drops back to Idle —
    /// unlike SwitchWallet, this doesn't disconnect the wallet, clear the MWA layer's own
    /// cached wallet-package pick, or start a new attempt: the user only backed out of
    /// waiting on *this* wallet's approval, not out of the wallet itself, and the next Connect
    /// attempt will (by design, via MwaWalletDiscovery's cache) silently retarget the same
    /// wallet anyway — so _walletName/_walletAddress are deliberately left as-is here; clearing
    /// them would just make the display wrong relative to what actually reconnects next.
    /// </summary>
    public void CancelPending()
    {
        _generation++;
        _walletPickTcs?.TrySetResult(null); // same reason as SwitchWalletAsync
        _walletPickSheet?.Hide();
        SetStage(Stage.Idle);
    }

    /// <summary>Forwards WalletConnect's own event under this class's name (a direct `+=` of one
    /// event to another would only capture OnWalletChooserSelected's value — likely null — at
    /// subscribe time, not forward future subscribers), and drives the ReadyToConnect/
    /// ConnectingWallet transition now that the wallet is decided but not yet opened.</summary>
    private void HandleWalletChooserSelected(string walletName)
    {
        _walletName = walletName;
        GameManager.Instance.SaveSession(walletName: walletName);
        SetStage(Stage.ReadyToConnect);
        SetStage(Stage.ConnectingWallet);
        OnWalletChooserSelected?.Invoke(walletName);
    }

    // Staleness is already filtered by the per-attempt closures that call this (see
    // StartConnecting/StartSigningAsync) before it ever runs, so no generation check here.
    private void HandleWalletConnectError(Exception e)
    {
        bool cancelled = e is OperationCanceledException;
        bool walletUnresponsive = e is WalletConnect.WalletUnresponsiveException;
        bool wrongSigner = e is WalletConnect.WrongSignerException;
        ErrorKind kind = _phase == Phase.Connect
            ? (walletUnresponsive ? ErrorKind.ConnectWalletUnresponsive
                : cancelled ? ErrorKind.ConnectCancelled : ErrorKind.ConnectFailed)
            : (wrongSigner ? ErrorKind.SignWrongWallet
                : cancelled ? ErrorKind.SignCancelled : ErrorKind.SignFailed);

        // Backing out before a wallet was even picked (Stage.SelectingWallet — e.g. the
        // ChooserAborted case) is a no-stakes cancel: no wallet was ever contacted, so there's
        // nothing to explain in a popup. Just return to Idle silently, same as tapping Cancel
        // would. A cancel/decline *after* a wallet was picked (ConnectingWallet, the wallet's
        // own Authorize prompt) still gets the normal popup below — the user has invested a
        // real step by then. A genuine failure (not a cancel) at SelectingWallet still needs
        // explaining, so this only short-circuits the cancelled case.
        if (kind == ErrorKind.ConnectCancelled && _stage == Stage.SelectingWallet)
        {
            GameLog.LogWarning($"[LoginScene] {kind} at SelectingWallet: {e.Message}");
            SetStage(Stage.Idle);
            return;
        }

        switch (kind)
        {
            case ErrorKind.ConnectFailed:
            case ErrorKind.ConnectCancelled:
            // Same recovery as ConnectFailed — a dead wallet is a failure, not a cancel. Only
            // the popup's text differs, and that is the UI layer's business.
            case ErrorKind.ConnectWalletUnresponsive:
                // Drop the base screen back to Idle (Connect's previous stage) right away,
                // instead of leaving "Waiting to connect..." frozen behind the popup. Figma:
                // both popups' "Try again" goes straight back to the waiting screen.
                SetStage(Stage.Idle);
                // allowPhantomUpgrade: true — "Try again" is the same deliberate connect tap as
                // Connect(), not a resume. Left false, a first login that needed one retry would
                // finish on MWA and re-prompt Connect for every transaction that session.
                _pendingRetry = () => StartConnecting(allowPhantomUpgrade: true).Forget();
                break;
            // Same recovery as SignFailed — the connect approval still stands, only the
            // signature has to be redone (after the user has silenced the other wallet). Only
            // the popup's text and its second button differ, and that is the UI layer's business.
            case ErrorKind.SignWrongWallet:
            case ErrorKind.SignFailed:
                // Drop the base screen back to ReadyToSign (Sign's previous stage) right
                // away, instead of leaving "Waiting to sign..." frozen behind the popup.
                // Figma: "Try again" goes straight back to "waiting to sign" — retry just
                // the signature, no need to redo the (already-succeeded) connect approval.
                SetStage(Stage.ReadyToSign);
                _pendingRetry = () => StartSigningAsync().Forget();
                break;
            case ErrorKind.SignCancelled:
                // Same immediate drop to ReadyToSign as SignFailed, but "Try again" here just
                // re-shows that screen — Figma: the user must tap Sign message again themselves.
                SetStage(Stage.ReadyToSign);
                _pendingRetry = () => SetStage(Stage.ReadyToSign);
                break;
        }

        GameLog.LogWarning($"[LoginScene] {kind}: {e.Message}");
        OnLoginError?.Invoke(kind, e.Message);
    }

    // ---------------- Approved + post-auth steps ----------------

    // Called both as the per-attempt OnAuthenticated closure's target (StartSigningAsync,
    // already generation-filtered before this runs) and directly by RunEditorBypass/resume
    // paths that aren't part of any attempt's staleness tracking at all.
    private void HandleAuthenticated(string accessToken)
    {
        GameManager.Instance.SetAccessToken(accessToken);
        GameManager.Instance.SaveSession(accessToken: accessToken);
        SetStage(Stage.Approved);
        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "SIGNED_IN", "Signed in."));
        OnToast?.Invoke(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "APPROVED", "Approved."), ToastMessage.ToastType.Success);

        // Approved is just the brief confirmation moment — the actual post-auth work (and
        // its own status text/loading bar) runs under ConnectingNetwork.
        SetStage(Stage.ConnectingNetwork);
        RunPostAuthStep(PostAuthStep.WalletAdapter);
    }

    // Every step transition — including a step handing off to the next one on success —
    // goes through here rather than calling the next StartXStep directly, so
    // _resumePostAuthStep is always updated in exactly one place, right where the step
    // actually starts running (not scattered across every call site).
    private void RunPostAuthStep(PostAuthStep step)
    {
        _resumePostAuthStep = step;
        switch (step)
        {
            case PostAuthStep.WalletAdapter: StartWalletAdapterStep().Forget(); break;
            case PostAuthStep.Socket: StartSocketStep(); break;
            case PostAuthStep.Profile: StartProfileStep().Forget(); break;
            case PostAuthStep.Config: StartConfigStep().Forget(); break;
            case PostAuthStep.WalletAssets: StartWalletAssetsStep().Forget(); break;
            case PostAuthStep.LoadHome: StartLoadHomeStep().Forget(); break;
        }
    }

    private void StartSocketStep()
    {
        // SocketIO.ConnectAsync no-ops (and never fires OnConnected again) when the socket is
        // already connected — e.g. a background reconnect nudge (NetworkManager.
        // OnApplicationPause/Focus) already succeeded before this step got to run. Without this
        // check, calling Connect() below would wait on an OnConnected that never comes and strand
        // ConnectingNetwork on "Connecting to server..." forever.
        if (NetworkManager.Instance.IsConnected)
        {
            RunPostAuthStep(PostAuthStep.Profile);
            return;
        }

        NetworkManager.Instance.OnConnected -= HandleConnected;
        NetworkManager.Instance.OnConnectionError -= HandleConnectionError;
        NetworkManager.Instance.OnConnected += HandleConnected;
        NetworkManager.Instance.OnConnectionError += HandleConnectionError;

        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "CONNECTING_TO_SERVER", "Connecting to server..."));
        NetworkManager.Instance.Connect();
    }

    private void HandleConnected()
    {
        NetworkManager.Instance.OnConnected -= HandleConnected;
        NetworkManager.Instance.OnConnectionError -= HandleConnectionError;

        ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "FETCHING_PROFILE_STATUS", "Connected and authenticated. Fetching profile..."));
        RunPostAuthStep(PostAuthStep.Profile);
    }

    private void HandleConnectionError(string error)
    {
        NetworkManager.Instance.OnConnected -= HandleConnected;
        NetworkManager.Instance.OnConnectionError -= HandleConnectionError;

        // The raw error is technical — logged; the popup gets the localized connection copy.
        GameLog.LogError($"[LoginScene] Socket connection failed: {error}");
        FailPostAuthStep(PostAuthStep.Socket, LanguageManager.Localized(LanguageManager.StringTableId.Message, "NETWORK_LOST", "Check your internet connection and try again."));
    }

    /// <summary>
    /// A JWT-resumed session (ResumeFromAccessToken) never called StartConnecting, so
    /// Web3.Wallet/Web3.Account are still null this whole run — nothing else in this pipeline
    /// needs them (Profile/Config are JWT+REST, WalletAssets goes through
    /// WalletAssetService.Active/Helius/RPC using just the address string), but anything a
    /// later scene does on-chain (ContractManager, CollectorClient, create/join table, claim
    /// card) calls Web3.Wallet/Web3.Account directly and
    /// would NullReferenceException without this. A fresh sign-in already has Web3.Wallet set
    /// from StartConnecting's own LoginWalletAdapter() call, so this is a no-op there. Runs
    /// first, before Socket/Profile/Config/WalletAssets, so a reconnect that isn't actually
    /// silent (the SDK's own wallet-side cache can go stale independent of the JWT — see
    /// ResumeFromAccessToken's own doc comment on the two being unrelated) fails fast instead
    /// of after wasting that other work. Skipped entirely in the Editor: LoginWalletAdapter()
    /// throws NotImplementedException in Standalone Play Mode, and RunEditorBypass's own
    /// optional LoginTestWalletIfConfigured (EditorLoginTestConfig.TestWalletSecret) is the
    /// only editor-side wallet setup — a JWT-resumed editor session has no equivalent to redo
    /// here.
    /// </summary>
    private async UniTaskVoid StartWalletAdapterStep()
    {
#if UNITY_EDITOR
        RunEditorBypass(true);
        RunPostAuthStep(PostAuthStep.Socket);
#else
        try
        {
            if (Web3.Wallet == null)
            {
                ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "RECONNECTING_WALLET_STATUS", "Reconnecting wallet..."));
                // UnattendedResume, never the upgrade: this runs by itself on app launch, so it
                // must resolve SILENTLY. The context is what enforces that — it bars both the
                // wallet-package shortcut and the deeplink's own Connect (PATCHES.md #32).
                const MobileWalletRouteContext resume = MobileWalletRouteContext.UnattendedResume;
#if UNITY_WEBGL
                // WebGL's route/context params are ignored entirely (see StartConnecting's own
                // comment) and SetCurrentWallet would otherwise re-derive a wallet from scratch —
                // auto-picking only when exactly one is currently detected, or else showing an
                // unwired picker UI. _walletName already holds the saved session's wallet
                // (ResumeFromAccessToken sets it), so reconnect straight to that one instead.
                if (!string.IsNullOrEmpty(_walletName))
                    SolanaWalletAdapterWebGL.PreferredWalletName = _walletName;
#endif
                var account = await Web3.Instance.LoginWalletAdapter(ResolveRoute(resume), resume);
                if (account == null)
                {
                    FailPostAuthStep(PostAuthStep.WalletAdapter, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_RECONNECT_WALLET_FAILED", "We couldn't reconnect your wallet. Please try again."));
                    return;
                }
            }

            RunPostAuthStep(PostAuthStep.Socket);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            FailPostAuthStep(PostAuthStep.WalletAdapter, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_RECONNECT_WALLET_FAILED", "We couldn't reconnect your wallet. Please try again."));
        }
#endif
    }

    private async UniTaskVoid StartProfileStep()
    {
        try
        {
            var minDelay = UniTask.Delay(1000);

            var outcome = await GameManager.Instance.FetchAndCacheProfile(_walletName);
            if (outcome != ProfileFetchOutcome.Success)
            {
                if (outcome == ProfileFetchOutcome.Unauthorized)
                {
                    // The token itself is bad — no post-auth step to resume from would get a
                    // fresh one, so drop all the way back to Idle (right away, not just as the
                    // "Try again" action) for a fresh sign-in. Also forget it as a saved session
                    // (relevant for ResumeFromAccessToken's shortcut) so a dead token isn't retried
                    // forever on the next app launch.
                    SetStage(Stage.Idle);
                    GameManager.Instance.ClearSavedSession();
                    _pendingRetry = () => SetStage(Stage.Idle);
                    UIManager.Instance.HideLoading();
                    ReportStatus("Session expired or unauthorized (401) — please sign in again.", isError: true);
                    OnLoginError?.Invoke(ErrorKind.PostAuthFailed, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_SESSION_EXPIRED", "Your session has expired. Please sign in again."));
                }
                else
                {
                    FailPostAuthStep(PostAuthStep.Profile, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_PROFILE_FETCH_FAILED", "We couldn't load your profile. Please try again."));
                }

                return;
            }

            await minDelay;

            RunPostAuthStep(PostAuthStep.Config);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            FailPostAuthStep(PostAuthStep.Profile, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_PROFILE_FETCH_FAILED", "We couldn't load your profile. Please try again."));
        }
    }

    private async UniTask StartConfigStep()
    {
        try
        {
            ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "FETCHING_CONFIG_STATUS", "Connected and authenticated. Fetching config..."));

            if (!await GameManager.Instance.FetchAndCacheConfig())
            {
                FailPostAuthStep(PostAuthStep.Config, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_CONFIG_FETCH_FAILED", "We couldn't load app settings. Please try again."));
                return;
            }

            ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "FETCHING_CARDS_STATUS", "Connected and authenticated. Fetching your cards..."));
            RunPostAuthStep(PostAuthStep.WalletAssets);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            FailPostAuthStep(PostAuthStep.Config, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_CONFIG_FETCH_FAILED", "We couldn't load app settings. Please try again."));
        }
    }

    private async UniTask StartWalletAssetsStep()
    {
        try
        {
            if (WalletAssetService.Instance == null)
            {
                FailPostAuthStep(PostAuthStep.WalletAssets, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WALLET_ASSETS_FAILED", "We couldn't load your wallet assets. Please try again."));
                return;
            }

            string walletAddress = GameManager.Instance.UserProfile?.WalletAddress;
            if (string.IsNullOrEmpty(walletAddress))
            {
                FailPostAuthStep(PostAuthStep.WalletAssets, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WALLET_ASSETS_FAILED", "We couldn't load your wallet assets. Please try again."));
                return;
            }

            if (CardDataCache.Instance.WalletCardData == null)
            {
                ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "FETCHING_CARDS_FOR_WALLET", $"Fetching cards for {walletAddress}...", walletAddress));
                var cards = await WalletAssetService.Active.GetAssetsByOwner(walletAddress);
                CardDataCache.Instance.SetWalletCardData(cards);
            }

            ReportStatus(LanguageManager.Localized(LanguageManager.StringTableId.LoginScene, "OPENING_HOME_STATUS", "Connected and authenticated. Opening HomeScene..."));
            RunPostAuthStep(PostAuthStep.LoadHome);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            FailPostAuthStep(PostAuthStep.WalletAssets, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WALLET_ASSETS_FAILED", "We couldn't load your wallet assets. Please try again."));
        }
    }

    private async UniTask StartLoadHomeStep()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.HomeScene);
            if (!await LoadSceneAsync(Constant.HomeScene, Constant.PreloadLabel))
            {
                FailPostAuthStep(PostAuthStep.LoadHome, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_HOME_LOAD_FAILED", "We couldn't load Home. Please try again."));
                return;
            }

            UIManager.Instance.HideLoading();
            UIManager.Instance.HideToast();
            OnLoginFinished?.Invoke(true);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            FailPostAuthStep(PostAuthStep.LoadHome, LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_HOME_LOAD_FAILED", "We couldn't load Home. Please try again."));
        }
    }

    private void FailPostAuthStep(PostAuthStep resumeFrom, string message)
    {
        _resumePostAuthStep = resumeFrom;

        // Drop the base screen back to Approved right away, instead of leaving the loading
        // bar frozen behind the popup — the wallet ceremony already succeeded by this point
        // (post-auth steps only run after HandleAuthenticated/ResumeFromAccessToken), so
        // Approved ("you're signed in, tap to continue") is accurate; ReadyToSign would
        // wrongly imply signing is still needed. "Try again" resumes the failed step directly
        // via ContinueToNetwork, same as tapping the base Login button would.
        SetStage(Stage.Approved);
        _pendingRetry = ContinueToNetwork;

        UIManager.Instance.HideLoading();
        ReportStatus(message, isError: true);
        OnLoginError?.Invoke(ErrorKind.PostAuthFailed, message);
    }

#if UNITY_EDITOR
    /// <summary>
    /// Editor bypass mirroring LoginConnectView.RunEditorBypass (see its own doc comment) —
    /// WalletConnect.ConnectWalletForSignIn/SignMessage both bottom out in Web3.Instance
    /// .LoginWalletAdapter(), which throws NotImplementedException in Standalone Editor Play
    /// Mode. Reads the same EditorLoginTestConfig pasted JWT, fakes the whole wallet ceremony
    /// as immediately done, and jumps straight to HandleAuthenticated.
    /// </summary>
    private void RunEditorBypass(bool onResume = false)
    {
        var editorLoginTestConfig = GameManager.Instance.EditorLoginTestConfig;
        if (editorLoginTestConfig == null || string.IsNullOrEmpty(editorLoginTestConfig.AccessToken))
        {
            var message =
                "No Editor Login Test Config assigned on GameManager (or its Access Token is empty) — set it in the Inspector (Bootstrap scene) to bypass wallet connect for testing.";
            SetStage(Stage.Idle);
            _pendingRetry = () => StartConnecting().Forget();
            ReportStatus(message, isError: true);
            OnLoginError?.Invoke(ErrorKind.ConnectFailed, message);
            return;
        }

        ReportStatus("Editor mode: using the provided access token, skipping wallet connect.");

        // Also save name/address (not just the token HandleAuthenticated saves below) so a
        // later Play Mode run's Start() can actually satisfy ResumeFromAccessToken's all-3
        // requirement — otherwise an editor-bypass session could never exercise the
        // returning-user shortcut in testing, even though a token was saved. Uses the config's
        // real WalletAddress (a view-only field devs fill in by hand) when set, falling back to
        // a placeholder since that field is optional.

        if (!onResume)
            SetStage(Stage.ReadyToSign);
        _walletName = "Editor Test Wallet";
        _walletAddress = string.IsNullOrEmpty(editorLoginTestConfig.WalletAddress)
            ? "Editor Test Wallet"
            : editorLoginTestConfig.WalletAddress;
        NetworkManager.Instance.SetAuthToken(editorLoginTestConfig.AccessToken);
        GameManager.Instance.SaveSession(walletName: _walletName, walletAddress: _walletAddress,
            accessToken: editorLoginTestConfig.AccessToken);
        OnWalletAddressChanged?.Invoke(_walletAddress);

        LoginTestWalletIfConfigured(editorLoginTestConfig);

        if (!onResume)
            HandleAuthenticated(editorLoginTestConfig.AccessToken);
    }

    /// <summary>Optional companion to RunEditorBypass — see LoginConnectView.LoginTestWalletIfConfigured's own doc comment, ported verbatim.</summary>
    private async void LoginTestWalletIfConfigured(EditorLoginTestConfig editorLoginTestConfig)
    {
        var secret = editorLoginTestConfig.TestWalletSecret;
        if (string.IsNullOrEmpty(secret)) return;

        if (Web3.Instance == null)
        {
            GameLog.LogWarning(
                "[LoginScene] EditorLoginTestConfig has a TestWalletSecret but no Web3.Instance was found — skipping test wallet login.");
            return;
        }

        var account = await Web3.Instance.CreateAccount(secret, "");
        if (account == null)
            GameLog.LogWarning("[LoginScene] Failed to log into the configured test wallet secret — check its format.");
        else
            GameLog.Log($"[LoginScene] Editor mode: logged into test wallet {account.PublicKey}.");
    }
#endif

    // ---------------- shared helpers ----------------

    private void SetStage(Stage stage)
    {
        _stage = stage;
        OnStageChanged?.Invoke(stage);
    }

    private void ReportStatus(string message, bool isError = false)
    {
        if (isError) GameLog.LogError($"[LoginScene] {message}");
        else GameLog.Log($"[LoginScene] {message}");
        OnStatusMessage?.Invoke(message);

        // Every post-auth step (Socket/Profile/Config/WalletAssets/LoadHome) reports its own
        // progress through here, so gating on the stage — rather than threading a ShowLoading
        // call through each step individually — keeps PopupLoading's message in sync with
        // whichever step is currently running for free. Errors are handled by HideLoading +
        // OnLoginError instead (see FailPostAuthStep/StartProfileStep's 401 branch), not by
        // showing the failure text in the loading popup itself.
        if (_stage == Stage.ConnectingNetwork && !isError)
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "LOADING", "Loading..."));
    }
}
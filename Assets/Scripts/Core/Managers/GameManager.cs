using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;
using AGame.ContentPipeline;

/// <summary>
/// Result of <see cref="GameManager.FetchAndCacheProfile"/>. Distinguishes an auth
/// failure (401 — the token is bad, so a plain retry is pointless and the caller
/// should re-authenticate) from any other failure (network blip etc. — safe to
/// retry the fetch as-is).
/// </summary>
public enum ProfileFetchOutcome
{
    Success,
    Unauthorized,
    Failed,
}

/// <summary>App-wide content language — read by MascotChatUI (and anything else with
/// per-language Remote Config content) instead of each picking its own locale source.</summary>
public enum AppLanguage
{
    English,
    Vietnamese,
}

/// <summary>
/// Simple, persistent client-side game flow manager.
///
/// Since this project's actual game logic lives on the server, this class does NOT
/// implement rules — it only tracks which high-level state the client UI/scenes
/// should be in, and exposes basic session info other systems can read.
/// Broadcast state changes via MessageSystem or the OnGameStateChanged event so
/// UI/scene scripts can react without needing a direct reference to GameManager.
/// </summary>
public class GameManager : SingletonMono<GameManager>
{
    public enum GameState
    {
        Login, // App just started, connecting to server etc.
        Home, //Main View
        Lobby, // Search, Create, Join match
        Game, // Actively playing a match
        QuickPlay, // PvE — QuickPlayScene's own House-vault pick/confirm wizard
    }

    [Header("Configuration")]
    [Tooltip(
        "Single shared instance for the whole app's environment (Local/Development/Production) " +
        "switch — NetworkManager and WalletConnect both read it from here instead of each holding " +
        "their own field, so there's only one place to assign the asset.")]
    [SerializeField]
    private ServerConfig _environmentConfig;

    [Tooltip("Shared small-value tunables (see GameConfig) — wallet-cache-time threshold, etc.")]
    [SerializeField]
    private GameConfig _gameConfig;

    [Header("Session Info")]
    // WARNING: this is a SerializeField for Inspector visibility during dev/testing,
    // which means Unity will write it into the scene YAML if the scene is saved
    // while a real token is set. Don't commit that — same caution as
    // NetworkConnectionTest.cs/WalletConnect.cs's editor-token fields.
    [Tooltip("Set once the server confirms login/auth (WalletConnect.OnAuthenticated). Read-only from other scripts.")]
    [SerializeField]
    private string _accessToken;

    [Tooltip(
        "Set once the server confirms login/auth (WalletConnect.OnAuthenticated), alongside AccessToken. Read-only from other scripts.")]
    [SerializeField]
    private UserProfile _userProfile;

    // Fetched via FetchAndCacheConfig (GET /config, no auth) — server-wide, not
    // user-specific, so unlike _userProfile it isn't cleared by ClearData(). Not a
    // [SerializeField]: ConfigResponse's nullable-int/JToken fields don't round-trip
    // through Unity's Inspector serializer anyway.
    private ConfigResponse _serverConfig;

    [SerializeField] private GameState _currentState = GameState.Login;

    [Tooltip("App-wide content language — see AppLanguage's own doc comment.")]
    [SerializeField]
    private AppLanguage _language = AppLanguage.English;

    // Set by LobbySceneUI.HandleMatchJoined/HandleTableClicked once pvp:table-update's "joined"
    // broadcast (or a direct tap on an already-live table) confirms this player's join_game
    // landed on-chain, read by GameScene.Start() to wire MatchManager. GameScene.cs has no other
    // way to receive load-context — a plain scene load can't pass parameters — so this
    // persistent (SingletonMono) instance is the handoff point, same role _accessToken/_userProfile
    // play for login state.
    private LobbyTableData _pendingMatch;

    // Same plain-scene-load handoff role as _pendingMatch above, for the PvE equivalent —
    // QuickPlayUI.HandlePveMatchJoined sets this instead of _pendingMatch (pve:game's own
    // "joined" push only ever carries a gameId, not a LobbyTableData-shaped table), and
    // GameScene.Start() reads PendingPveGameId specifically to decide whether to wire
    // PveMatchManager/PveBattleUI instead of MatchManager/GameSceneUI for this visit — see that
    // method's own doc comment.
    private string _pendingPveGameId;

    // Client-clock-anchored match-start deadline for _pendingPveGameId above, computed by
    // QuickTableGroup2UI.HandlePveGameEvent's own "eos_committed" case off SecondsRemaining —
    // same UtcNow+offset anchoring LobbyTableData.StartsAt uses for the PvP equivalent. Null if
    // the eos_committed push carried neither SecondsRemaining nor StartsAt.
    private DateTime? _pendingPveMatchStartsAt;

    // Set by GameSceneUI.HandleClaimClicked (WinPopup's Claim button) right before switching to
    // HomeScene, read+cleared by HomeSceneUI.Start() once there — same plain-scene-load handoff
    // role as _pendingMatch above, just going the other direction (Game -> Home instead of
    // Lobby -> Game). Null means "HomeScene wasn't entered via this flow, leave ClaimPopup
    // closed"; empty string ("") means "open ClaimPopup but there's no known match to drill into
    // (BattleMatchData.MatchId was empty)"; otherwise it's the matchId to auto-open in
    // ClaimDetailViewUI once ClaimPopup's own claimable-list fetch resolves.
    private string _pendingClaimMatchId;

    private double _usdcBalance;
    private bool _usdcBalanceKnown;

    private double _solBalance;
    private bool _solBalanceKnown;

    // Set by HomeSceneUI.Start() the first time HomeScene's Arena spine plays its "appear" ->
    // "idle" transition this session, so every later HomeScene visit (e.g. back from LobbyScene)
    // skips straight to the idle loop instead of replaying the intro. Only cleared by ClearData()
    // (fresh app open or logout via LoginScene.Start()), same session-scoped lifetime as
    // ProfileFetched/ConfigFetched above.
    private bool _arenaIntroPlayed;

#if UNITY_EDITOR
    [Header("Editor-only test login (bypasses wallet connect)")]
    [Tooltip(
        "Shared team test credentials — see EditorLoginTestConfig. Assign via Assets > Create > " +
        "The Collector > Editor Login Test Config. Lives here (not on LoginScene itself) so it's " +
        "set up once on GameManager's persistent Bootstrap-scene GameObject, alongside every " +
        "other manager config, instead of per LoginScene prefab instance.")]
    [SerializeField]
    private EditorLoginTestConfig _editorLoginTestConfig;

    /// <summary>Editor-only bypass config LoginScene reads to skip wallet connect — see EditorLoginTestConfig's own doc comment. Null outside the Editor's own field (the type itself is #if UNITY_EDITOR-only, so this accessor is too).</summary>
    public EditorLoginTestConfig EditorLoginTestConfig => _editorLoginTestConfig;
#endif

    /// <summary>The shared per-environment ServerConfig asset — see its field's own doc comment. Read by NetworkManager/WalletConnect instead of each holding a duplicate reference.</summary>
    public ServerConfig EnvironmentConfig => _environmentConfig;

    /// <summary>Base URL for LobbyTableUI's invite deeplink (EnvironmentConfig's "Deeplink" entry) — DeepLinkManager's own parser must stay in sync with this format, see its doc comment.</summary>
    public string InviteDeeplinkBaseUrl => _environmentConfig.Get("Deeplink");

    /// <summary>Threshold (seconds) for CardDataCache's app-resume wallet-asset refetch — see GameConfig.WalletCacheTimeSeconds.</summary>
    public float WalletCacheTimeSeconds => _gameConfig.WalletCacheTimeSeconds;

    /// <summary>Smoothing time for ChatPopup's keyboard-avoid slide — see GameConfig.KeyboardAvoidSmoothTime.</summary>
    public float KeyboardAvoidSmoothTime => _gameConfig.KeyboardAvoidSmoothTime;

    /// <summary>SOL amount reserved for network fees on a transfer — see GameConfig.SolTransfer.</summary>
    public double SolTransfer => _gameConfig.SolTransfer;

    public GameState CurrentState => _currentState;

    public AppLanguage Language => _language;

    public UserProfile UserProfile => _userProfile;

    public LobbyTableData PendingMatch => _pendingMatch;

    /// <summary>Non-null only when GameScene was entered via QuickPlayUI.HandlePveMatchJoined rather than LobbySceneUI's own PvP handoff — GameScene.Start() branches on this to decide which pipeline to wire for this visit. See _pendingPveGameId's own doc comment.</summary>
    public string PendingPveGameId => _pendingPveGameId;

    /// <summary>See _pendingPveMatchStartsAt's own doc comment — read alongside PendingPveGameId by GameScene.Start() and passed to PveBattleUI.StartMatch.</summary>
    public DateTime? PendingPveMatchStartsAt => _pendingPveMatchStartsAt;

    /// <summary>See _pendingClaimMatchId's own doc comment for the null/empty/matchId three-way meaning.</summary>
    public string PendingClaimMatchId => _pendingClaimMatchId;

    /// <summary>True once RestService.GetProfile (GET /users/me) has been fetched this session — lets HomeScene skip refetching on every visit.
    /// Checks Id rather than just _userProfile != null: Unity can't serialize a true null for a plain [Serializable] field like
    /// _userProfile, so after a domain reload/fresh scene load it starts out as a non-null instance with every field empty — only a
    /// real fetch (which always populates Id from the server) tells that apart from "never fetched".</summary>
    public bool ProfileFetched => !string.IsNullOrEmpty(_userProfile?.Id);

    /// <summary>Cached GET /config result — fee/limit bps constants and the collection allowlist. Null until FetchAndCacheConfig has run at least once this session.</summary>
    public ConfigResponse ServerConfig => _serverConfig;

    /// <summary>True once RestService.GetConfig (GET /config) has been fetched this session — lets FetchAndCacheConfig skip refetching on retry/re-login.</summary>
    public bool ConfigFetched => _serverConfig != null;

    /// <summary>Last value fetched by FetchAndCacheUsdcBalance; 0 until that's run at least once this session.</summary>
    public double UsdcBalance => _usdcBalance;

    /// <summary>True once FetchAndCacheUsdcBalance has resolved successfully at least once this session; false if it's never run or its last attempt failed. Callers that would otherwise misread a failed fetch's stale/zero UsdcBalance as a real balance (e.g. ClaimDetailViewUI's insufficient-funds check) should gate on this first.</summary>
    public bool UsdcBalanceKnown => _usdcBalanceKnown;

    /// <summary>Last value fetched by FetchAndCacheSolBalance; 0 until that's run at least once this session.</summary>
    public double SolBalance => _solBalance;

    /// <summary>True once FetchAndCacheSolBalance has resolved successfully at least once this session; false if it's never run or its last attempt failed.</summary>
    public bool SolBalanceKnown => _solBalanceKnown;

    /// <summary>True once HomeScene's Arena spine has played its "appear" intro this session — see _arenaIntroPlayed's own doc comment.</summary>
    public bool ArenaIntroPlayed => _arenaIntroPlayed;

    /// <summary>Raised whenever CurrentState changes. Subscribers get (previous, next).</summary>
    public event Action<GameState, GameState> OnGameStateChanged;

    /// <summary>Raised whenever FetchAndCacheUsdcBalance resolves, with the new balance — lets CardBarUI (and anything else showing the USDC chip) update without polling.</summary>
    public event Action<double> OnUsdcBalanceChanged;

    /// <summary>Raised whenever FetchAndCacheSolBalance resolves, with the new balance.</summary>
    public event Action<double> OnSolBalanceChanged;

    protected override void Awake()
    {
        base.Awake();

        // Belt-and-suspenders beyond SingletonMono's own DontDestroyOnLoad call: several other
        // managers' Awake() (NetworkManager, WalletAssetService, BagManager, ...) read *their*
        // dependency's .Instance before their own Awake runs — Unity gives no ordering guarantee
        // across different GameObjects' Awake calls. If one of those touches GameManager.Instance
        // before this Awake runs, SingletonMono<GameManager>.Instance's FindFirstObjectByType
        // fallback sets _instance to this object without ever calling DontDestroyOnLoad (that only
        // happens inside Awake's own branch) — so by the time this Awake runs, _instance already
        // equals `this` and SingletonMono.Awake()'s if/else-if both skip, silently never marking
        // this object persistent. It would then get destroyed with Bootstrap on the scene switch,
        // and the next .Instance access would auto-create a blank "GameManager (Singleton)" in its
        // place. Calling this unconditionally closes that gap regardless of Awake ordering.
        DontDestroyOnLoad(gameObject);
    }

    public void SetState(GameState newState)
    {
        if (newState == _currentState) return;

        var previous = _currentState;
        _currentState = newState;
        
        GameLog.Log($"[GameManager] State changed: {previous} -> {newState}");
        OnGameStateChanged?.Invoke(previous, newState);
    }

    public void SetLanguage(AppLanguage language)
    {
        _language = language;
    }

    public void SetAccessToken(string accessToken)
    {
        _accessToken = accessToken;
    }

    public string GetAccessToken()
    {
        return _accessToken;
    }

    // Returning-user login shortcut: persists across app restarts (unlike _accessToken/
    // _userProfile above, which are in-memory only and wiped by ClearData()). Deliberately a
    // separate PlayerPrefs namespace from ClearData() — LoginScene.Start() calls ClearData()
    // unconditionally on every load, which is exactly the moment this needs to still be
    // readable so LoginScene.Connect() can offer the shortcut. Plaintext PlayerPrefs, same
    // tradeoff the embedded Solana SDK's own PlayerPrefsAuthCache already accepts.
    private const string PrefSavedAccessToken = "GameManager.SavedAccessToken";
    private const string PrefSavedWalletName = "GameManager.SavedWalletName";
    private const string PrefSavedWalletAddress = "GameManager.SavedWalletAddress";

    /// <summary>Incrementally updates the saved session — called once per field, as soon as
    /// LoginScene actually learns it (walletName at Stage.ReadyToConnect, walletAddress at
    /// Stage.ReadyToSign — both straight from the wallet-connect step, not from the later
    /// profile fetch — and accessToken once Stage.Approved), rather than all at once. Omitted
    /// (null) parameters leave whatever was already saved untouched, so each call only writes
    /// the one field it actually has. walletAddress is the full (untruncated) address, same as
    /// OnWalletAddressChanged's source — LoginSceneUI truncates for display.</summary>
    public void SaveSession(string accessToken = null, string walletName = null, string walletAddress = null)
    {
        if (accessToken != null) SaveManager.SetString(PrefSavedAccessToken, accessToken);
        if (walletName != null) SaveManager.SetString(PrefSavedWalletName, walletName);
        if (walletAddress != null) SaveManager.SetString(PrefSavedWalletAddress, walletAddress);
    }

    /// <summary>Returns true (with the saved token/wallet name/wallet address) if a prior session was saved via SaveSession and never cleared.</summary>
    public bool TryGetSavedSession(out string accessToken, out string walletName, out string walletAddress)
    {
        accessToken = SaveManager.GetString(PrefSavedAccessToken, "");
        walletName = SaveManager.GetString(PrefSavedWalletName, "");
        walletAddress = SaveManager.GetString(PrefSavedWalletAddress, "");
        return !string.IsNullOrEmpty(accessToken);
    }

    /// <summary>Forgets the saved session — called when the backend rejects it (401) or the user explicitly switches wallets, so a dead/stale token isn't retried on the next launch.</summary>
    public void ClearSavedSession()
    {
        SaveManager.Delete(PrefSavedAccessToken);
        SaveManager.Delete(PrefSavedWalletName);
        SaveManager.Delete(PrefSavedWalletAddress);
    }

    // The login screen's one-time intro: the mascot's "1.comp" entrance clip plus the delayed
    // title-logo reveal timed to it (see LoginSceneUI.PlayIntroAsync). Once a launch has actually
    // shown it through to the end, this flags it as seen so every later launch drops straight into
    // the mascot's idle loop with the logo already up. Deliberately *not* cleared by
    // ClearSavedSession — signing out or switching wallets doesn't make the intro new again; only a
    // full LoginScene.ClearData() (SaveManager.DeleteAll) brings it back.
    private const string PrefLoginIntroSeen = "GameManager.LoginIntroSeen";

    /// <summary>True once a previous launch played the login intro to completion (see MarkLoginIntroSeen).</summary>
    public bool LoginIntroSeen => SaveManager.GetBool(PrefLoginIntroSeen);

    /// <summary>Records that the login intro has now been shown in full — called by LoginSceneUI when the mascot's entrance clip finishes, not when it starts, so a launch killed mid-intro still replays it next time.</summary>
    public void MarkLoginIntroSeen()
    {
        if (SaveManager.GetBool(PrefLoginIntroSeen)) return;
        SaveManager.SetBool(PrefLoginIntroSeen, true);
    }

    /// <summary>
    /// Fetches GET /users/me and caches it into UserProfile, unless already done this
    /// session (ProfileFetched, i.e. UserProfile != null) — safe to call from both
    /// LoginScene (right after connecting, so HomeScene opens with the profile already
    /// in hand) and HomeScene (as a no-op fallback for flows that reach it without going
    /// through LoginScene, e.g. opening the scene directly in the Editor). Returns
    /// Unauthorized on a 401 (bad token — re-auth needed) and Failed on a missing token
    /// or any other request failure; caller decides how to report/retry that.
    /// </summary>
    public async UniTask<ProfileFetchOutcome> FetchAndCacheProfile(string walletName = null)
    {
        if (ProfileFetched) return ProfileFetchOutcome.Success;

        if (string.IsNullOrEmpty(_accessToken))
        {
            GameLog.LogError("[GameManager] FetchAndCacheProfile: no access token — log in first.");
            return ProfileFetchOutcome.Failed;
        }

        try
        {
            var response = await RestService.GetProfile(NetworkManager.Instance.BaseUrl, _accessToken);

            // /users/me doesn't return createdAt (unlike /auth/verify's user object, which
            // this codebase no longer captures anywhere — see WalletConnect.OnAuthenticated).
            _userProfile = new UserProfile
            {
                Id = response.Id,
                WalletAddress = response.WalletAddress,
                Username = response.Username,
                Avatar = response.Avatar,
                DisplayName = response.DisplayName,
                Stats = response.Stats,
                WalletName = walletName,
            };
            GameLog.Log($"[GameManager] FetchAndCacheProfile success: Id={_userProfile.Id}, WalletAddress={_userProfile.WalletAddress}, Username={_userProfile.Username}, DisplayName={_userProfile.DisplayName}, Avatar={_userProfile.Avatar}, Stats={JsonUtility.ToJson(_userProfile.Stats)}");
            return ProfileFetchOutcome.Success;
        }
        catch (ApiException e) when (e.IsUnauthorized)
        {
            GameLog.LogError($"[GameManager] FetchAndCacheProfile unauthorized (401): {e.Message}");
            return ProfileFetchOutcome.Unauthorized;
        }
        catch (Exception e)
        {
            GameLog.LogError($"[GameManager] FetchAndCacheProfile failed: {e.Message}");
            return ProfileFetchOutcome.Failed;
        }
    }

    /// <summary>
    /// Fetches GET /config (no auth) and caches it into ServerConfig, unless already done
    /// this session (ConfigFetched). Called from LoginScene right after the profile fetch —
    /// see LoginScene.StartConfigStep. Returns false on any failure; caller decides how to
    /// report/retry that.
    /// </summary>
    public async UniTask<bool> FetchAndCacheConfig()
    {
        if (ConfigFetched) return true;

        try
        {
            _serverConfig = await RestService.GetConfig(NetworkManager.Instance.BaseUrl);
            GameLog.Log($"[GameManager] FetchAndCacheConfig success: PvpMakerBps={_serverConfig.PvpMakerBps}, PvpTakerBps={_serverConfig.PvpTakerBps}, PveMakerBps={_serverConfig.PveMakerBps}, PveTakerBps={_serverConfig.PveTakerBps}, MinBpsFloor={_serverConfig.MinBpsFloor}, MaxBpsCeiling={_serverConfig.MaxBpsCeiling}, TableMinBps={_serverConfig.TableMinBps}, TableMaxBps={_serverConfig.TableMaxBps}, SettleWindow={_serverConfig.SettleWindow}, ClaimWindow={_serverConfig.ClaimWindow}, AllowedCollections=[{string.Join(",", _serverConfig.AllowedCollections ?? new System.Collections.Generic.List<string>())}]");
            return true;
        }
        catch (Exception e)
        {
            GameLog.LogError($"[GameManager] FetchAndCacheConfig failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Fetches the wallet's USDC balance via WalletAssetService.Active.GetUsdcBalance and caches
    /// it, raising OnUsdcBalanceChanged so subscribers (e.g. CardBarUI) refresh without polling.
    /// Requires UserProfile.WalletAddress, i.e. FetchAndCacheProfile must have already run —
    /// called from HomeScene.Start(). Returns false (and leaves UsdcBalanceKnown false) on any
    /// failure — GetUsdcBalance throws rather than swallowing into a 0 return, so this can tell
    /// "confirmed zero balance" apart from "couldn't fetch it"; caller decides how to report that
    /// (see ClaimPopup.Show(), which alerts but still lets the user continue).
    /// </summary>
    public async UniTask<bool> FetchAndCacheUsdcBalance()
    {
        if (string.IsNullOrEmpty(_userProfile?.WalletAddress))
        {
            GameLog.LogError("[GameManager] FetchAndCacheUsdcBalance: no wallet address cached — fetch the profile first.");
            return false;
        }

        if (!WalletAssetService.HasInstance)
        {
            GameLog.LogError("[GameManager] FetchAndCacheUsdcBalance: no WalletAssetService instance.");
            return false;
        }

        try
        {
            _usdcBalance = await WalletAssetService.Active.GetUsdcBalance(_userProfile.WalletAddress);
            _usdcBalanceKnown = true;
            OnUsdcBalanceChanged?.Invoke(_usdcBalance);
            return true;
        }
        catch (Exception e)
        {
            _usdcBalanceKnown = false;
            GameLog.LogError($"[GameManager] FetchAndCacheUsdcBalance failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Fetches the wallet's native SOL balance via WalletAssetService.Active.GetSolBalance and
    /// caches it, raising OnSolBalanceChanged so subscribers refresh without polling. Requires
    /// UserProfile.WalletAddress, i.e. FetchAndCacheProfile must have already run — called from
    /// PocketPopup's ShowAsync and CreateTableViewUI/JoinTableViewUI's OnEnable, alongside their existing
    /// CardDataCache.RefetchWalletAssets call. Returns false (and leaves SolBalanceKnown false)
    /// on any failure — GetSolBalance throws rather than swallowing into a 0 return, same as
    /// GetUsdcBalance, so this can tell "confirmed zero balance" apart from "couldn't fetch it."
    /// </summary>
    public async UniTask<bool> FetchAndCacheSolBalance()
    {
        if (string.IsNullOrEmpty(_userProfile?.WalletAddress))
        {
            GameLog.LogError("[GameManager] FetchAndCacheSolBalance: no wallet address cached — fetch the profile first.");
            return false;
        }

        if (!WalletAssetService.HasInstance)
        {
            GameLog.LogError("[GameManager] FetchAndCacheSolBalance: no WalletAssetService instance.");
            return false;
        }

        try
        {
            _solBalance = await WalletAssetService.Active.GetSolBalance(_userProfile.WalletAddress);
            _solBalanceKnown = true;
            OnSolBalanceChanged?.Invoke(_solBalance);
            return true;
        }
        catch (Exception e)
        {
            _solBalanceKnown = false;
            GameLog.LogError($"[GameManager] FetchAndCacheSolBalance failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Fetches SOL balance first, then refetches wallet assets (CardDataCache.RefetchWalletAssets)
    /// — shared by PocketPopup's ShowAsync and CreateTableViewUI/JoinTableViewUI's OnEnable so this sequencing
    /// lives in one place instead of three duplicated copies. Sequenced (not run concurrently)
    /// because UIManager's loading overlay doesn't stack — each fetch's own ShowLoading/HideLoading
    /// would otherwise race the other's. onClose (typically the caller's own Hide) is forwarded to
    /// RefetchWalletAssets, invoked if a failure popup for that fetch ends up shown and the player
    /// closes it instead of retrying. Returns UniTask (not UniTaskVoid, despite every other
    /// caller here just calling .Forget() on it) so PocketPopup.ShowAsync can await it directly —
    /// UniTaskVoid deliberately has no awaiter, only .Forget().
    /// </summary>
    public async UniTask RefetchSolBalanceThenWalletAssetsAsync(Action onClose = null)
    {
        if (UIManager.HasInstance) UIManager.Instance.ShowLoadingLogo();
        await FetchAndCacheSolBalance();
        if (UIManager.HasInstance) UIManager.Instance.HideLoading();

        if (CardDataCache.HasInstance) await CardDataCache.Instance.RefetchWalletAssets(onClose);
    }

    /// <summary>Stashes the table this player just joined (or tapped into) so GameScene.Start() can pick it up once the scene switch completes — see LobbySceneUI.HandleMatchJoined/HandleTableClicked.</summary>
    public void SetPendingMatch(LobbyTableData table)
    {
        _pendingMatch = table;
    }

    /// <summary>Clears the pending match handoff once GameScene has consumed it (see GameScene.Start()), so a stale table doesn't leak into some later unrelated scene visit.</summary>
    public void ClearPendingMatch()
    {
        _pendingMatch = null;
    }

    /// <summary>Stashes the PvE match this player just joined so GameScene.Start() can pick it up once the scene switch completes — see QuickPlayUI.HandlePveMatchJoined. gameId mirrors exactly what pve:game's own "eos_committed" push carries (see PveGameEvent's doc comment); startsAt is that same push's client-clock-anchored deadline, or null if it carried neither SecondsRemaining nor StartsAt.</summary>
    public void SetPendingPveMatch(string gameId, DateTime? startsAt)
    {
        _pendingPveGameId = gameId;
        _pendingPveMatchStartsAt = startsAt;
    }

    /// <summary>Clears the pending PvE match handoff once GameScene has consumed it (see GameScene.Start()), so a stale game doesn't leak into some later unrelated scene visit.</summary>
    public void ClearPendingPveMatch()
    {
        _pendingPveGameId = null;
        _pendingPveMatchStartsAt = null;
    }

    /// <summary>Stashes the just-won match's id so HomeSceneUI.Start() can auto-open ClaimPopup (and drill into this match's detail) once HomeScene loads — see GameSceneUI.HandleClaimClicked and _pendingClaimMatchId's own doc comment. matchId itself may be empty (not null) when BattleMatchData never got one — that's still recorded as "open the popup" so the null/empty distinction only collapses at Clear.</summary>
    public void SetPendingClaimMatchId(string matchId)
    {
        _pendingClaimMatchId = matchId ?? string.Empty;
    }

    /// <summary>Clears the pending claim handoff once HomeSceneUI has consumed it, so a stale matchId doesn't leak into some later unrelated Home visit.</summary>
    public void ClearPendingClaimMatchId()
    {
        _pendingClaimMatchId = null;
    }

    /// <summary>Marks the Arena spine's "appear" intro as played this session — see _arenaIntroPlayed's own doc comment.</summary>
    public void MarkArenaIntroPlayed()
    {
        _arenaIntroPlayed = true;
    }

    /// <summary>Force-invalidates the cached profile so the next FetchAndCacheProfile() call actually re-fetches GET /users/me instead of treating it as a no-op — e.g. after the user edits their profile (username/avatar) elsewhere and the cached copy is now stale.</summary>
    public void InvalidateProfile()
    {
        _userProfile = null;
    }

    /// <summary>Clears session data (access token, user profile, cached card data) so a fresh login doesn't inherit the previous session's state. Also drops the ImageCache — this is the game's "fresh session" boundary (there's no explicit logout), so the previous session's cached avatars/card images are released and their native texture memory freed here. Does not touch CurrentState — call SetState separately.</summary>
    public void ClearData()
    {
        _accessToken = null;
        _userProfile = null;
        _usdcBalance = 0;
        _usdcBalanceKnown = false;
        _solBalance = 0;
        _solBalanceKnown = false;
        _arenaIntroPlayed = false;
        if (CardDataCache.HasInstance) CardDataCache.Instance.Clear();

        // Safe from LoginScene.Start (the only caller): the prior scene's UI is already
        // torn down, so nothing on screen is still referencing a cached sprite.
        ImageCache.Clear();
    }
}
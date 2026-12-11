using System;
using System.Text;
using Cysharp.Threading.Tasks;
using Merkator.BitCoin;
using Solana.Unity.SDK;
using Solana.Unity.Wallet;
using UnityEngine;
using AGame.Core;
using AGame.ContentPipeline;

/// <summary>
/// Thin wrapper around the Solana Unity SDK's wallet-adapter login
/// (Web3.Instance.LoginWalletAdapter()), plus the SIWS sign-in ceremony that
/// exchanges a signed message for a JWT via the backend's REST auth exchange
/// (POST /auth/nonce, POST /auth/verify — reverse-engineered from
/// Docs/PostmanDoc/create-auth-jwt.ts, a reference CLI script). The actual HTTP
/// calls live in RestService; this class builds the requests (SIWS message,
/// signature) and owns the wallet-adapter ceremony around them. Deep-links to a
/// real wallet app — Mobile Wallet Adapter (Phantom/Solflare/etc.) on Android,
/// Phantom deep link on iOS, a browser popup on WebGL — matching
/// Docs/GDD/00-overview.md's "connect a Solana wallet to log in" requirement.
///
/// Requires a configured Web3 component to already exist in the scene (its Rpc
/// Settings + Wallets Options are Inspector-only — see the SDK's "Solana Wallet"
/// sample scene at Packages/com.solana.unity_sdk/Samples~/Solana Wallet for a
/// reference setup). This script does not create one, since the Mobile Wallet
/// Adapter identity fields (app name/icon/uri) need real values the SDK can't
/// guess. In LoginScene, it lives on the "BlockChain" GameObject alongside
/// WalletConnect itself.
///
/// NOTE: LoginWalletAdapter() throws NotImplementedException on Standalone
/// (macOS/Windows/Linux) — including the Unity Editor's default Play Mode
/// target — since the SDK only implements a wallet adapter for Android/iOS/
/// WebGL. Test this by switching the Editor's build target to Android (or on an
/// actual device/build), not by pressing Play as-is.
///
/// Uses AGame.Core's SingletonMono (persistent, DontDestroyOnLoad) since the
/// shared com.agame.core package no longer ships a scene-scoped singleton
/// variant. It caches no state of its own — IsConnected/Account just read
/// Web3.Account/Web3.Wallet fresh each call — so later scenes that need to sign
/// an on-chain transaction (e.g. LobbyScene's create_game/join_game,
/// post-GameScene's claim_card) go through Web3.Wallet directly, not through
/// this class, even though the instance itself now survives scene loads.
/// </summary>
public class WalletConnect : SingletonMono<WalletConnect>
{
    // Shared with NetworkManager — both read the same asset off GameManager instead of each
    // holding their own field (see GameManager.EnvironmentConfig). Auth REST calls (POST
    // /auth/nonce, /auth/verify) and the SIWS domain/uri below are all derived from its
    // ServerUrl entry.
    private ServerConfig _config => GameManager.Instance.EnvironmentConfig;

    [Header("Sign-In-With-Solana (used by SignIn())")] [SerializeField]
    private string _siwsStatement = "Sign in to The Collector";

    [SerializeField] private string _siwsVersion = "1";
    // chainId now comes from the config's "SwisChainId" entry (per-environment —
    // see ServerConfig) instead of a fixed field here, since it needs to track
    // whichever environment is currently selected the same way ServerUrl does.

    public event Action<Account> OnWalletConnected;
    public event Action OnWalletDisconnected;
    public event Action<Exception> OnWalletConnectError;

    /// <summary>
    /// Fires the moment the wallet is DECIDED — remembered, only one installed, or picked in the
    /// in-app list — which is now strictly before any wallet app is opened. Carries a
    /// human-readable name for known wallets, or <see cref="UnknownWalletName"/> for an unmapped
    /// package; it always fires for a real pick, because it is the only thing that advances
    /// LoginScene past Stage.SelectingWallet.
    /// </summary>
    public event Action<string> OnWalletChooserSelected;

    public const string UnknownWalletName = "Unknown Wallet";

    // Verified Android package names, not guessed — Phantom via Google Play listing
    // (id=app.phantom), Solflare via Google Play listing (id=com.solflare.mobile),
    // Backpack via Google Play listing (id=app.backpack.mobile), Seed Vault Wallet
    // via `pm list packages` on an actual Seeker device (id=com.solanamobile.wallet —
    // published under Solana Mobile's own namespace, not Solflare's, despite being a
    // Solflare-built app; com.solanamobile.seedvaultimpl is the underlying secure
    // key-storage service, not a wallet the chooser ever lists). Add entries here as
    // more wallets are confirmed; an unmapped package still raises OnWalletChooserSelected
    // (see its own doc comment) with UnknownWalletName rather than guessing a display name
    // from the raw package string.
    private static readonly System.Collections.Generic.Dictionary<string, string> KnownWalletNames = new()
    {
        { "app.phantom", "Phantom" },
        { "com.solflare.mobile", "Solflare" },
        { "app.backpack.mobile", "Backpack" },
        { "app.backpack.mobile.standalone", "Backpack" },
        { "com.solanamobile.wallet", "Seed Vault Wallet" },
    };

    /// <summary>
    /// Fires once /auth/verify succeeds and NetworkManager.SetAuthToken() has been called
    /// with the result. Only carries the access token — the profile itself is fetched via
    /// GameManager.FetchAndCacheProfile() (GET /users/me) once LoginScene's NetworkManager
    /// socket connection is up, not built from /auth/verify's response here.
    /// </summary>
    public event Action<string> OnAuthenticated;

    public bool IsConnected => Web3.Account != null;
    public Account Account => Web3.Account;

    private void OnEnable()
    {
#if UNITY_WEBGL
        // This game is a plain browser page, never an xNFT container — but Backpack's BROWSER
        // EXTENSION injects window.xnft into every page it touches, and the SDK's
        // InitWalletAdapter reads that as "we are running inside an xNFT" the moment the
        // provider carries a publicKey (i.e. from the first Backpack connect onwards). That
        // short-circuits the wallet-select screen and silently reconnects Backpack, which is
        // exactly what "Switch wallet" is trying to get away from. Opt out once, here, so the
        // wallet list is always the path taken. See the SDK's PATCHES.md.
        SolanaWalletAdapterWebGL.AllowXnftAutoDetect = false;
#endif
        Web3.OnLogin += HandleLogin;
        Web3.OnLogout += HandleLogout;
    }

    private void OnDisable()
    {
        Web3.OnLogin -= HandleLogin;
        Web3.OnLogout -= HandleLogout;
    }

    /// <summary>
    /// Records the decided wallet and announces it: remembers the package so the MWA association
    /// targets it (and so the next login skips the question), keeps it as identity source ③, and
    /// maps it to a display name here — once — instead of pushing package names out to the UI.
    /// Called BEFORE any wallet app is opened; an unmapped package still announces, under
    /// <see cref="UnknownWalletName"/>.
    /// </summary>
    public void AnnounceChosenWallet(string chosenPackage)
    {
        if (string.IsNullOrEmpty(chosenPackage)) return;
        _lastChooserPackage = chosenPackage;
        MwaWalletIdentity.RememberWalletPackage(chosenPackage);
        string name = KnownWalletNames.TryGetValue(chosenPackage, out var known) ? known : UnknownWalletName;
        OnWalletChooserSelected?.Invoke(name);
    }

    /// <summary>Display name for a package, for the in-app wallet list. Falls back to the label
    /// the OS reported, then to <see cref="UnknownWalletName"/> — never to a raw package.</summary>
    public static string DisplayNameFor(string walletPackage, string osLabel = null)
    {
        if (!string.IsNullOrEmpty(walletPackage) &&
            KnownWalletNames.TryGetValue(walletPackage, out var known))
            return known;

        return string.IsNullOrEmpty(osLabel) ? UnknownWalletName : osLabel;
    }

    // Raw package of the wallet decided for this session — identity source ③ (see
    // MwaWalletIdentity). Kept as the package, not the display name, so all three sources
    // speak one vocabulary.
    private string _lastChooserPackage;

    /// <summary>Connected wallet as an Android package, or null when no source knows. Merges
    /// all three sources (MwaWalletIdentity); this session's pick ranks last, behind what the
    /// wallet said about itself and what a previous connect remembered.</summary>
    public string ResolveConnectedWalletPackage()
    {
        var package = MwaWalletIdentity.ResolveConnected(_lastChooserPackage, out var source);
        GameLog.Log($"[PhantomRoute] connected wallet package={package ?? "<unknown>"} source={source}");
        return package;
    }

    /// <summary>Whether the connected wallet is Phantom — the one question the deeplink
    /// upgrade needs answered (see LoginScene's upgrade guard).</summary>
    public bool IsConnectedWalletPhantom() => MwaWalletIdentity.IsPhantom(ResolveConnectedWalletPackage());

    /// <summary>Opens the wallet-adapter connect flow. Safe to bind directly to a UI Button's OnClick.</summary>
    public async UniTask ConnectWallet()
    {
        if (Web3.Instance == null)
        {
            GameLog.LogError(
                "[WalletConnect] No Web3 component in the scene. Add one (Solana SDK) and configure Rpc Settings / Wallets Options before connecting.");
            return;
        }

        try
        {
            var account = await Web3.Instance.LoginWalletAdapter();
            if (account == null)
            {
                GameLog.LogWarning("[WalletConnect] Wallet login returned no account (user likely cancelled).");
            }
        }
        catch (Exception e)
        {
            GameLog.LogError($"[WalletConnect] Wallet connect failed: {e.Message}");
            OnWalletConnectError?.Invoke(e);
        }
    }

    /// <summary>
    /// Just the connect half of <see cref="SignIn"/> (Web3.Instance.LoginWalletAdapter()),
    /// split out as its own step so a caller (e.g. LoginScene) can pause between connect and
    /// sign to show its own "Sign message" screen — <see cref="SignIn"/> itself still runs
    /// both halves back-to-back for existing callers (see its own doc comment).
    /// Fires OnWalletConnectError itself on failure/cancel (same OperationCanceledException
    /// convention as SignIn), so callers only need to check for a null return, not catch
    /// anything themselves.
    /// </summary>
    /// <param name="route">Android protocol; Auto = Mobile Wallet Adapter = pre-patch behavior
    /// (see MobileWalletRoute). The wallet itself is already decided by the time this runs — see
    /// <see cref="AnnounceChosenWallet"/>.</param>
    public async UniTask<Account> ConnectWalletForSignIn(MobileWalletRoute route = MobileWalletRoute.Auto)
    {
        if (Web3.Instance == null)
        {
            var error = "No Web3 component in the scene. Add one (Solana SDK) and configure Rpc Settings / Wallets Options before connecting.";
            GameLog.LogError($"[WalletConnect] {error}");
            OnWalletConnectError?.Invoke(new InvalidOperationException(error));
            return null;
        }

        ApplyPhantomAppMetaData();

        // On a deeplink route the wallet is known by construction. The resume paths (a saved
        // deeplink session, the post-auth reconnect) reach here without the pick step having run,
        // so this is still the only announcement they get. Announcing twice is harmless.
        if (route == MobileWalletRoute.PhantomDeepLink)
            AnnounceRouteWallet(MwaWalletIdentity.PhantomPackage, MwaWalletIdentity.IsPhantom);
        else if (route == MobileWalletRoute.BackpackDeepLink)
            AnnounceRouteWallet(MwaWalletIdentity.BackpackPackage, MwaWalletIdentity.IsBackpack);

        try
        {
            var connectedAccount = await Web3.Instance.LoginWalletAdapter(route);
            if (connectedAccount == null)
            {
                // User cancelled at the wallet's connect prompt. This must still fire a
                // terminal event: callers subscribe OnAuthenticated/OnWalletConnectError
                // per attempt and only unsubscribe when one of them fires — returning
                // silently here would leave them subscribed AND leave the login button stuck
                // disabled. Report it as an error so the flow terminates cleanly and the user
                // can retry.
                GameLog.LogWarning($"{WalletLog.Done} no account — the user cancelled at the " +
                                   $"wallet. route={route}");
                ForgetGuessedDeepLinkRoute(route);
                OnWalletConnectError?.Invoke(new OperationCanceledException("Wallet connection cancelled."));
                return null;
            }

            GameLog.Log($"{WalletLog.Done} connected route={route} " +
                        $"wallet={ResolveConnectedWalletPackage() ?? "<unknown>"} " +
                        $"address={connectedAccount.PublicKey}");
            return connectedAccount;
        }
        catch (Exception e)
        {
            GameLog.LogError($"{WalletLog.Done} connect FAILED route={route}: {e.Message}");
            ForgetGuessedDeepLinkRoute(route);

#if UNITY_WEBGL
            // SolanaWalletAdapterWebGL.OnWalletConnected collapses "no injected wallet extension"
            // and "user rejected the connect prompt" into the exact same plain
            // Exception("Login cancelled") — the real JS-side error (window.solana/window.phantom
            // etc. missing) is only console.error'd on the JS side and never crosses the .jslib
            // boundary back into C#, so the two cases can't be told apart here. Treat it as a
            // cancel (matches the connectedAccount==null path above) rather than letting it fall
            // through as an unclassified ConnectFailed below.
            if (e.GetType() == typeof(Exception) && e.Message == "Login cancelled")
            {
                OnWalletConnectError?.Invoke(new OperationCanceledException("Wallet connection cancelled.", e));
                return null;
            }
#endif

            // On Android/MWA, a declined (or expired) authorization throws MwaRpcException
            // (SolanaMobileWalletAdapter._LoginInternal) rather than the connectedAccount==null
            // path above ever running. AuthorizationFailed (-1) is the same code the wallet
            // returns whether the user actively declined or a stale cached token was rejected
            // (ambiguous per MWA's own protocol — see RunPrivileged's comments) — best signal
            // available, so still treated as a cancel here for LoginScene.HandleWalletConnectError
            // to classify as ConnectCancelled instead of ConnectFailed. ChooserAborted (-100) is
            // the client-local sentinel for coming back to the app before the wallet's websocket
            // ever connected — since P12 that means the user left the wallet (or Android's
            // resolver, on the untargeted fail-soft) — same cancel treatment, just an earlier point.
            // SessionClosed (-101) is the client-local sentinel for the local WebSocket session
            // dropping (closed or errored) after it was already open but before a proper
            // JSON-RPC response arrived — e.g. the user closed/backgrounded the wallet app via
            // its own close affordance mid-approval rather than tapping Reject (see
            // LocalAssociationScenario.OnWsClose/OnWsError) — same ambiguity/cancel treatment.
            // A wallet that opened and stayed silent is NOT a cancel: it cannot serve this route at
            // all. ShouldForgetWalletOnError is the single gate for "which codes mean that" — the
            // pattern below only unpacks the code, it does not decide.
            if (e is MwaRpcException rpcError &&
                MwaWalletIdentity.ShouldForgetWalletOnError(rpcError.Code))
            {
                // Read the name BEFORE forgetting: both sources of it are about to be cleared.
                var name = DisplayNameFor(_lastChooserPackage ?? MwaWalletIdentity.CachedWalletPackage());
                // Both, not just PlayerPrefs: _lastChooserPackage is what AnnounceRouteWallet reads
                // FIRST, so leaving it would re-announce the dead wallet for the rest of the process.
                _lastChooserPackage = null;
                MwaWalletIdentity.ClearCachedWalletPackage();
                OnWalletConnectError?.Invoke(new WalletUnresponsiveException(UnresponsiveWalletMessage(name), e));
                return null;
            }

            if (e is MwaRpcException { Code: MwaErrorCodes.AuthorizationFailed or MwaErrorCodes.ChooserAborted or MwaErrorCodes.SessionClosed })
                OnWalletConnectError?.Invoke(new OperationCanceledException("Wallet connection cancelled.", e));
            else
                OnWalletConnectError?.Invoke(e);

            return null;
        }
    }

    // Re-announcing must keep the exact INSTALL VARIANT the user picked — Backpack ships two
    // package ids and only one is installed, so overwriting it with the canonical one would
    // remember a package no targeted intent can resolve.
    private void AnnounceRouteWallet(string canonicalPackage, Func<string, bool> isSameWallet)
    {
        var known = _lastChooserPackage ?? MwaWalletIdentity.CachedWalletPackage();
        AnnounceChosenWallet(isSameWallet(known) ? known : canonicalPackage);
    }

    // A deeplink route chosen from the remembered package alone — no session yet — is a guess.
    // Forget it when the attempt fails, or a device where the deeplink cannot work sends every
    // retry back down the same dead path and never tries the Mobile Wallet Adapter again.
    private static void ForgetGuessedDeepLinkRoute(MobileWalletRoute route)
    {
        if (route == MobileWalletRoute.PhantomDeepLink && !HasPhantomDeepLinkSession())
            ForgetRememberedWallet();
        else if (route == MobileWalletRoute.BackpackDeepLink && !HasBackpackDeepLinkSession())
            ForgetRememberedWallet();
    }

    private static void ForgetRememberedWallet()
    {
        GameLog.LogWarning("[PhantomRoute] deeplink connect failed with no session to fall back " +
                           "on — forgetting the remembered wallet so the next attempt uses MWA.");
        MwaWalletIdentity.ClearCachedWalletPackage();
    }

    /// <summary>
    /// Just the sign half of <see cref="SignIn"/>: fetch a server-issued nonce → sign a SIWS
    /// message containing that nonce → exchange the signature for a JWT via /auth/verify →
    /// feed the JWT into NetworkManager.SetAuthToken(). Split out (see
    /// <see cref="ConnectWalletForSignIn"/>'s own doc comment) so a caller can retry just this
    /// half — e.g. after a signature-only failure — without re-running the wallet's connect
    /// approval. connectedAccount must already be the result of a successful connect
    /// (ConnectWalletForSignIn or SignIn's own internal call); this does not connect on its own.
    ///
    /// MANUAL SIWS FALLBACK, NOT the SDK's native LoginWalletAdapter(payload): on
    /// the Seeker's com.solanamobile.wallet, the combined `authorize` +
    /// `sign_in_payload` MWA call (what LoginWalletAdapter(payload) sends) never
    /// returns *any* response — not a success, not a rejection, just silence until
    /// our own client-side timeout fires. Verified via device logcat across many
    /// wallet accounts and identityUri values. Plain Web3.Wallet.SignMessage(),
    /// by contrast, reliably works (confirmed ~20s round trip). So instead of the
    /// combined call, this builds the SIWS message text itself and signs it via
    /// plain SignMessage() — replicating the SDK's own fallback logic in
    /// SolanaMobileWalletAdapter.LoginWithSignInImpl (used there for wallets
    /// without native SIWS support), just triggered directly since that fallback
    /// is otherwise unreachable — it only runs after the combined call succeeds,
    /// which never happens on this wallet. If this turns out to be fixed in a
    /// future wallet version, this can revert to LoginWalletAdapter(payload)
    /// (see WalletConnect.cs.bak-equivalent in git history for the original).
    /// </summary>
    public async UniTask SignMessage(Account connectedAccount)
    {
        if (_config == null)
        {
            var error = "No ServerConfig assigned — cannot resolve the auth endpoint.";
            GameLog.LogError($"[WalletConnect] {error}");
            OnWalletConnectError?.Invoke(new InvalidOperationException(error));
            return;
        }

        try
        {
            string walletAddress = connectedAccount.PublicKey.ToString();
            string nonce = await FetchNonce(walletAddress);

            // SIWS follows EIP-4361, whose grammar restricts the nonce to 8+ ALPHANUMERIC
            // characters, and Phantom's extension enforces that before it will show a prompt at
            // all. Reproduced directly against the extension: a base64url nonce (one containing
            // '-' or '_') is refused outright with "The app's signature request cannot be shown
            // due to invalid formatting", while the same message with an alphanumeric nonce is
            // accepted. Nothing on this side can rewrite it — /auth/verify only accepts back the
            // nonce /auth/nonce issued — so this names the cause rather than leaving a refusal
            // that looks like a message-formatting bug in this client.
            if (!IsAlphanumeric(nonce))
            {
#if UNITY_WEBGL
                GameLog.LogWarning(
                    "[WalletConnect] /auth/nonce returned a nonce that is not purely alphanumeric. " +
                    "SIWS/EIP-4361 does not allow that, and a browser wallet (Phantom at least) will " +
                    "REFUSE to display this signature request as 'invalid formatting' before the user " +
                    "ever sees it. This has to be fixed where the nonce is issued — the backend must " +
                    "return an alphanumeric nonce (no '-' or '_', i.e. not base64url).");
#else
                // The browser-extension refusal above is measured only against Phantom on WebGL —
                // the mobile deeplink/MWA sign path this build actually uses here has not been
                // shown to enforce the same grammar check, so don't assert it will refuse. The
                // nonce is still spec-non-compliant either way, which is the actionable part.
                GameLog.LogWarning(
                    "[WalletConnect] /auth/nonce returned a nonce that is not purely alphanumeric. " +
                    "SIWS/EIP-4361 does not allow that; whether this wallet's mobile sign path " +
                    "enforces that as strictly as Phantom's browser extension does on WebGL is " +
                    "unconfirmed, but the nonce is still spec-non-compliant. This has to be fixed " +
                    "where the nonce is issued — the backend must return an alphanumeric nonce " +
                    "(no '-' or '_', i.e. not base64url).");
#endif
            }

            // Domain/Uri default to the shared config's ServerUrl entry, matching how
            // create-auth-jwt.ts derives them from --base-url when not explicitly
            // overridden (domain = url.host, uri = url.origin) — kept in sync with
            // whichever environment NetworkManager is also pointed at. That CLI script has no
            // browser tab to bind to, so this default is harmless there and on mobile (deeplink/
            // MWA — no page origin exists either). On WebGL it is wrong: Phantom's extension
            // parses a raw signMessage payload that LOOKS like a SIWS message and checks the
            // declared Domain against the PAGE'S OWN origin as an anti-phishing measure —
            // confirmed by its own error, "the domain in the sign-in message does not match the
            // requesting app's origin." The game host and the API host are different domains
            // here (e.g. b05-dev-game.thecollector.fun serving the game vs
            // b05-dev-api.thecollector.fun answering /auth/*), so ServerUrl's host always fails
            // that check — Phantom refuses the request outright, before the user ever sees a
            // prompt. Below, WebGL overrides Domain/Uri with the browser's actual origin so the
            // message matches what Phantom is comparing against.
            //
            // Authority, NOT Host: Phantom compares against `window.location.host`, which INCLUDES
            // a non-default port. Measured directly against the extension — domain "localhost"
            // against an origin of "localhost:8443" is refused, "localhost:8443" is accepted.
            // Uri.Authority has exactly window.location.host's semantics (it appends the port only
            // when it isn't the scheme's default), so this stays correct on a plain https host
            // where there is no port to add.
            var serverUri = new Uri(_config.Get("ServerUrl"));
            string domain = serverUri.Host;
            string uri = serverUri.GetLeftPart(UriPartial.Authority);
#if UNITY_WEBGL
            if (!string.IsNullOrEmpty(Application.absoluteURL))
            {
                try
                {
                    var pageUri = new Uri(Application.absoluteURL);
                    // A file:// origin (a local .html build opened straight from disk, no dev
                    // server) parses without throwing but yields an empty Authority — overwriting
                    // the ServerUrl fallback with "" would send Phantom a blank domain instead of
                    // one that's merely wrong, so leave the fallback standing in that case.
                    if (!string.IsNullOrEmpty(pageUri.Authority))
                    {
                        domain = pageUri.Authority;
                        uri = pageUri.GetLeftPart(UriPartial.Authority);
                    }
                    else
                    {
                        GameLog.LogWarning($"[WalletConnect] Application.absoluteURL " +
                                           $"'{Application.absoluteURL}' has no Authority (e.g. a file:// " +
                                           "origin) — falling back to ServerUrl's host for the SIWS domain; " +
                                           "Phantom will likely refuse it.");
                    }
                }
                catch (Exception e)
                {
                    GameLog.LogWarning($"[WalletConnect] Could not parse Application.absoluteURL " +
                                       $"'{Application.absoluteURL}' ({e.Message}) — falling back to " +
                                       "ServerUrl's host for the SIWS domain; Phantom will likely refuse it.");
                }
            }
#endif
            var payload = new SignInPayload
            {
                Domain = domain,
                Address = walletAddress,
                Uri = uri,
                Statement = _siwsStatement,
                Version = _siwsVersion,
                ChainId = string.IsNullOrEmpty(_config.Get("SwisChainId")) ? null : _config.Get("SwisChainId"),
                Nonce = nonce,
                IssuedAt = DateTime.UtcNow.ToString("o"),
            };

            string siwsMessage = BuildSiwsMessage(payload, walletAddress);
            byte[] siwsBytes = Encoding.UTF8.GetBytes(siwsMessage);
            byte[] signedBytes = await Web3.Wallet.SignMessage(siwsBytes);
            if (signedBytes == null || signedBytes.Length < 64)
            {
                // Same as the connect-cancel path above: fire a terminal event so the login
                // flow doesn't hang on a silently-abandoned signature prompt.
                GameLog.LogWarning("[WalletConnect] Sign-in returned no signature (user likely cancelled).");
                OnWalletConnectError?.Invoke(new OperationCanceledException("Wallet signature cancelled."));
                return;
            }

            // Trailing 64 bytes are the ed25519 signature, robust whether the
            // wallet returns the bare signature or a `message || signature`
            // envelope — same extraction the SDK's own SIWS fallback uses.
            var signature = new byte[64];
            Array.Copy(signedBytes, signedBytes.Length - 64, signature, 0, 64);

            // The wallet that SIGNED must be the wallet that CONNECTED. Nothing upstream of here
            // guarantees that on WebGL: a second extension can patch signMessage on the connected
            // wallet's own injected provider (measured with Backpack over Phantom — see
            // WrongSignerMessage), answer the prompt itself and return a signature from a
            // different account. The server rejects that anyway, but only as an opaque verify
            // failure; catching it here is what lets the user be told what to actually do.
            if (!SignatureBelongsTo(connectedAccount, siwsBytes, signature))
            {
#if UNITY_WEBGL
                // Aborting is safe precisely BECAUSE this check mirrors the server's: /auth/verify
                // is handed SignedMessage = base64(siwsBytes) and this same signature, so a
                // signature that fails here fails there too. Nothing is being refused that would
                // otherwise have succeeded — it is refused ~200ms earlier, with a cause attached.
                GameLog.LogError($"[WalletConnect] The signature does NOT verify against the " +
                                 $"connected account {walletAddress} — another wallet signed this " +
                                 "message. Not sending it to /auth/verify.");
                OnWalletConnectError?.Invoke(new WrongSignerException(WrongSignerMessage()));
                return;
#else
                // Mobile has no equivalent of one extension patching another's provider, and the
                // check has never been exercised against a deeplink/MWA wallet's signed payload —
                // so here it only reports. A warning, not an error: this path still continues.
                GameLog.LogWarning($"[WalletConnect] The signature does not verify against the " +
                                   $"connected account {walletAddress} — sending it to " +
                                   "/auth/verify anyway and letting the server be the judge.");
#endif
            }

            var signInResult = new SignInResult
            {
                Address = walletAddress,
                SignedMessage = Convert.ToBase64String(siwsBytes),
                Signature = Convert.ToBase64String(signature),
                SignatureType = "ed25519",
            };

            GameLog.Log(
                $"[WalletConnect] Signed in as {walletAddress}. Exchanging signature for an access token...");
            await ExchangeSignInForToken(connectedAccount, signInResult, payload);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[WalletConnect] Sign-in failed: {e.Message}");

            // On Android/MWA, a declined sign_messages (or a declined reauthorize attempted
            // as part of it) throws MwaRpcException rather than the signedBytes==null path
            // above ever running — see SolanaMobileWalletAdapter.RunPrivileged. SessionClosed
            // covers the same session dropping mid-approval instead of a proper decline (see
            // ConnectWalletForSignIn's own comment above). Recognizing these codes here is what
            // lets LoginScene.HandleWalletConnectError classify this as SignCancelled instead of
            // SignFailed.
            if (e is MwaRpcException { Code: MwaErrorCodes.NotSigned or MwaErrorCodes.AuthorizationFailed or MwaErrorCodes.SessionClosed })
                OnWalletConnectError?.Invoke(new OperationCanceledException("Wallet signature cancelled.", e));
            else
                OnWalletConnectError?.Invoke(e);
        }
    }

    private static bool IsAlphanumeric(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (var c in value)
            if (!char.IsLetterOrDigit(c)) return false;
        return true;
    }

    /// <summary>Whether <paramref name="signature"/> is a valid ed25519 signature by
    /// <paramref name="account"/> over <paramref name="message"/>. Fail-soft by design: an
    /// exception here means this client could not perform the check, not that the signature is
    /// bad, so it answers true and lets the server be the judge — the guard exists to explain a
    /// rejection that would happen anyway, never to invent one.</summary>
    private static bool SignatureBelongsTo(Account account, byte[] message, byte[] signature)
    {
        try
        {
            return account.PublicKey.Verify(message, signature);
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[WalletConnect] Could not verify the signature locally " +
                               $"({e.Message}) — letting /auth/verify decide.");
            return true;
        }
    }

    /// <summary>
    /// Full sign-in: <see cref="ConnectWalletForSignIn"/> then <see cref="SignMessage"/> — kept
    /// as a single call for existing callers (e.g. LoginConnectView) that don't need a pause
    /// between the two approvals. Each half already fires OnWalletConnectError on its own
    /// failure/cancellation, so this only needs to stop early on a null connect.
    /// </summary>
    public async UniTask SignIn(MobileWalletRoute route = MobileWalletRoute.Auto)
    {
        var connectedAccount = await ConnectWalletForSignIn(route);
        if (connectedAccount == null) return;
        await SignMessage(connectedAccount);
    }

    /// <summary>
    /// Builds a Sign-In-With-Solana message from the payload, matching the SIWS /
    /// EIP-4361 text layout. Ported from (private, otherwise inaccessible)
    /// SolanaMobileWalletAdapter.BuildSiwsMessage — kept byte-for-byte identical
    /// so the message this signs matches what a native-SIWS wallet would have
    /// signed, and what the backend's /auth/verify expects to validate.
    /// </summary>
    private static string BuildSiwsMessage(SignInPayload p, string addressBase58)
    {
        string address = !string.IsNullOrEmpty(p.Address) ? p.Address : addressBase58;
        var sb = new StringBuilder();
        sb.Append($"{p.Domain} wants you to sign in with your Solana account:\n");
        sb.Append(address);
        if (!string.IsNullOrEmpty(p.Statement))
            sb.Append($"\n\n{p.Statement}");

        var fields = new System.Collections.Generic.List<string>();
        if (!string.IsNullOrEmpty(p.Uri)) fields.Add($"URI: {p.Uri}");
        if (!string.IsNullOrEmpty(p.Version)) fields.Add($"Version: {p.Version}");
        if (!string.IsNullOrEmpty(p.ChainId)) fields.Add($"Chain ID: {p.ChainId}");
        if (!string.IsNullOrEmpty(p.Nonce)) fields.Add($"Nonce: {p.Nonce}");
        if (!string.IsNullOrEmpty(p.IssuedAt)) fields.Add($"Issued At: {p.IssuedAt}");
        if (!string.IsNullOrEmpty(p.ExpirationTime)) fields.Add($"Expiration Time: {p.ExpirationTime}");
        if (!string.IsNullOrEmpty(p.NotBefore)) fields.Add($"Not Before: {p.NotBefore}");
        if (!string.IsNullOrEmpty(p.RequestId)) fields.Add($"Request ID: {p.RequestId}");
        if (fields.Count > 0)
            sb.Append("\n\n").Append(string.Join("\n", fields));

        if (p.Resources != null && p.Resources.Length > 0)
        {
            sb.Append("\nResources:");
            foreach (var r in p.Resources)
                sb.Append($"\n- {r}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// POST /auth/nonce { walletAddress, chainId? } → { nonce }, via RestService.
    /// Public (not just an internal step of SignIn()) since it's pure REST with no
    /// wallet-adapter dependency — unlike the rest of the sign-in flow, it's
    /// directly testable in the Editor's default Standalone Play Mode target. See
    /// WalletConnectTest.cs.
    /// </summary>
    public UniTask<string> FetchNonce(string walletAddress) =>
        RestService.FetchNonce(_config.Get("ServerUrl"), walletAddress, _config.Get("SwisChainId"));

    /// <summary>
    /// POST /auth/verify { input: SignInPayload, output: { account, signedMessage, signature, signatureType } }
    /// → { accessToken, user }. Per create-auth-jwt.ts, signedMessage/signature must be
    /// base58 — but SignInResult (from the Solana Unity SDK) returns them base64-encoded,
    /// so both are decoded and re-encoded here before sending.
    /// </summary>
    private async UniTask ExchangeSignInForToken(Account account, SignInResult signInResult, SignInPayload payload)
    {
        try
        {
            byte[] signedMessageBytes = Convert.FromBase64String(signInResult.SignedMessage);
            byte[] signatureBytes = Convert.FromBase64String(signInResult.Signature);
            string walletAddress = account.PublicKey.ToString();

            var verifyRequest = new SiwsVerifyRequest
            {
                Input = payload,
                Output = new SiwsVerifyOutput
                {
                    Account = new SiwsVerifyAccount { Address = walletAddress, PublicKey = walletAddress },
                    SignedMessage = Base58Encoding.Encode(signedMessageBytes),
                    Signature = Base58Encoding.Encode(signatureBytes),
                    SignatureType = string.IsNullOrEmpty(signInResult.SignatureType)
                        ? "ed25519"
                        : signInResult.SignatureType,
                },
            };

            var authResponse = await RestService.VerifySignIn(_config.Get("ServerUrl"), verifyRequest);
            if (string.IsNullOrEmpty(authResponse?.AccessToken))
            {
                // Terminal failure — must fire OnWalletConnectError, or LoginScene hangs
                // with its handlers still subscribed and the button stuck disabled.
                var error = "/auth/verify succeeded but returned no accessToken.";
                GameLog.LogError($"[WalletConnect] {error}");
                OnWalletConnectError?.Invoke(new InvalidOperationException(error));
                return;
            }

            GameLog.Log($"[WalletConnect] Authenticated as {authResponse.User?.WalletAddress}. Access token received.");
            NetworkManager.Instance.SetAuthToken(authResponse.AccessToken);
            OnAuthenticated?.Invoke(authResponse.AccessToken);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[WalletConnect] Auth token exchange failed: {e.Message}");
            OnWalletConnectError?.Invoke(e);
        }
    }

    /// <summary>Points Phantom's app_url at this environment's own site before any connect —
    /// app_url is what Phantom SHOWS THE USER, and the SDK's default is the SDK's own GitHub
    /// repo. Per-environment, so it comes from ServerConfig. See PATCHES.md, "Game-side".</summary>
    private void ApplyPhantomAppMetaData()
    {
        var adapterOptions = Web3.Instance?.solanaWalletAdapterOptions;
        var options = adapterOptions?.phantomWalletOptions;
        if (adapterOptions == null) return;

        var metaDataUrl = _config?.Get("PhantomAppMetaDataUrl");
        if (string.IsNullOrEmpty(metaDataUrl))
        {
            GameLog.LogWarning(
                "[WalletConnect] ServerConfig has no PhantomAppMetaDataUrl for the current environment — " +
                $"the wallet's Connect screen will show whatever is in the scene ({options?.AppMetaDataUrl}).");
            return;
        }

        // app_url is what the WALLET SHOWS THE USER, so every deeplink wallet needs it, not just
        // Phantom — Backpack's Connect screen reads the same parameter.
        if (options != null) options.AppMetaDataUrl = metaDataUrl;
        if (adapterOptions.backpackWalletOptions != null)
            adapterOptions.backpackWalletOptions.AppMetaDataUrl = metaDataUrl;
    }

    /// <summary>Whether a Phantom-deeplink session already exists, i.e. whether a login can
    /// resume without Phantom's Connect screen. Wrapped so callers never learn where the
    /// session is stored.</summary>
    public static bool HasPhantomDeepLinkSession()
        => SolanaWalletAdapter.PhantomDeepLinkSession.HasSession(
            SolanaWalletAdapter.PhantomDeepLinkSession.PhantomSessionKeyPrefix);

    /// <summary>Same question for Backpack, which keeps its own session namespace.</summary>
    public static bool HasBackpackDeepLinkSession()
        => SolanaWalletAdapter.PhantomDeepLinkSession.HasSession(
            SolanaWalletAdapter.PhantomDeepLinkSession.BackpackSessionKeyPrefix);

    /// <summary>Whether ANY deeplink wallet can resume, i.e. whether "which wallet?" is already
    /// answered and the login may skip the bottom sheet.</summary>
    public static bool HasAnyDeepLinkSession()
        => SolanaWalletAdapter.PhantomDeepLinkSession.HasAnySession();

    /// <summary>LOCAL PATCH (see PATCHES.md P16). A connect failure whose MESSAGE is the payload:
    /// it names the wallet that went silent. Its own type so LoginScene can map it to an ErrorKind
    /// the UI does not overwrite from the message catalog — a plain Exception was reported as
    /// ConnectFailed and the name was replaced by "We couldn't connect your wallet."</summary>
    public class WalletUnresponsiveException : Exception
    {
        public WalletUnresponsiveException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>A signature that came back signed by an account other than the one we connected.
    /// Its own type so LoginScene can map it to a kind whose popup keeps this runtime message —
    /// a plain Exception lands on SignFailed and is rewritten to the generic verify-failed copy,
    /// which explains nothing about what actually happened. See <see cref="WrongSignerMessage"/>.</summary>
    public class WrongSignerException : Exception
    {
        public WrongSignerException(string message) : base(message) { }
    }

    /// <summary>Popup text for the case a second wallet extension answers a signature request
    /// aimed at the connected one. Measured on WebGL with Phantom + Backpack both installed:
    /// connect resolves to Phantom and returns Phantom's account, then Backpack intercepts
    /// signMessage on Phantom's own injected provider, shows the SIWS text in its own UI and
    /// signs with ITS account — so /auth/verify gets a signature that does not match the address
    /// inside the message. Naming the remedy matters here: nothing the game does can stop another
    /// extension from patching a provider it does not own.</summary>
    public static string WrongSignerMessage()
        => LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WRONG_SIGNER",
            "Another wallet extension answered the signature request, so the message was signed by " +
            "a different account. Disable or lock the other wallet (Backpack is the usual one) and " +
            "try again, or switch to that wallet instead.");

    /// <summary>Popup text for a wallet that opened and never answered (MwaErrorCodes
    /// .WalletNeverAnswered). Names the wallet and points at the one action that helps.</summary>
    public static string UnresponsiveWalletMessage(string walletName)
        => LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WALLET_UNRESPONSIVE_NAMED",
            $"{walletName} did not respond to the connection request. Please try again, or choose " +
            "a different wallet.", walletName);

    /// <summary>LOCAL PATCH (see PATCHES.md P17). Popup text for a wallet that cannot complete a
    /// connect at all. Lives beside the unresponsive copy so both wallet-name sentences are in
    /// one place, and here rather than in the SDK, which only knows package ids.</summary>
    public static string UnsupportedWalletMessage(string walletName)
        => LanguageManager.Localized(LanguageManager.StringTableId.Message, "LOGIN_WALLET_UNSUPPORTED_NAMED",
            $"{walletName} can't sign in from an app on Android yet. Please choose another wallet.", walletName);

    /// <summary>Whether a picked wallet can complete a connect at all — see
    /// MwaWalletIdentity.IsConnectUnsupported. Wrapped like the route questions, so the app layer
    /// asks WalletConnect instead of reaching into the SDK.</summary>
    public static bool IsConnectUnsupported(string walletPackage)
        => MwaWalletIdentity.IsConnectUnsupported(walletPackage);

    /// <summary>Forgets the remembered wallet after a pick was blocked. Without this a device that
    /// already remembers the blocked wallet takes the UseRemembered path forever and the sheet
    /// never asks again.</summary>
    public static void ForgetBlockedWallet(string walletPackage)
    {
        GameLog.LogWarning($"{WalletLog.Pick} forgetting remembered wallet {walletPackage} — it " +
                           "cannot complete a connect, so the next login must ask again.");
        MwaWalletIdentity.ClearCachedWalletPackage();
    }

    /// <summary>Scans the installed wallets and decides what to do about "which wallet" — see
    /// WalletPickPlan. Opens NOTHING; that is the whole point of splitting the question from the
    /// launch. Logs the scan and the verdict, including why.</summary>
    public static WalletPickPlan PlanWalletPick(out System.Collections.Generic.IReadOnlyList<InstalledWallet> installed)
    {
        installed = MwaInstalledWallets.Query();
        var remembered = MwaWalletIdentity.CachedWalletPackage();
        var plan = WalletPickPlan.Decide(remembered, installed);

        GameLog.Log($"{WalletLog.Pick} scan found {installed.Count} wallet(s): " +
                    $"{MwaInstalledWallets.Describe(installed)}");
        GameLog.Log($"{WalletLog.Pick} remembered={remembered ?? "<none>"} → {plan}");
        return plan;
    }

    /// <summary>Which protocol a wallet the user just picked speaks. Wrapped so the UI layer
    /// depends on one app-level call, not on SDK internals.</summary>
    public static MobileWalletRoute RouteForPickedWallet(string walletPackage)
        => SolanaWalletAdapter.RouteForPickedWallet(walletPackage);

    /// <summary>Which protocol the next login should talk. Single source of truth — see
    /// SolanaWalletAdapter.ResolveMobileWalletRoute. Wrapped so LoginScene depends on one
    /// app-level call, not on SDK internals.</summary>
    /// <param name="context">Unattended resume must not be able to open a wallet app.</param>
    public static MobileWalletRoute ResolveMobileWalletRoute(
        MobileWalletRouteContext context = MobileWalletRouteContext.ConnectCeremony)
        => SolanaWalletAdapter.ResolveMobileWalletRoute(context);

    /// <summary>One-time upgrade after a successful MWA connect: re-connect over Phantom's own
    /// deeplink so every later login and transaction is silent. FAIL-SOFT — never throws, never
    /// fires OnWalletConnectError; returns null and the caller keeps its MWA account.
    ///
    /// Tested 2026-09-14 and ruled out: forcing every route back to MWA (i.e. skipping this
    /// upgrade) does NOT stop Phantom Android showing "Couldn't fetch network fee" / "problem
    /// estimating the fee" on devnet. The banner follows neither the transport nor anything in
    /// the transaction (the priority fee was A/B'd on device too) — don't re-run either
    /// experiment. See phantom/discussions/264, where Phantom's own maintainers call it an
    /// unfixed issue with their simulation and fee estimation on devnet.
    ///
    /// Re-investigated 2026-09-14 from the transaction side, and every client-side variable came
    /// back clean — treat this as a CLOSED case and don't spend a third day on it:
    ///   - The banner is cosmetic. Phantom only signs here (CollectorClient.SignThenSendAsync
    ///     broadcasts), and of the program's last 300 devnet transactions 299 confirmed — 39 of
    ///     them on the day of the reported screenshot, 0 failures. The 1 failure was unrelated
    ///     (2026-09-04, Custom 57).
    ///   - Replaying a real client-built transaction through simulateTransaction on devnet
    ///     (sigVerify:false, replaceRecentBlockhash:true) executes all three ComputeBudget
    ///     instructions and reaches the program, returning an ordinary Anchor error from moved-on
    ///     state — not a sanitize, precompile, or blockhash failure. Devnet can simulate what we
    ///     send.
    ///   - getFeeForMessage on devnet prices CollectorClient's exact prefix
    ///     (SetComputeUnitLimit 1.4M + SetComputeUnitPrice 1000 + RequestHeapFrame 256KB) at 6400
    ///     lamports. The ComputeBudget instructions do not break fee estimation.
    ///   - WalletProviderConfig's devnet RPC (rpc.magicblock.app/devnet) is genuine Solana devnet:
    ///     its genesis hash matches, and its blockhashes return isBlockhashValid:true on an
    ///     unrelated devnet provider. Not an ephemeral-rollup endpoint.
    ///   - Cluster is advertised correctly on BOTH transports: cluster=devnet on the Phantom
    ///     deeplink, solana:devnet (CAIP-2) over MWA. The vendored SDK is 1.3.0 and already
    ///     carries Solana.Unity-SDK PR #288, so the Seeker wrong-network bug (issue #287) does
    ///     not apply.
    ///   - CollectorProgramId matches the-collector-smart-contract's scripts/constants.ts and the
    ///     account is executable on devnet; the signing wallets are funded.
    ///   - Phantom itself was confirmed on Devnet (Settings > Developer Settings > Testnet Mode),
    ///     so a devnet-blockhash-against-testnet-RPC mismatch — which does reproduce both strings
    ///     exactly, getFeeForMessage returning null — is NOT what is happening here.
    /// phantom/discussions/488 (2026-04-12) has the same shape on Phantom v26.11.1: the reporter's
    /// own simulateTransaction passes, the transaction lands every time, and only Phantom's
    /// internal simulation reports failure. Phantom never fixed it. Note also that Phantom mobile
    /// emits nothing to logcat for simulation (solana.stackexchange.com/questions/22685) — the
    /// desktop extension gives far better error text if this ever needs reproducing again.
    /// The one test that would close this conclusively is running the same flow on MAINNET: if the
    /// fee row populates there with unchanged code, it is the cluster and nothing else.</summary>
    public async UniTask<Account> TryUpgradeToPhantomDeepLink()
    {
        if (Web3.Instance == null) return null;

        // Nothing to gain if a session already exists — and re-connecting would cost the user a
        // Connect prompt they should never see again after the first login.
        if (HasPhantomDeepLinkSession()) return null;

        ApplyPhantomAppMetaData();

        try
        {
            var account = await Web3.Instance.LoginWalletAdapter(MobileWalletRoute.PhantomDeepLink);
            if (account == null)
            {
                GameLog.LogWarning(
                    "[WalletConnect] Phantom deeplink upgrade returned no account (user likely declined " +
                    "the second Connect prompt). Continuing on the Mobile Wallet Adapter session — " +
                    "transactions will keep re-prompting Connect until the upgrade succeeds.");
                return null;
            }

            GameLog.Log("[WalletConnect] Phantom deeplink session established — later logins and transactions are one tap.");
            return account;
        }
        catch (Exception e)
        {
            GameLog.LogWarning(
                $"[WalletConnect] Phantom deeplink upgrade failed: {e.Message}. Continuing on the " +
                "Mobile Wallet Adapter session (unchanged behavior); the upgrade will be retried on the next connect.");
            return null;
        }
    }

    /// <summary>Disconnects locally and clears the cached session. Does not revoke wallet-side approval.</summary>
    public async UniTask DisconnectWallet()
    {
        // Cleared unconditionally and BEFORE the adapter teardown: the case that needs it most
        // is a stale Phantom session while the active wallet is MWA, where no PhantomDeepLink
        // instance exists for the SDK's teardown to reach. This is what lets "Switch wallet" switch.
        SolanaWalletAdapter.PhantomDeepLinkSession.ClearAllSessions();

        // Same reason the session goes: a surviving identity would still resolve to the wallet
        // the user just asked to leave. Done here too because the SDK's own reset only runs when
        // the active internal wallet is the Mobile Wallet Adapter.
        _lastChooserPackage = null;
        MwaWalletIdentity.Reset();
        MwaWalletIdentity.ClearCachedWalletPackage();

        // MWA persists pk + auth_token on its own; the SDK only clears them when the ACTIVE wallet is
        // MWA. After a deeplink upgrade nothing reaches them, and the next MWA pick's fast path
        // returns the previous wallet's key without opening anything.
        await SolanaWalletAdapter.ClearCachedSession();

        if (Web3.Instance == null) return;
        await Web3.Instance.DisconnectWalletAdapter();
    }

    private void HandleLogin(Account account)
    {
        GameLog.Log($"[WalletConnect] Wallet connected: {account.PublicKey}");
        OnWalletConnected?.Invoke(account);
    }

    private void HandleLogout()
    {
        GameLog.Log("[WalletConnect] Wallet disconnected.");
        OnWalletDisconnected?.Invoke();
    }

}
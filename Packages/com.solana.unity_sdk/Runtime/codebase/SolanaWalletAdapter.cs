using System;
using System.Threading.Tasks;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    
    [Serializable]
    public class SolanaWalletAdapterOptions
    {
        public SolanaMobileWalletAdapterOptions solanaMobileWalletAdapterOptions;
        public SolanaWalletAdapterWebGLOptions solanaWalletAdapterWebGLOptions;
        public PhantomWalletOptions phantomWalletOptions;

        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). Null on a scene saved before this field
        /// existed; the adapter substitutes the defaults rather than failing the route.</summary>
        public BackpackWalletOptions backpackWalletOptions;
    }

    /// <summary>LOCAL PATCH (see PATCHES.md #7). Which mobile wallet protocol Android should
    /// talk; the platform used to be the only input, so Android could only ever use MWA.
    /// <see cref="Auto"/> is the default and keeps the pre-patch behavior exactly.</summary>
    public enum MobileWalletRoute
    {
        Auto = 0,
        MobileWalletAdapter = 1,
        PhantomDeepLink = 2,

        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). Backpack declares solana-wallet: but never
        /// answers an MWA association, so it needs its own deeplink like Phantom does.</summary>
        BackpackDeepLink = 3
    }

    /// <summary>Which deeplink wallet a route asks for. <see cref="None"/> means Mobile Wallet
    /// Adapter — the value every pre-existing route keeps.</summary>
    public enum DeepLinkWalletKind
    {
        None = 0,
        Phantom = 1,
        Backpack = 2
    }

    /// <summary>LOCAL PATCH (see PATCHES.md #32). WHO is watching. A connect ceremony is a tap
    /// the user just made, so opening a wallet is expected; an unattended resume runs by itself
    /// at app launch, where opening a wallet is a bug.</summary>
    public enum MobileWalletRouteContext
    {
        ConnectCeremony = 0,
        UnattendedResume = 1
    }

    public class SolanaWalletAdapter: WalletBase
    {
        private readonly WalletBase _internalWallet;

        public event Action OnWalletDisconnected;
        public event Action OnWalletReconnected;

        /// <summary>
        /// Creates a cross-platform wallet adapter.
        /// </summary>
        /// <param name="authCache">
        /// Optional Mobile Wallet Adapter auth-token cache. Forwarded to the
        /// Android <see cref="SolanaMobileWalletAdapter"/>. Ignored on WebGL
        /// and iOS since those platforms do not use MWA bearer tokens. When
        /// left <c>null</c> the SDK falls back to
        /// <see cref="PlayerPrefsAuthCache"/>. Pass a custom
        /// <see cref="IMwaAuthCache"/> (e.g. Android Keystore /
        /// EncryptedSharedPreferences) for production builds that need
        /// encryption at rest.
        /// </param>
        /// <param name="walletSelectionCache">
        /// Optional cache for the user's wallet package selection. Forwarded to
        /// the Android <see cref="SolanaMobileWalletAdapter"/>. Ignored on
        /// other platforms. When left <c>null</c> the SDK falls back to
        /// <see cref="PlayerPrefsMwaWalletSelectionCache"/>.
        /// </param>
        /// <param name="route">
        /// LOCAL PATCH (see PATCHES.md #7). Android only: which mobile wallet protocol to use —
        /// see <see cref="MobileWalletRoute"/>. Defaults to Auto (pre-patch behavior).</param>
        /// <param name="context">
        /// LOCAL PATCH (see PATCHES.md #32). Whether a user is watching: outside a connect
        /// ceremony the deeplink wallet may never open Phantom on its own.</param>
        public SolanaWalletAdapter(SolanaWalletAdapterOptions options, RpcCluster rpcCluster = RpcCluster.DevNet, string customRpcUri = null, string customStreamingRpcUri = null, bool autoConnectOnStartup = false, IMwaAuthCache authCache = null, IMwaWalletSelectionCache walletSelectionCache = null, MobileWalletRoute route = MobileWalletRoute.Auto, MobileWalletRouteContext context = MobileWalletRouteContext.ConnectCeremony) : base(rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup)
        {
            #if UNITY_ANDROID
            #pragma warning disable CS0618
            var deepLinkWallet = DeepLinkWalletForRoute(route);
            if (deepLinkWallet != DeepLinkWalletKind.None)
                _internalWallet = CreateDeepLinkWallet(deepLinkWallet, options, rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup, AllowsInteractiveConnect(context));
            else
                _internalWallet = new SolanaMobileWalletAdapter(options.solanaMobileWalletAdapterOptions, rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup, authCache, walletSelectionCache);
            #elif UNITY_WEBGL
            #pragma warning disable CS0618
            _internalWallet = new SolanaWalletAdapterWebGL(options.solanaWalletAdapterWebGLOptions, rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup);
            #elif UNITY_IOS
            #pragma warning disable CS0618
            // iOS has no MWA at all, so a non-deeplink route still lands on Phantom, as before.
            var iosWallet = DeepLinkWalletForRoute(route);
            _internalWallet = CreateDeepLinkWallet(iosWallet == DeepLinkWalletKind.None ? DeepLinkWalletKind.Phantom : iosWallet, options, rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup, AllowsInteractiveConnect(context));
            #else
            #endif

            #if UNITY_ANDROID
            if (_internalWallet is SolanaMobileWalletAdapter mobileAdapter)
            {
                mobileAdapter.OnWalletDisconnected += () => OnWalletDisconnected?.Invoke();
                mobileAdapter.OnWalletReconnected += () => OnWalletReconnected?.Invoke();
            }
            #endif
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #7, #46). The adapter choice as a pure function of
        /// the route, extracted out of the <c>#if UNITY_ANDROID</c> block purely so it is testable
        /// in the Editor. Only the deeplink routes divert; every other value keeps MWA.</summary>
        internal static DeepLinkWalletKind DeepLinkWalletForRoute(MobileWalletRoute route)
            => route switch
            {
                MobileWalletRoute.PhantomDeepLink => DeepLinkWalletKind.Phantom,
                MobileWalletRoute.BackpackDeepLink => DeepLinkWalletKind.Backpack,
                _ => DeepLinkWalletKind.None
            };

        // Missing options are substituted rather than thrown on: a scene saved before the wallet
        // existed would otherwise take down the whole login instead of one wallet's defaults.
        private static WalletBase CreateDeepLinkWallet(DeepLinkWalletKind wallet,
            SolanaWalletAdapterOptions options, RpcCluster rpcCluster, string customRpcUri,
            string customStreamingRpcUri, bool autoConnectOnStartup, bool allowInteractiveConnect)
        {
            if (wallet == DeepLinkWalletKind.Backpack)
            {
                var backpackOptions = options.backpackWalletOptions ?? new BackpackWalletOptions();
                if (options.backpackWalletOptions == null)
                    Debug.LogWarning("[WalletRoute] the scene has no backpackWalletOptions — " +
                                     "falling back to the built-in Backpack defaults.");
                return new BackpackDeepLink(backpackOptions, rpcCluster, customRpcUri,
                    customStreamingRpcUri, autoConnectOnStartup, allowInteractiveConnect);
            }

            return new PhantomDeepLink(options.phantomWalletOptions, rpcCluster, customRpcUri,
                customStreamingRpcUri, autoConnectOnStartup, allowInteractiveConnect);
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #32). Whether the deeplink wallet may open Phantom
        /// by itself. Only inside a connect ceremony, where the user just asked for one.</summary>
        internal static bool AllowsInteractiveConnect(MobileWalletRouteContext context)
            => context == MobileWalletRouteContext.ConnectCeremony;

        /// <summary>LOCAL PATCH (see PATCHES.md #33). Releases the internal wallet's Unity-global
        /// handlers when this adapter is thrown away without ever becoming the active wallet.
        /// Idempotent; a no-op for every wallet that registers none.</summary>
        public void Teardown()
        {
            // Pattern-matches BackpackDeepLink too — it derives from PhantomDeepLink, and its
            // Unity-global handlers are the base class's, registered in the base constructor.
            if (_internalWallet is PhantomDeepLink deepLink)
                deepLink.Teardown();
        }

        protected override Task<Account> _Login(string password = null)
        {
            if (_internalWallet != null)
                return _internalWallet.Login(password);
            throw new NotImplementedException();
        }

        protected override Task<Transaction> _SignTransaction(Transaction transaction)
        {
            if (_internalWallet != null)
                return _internalWallet.SignTransaction(transaction);
            throw new NotImplementedException();
        }

        protected override Task<Transaction[]> _SignAllTransactions(Transaction[] transactions)
        {
            if (_internalWallet != null)
                return _internalWallet.SignAllTransactions(transactions);
            throw new NotImplementedException();
        }

        public override Task<byte[]> SignMessage(byte[] message)
        {
            if (_internalWallet != null)
                return _internalWallet.SignMessage(message);
            throw new NotImplementedException();
        }

        /// <summary>
        /// Signs multiple arbitrary messages in a single wallet round-trip (Android MWA only),
        /// the batch counterpart to <see cref="SignMessage"/> and the equivalent of the React
        /// Native SDK's <c>signMessages</c>. Returns one signed payload per input message.
        /// </summary>
        public async Task<byte[][]> SignMessages(byte[][] messages)
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
                return await mobileAdapter.SignMessages(messages);
            if (_internalWallet != null)
                throw new NotImplementedException();
            return null;
        }

        protected override Task<Account> _CreateAccount(string mnemonic = null, string password = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Disconnects locally: clears the cached session (in-memory token, cached public key,
        /// auth-token cache, remembered wallet). Does NOT revoke wallet-side — use
        /// <see cref="DeauthorizeWallet"/> for that. The next <c>Login()</c> re-prompts.
        /// When active, also nulls <c>Web3.Wallet</c> (fires <c>Web3.OnLogout</c> / <c>OnWalletChangeState</c>).
        /// </summary>
        public async Task DisconnectWallet()
        {
            base.Logout();
            if (_internalWallet is SolanaMobileWalletAdapter mobileAdapter)
                await mobileAdapter.DisconnectWallet();
            else
                _internalWallet?.Logout();
            DetachFromWeb3IfActive();
        }

        /// <summary>
        /// <see cref="WalletBase"/> override; performs the same local clear as
        /// <see cref="DisconnectWallet"/>.
        /// </summary>
        public override void Logout() => DisconnectWallet().GetAwaiter().GetResult();

        /// <summary>
        /// Revokes the authorization wallet-side and clears local state (Android MWA only),
        /// firing <c>OnWalletDisconnected</c>. For a local-only disconnect use
        /// <see cref="DisconnectWallet"/>. When active, also nulls <c>Web3.Wallet</c>.
        /// </summary>
        public async Task DeauthorizeWallet()
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
            {
                await mobileAdapter.DeauthorizeWallet();
                DetachFromWeb3IfActive();
                return;
            }
            if (_internalWallet != null)
                throw new NotImplementedException();
            // No internal wallet configured - nothing to deauthorize
        }

        // Null Web3.Wallet when this adapter is the active one. No-op when standalone
        // or when a different wallet is active.
        private void DetachFromWeb3IfActive()
        {
            if (Web3.Instance != null && ReferenceEquals(Web3.Instance.WalletBase, this))
                Web3.Instance.WalletBase = null;
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #13b, #17). Instance-free view of the Phantom
        /// session in PlayerPrefs: the case that most needs clearing is a stale session while the
        /// active wallet is MWA, where no <see cref="PhantomDeepLink"/> instance exists to ask.</summary>
        public static class PhantomDeepLinkSession
        {
            /// <summary>LOCAL PATCH (see PATCHES.md "P16"). The two session namespaces in use. Kept
            /// here, not derived from a wallet's display name, so a rename cannot log users out.</summary>
            public const string PhantomSessionKeyPrefix = PhantomDeepLink.DefaultSessionKeyPrefix;
            public const string BackpackSessionKeyPrefix = "backpack";

            /// <summary>True when PlayerPrefs holds a COMPLETE session for that wallet — all four
            /// keys. Without the keypair and the wallet's encryption key nothing can be decrypted,
            /// so a partial session must not pin the route to a deeplink (PATCHES.md #34).</summary>
            public static bool HasSession(string sessionKeyPrefix)
            {
                foreach (var key in PhantomDeepLink.SessionKeysFor(sessionKeyPrefix))
                    if (string.IsNullOrEmpty(PlayerPrefs.GetString(key, null)))
                        return false;
                return true;
            }

            /// <summary>Whether ANY deeplink wallet has a resumable session — the question
            /// "may the login skip the wallet question?" (see LoginScene.DecideWalletRouteAsync).</summary>
            public static bool HasAnySession()
                => HasSession(PhantomSessionKeyPrefix) || HasSession(BackpackSessionKeyPrefix);

            /// <summary>Clears one wallet's namespace. "Switch wallet" clears EVERY namespace via
            /// <see cref="ClearAllSessions"/> — leaving one behind would re-pin the next login.</summary>
            public static void ClearSession(string sessionKeyPrefix)
            {
                Debug.Log($"[PhantomRoute] clearing '{sessionKeyPrefix}' deeplink session " +
                          $"(had one: {HasSession(sessionKeyPrefix)}).");
                foreach (var key in PhantomDeepLink.SessionKeysFor(sessionKeyPrefix))
                    PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }

            /// <summary>Every deeplink wallet's session at once.</summary>
            public static void ClearAllSessions()
            {
                ClearSession(PhantomSessionKeyPrefix);
                ClearSession(BackpackSessionKeyPrefix);
            }
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #28, #32). The deeplink when a usable Phantom
        /// session exists, or — in a connect ceremony ONLY — when the cached wallet is Phantom:
        /// with no session that means connecting, i.e. opening Phantom unattended.</summary>
        public static MobileWalletRoute ResolveMobileWalletRoute(
            MobileWalletRouteContext context = MobileWalletRouteContext.ConnectCeremony)
        {
            var hasPhantomSession = PhantomDeepLinkSession.HasSession(
                PhantomDeepLinkSession.PhantomSessionKeyPrefix);
            var hasBackpackSession = PhantomDeepLinkSession.HasSession(
                PhantomDeepLinkSession.BackpackSessionKeyPrefix);
            var cachedPackage = MwaWalletIdentity.CachedWalletPackage();
            var route = ResolveMobileWalletRoute(hasPhantomSession, hasBackpackSession,
                cachedPackage, context);

            Debug.Log($"{WalletLog.Route} route={route} context={context} " +
                      $"phantomSession={hasPhantomSession} backpackSession={hasBackpackSession} " +
                      $"cachedWalletPackage={cachedPackage ?? "<none>"}");
            return route;
        }

        /// <summary>The decision alone, pure so it is testable. A stored session wins over the
        /// remembered package: it is proof the deeplink works, whereas the package is a guess.</summary>
        internal static MobileWalletRoute ResolveMobileWalletRoute(
            bool hasPhantomSession, bool hasBackpackSession, string cachedPackage,
            MobileWalletRouteContext context)
        {
            if (hasPhantomSession) return MobileWalletRoute.PhantomDeepLink;
            if (hasBackpackSession) return MobileWalletRoute.BackpackDeepLink;

            // Without a session the package alone means CONNECTING, i.e. opening a wallet — which
            // an unattended resume must never do on its own (PATCHES.md #32).
            if (context != MobileWalletRouteContext.ConnectCeremony) return MobileWalletRoute.Auto;

            if (MwaWalletIdentity.IsPhantom(cachedPackage)) return MobileWalletRoute.PhantomDeepLink;
            if (MwaWalletIdentity.IsBackpack(cachedPackage)) return MobileWalletRoute.BackpackDeepLink;
            return MobileWalletRoute.Auto;
        }

        /// <summary>LOCAL PATCH (see PATCHES.md, "P12"). Which protocol a wallet the user just
        /// PICKED speaks. Phantom gets its own deeplink because it never implements MWA's silent
        /// reauthorize; every other wallet keeps MWA, only now with a targeted intent.</summary>
        public static MobileWalletRoute RouteForPickedWallet(string walletPackage)
        {
            if (MwaWalletIdentity.IsPhantom(walletPackage)) return MobileWalletRoute.PhantomDeepLink;
            if (MwaWalletIdentity.IsBackpack(walletPackage)) return MobileWalletRoute.BackpackDeepLink;
            return MobileWalletRoute.Auto;
        }

        /// <summary>
        /// Clears the cached wallet-adapter session without an instance (e.g. a cached account
        /// shown before login). Local only; does not revoke wallet-side.
        /// </summary>
        public static Task ClearCachedSession() => MwaSession.ClearCachedSession();

        /// <summary>
        /// Signs AND submits transactions via the wallet (Android MWA only), returning a
        /// typed <see cref="SignAndSendTxResult"/> (Success / UserDeclined / NotSubmitted /
        /// NotSupported / …). No fallback to local signing.
        /// </summary>
        public async Task<SignAndSendTxResult> SignAndSendTransactions(
            Transaction[] transactions, SignAndSendTransactionsOptions options = null)
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
                return await mobileAdapter.SignAndSendTransactions(transactions, options);
            if (_internalWallet != null)
                throw new NotImplementedException();
            return null;
        }

        /// <summary>
        /// Clones the current authorization into a new auth_token (Android MWA only).
        /// Throws <see cref="NotSupportedException"/> if the wallet does not implement it.
        /// </summary>
        public async Task<string> CloneAuthorization()
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
                return await mobileAdapter.CloneAuthorization();
            if (_internalWallet != null)
                throw new NotImplementedException();
            return null;
        }

        /// <summary>
        /// Logs in with Sign-In-With-Solana (Android MWA only), returning the account and
        /// the SIWS result (native sign_in_result or a sign_messages fallback).
        /// </summary>
        public async Task<(Account account, SignInResult signInResult)> LoginWithSignIn(SignInPayload payload)
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
            {
                var result = await mobileAdapter.LoginWithSignIn(payload);
                // SIWS bypasses Login(), so set Account here.
                Account = result.account;
                return result;
            }
            if (_internalWallet != null)
                throw new NotImplementedException();
            return default;
        }

        public async Task ReconnectWallet()
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
            {
                await mobileAdapter.ReconnectWallet();
                return;
            }
            if (_internalWallet != null)
                throw new NotImplementedException();
            // No internal wallet configured - nothing to reconnect
        }

        /// <summary>
        /// Forwards app-focus lifecycle to platform adapters that need it.
        /// Currently used by Android MWA for silent resume checks.
        /// </summary>
        public async Task HandleApplicationFocus(bool hasFocus)
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
            {
                await mobileAdapter.HandleApplicationFocus(hasFocus);
            }
        }

        /// <summary>
        /// Queries the connected wallet's supported features and limits.
        /// </summary>
        /// <returns>
        /// A <see cref="CapabilitiesResult"/> containing wallet feature limits
        /// (MaxTransactionsPerRequest, MaxMessagesPerRequest,
        /// SupportedTransactionVersions, SupportsCloneAuthorization)
        /// when running on Android with a connected SolanaMobileWalletAdapter.
        /// Returns null when _internalWallet is null or not configured.
        /// Throws <see cref="NotImplementedException"/> when _internalWallet
        /// is non-null but is not a SolanaMobileWalletAdapter (e.g. WebGL,
        /// iOS). Callers must handle the null return case.
        /// </returns>
        public async Task<CapabilitiesResult> GetCapabilities()
        {
            var mobileAdapter = _internalWallet as SolanaMobileWalletAdapter;
            if (mobileAdapter != null)
                return await mobileAdapter.GetCapabilities();
            if (_internalWallet != null)
                throw new NotImplementedException();
            return null;
        }
    }
}

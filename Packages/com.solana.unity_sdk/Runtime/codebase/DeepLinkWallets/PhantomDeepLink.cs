using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Chaos.NaCl;
using JetBrains.Annotations;
using Merkator.Tools;
using Solana.Unity.KeyStore.Services;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;
using Solana.Unity.Wallet.Utilities;
using UnityEngine;
using Pbkdf2Params = Solana.Unity.KeyStore.Model.Pbkdf2Params;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    public class PhantomDeepLink: WalletBase
    {
        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). The one place the historical "phantom-"
        /// namespace is spelled out; every other wallet gets its own prefix and its own session.
        /// Changing this string logs every existing user out.</summary>
        internal const string DefaultSessionKeyPrefix = "phantom";

        // Suffixes, so <prefix> + <suffix> is the only way a session key is ever built. Order
        // here is the order SessionKeysFor returns and DeleteStoredSessionInfo deletes.
        private const string KeypairSuffix = "-kp-session";
        private const string SessionIdSuffix = "-session-id";
        private const string EncryptionPubKeySuffix = "-pk-encryption";
        private const string PublicKeySuffix = "-pk-session";

        // The Phantom key set, still as named consts: SolanaWalletAdapter.PhantomDeepLinkSession
        // mirrors them by name (PATCHES.md #17) and PhantomDeepLinkSessionKeyMirrorTests counts them.
        private const string TempKpPrefEntry = DefaultSessionKeyPrefix + KeypairSuffix;
        private const string SessionIdPrefEntry = DefaultSessionKeyPrefix + SessionIdSuffix;
        private const string PhantomEncryptionPubKeyPrefEntry = DefaultSessionKeyPrefix + EncryptionPubKeySuffix;
        private const string PhantomPublicKeyPrefEntry = DefaultSessionKeyPrefix + PublicKeySuffix;

        /// <summary>An empty/blank prefix would collapse a wallet's keys onto "-kp-session" and
        /// collide with every other blank-prefixed wallet, so it falls back to Phantom's.</summary>
        internal static string NormalizeSessionKeyPrefix(string sessionKeyPrefix)
            => string.IsNullOrWhiteSpace(sessionKeyPrefix)
                ? DefaultSessionKeyPrefix
                : sessionKeyPrefix.Trim();

        /// <summary>The four PlayerPrefs keys one wallet's session occupies: keypair, session id,
        /// wallet encryption key, public key — in that order.</summary>
        internal static string[] SessionKeysFor(string sessionKeyPrefix)
        {
            var prefix = NormalizeSessionKeyPrefix(sessionKeyPrefix);
            return new[]
            {
                prefix + KeypairSuffix,
                prefix + SessionIdSuffix,
                prefix + EncryptionPubKeySuffix,
                prefix + PublicKeySuffix,
            };
        }

        /// <summary>Same answer as <see cref="WalletPackageForBaseUrl"/>, but LOUD when there is
        /// none. <c>BaseUrl</c> is a scene-editable field, so a typo silently downgrades every
        /// deeplink to <c>Application.OpenURL</c> — which is how the connect URL, carrying
        /// <c>dapp_encryption_public_key</c>, used to walk through a browser (PATCHES.md #43).</summary>
        internal static string ResolveWalletPackageOrComplain(string baseUrl)
        {
            var package = WalletPackageForBaseUrl(baseUrl);
            if (!string.IsNullOrEmpty(package)) return package;

            Debug.LogError($"[PhantomRoute] no wallet app is mapped to BaseUrl '{baseUrl ?? "<null>"}' " +
                           "— every deeplink for this wallet will be handed to the OS instead of a " +
                           "targeted intent, so the connect URL (which carries " +
                           "dapp_encryption_public_key) can be opened by a browser. Fix the wallet " +
                           "options' BaseUrl, or add the host to MwaWalletIdentity.HostToPackage.");
            return null;
        }

        /// <summary>The wallet app a base URL belongs to, or null when the host is not one
        /// <see cref="MwaWalletIdentity"/> has verified — then the OS resolves the link.</summary>
        internal static string WalletPackageForBaseUrl(string baseUrl)
            => Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                ? MwaWalletIdentity.PackageFromWalletUriBase(uri)
                : null;

        /// <summary>The literal Phantom key names, so a test can pin that the prefix machinery
        /// still produces exactly the strings shipped before it existed.</summary>
        internal static string[] PhantomSessionKeys() => new[]
        {
            TempKpPrefEntry, SessionIdPrefEntry, PhantomEncryptionPubKeyPrefEntry, PhantomPublicKeyPrefEntry,
        };

        // Deliberately NOT a *PrefEntry: this is a key-derivation salt, not session state, so it
        // survives Logout / "Switch wallet" (see PhantomDeepLinkSessionKeyMirrorTests).
        internal const string InstallEncryptionSecretKey = "phantom-install-secret";
        
        private readonly PhantomWalletOptions _deepLinksWalletOptions;

        // Which app the deeplinks are aimed at, derived from the options' BaseUrl host so there
        // is no second place to keep in sync. Null (unmapped host) means "let the OS resolve it".
        private readonly string _walletPackage;

        // This wallet's own four session keys, resolved once from the options' prefix.
        private readonly string _sessionKeyPrefix;
        private readonly string _keypairKey;
        private readonly string _sessionIdKey;
        private readonly string _encryptionPubKeyKey;
        private readonly string _publicKeyKey;
        
        private static Account _tmpPhantomConnectionAccount = new();
        private static byte[] PhantomConnectionAccountPrivateKey 
            => ArrayHelpers.SubArray(_tmpPhantomConnectionAccount.PrivateKey.KeyBytes, 0, 32);
        private static byte[] PhantomConnectionAccountPublicKey =>
            MontgomeryCurve25519.GetPublicKey(PhantomConnectionAccountPrivateKey);
        
        private string _sessionId;
        private byte[] _phantomEncryptionPubKey;
        
        private TaskCompletionSource<Account> _loginTaskCompletionSource;
        private TaskCompletionSource<Transaction> _signedTransactionTaskCompletionSource;
        private TaskCompletionSource<Transaction[]> _signedAllTransactionsTaskCompletionSource;
        private TaskCompletionSource<byte[]> _signedMessageTaskCompletionSource;

        // ---- LOCAL PATCH (see PATCHES.md #11): cancel / timeout guards ---------------------
        // Phantom's protocol has no callback for "user pressed Back", and no guarantee any
        // callback arrives at all. Without these, every source above waits forever.

        // FOREGROUND seconds, not wall clock (PATCHES.md #45): biometrics and a long read inside
        // the wallet must not expire a round-trip the user is still answering.
        private const int OperationTimeoutSeconds = 120;

        // After a resume, how long the app must stay in front with no callback before the trip is
        // called abandoned. The return intent races the resume, so this is a grace window.
        private const int WalletReturnSettleMilliseconds = 3000;

        // Bumped for every wallet round-trip we start, so a watcher armed for an earlier
        // operation can never abort a later one. Read from timer threads, hence volatile.
        private volatile int _operationId;
        private volatile bool _operationPending;

        // Pause/resume state machine for "came back empty-handed". Rebuilt per round-trip so a
        // superseded operation's half-finished window can never abort the next one.
        private volatile WalletReturnWatcher _returnWatcher;

        // What the previous round-trip ended as, so a callback arriving after it can be reported
        // as "possibly a late real answer" instead of a bare "no operation is pending".
        private volatile string _lastEndReason;
        private volatile string _lastEndKind;
        private DateTime _lastEndUtc;

        // Which round-trip _operationId names. Compared against the callback's own kind so a
        // signMessage answer can never complete a pending signTransaction.
        private volatile string _operationKind;

        // LOCAL PATCH (see PATCHES.md #41): the unguessable half of the guard. Any app on the
        // device can fire our scheme, so the callback must echo THIS, not a predictable counter.
        private volatile string _operationToken;
        private bool _torndown;

        internal const string OpConnect = "connect";
        internal const string OpSignTransaction = "signTransaction";
        internal const string OpSignAllTransactions = "signAllTransactions";
        internal const string OpSignMessage = "signMessage";

        // False on the unattended resume path: there, an absent or unusable session must fail
        // quietly instead of throwing the user into Phantom while they never asked to log in.
        private readonly bool _allowInteractiveConnect;

        public PhantomDeepLink(
            PhantomWalletOptions deepLinksWalletOptions,
            RpcCluster rpcCluster = RpcCluster.DevNet, string customRpcUri = null, string customStreamingRpcUri = null, bool autoConnectOnStartup = false,
            bool allowInteractiveConnect = true) 
            : base(rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup)
        {
            _deepLinksWalletOptions = deepLinksWalletOptions;
            _walletPackage = ResolveWalletPackageOrComplain(deepLinksWalletOptions?.BaseUrl);
            _sessionKeyPrefix = NormalizeSessionKeyPrefix(deepLinksWalletOptions?.SessionKeyPrefix);
            var sessionKeys = SessionKeysFor(_sessionKeyPrefix);
            _keypairKey = sessionKeys[0];
            _sessionIdKey = sessionKeys[1];
            _encryptionPubKeyKey = sessionKeys[2];
            _publicKeyKey = sessionKeys[3];
            _allowInteractiveConnect = allowInteractiveConnect;
            Application.deepLinkActivated += OnDeepLinkActivated;
            // LOCAL PATCH: subscribed for the object's whole lifetime rather than per
            // operation, so the handler is only ever added/removed on the main thread; the
            // handler itself no-ops unless an operation is actually in flight.
            Application.focusChanged += OnFocusChanged;
            // PATCHES.md #45: pause is the signal that means "the wallet took the screen"; the
            // bridge also hosts the per-operation watchdog coroutine.
            AppPauseBridge.PauseChanged += OnAppPauseChanged;
            AppPauseBridge.Ensure();
            if (!string.IsNullOrEmpty(Application.absoluteURL))
                OnDeepLinkActivated(Application.absoluteURL);
        }

        protected override Task<Account> _Login(string password = null)
        {
            var pk = PlayerPrefs.GetString(_publicKeyKey, null);
            if (!string.IsNullOrEmpty(pk))
            {
                try
                {
                    LoadSessionInfo(new PublicKey(pk));
                    return Task.FromResult(new Account(string.Empty, new PublicKey(pk)));
                }
                catch (Exception)
                {
                    Debug.LogError("Corrupted session info.");
                    DestroySessionInfo();
                }
            }
            // LOCAL PATCH (see PATCHES.md #32): StartLogin() OPENS PHANTOM. On the unattended
            // resume path nobody is watching, so a missing/corrupt session reports "no account"
            // instead of yanking the user into the wallet at app launch.
            if (!_allowInteractiveConnect)
            {
                Debug.LogWarning("[PhantomDeepLink] No usable stored session and interactive " +
                                 "connect is not allowed here — resolving to no account.");
                return Task.FromResult<Account>(null);
            }
            RefuseIfBusy(OpConnect);
            _loginTaskCompletionSource = new TaskCompletionSource<Account>();
            BeginOperation(OpConnect);
            LaunchOrFail(StartLogin, OpConnect);
            return _loginTaskCompletionSource.Task;
        }
        
        // LOCAL PATCH (PATCHES.md #39, and "P12"): local only — "Switch wallet" must not open
        // the wallet the user is leaving. What broke the next Connect was the second intent
        // racing Phantom's singleTask teardown, and P12 never sends a second one.
        public override void Logout()
        {
            DestroySessionInfo();
            Teardown();
            base.Logout();
        }

        protected override Task<Transaction> _SignTransaction(Transaction transaction)
        {
            RefuseIfBusy(OpSignTransaction);
            _signedTransactionTaskCompletionSource = new TaskCompletionSource<Transaction>();
            BeginOperation(OpSignTransaction);
            LaunchOrFail(() => StartSignTransaction(transaction), OpSignTransaction);
            return _signedTransactionTaskCompletionSource.Task;
        }

        protected override Task<Transaction[]> _SignAllTransactions(Transaction[] transactions)
        {
            RefuseIfBusy(OpSignAllTransactions);
            _signedAllTransactionsTaskCompletionSource = new TaskCompletionSource<Transaction[]>();
            BeginOperation(OpSignAllTransactions);
            LaunchOrFail(() => StartSignAllTransactions(transactions), OpSignAllTransactions);
            return _signedAllTransactionsTaskCompletionSource.Task;
        }

        public override Task<byte[]> SignMessage(byte[] message)
        {
            RefuseIfBusy(OpSignMessage);
            _signedMessageTaskCompletionSource = new TaskCompletionSource<byte[]>();
            BeginOperation(OpSignMessage);
            LaunchOrFail(() => StartSignMessage(message), OpSignMessage);
            return _signedMessageTaskCompletionSource.Task;
        }

        // The MWA adapter refuses a second association the same way (OperationInFlightException).
        // Without this the newer call overwrote the pending TaskCompletionSource and the first
        // caller waited forever — the watchdog only ever touches the current one.
        private void RefuseIfBusy(string operation)
        {
            if (_operationPending)
                throw new OperationInFlightException(operation);
        }

        // Building a deeplink needs session key material, which ForgetSessionIfUnusable may have
        // just dropped — and the throw landed after BeginOperation, leaving the flag open until
        // the watchdog. Close it here and hand the caller the real error.
        private void LaunchOrFail(Action launch, string operation)
        {
            try { launch(); }
            catch (Exception e)
            {
                FailPendingOperation(_operationId, e, $"the {operation} request could not be sent");
                throw;
            }
        }

        protected override Task<Account> _CreateAccount(string mnemonic = null, string password = null)
        {
            throw new NotImplementedException();
        }
        
        private RpcCluster GetCluster()
        {
            return RpcCluster switch
            {
                RpcCluster.DevNet => RpcCluster.DevNet,
                RpcCluster.TestNet => RpcCluster.TestNet,
                RpcCluster.MainNet => RpcCluster.MainNet,
                RpcCluster.LocalNet => RpcCluster.LocalNet,
                _ => RpcCluster.MainNet
            };
        }
        
        #region DeepLinks

        private void StartLogin()
        {
            var url = Utils.CreateLoginDeepLink(
                baseUrl: _deepLinksWalletOptions.BaseUrl,
                redirectScheme: _deepLinksWalletOptions.DeeplinkUrlScheme,
                metadataUrl: _deepLinksWalletOptions.AppMetaDataUrl,
                apiVersion: _deepLinksWalletOptions.ApiVersion,
                connectionPublicKey: Encoders.Base58.EncodeData(PhantomConnectionAccountPublicKey),
                cluster: GetCluster(),
                operationToken: OperationToken
            );
            PhantomAppLauncher.Open(url, _walletPackage);
        }
        
        private void StartSignTransaction(Transaction transaction)
        {
            var url = Utils.CreateSignTransactionDeepLink(
                transaction: transaction,
                phantomEncryptionPubKey: _phantomEncryptionPubKey,
                connectionPublicKey: Encoders.Base58.EncodeData(PhantomConnectionAccountPublicKey),
                phantomConnectionAccountPrivateKey: PhantomConnectionAccountPrivateKey,
                baseUrl:  _deepLinksWalletOptions.BaseUrl,
                redirectScheme:  _deepLinksWalletOptions.DeeplinkUrlScheme,
                apiVersion: _deepLinksWalletOptions.ApiVersion,
                sessionId: _sessionId,
                cluster: GetCluster(),
                operationToken: OperationToken
            );
            PhantomAppLauncher.Open(url, _walletPackage);
        }

        private void StartSignAllTransactions(Transaction[] transactions)
        {
            var url = Utils.CreateSignAllTransactionsDeepLink(
                transactions: transactions,
                phantomEncryptionPubKey: _phantomEncryptionPubKey,
                connectionPublicKey: Encoders.Base58.EncodeData(PhantomConnectionAccountPublicKey),
                phantomConnectionAccountPrivateKey: PhantomConnectionAccountPrivateKey,
                baseUrl: _deepLinksWalletOptions.BaseUrl,
                redirectScheme: _deepLinksWalletOptions.DeeplinkUrlScheme,
                apiVersion: _deepLinksWalletOptions.ApiVersion,
                sessionId: _sessionId,
                cluster: GetCluster(),
                operationToken: OperationToken
            );
            PhantomAppLauncher.Open(url, _walletPackage);
        }
        
        private void StartSignMessage(byte[] message)
        {
            var url = Utils.CreateSignMessageDeepLink(
                message: message,
                phantomEncryptionPubKey: _phantomEncryptionPubKey,
                connectionPublicKey: Encoders.Base58.EncodeData(PhantomConnectionAccountPublicKey),
                phantomConnectionAccountPrivateKey: PhantomConnectionAccountPrivateKey,
                baseUrl:  _deepLinksWalletOptions.BaseUrl,
                redirectScheme:  _deepLinksWalletOptions.DeeplinkUrlScheme,
                apiVersion: _deepLinksWalletOptions.ApiVersion,
                sessionId: _sessionId,
                cluster: GetCluster(),
                operationToken: OperationToken
            );
            PhantomAppLauncher.Open(url, _walletPackage);
        }
        
        #endregion        

        #region Callbacks

        // LOCAL PATCH: Application.deepLinkActivated is multicast — an escaping exception
        // silences every handler registered after this one (that is exactly how Web3Auth used
        // to eat OUR callback). Contain our own failures instead of passing the bug on.
        private void OnDeepLinkActivated(string url)
        {
            try
            {
                DispatchDeepLink(url);
            }
            catch (Exception e)
            {
                // A malformed callback (Android redelivery, a wallet-side format change, a junk
                // parameter) must fail the round-trip now — leaving the flag open stranded the
                // caller until the 120s watchdog fired.
                Debug.LogError($"[PhantomDeepLink] Failed to handle deep link: {e}");
                FailPendingOperation(_operationId, e, "its callback could not be parsed");
            }
        }

        // LOCAL PATCH (see PATCHES.md #41): branch on the HOST, not Contains() over the whole URL.
        // A query value used to pick the branch — `thecollector://disconnect?x=transactionsigned`
        // landed in the signTransaction parser.
        private void DispatchDeepLink(string url)
        {
            var host = ExtractHost(url);
            if (host == null) return;
            if (IsConnectHost(host))
            {
                if (IsCallbackForCurrentOperation(url, OpConnect))
                    ParseConnectionSuccessful(url);
                return;
            }
            switch (host)
            {
                case "alltransactionssigned":
                    if (IsCallbackForCurrentOperation(url, OpSignAllTransactions))
                        ParseSuccessfullySignedAllTransactions(url);
                    break;
                case "transactionsigned":
                    if (IsCallbackForCurrentOperation(url, OpSignTransaction))
                        ParseSuccessfullySignedTransaction(url);
                    break;
                case "messagesigned":
                    if (IsCallbackForCurrentOperation(url, OpSignMessage))
                        ParseSuccessfullySignedMessage(url);
                    break;
                case "disconnect":
                    // LOCAL PATCH (see PATCHES.md #41): we no longer SEND a disconnect deeplink
                    // (#39), so this can only come from another app — and it used to wipe the
                    // session. Logout() already clears local state on the paths we do drive.
                    Debug.LogWarning("[PhantomDeepLink] Ignored a disconnect callback: nothing " +
                                     "here sends a disconnect deeplink, so it is unsolicited.");
                    break;
            }
        }

        private void ParseConnectionSuccessful(string url)
        {
            var result = ParseQueryString(url);
            // LOCAL PATCH: an error callback carries only errorCode/errorMessage, so indexing the
            // encryption key threw KeyNotFoundException out of the handler and the login task hung
            // until the timeout — the error branches below were unreachable.
            if (result.TryGetValue($"{_deepLinksWalletOptions.WalletName}_encryption_public_key",
                    out var encryptionPubKey) && !string.IsNullOrEmpty(encryptionPubKey))
                _phantomEncryptionPubKey = Encoders.Base58.DecodeData(encryptionPubKey);
            result.TryGetValue("nonce", out var phantomNonce);
            result.TryGetValue("data", out var data);
            result.TryGetValue("errorMessage", out var errorMessage);
            result.TryGetValue("errorCode", out var connectErrorCode);
            if (!string.IsNullOrEmpty(errorMessage))
            {
                // LOCAL PATCH: a null result is what the caller reads as "user cancelled"
                // (WalletConnect.ConnectWalletForSignIn turns it into OperationCanceledException),
                // but the guards also have to be disarmed or the timeout still fires later.
                EndOperation();
                ForgetSessionIfUnusable("connect", connectErrorCode);
                _loginTaskCompletionSource?.TrySetResult(null);
                return;
            }
            if (string.IsNullOrEmpty(data))
            {
                EndOperation();
                _loginTaskCompletionSource?.TrySetResult(null);
                return;
            }
            data = data.Replace("#", "");
            var k = MontgomeryCurve25519.KeyExchange(_phantomEncryptionPubKey, PhantomConnectionAccountPrivateKey);
            var unencryptedMessage = RequireDecrypted(XSalsa20Poly1305.TryDecrypt(
                Encoders.Base58.DecodeData(data), k, Encoders.Base58.DecodeData(phantomNonce)), "connect");
            var bytesToUtf8String = Encoding.UTF8.GetString(unencryptedMessage);
            var connectSuccess = JsonUtility.FromJson<PhantomWalletConnectSuccess>(bytesToUtf8String);
            var error = JsonUtility.FromJson<PhantomWalletError>(bytesToUtf8String);
            if (!string.IsNullOrEmpty(connectSuccess.public_key))
            {
                _sessionId = connectSuccess.session;
                var account = new Account(string.Empty, connectSuccess.public_key);
                EndOperation();
                // LOCAL PATCH (see PATCHES.md #10): persist BEFORE handing the account to the
                // caller — TrySetResult can resume the awaiting Login() synchronously.
                SaveSessionInfo(account.PublicKey);
                _loginTaskCompletionSource?.TrySetResult(account);
            }
            else
            {
                if (string.IsNullOrEmpty(error.errorCode)) return;
                EndOperation();
                ForgetSessionIfUnusable("connect", error.errorCode);
                _loginTaskCompletionSource?.TrySetResult(null);
                Debug.LogError($"Deeplink error: {error.errorCode} {error.errorMessage}");
            }
        }
        
        private void ParseSuccessfullySignedAllTransactions(string url)
        {
            var result = ParseQueryString(url);
            result.TryGetValue("nonce", out var nonce);
            result.TryGetValue("data", out var data);
            result.TryGetValue("errorMessage", out var errorMessage);
            if (!string.IsNullOrEmpty(errorMessage) || string.IsNullOrEmpty(data))
            {
                result.TryGetValue("errorCode", out var errorCode);
                EndOperation();
                ForgetSessionIfUnusable("signAllTransactions", errorCode);
                // LOCAL PATCH: surface it as a cancel instead of a null transaction array —
                // callers (WalletBase.SignAllTransactions) dereference the result immediately,
                // so null used to turn a plain user-decline into a NullReferenceException.
                _signedAllTransactionsTaskCompletionSource?.TrySetException(
                    new OperationCanceledException(DeclineMessage("signAllTransactions", errorCode, errorMessage)));
                Debug.LogError($"Deeplink error: Error: {errorMessage} + Data: {data}");
                return;
            }

            data = data.Replace("#", "");
            var k = MontgomeryCurve25519.KeyExchange(_phantomEncryptionPubKey, PhantomConnectionAccountPrivateKey);
            var unencryptedMessage =
                RequireDecrypted(XSalsa20Poly1305.TryDecrypt(Encoders.Base58.DecodeData(data), k, Encoders.Base58.DecodeData(nonce)), "signing");
            var bytesToUtf8String = Encoding.UTF8.GetString(unencryptedMessage);
            var success = JsonUtility.FromJson<PhantomWalletAllTransactionsSignedSuccessfully>(bytesToUtf8String);
            var base58TransBytes = success.transactions.Select(x => Encoders.Base58.DecodeData(x));
            var transactions = base58TransBytes.Select(x => Transaction.Deserialize(x)).ToArray();
            EndOperation();
            _signedAllTransactionsTaskCompletionSource?.TrySetResult(transactions);
        }

        private void ParseSuccessfullySignedTransaction(string url)
        {
            var result = ParseQueryString(url);
            result.TryGetValue("nonce", out var nonce);
            result.TryGetValue("data", out var data);
            result.TryGetValue("errorMessage", out var errorMessage);
            if (!string.IsNullOrEmpty(errorMessage) || string.IsNullOrEmpty(data))
            {
                // LOCAL PATCH: this branch used to only log and return, leaving the awaiting
                // task pending forever — a declined signature froze the app.
                result.TryGetValue("errorCode", out var errorCode);
                EndOperation();
                ForgetSessionIfUnusable("signTransaction", errorCode);
                _signedTransactionTaskCompletionSource?.TrySetException(
                    new OperationCanceledException(DeclineMessage("signTransaction", errorCode, errorMessage)));
                Debug.LogError($"Deeplink error: Error: {errorMessage} + Data: {data}");
                return;
            }
            data = data.Replace("#", "");
            var k = MontgomeryCurve25519.KeyExchange(_phantomEncryptionPubKey, PhantomConnectionAccountPrivateKey);
            var unencryptedMessage = RequireDecrypted(XSalsa20Poly1305.TryDecrypt(Encoders.Base58.DecodeData(data), k, Encoders.Base58.DecodeData(nonce)), "signing");
            var bytesToUtf8String = Encoding.UTF8.GetString(unencryptedMessage);
            var success = JsonUtility.FromJson<PhantomWalletTransactionSignedSuccessfully>(bytesToUtf8String);
            var base58TransBytes = Encoders.Base58.DecodeData(success.transaction);
            var transaction = Transaction.Deserialize(base58TransBytes);
            EndOperation();
            // LOCAL PATCH: TrySetResult, not SetResult — a duplicate return intent (Android can
            // redeliver one) used to throw InvalidOperationException out of the deeplink handler.
            _signedTransactionTaskCompletionSource?.TrySetResult(transaction);
        }

        private void ParseSuccessfullySignedMessage(string url)
        {
            var result = ParseQueryString(url);
            result.TryGetValue("nonce", out var nonce);
            result.TryGetValue("data", out var data);
            result.TryGetValue("errorMessage", out var errorMessage);
            if (!string.IsNullOrEmpty(errorMessage) || string.IsNullOrEmpty(data))
            {
                // LOCAL PATCH: same hang as ParseSuccessfullySignedTransaction had — a declined
                // SIWS signature left LoginScene stuck on "Waiting to sign...".
                result.TryGetValue("errorCode", out var errorCode);
                EndOperation();
                ForgetSessionIfUnusable("signMessage", errorCode);
                _signedMessageTaskCompletionSource?.TrySetException(
                    new OperationCanceledException(DeclineMessage("signMessage", errorCode, errorMessage)));
                Debug.LogError($"Deeplink error: Error: {errorMessage} + Data: {data}");
                return;
            }
            data = data.Replace("#", "");
            var k = MontgomeryCurve25519.KeyExchange(_phantomEncryptionPubKey, PhantomConnectionAccountPrivateKey);
            var unencryptedMessage = RequireDecrypted(XSalsa20Poly1305.TryDecrypt(Encoders.Base58.DecodeData(data), k, Encoders.Base58.DecodeData(nonce)), "signing");
            var bytesToUtf8String = Encoding.UTF8.GetString(unencryptedMessage);
            var success = JsonUtility.FromJson<PhantomWalletMessageSignedSuccessfully>(bytesToUtf8String);
            var base58SigBytes = Encoders.Base58.DecodeData(success.signature);
            EndOperation();
            _signedMessageTaskCompletionSource?.TrySetResult(base58SigBytes);
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #9). Recognises Phantom's connect callback.
        /// Both spellings are accepted so an upstream rename either way cannot re-break it;
        /// <c>internal static</c> and side-effect free purely so it is testable in the Editor.</summary>
        internal static bool IsConnectCallback(string url) => IsConnectHost(ExtractHost(url));

        private static bool IsConnectHost(string host)
            => host == "onphantomconnected" || host == "onconnected";

        /// <summary>The HOST of a callback (<c>scheme://HOST/token?query</c>), lowercased, or null
        /// when the string is not one of our redirects. Static and side-effect free so it is
        /// testable in the Editor.</summary>
        internal static string ExtractHost(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var scheme = url.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return null;
            var rest = url.Substring(scheme + 3);
            var end = rest.IndexOfAny(new[] { '/', '?', '#' });
            if (end >= 0) rest = rest.Substring(0, end);
            return rest.Length == 0 ? null : rest.ToLowerInvariant();
        }

        // TryDecrypt returns null on a wrong key or nonce, and every caller fed that straight
        // into GetString. Fail loudly instead: OnDeepLinkActivated turns this into a clean
        // cancel rather than a NullReferenceException from deep inside a parser.
        private static byte[] RequireDecrypted(byte[] plaintext, string operation)
            => plaintext ?? throw new InvalidOperationException(
                $"Phantom's {operation} payload could not be decrypted with this session.");

        private static Dictionary<string, string> ParseQueryString(string url)
        {
            // Defensive: the caller is an intent anyone on the device can send. A pair without
            // '=', a repeated key, or no '?' at all used to throw out of the deep-link handler.
            var dict = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(url)) return dict;
            var mark = url.IndexOf('?');
            if (mark < 0) return dict;
            foreach (var pair in url.Substring(mark + 1).Split('&'))
            {
                var split = pair.IndexOf('=');
                if (split <= 0) continue;
                var key = pair.Substring(0, split);
                if (!dict.ContainsKey(key)) dict[key] = pair.Substring(split + 1);
            }
            return dict;
        }

        #endregion

        #region Cancel / timeout guards (LOCAL PATCH — see PATCHES.md)

        /// <summary>Arms the watchdog for a wallet round-trip that is about to be opened. Every
        /// operation gets a fresh id and a fresh return watcher, so anything left over from a
        /// superseded operation can never abort the current one.</summary>
        private void BeginOperation(string operationName)
        {
            _operationId++;
            _operationKind = operationName;
            _operationToken = NewOperationToken();
            _operationPending = true;
            _returnWatcher = new WalletReturnWatcher(WalletReturnSettleMilliseconds / 1000d);
            // No-op outside play mode: coroutines are not pumped there, so the Editor simply has
            // no watchdog rather than a wall-clock one that fires while nobody is playing.
            AppPauseBridge.Run(WatchOperation(_operationId, operationName));
        }

        /// <summary>Disarms both watchers. Safe (and required) to call more than once.</summary>
        private void EndOperation(string reason = "answered")
        {
            if (_operationPending)
            {
                _lastEndReason = reason;
                _lastEndKind = _operationKind;
                _lastEndUtc = DateTime.UtcNow;
            }
            _operationPending = false;
            _returnWatcher = null;
        }

        /// <summary>What the current round-trip puts in its redirect path, and what its callback
        /// has to echo back to be accepted. Null until the first <c>BeginOperation</c>.</summary>
        private string OperationToken => _operationToken;

        /// <summary>16 bytes of CSPRNG, base58 so it survives a URL path unescaped. Unguessable
        /// on purpose: the old counter (1, 2, …) let any app on the device forge a callback for
        /// the operation in flight. Internal only so it is testable.</summary>
        internal static string NewOperationToken()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Encoders.Base58.EncodeData(bytes);
        }

        /// <summary>LOCAL PATCH (PATCHES.md #31, tightened in #41). THE P0 GUARD: a callback is
        /// only accepted while the operation is open, of the same KIND, and echoing its exact
        /// TOKEN. Anything else is dropped with a WARN, never thrown.</summary>
        private bool IsCallbackForCurrentOperation(string url, string callbackKind)
        {
            if (!_operationPending)
            {
                Debug.LogWarning($"[PhantomDeepLink] Ignored a {callbackKind} callback: " +
                                 "no operation is pending." + DescribeLastOperationEnd());
                return false;
            }
            if (_operationKind != callbackKind)
            {
                Debug.LogWarning($"[PhantomDeepLink] Ignored a {callbackKind} callback: " +
                                 $"the pending operation is {_operationKind}.");
                return false;
            }
            // The token is MANDATORY: Phantom echoes our redirect path back verbatim (measured on
            // device, see PATCHES.md #41), so a callback without it was not produced by the
            // round-trip we opened. Values are never logged — the token is the shared secret.
            var token = ExtractOperationToken(url);
            if (string.IsNullOrEmpty(token) || token != OperationToken)
            {
                Debug.LogWarning($"[PhantomDeepLink] Ignored a {callbackKind} callback: its token " +
                                 "is missing or does not match the operation in flight.");
                return false;
            }
            return true;
        }

        /// <summary>The operation token out of the redirect PATH (<c>scheme://kind/TOKEN?...</c>),
        /// or null when the callback carries none. Static and side-effect free so it is testable.</summary>
        internal static string ExtractOperationToken(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var path = url;
            var query = path.IndexOf('?');
            if (query >= 0) path = path.Substring(0, query);
            var scheme = path.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return null;
            var afterScheme = path.Substring(scheme + 3);
            var slash = afterScheme.IndexOf('/');
            if (slash < 0) return null;
            var token = afterScheme.Substring(slash + 1).Trim('/');
            return string.IsNullOrEmpty(token) ? null : token;
        }

        /// <summary>LOCAL PATCH (see PATCHES.md #33). Drops the two Unity-global handlers the ctor
        /// registered. Idempotent, and required on EVERY failed login: an adapter that never
        /// becomes Web3.WalletBase is discarded without Logout(), so its handlers would pile up.</summary>
        public void Teardown()
        {
            if (_torndown) return;
            _torndown = true;
            EndOperation("the wallet adapter was torn down");
            Application.deepLinkActivated -= OnDeepLinkActivated;
            Application.focusChanged -= OnFocusChanged;
            AppPauseBridge.PauseChanged -= OnAppPauseChanged;
        }

        /// <summary>Both watchdogs, on the frame loop. Unity runs no frames while Android holds
        /// the app in the background, so the timeout counts foreground time only and the settle
        /// window cannot elapse while the player is still inside the wallet.</summary>
        private IEnumerator WatchOperation(int id, string operationName)
        {
            var foregroundSeconds = 0d;
            while (_operationPending && id == _operationId)
            {
                yield return null;
                var frameSeconds = Time.unscaledDeltaTime;
                var watcher = _returnWatcher;
                if (watcher != null && watcher.Tick(frameSeconds))
                {
                    FailPendingOperation(id, new OperationCanceledException(
                        "Returned from Phantom without an answer — treating it as cancelled."),
                        "the player came back from the wallet without answering");
                    yield break;
                }
                foregroundSeconds = WalletTripWatch.AddForegroundTime(foregroundSeconds, frameSeconds);
                if (!WalletTripWatch.TimedOut(foregroundSeconds, OperationTimeoutSeconds)) continue;
                FailPendingOperation(id, new TimeoutException(
                    $"Phantom did not answer the {operationName} request within " +
                    $"{OperationTimeoutSeconds}s of foreground time."), "it timed out");
                yield break;
            }
        }

        /// <summary>The wallet taking the screen is a PAUSE. Only a pause arms "came back empty
        /// handed"; the settle window then runs on the frame loop in WatchOperation.</summary>
        private void OnAppPauseChanged(bool paused)
        {
            if (!_operationPending) return;
            _returnWatcher?.OnPauseChanged(paused);
            Debug.Log($"[PhantomDeepLink] app {(paused ? "paused" : "resumed")} while " +
                      $"{_operationKind} is in flight.");
        }

        /// <summary>Logging ONLY (PATCHES.md #45). A focus change also fires for the notification
        /// shade, a call, and the wallet's own biometric screen, so it used to cancel round-trips
        /// the user was still answering. Kept because logcat needs both signals side by side.</summary>
        private void OnFocusChanged(bool hasFocus)
        {
            if (!_operationPending) return;
            Debug.Log($"[PhantomDeepLink] focus {(hasFocus ? "regained" : "lost")} while " +
                      $"{_operationKind} is in flight (informational — does not cancel).");
        }

        private string DescribeLastOperationEnd()
            => WalletTripWatch.DescribeRecentOperationEnd(_lastEndKind, _lastEndReason,
                _lastEndReason == null ? 0d : (DateTime.UtcNow - _lastEndUtc).TotalSeconds);

        /// <summary>Completes whichever operation is still pending with <paramref name="error"/>,
        /// ignored unless <paramref name="id"/> is still current so a late watcher cannot kill a
        /// newer request. TrySetException on completed sources is a no-op — hence all four.</summary>
        private void FailPendingOperation(int id, Exception error, string reason = "it was aborted")
        {
            if (id != _operationId || !_operationPending) return;
            EndOperation(reason);
            Debug.LogWarning($"[PhantomDeepLink] Aborting pending operation: {error.Message}");
            _loginTaskCompletionSource?.TrySetException(error);
            _signedTransactionTaskCompletionSource?.TrySetException(error);
            _signedAllTransactionsTaskCompletionSource?.TrySetException(error);
            _signedMessageTaskCompletionSource?.TrySetException(error);
        }

        // LOCAL PATCH (PATCHES.md #13). Whitelist, not blacklist: an unrecognised code KEEPS the
        // session, because a wrong "yes" here costs a decline (4001) its session and two taps.
        // Full code table + why each is in or out: PATCHES.md #13.
        internal static bool IsSessionInvalidErrorCode(string errorCode)
        {
            if (string.IsNullOrEmpty(errorCode)) return false;
            switch (errorCode.Trim())
            {
                // 4100 Unauthorized: the account/method is no longer authorized for this session.
                // -32000 Invalid Input is INFERRED, not documented as a session error — the session
                // token is one of the parameters, so Phantom refusing it lands here.
                case "4100":
                case "-32000":
                    return true;
                default:
                    return false;
            }
        }

        // Static so the cleanup is testable: PhantomDeepLink cannot be constructed in the Editor
        // (its ctor wires Unity player callbacks). Returns whether the session was dropped.
        internal static bool ForgetStoredSessionIfUnusable(string operation, string errorCode,
            string sessionKeyPrefix)
        {
            if (!IsSessionInvalidErrorCode(errorCode)) return false;
            _tmpPhantomConnectionAccount = new();
            DeleteStoredSessionInfo(sessionKeyPrefix);
            Debug.LogWarning($"[PhantomDeepLink] the wallet rejected {operation} with code " +
                             $"{errorCode} — dropped the deeplink session so the next attempt reconnects.");
            return true;
        }

        private void ForgetSessionIfUnusable(string operation, string errorCode)
        {
            if (!ForgetStoredSessionIfUnusable(operation, errorCode, _sessionKeyPrefix)) return;
            _sessionId = null;
            _phantomEncryptionPubKey = null;
        }

        // Every error at a sign prompt reads as a cancel to the UI, so the code is not branched on
        // here — only in IsSessionInvalidErrorCode — but it is worth carrying into logcat.
        private static string DeclineMessage(string operation, string errorCode, string errorMessage)
            => $"Phantom declined the {operation} request" +
               (string.IsNullOrEmpty(errorCode) ? "" : $" (code {errorCode})") +
               (string.IsNullOrEmpty(errorMessage) ? "." : $": {errorMessage}");

        #endregion

        #region Utils
        
        private void SaveSessionInfo(PublicKey account)
        {
            // LOCAL PATCH (see PATCHES.md #10): derive from the account being saved, not from
            // Web3.Account — which is still null here on a first connect, so this threw and the
            // session was never persisted at all.
            var password = DeriveEncryptionPassword(account);

            // LOCAL PATCH (see PATCHES.md #34): the keypair is encrypted and written BEFORE the
            // three markers HasSession() reads, and everything is flushed by the single Save()
            // below — a kill mid-way can no longer leave a session that looks usable but is not.
            StoreEncryptedSecret(
                password,
                _tmpPhantomConnectionAccount.PrivateKey.Key,
                _keypairKey,
                account);
            PlayerPrefs.SetString(_sessionIdKey, _sessionId);
            var phantomEncryptionPubKey = Encoders.Base58.EncodeData(_phantomEncryptionPubKey);
            PlayerPrefs.SetString(_encryptionPubKeyKey, phantomEncryptionPubKey);
            PlayerPrefs.SetString(_publicKeyKey, account);
            // Flush now: without it the session lives only in memory until Unity's own
            // autosave, and a process kill (very likely right after a wallet round-trip)
            // loses it — the next login would pay the Connect prompt all over again.
            PlayerPrefs.Save();
            Debug.Log("[PhantomRoute] Phantom deeplink session saved — later logins resume it " +
                      "with no Connect prompt.");
        }
        
        private void LoadSessionInfo(PublicKey account)
        {
            var password = DeriveEncryptionPassword(account);
            var keystoreService = new KeyStorePbkdf2Service();
            var encryptedKeystoreJson = PlayerPrefs.GetString(_keypairKey);
            var decryptedKeystore = keystoreService.DecryptKeyStoreFromJson(password, encryptedKeystoreJson);
            var secret = Encoding.UTF8.GetString(decryptedKeystore);
            _tmpPhantomConnectionAccount = FromSecretKey(secret);
            _sessionId = PlayerPrefs.GetString(_sessionIdKey);
            var phantomEncryptionPubKey = PlayerPrefs.GetString(_encryptionPubKeyKey);
            _phantomEncryptionPubKey = Encoders.Base58.DecodeData(phantomEncryptionPubKey);
        }
        
        private void DestroySessionInfo()
        {
            _tmpPhantomConnectionAccount = new();
            _sessionId = null;
            _phantomEncryptionPubKey = null;
            DeleteStoredSessionInfo(_sessionKeyPrefix);
        }

        // Split out of DestroySessionInfo so the on-disk half is reachable without an instance.
        private static void DeleteStoredSessionInfo(string sessionKeyPrefix)
        {
            Debug.Log($"[PhantomRoute] '{NormalizeSessionKeyPrefix(sessionKeyPrefix)}' deeplink " +
                      "session deleted — the next login goes back through Mobile Wallet Adapter.");
            foreach (var key in SessionKeysFor(sessionKeyPrefix))
                PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        /// <summary>Deterministic password derivation, each account has a unique password.
        /// LOCAL PATCH (see PATCHES.md #35): mixes in a per-installation random secret, so the
        /// string shipped in the scene/APK is no longer the whole secret.</summary>
        private string DeriveEncryptionPassword([NotNull] PublicKey account)
            => DeriveSessionEncryptionPassword(
                account == null ? throw new ArgumentNullException(nameof(account)) : account.Key,
                _deepLinksWalletOptions.SessionEncryptionPassword,
                InstallationSecret(),
                Application.platform);

        // Pure and static purely so the per-installation part is testable without a device.
        internal static string DeriveSessionEncryptionPassword(
            string accountKey, string configuredPassword, string installationSecret,
            RuntimePlatform platform)
        {
            var rawData = accountKey + configuredPassword + installationSecret + platform;
            using SHA256 sha256Hash = SHA256.Create();
            var bytes = sha256Hash.ComputeHash(Encoding.UTF8.GetBytes(rawData));
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>Random once per installation, then reused. Not session state: it survives
        /// Logout, and losing it only means the stored session stops decrypting — <c>_Login</c>
        /// already drops an undecryptable session and reconnects.</summary>
        internal static string InstallationSecret()
        {
            var stored = PlayerPrefs.GetString(InstallEncryptionSecretKey, null);
            if (!string.IsNullOrEmpty(stored)) return stored;

            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var secret = Convert.ToBase64String(bytes);
            PlayerPrefs.SetString(InstallEncryptionSecretKey, secret);
            PlayerPrefs.Save();
            return secret;
        }
        
        /// <summary>
        /// Save an Encrypted Secret in a secure way
        /// </summary>
        /// <param name="password">The password used for the encryption</param>
        /// <param name="secret">The secret</param>
        /// <param name="prefKey">The key used for the player preference</param>
        /// <param name="account">The account public key to associated the secret</param>
        private static void StoreEncryptedSecret(
            string password, 
            string secret, 
            string prefKey,
            [NotNull] PublicKey account)
        {
            if (account == null) throw new ArgumentNullException(nameof(account));
            password ??= "";
            
            var keystoreService = new KeyStorePbkdf2Service();
            var stringByteArray = Encoding.UTF8.GetBytes(secret);
            var pbkdf2Params = new Pbkdf2Params()
            {
                Dklen = 32, Count = 10000, Prf = "hmac-sha256"
            };
            var encryptedKeystoreJson = keystoreService.EncryptAndGenerateKeyStoreAsJson(
                password, stringByteArray, account.Key, pbkdf2Params);

            PlayerPrefs.SetString(prefKey, encryptedKeystoreJson);
        }
        
        /// <summary>
        /// Returns an instance of Keypair from a secret key
        /// </summary>
        /// <param name="secretKey"></param>
        /// <returns></returns>
        private static Account FromSecretKey(string secretKey)
        {
            try
            {
                var wallet = new Wallet.Wallet(new PrivateKey(secretKey).KeyBytes, "", SeedMode.Bip39);
                return wallet.Account;
            }catch (ArgumentException)
            {
                return null;
            }

        }

        #endregion
    }
}
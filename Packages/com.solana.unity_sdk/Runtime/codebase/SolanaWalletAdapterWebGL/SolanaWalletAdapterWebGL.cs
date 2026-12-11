using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AOT;
using Newtonsoft.Json;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    [Serializable]
    public class SolanaWalletAdapterWebGLOptions
    {
        public GameObject walletAdapterButtonPrefab;

        public GameObject walletAdapterUIPrefab;
    }
    public class SolanaWalletAdapterWebGL: WalletBase
    {
        private static SolanaWalletAdapterWebGLOptions _walletOptions;
        private static TaskCompletionSource<Account> _loginTaskCompletionSource;
        private static TaskCompletionSource<string> _getWalletsTaskCompletionSource;
        private static TaskCompletionSource<bool> _walletsInitializedTaskCompletionSource;
        private static TaskCompletionSource<Transaction> _signedTransactionTaskCompletionSource;
        private static TaskCompletionSource<Transaction[]> _signedAllTransactionsTaskCompletionSource;
        private static TaskCompletionSource<byte[]> _signedMessageTaskCompletionSource;
        private static Account _account;
        public static GameObject WalletAdapterUI { get; private set; }

        [Serializable]
        public class WalletSpecs
        {
            public string name;
            public bool installed;
            public string icon;
            public override string ToString()
            {
                return $"{name}: installed? {installed}";
            }
        }
        
        [Serializable]
        public class WalletSpecsObject
        {
            public WalletSpecs[] wallets;
        }

        
        public static WalletSpecs[] Wallets { get; private set; }

        private static WalletSpecs _currentWallet;

        /// <summary>The connected wallet's display name (e.g. "Phantom", "Solflare", "XNFT"), as
        /// picked in <see cref="SetCurrentWallet"/> and set before <see cref="_Login"/> connects.
        /// Null before any connect on this page. WebGL has no equivalent to Android's
        /// AnnounceChosenWallet (no wallet-picker step — see LoginScene.DecideWalletRouteAsync),
        /// so callers that need a wallet name to persist alongside the session (GameManager.
        /// SaveSession) read it from here instead.</summary>
        public static string CurrentWalletName => _currentWallet?.name;

        /// <summary>Set by a caller (LoginScene, resuming a saved session) to reconnect straight
        /// to a specific wallet by name instead of letting <see cref="SetCurrentWallet"/> re-derive
        /// one from scratch — which always either auto-picks only when exactly one wallet is
        /// currently detected, or otherwise shows the wallet-picker UI (unwanted on a resume that's
        /// supposed to be silent, however well wired the screen itself is). Consumed
        /// (cleared) by SetCurrentWallet on first read, so a stale value can't leak into a later,
        /// unrelated connect. Falls through to the normal auto-select/ask flow if the named wallet
        /// isn't among the wallets actually detected this run (e.g. the extension was uninstalled).</summary>
        public static string PreferredWalletName { get; set; }

        /// <summary>LOCAL PATCH (see PATCHES.md). Whether a detected <c>window.xnft</c> provider
        /// is allowed to short-circuit the wallet list and become the connected wallet outright.
        /// Upstream always lets it (hence the default), but Backpack's BROWSER EXTENSION injects
        /// <c>window.xnft</c> into ordinary pages too — so any page that has connected Backpack
        /// once satisfies the jslib's <c>window.xnft.solana.publicKey != undefined</c> check
        /// forever after, and <see cref="SetCurrentWallet"/> returns before it can show the
        /// wallet-select screen. A game that is a plain browser page, never an xNFT container,
        /// sets this to false at startup and always takes the wallet-list path.</summary>
        public static bool AllowXnftAutoDetect { get; set; } = true;

        private static string _clusterName;
        private static string _subscribedWalletName;
        private static bool _walletEventsSubscribed;

        [Serializable]
        private class WalletAdapterEventPayload
        {
            public string @event;
            public string publicKey;
            public string account;
            public string[] accounts;
            public string walletName;
            public string error;
        }

        /// <summary>
        /// Fired when the WebGL wallet provider emits lifecycle/account events.
        /// Payload comes from the JS bridge and can include:
        /// event, walletName, publicKey/account/accounts, error.
        /// </summary>
        public static event Action<string> OnWalletAdapterEvent;
            

        [Obsolete("Use SolanaWalletAdapter class instead, which is the cross platform wrapper.")]
        public SolanaWalletAdapterWebGL(
            SolanaWalletAdapterWebGLOptions solanaWalletOptions,
            RpcCluster rpcCluster = RpcCluster.DevNet,
            string customRpcUri = null,
            string customStreamingRpcUri = null,
            bool autoConnectOnStartup = false) 
            : base(rpcCluster, customRpcUri, customStreamingRpcUri, autoConnectOnStartup)
        {
            _walletOptions = solanaWalletOptions;
            if (Application.platform != RuntimePlatform.WebGLPlayer)
            {
                throw new Exception("SolanaWalletAdapterWebGL can only be used on WebGL");
            }
            _clusterName = RPCNameMap[(int)RpcCluster];
        }
        
        private static async Task InitWallets() {
            _currentWallet = null;
            _walletsInitializedTaskCompletionSource = new TaskCompletionSource<bool>();
            
            // LOCAL PATCH (see PATCHES.md): the flag is handed to JS rather than only applied to
            // the answer, because the probe itself has a side effect — reading
            // window.xnft.solana.publicKey is reading BACKPACK'S provider, and a locked Backpack
            // answers that by raising its own unlock window mid-connect. With 0 the bridge never
            // touches window.xnft and always reports false.
            InitWalletAdapter(OnWalletsInitialized, _clusterName, AllowXnftAutoDetect ? 1 : 0);
            bool isXnft = await _walletsInitializedTaskCompletionSource.Task;
            // Belt to the bridge's braces: an injected xnft provider is not proof of an xNFT host,
            // and this still answers for a bridge built before the flag existed.
            if (isXnft && !AllowXnftAutoDetect)
            {
                Debug.Log("[WebGL] An xnft provider is injected, but XNFT auto-detect is off — " +
                          "treating this as an ordinary browser page and using the wallet list.");
                isXnft = false;
            }
            if (isXnft){
               _currentWallet = new WalletSpecs()
               {
                   name = "XNFT",
                   icon = "",
                   installed = true
               };
            } else{
                _getWalletsTaskCompletionSource = new TaskCompletionSource<string>();
                ExternGetWallets(OnWalletsLoaded);
                var walletsData = await _getWalletsTaskCompletionSource.Task;
                Wallets = JsonUtility.FromJson<WalletSpecsObject>(walletsData).wallets;
            }
        }
        
        
        /// <summary>
        /// Check whether it's an XNFT or not
        /// </summary>
        /// <returns> true if it's an XNFT, false otherwise</returns>
        public static async Task<bool> IsXnft(){
            if(RuntimePlatform.WebGLPlayer != Application.platform){
                return false;
            }
            await InitWallets();
            return _currentWallet != null && _currentWallet.name == "XNFT";
        }

        protected override async Task<Account> _Login(string password = null)
        {
            await SetCurrentWallet();
            _loginTaskCompletionSource = new TaskCompletionSource<Account>();
            try
            {
                ExternConnectWallet(_currentWallet.name, OnWalletConnected);
            }
            catch (Exception e)
            {
                Debug.LogError("WalletAdapter _Login -> Exception: " + e);
                _loginTaskCompletionSource.SetResult(null);
            }
            if (WalletAdapterUI != null ){
                WalletAdapterUI.SetActive(false);
            }
            return await _loginTaskCompletionSource.Task;
        }
        
        private static async Task SetCurrentWallet()
        {
            await InitWallets();
            if (_currentWallet == null)
            {
                // Reconnect straight to a remembered wallet (a resumed session already knows
                // which one) instead of re-deriving one — see PreferredWalletName's own comment.
                var preferredName = PreferredWalletName;
                PreferredWalletName = null;
                if (!string.IsNullOrEmpty(preferredName) && Wallets != null)
                {
                    _currentWallet = Array.Find(Wallets, wallet => wallet.name == preferredName);
                    if (_currentWallet != null) return;
                }

                // Auto-select when only one wallet adapter is available
                if (Wallets != null && Wallets.Length == 1)
                {
                    _currentWallet = Wallets[0];
                    return;
                }

                if (WalletAdapterUI == null)
                {
                    WalletAdapterUI = GameObject.Instantiate(_walletOptions.walletAdapterUIPrefab);
                }

                var waitForWalletSelectionTask = new TaskCompletionSource<string>();
                var walletAdapterScreen = WalletAdapterUI.GetComponent<WalletAdapterScreen>();
                walletAdapterScreen.buttonPrefab = _walletOptions.walletAdapterButtonPrefab;
                walletAdapterScreen.OnSelectedAction = walletName =>
                {
                    waitForWalletSelectionTask.SetResult(walletName);
                };
                WalletAdapterUI.SetActive(true);
                var walletName = await waitForWalletSelectionTask.Task;
                _currentWallet = Array.Find(Wallets, wallet => wallet.name == walletName);
            }
        }

        protected override Task<Transaction> _SignTransaction(Transaction transaction)
        {
            _signedTransactionTaskCompletionSource = new TaskCompletionSource<Transaction>();
            var base64TransactionStr = Convert.ToBase64String(transaction.Serialize()) ;
            ExternSignTransactionWallet(_currentWallet.name,base64TransactionStr, OnTransactionSigned);
            return _signedTransactionTaskCompletionSource.Task;
        }

        public override Task<byte[]> SignMessage(byte[] message)
        {
            _signedMessageTaskCompletionSource = new TaskCompletionSource<byte[]>();
            var base64MessageStr = Convert.ToBase64String(message) ;
            ExternSignMessageWallet(_currentWallet.name, base64MessageStr, OnMessageSigned);
            return _signedMessageTaskCompletionSource.Task;
        }
        /// <summary>LOCAL PATCH (see PATCHES.md): upstream cleared C# state only, leaving the
        /// browser extension still connected to the page — so the next Login() silently
        /// reconnected the very wallet the user asked to leave (and, for Backpack, skipped the
        /// wallet-select screen entirely via the XNFT branch above). The disconnect is
        /// fire-and-forget because this method is synchronous; no caller waits on it, and the
        /// next connect is a human interaction away.</summary>
        public override void Logout()
        {
            base.Logout();
            var disconnectingWallet = _currentWallet?.name;
            _account = null;
            TryUnsubscribeWalletEvents();
            // Both are per-connection state: a surviving name would answer for the wallet that
            // was just dropped, on a later and unrelated connect.
            _currentWallet = null;
            PreferredWalletName = null;
            if (!string.IsNullOrEmpty(disconnectingWallet))
            {
                ExternDisconnectWallet(disconnectingWallet);
            }
        }

        protected override Task<Account> _CreateAccount(string mnemonic = null, string password = null)
        {
            throw new NotImplementedException();
        }

        protected override Task<Transaction[]> _SignAllTransactions(Transaction[] transactions)
        {
            _signedAllTransactionsTaskCompletionSource = new TaskCompletionSource<Transaction[]>();
            string[] base64Transactions = new string[transactions.Length];
            for (int i = 0; i < transactions.Length; i++)
            {
                base64Transactions[i] = Convert.ToBase64String(transactions[i].Serialize());
            }
            var base64TransactionsStr = string.Join(",", base64Transactions);
            ExternSignAllTransactionsWallet(_currentWallet.name,base64TransactionsStr, OnAllTransactionsSigned);
            return _signedAllTransactionsTaskCompletionSource.Task;
        }

        #region WebGL Callbacks
        
        /// <summary>
        /// Called from javascript when the wallet adapter approves the connection
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<string>))]
        private static void OnWalletConnected(string walletPubKey)
        {
            if (walletPubKey == null)
            {
                _loginTaskCompletionSource.TrySetException(new Exception("Login cancelled"));
                _loginTaskCompletionSource.TrySetResult(null);
                return;
            }
            Debug.Log($"Wallet {walletPubKey} connected!");
            _account = new Account("", walletPubKey);
            TrySubscribeWalletEvents();
            _loginTaskCompletionSource.TrySetResult(_account);
        }

        /// <summary>
        /// Called from javascript when the wallet signed the transaction and return the signature
        /// that we then need to put into the transaction before we send it out.
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<string>))]
        public static void OnTransactionSigned(string transaction)
        {
            if (transaction == null)
            {
                _signedTransactionTaskCompletionSource.TrySetException(new Exception("Transaction signing cancelled"));
                _signedTransactionTaskCompletionSource.TrySetResult(null);
                return;
            }
            var tx = Transaction.Deserialize(Convert.FromBase64String(transaction));
            _signedTransactionTaskCompletionSource.SetResult(tx);
        }
        
        /// <summary>
        /// Called from javascript when the wallet signs all transactions and returns the signed transactions,
        /// which we then need to send out.
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<string>))]
        public static void OnAllTransactionsSigned(string transactions)
        {
            if (transactions == null)
            {
                _signedAllTransactionsTaskCompletionSource.TrySetException(new Exception("Transactions signing cancelled"));
                _signedAllTransactionsTaskCompletionSource.TrySetResult(null);
                return;
            }
            string[] transactionsList = transactions.Split(',');
            var txList = new Transaction[transactionsList.Length];
            
            for (int i = 0; i < transactionsList.Length; i++)
            {
                txList[i] = Transaction.Deserialize(transactionsList[i]);
            }
            _signedAllTransactionsTaskCompletionSource.SetResult(txList);
        }
        
        
        
        /// <summary>
        /// Called from javascript when the wallet adapter signed the message and return the signature.
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<string>))]
        public static void OnMessageSigned(string signature)
        {
            if (signature == null)
            {
                _signedMessageTaskCompletionSource.TrySetException(new Exception("Message signing cancelled"));
                _signedMessageTaskCompletionSource.TrySetResult(null);
                return;
            }
            _signedMessageTaskCompletionSource.SetResult(Convert.FromBase64String(signature));
        }

        /// <summary>
        /// Called from javascript when the wallet adapter script is loaded. Returns whether it's an XNFT or not.
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<bool>))]
        private static void OnWalletsInitialized(bool isXnft)
        {
            _walletsInitializedTaskCompletionSource.SetResult(isXnft);
        }
        
        /// <summary>
        /// Called from javascript when the wallets are loaded
        /// </summary>
        [MonoPInvokeCallback(typeof(Action<string>))]
        private static void OnWalletsLoaded(string walletsData)
        {
            _getWalletsTaskCompletionSource.SetResult(walletsData);
        }

        [MonoPInvokeCallback(typeof(Action<string>))]
        private static void OnWalletEvent(string payload)
        {
            if (string.IsNullOrEmpty(payload))
            {
                return;
            }

            OnWalletAdapterEvent?.Invoke(payload);

            try
            {
                var evt = JsonConvert.DeserializeObject<WalletAdapterEventPayload>(payload);
                if (evt == null)
                {
                    return;
                }

                string eventName = evt.@event ?? string.Empty;
                if (eventName.Equals("disconnect", StringComparison.OrdinalIgnoreCase))
                {
                    _account = null;
                    return;
                }

                if (eventName.Equals("accountsChanged", StringComparison.OrdinalIgnoreCase) ||
                    eventName.Equals("accountChanged", StringComparison.OrdinalIgnoreCase) ||
                    eventName.Equals("change", StringComparison.OrdinalIgnoreCase))
                {
                    var nextPk = evt.publicKey ?? evt.account;
                    if (!string.IsNullOrEmpty(nextPk))
                    {
                        _account = new Account("", nextPk);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WebGL] Failed to parse wallet event payload: {e.Message}");
            }
        }

        private static void TrySubscribeWalletEvents()
        {
            if (_currentWallet == null || string.IsNullOrEmpty(_currentWallet.name))
            {
                return;
            }

            if (_walletEventsSubscribed && string.Equals(_subscribedWalletName, _currentWallet.name, StringComparison.Ordinal))
            {
                return;
            }

            TryUnsubscribeWalletEvents();
            ExternSubscribeWalletEvents(_currentWallet.name, OnWalletEvent);
            _subscribedWalletName = _currentWallet.name;
            _walletEventsSubscribed = true;
        }

        private static void TryUnsubscribeWalletEvents()
        {
            if (!_walletEventsSubscribed || string.IsNullOrEmpty(_subscribedWalletName))
            {
                return;
            }

            ExternUnsubscribeWalletEvents(_subscribedWalletName);
            _subscribedWalletName = null;
            _walletEventsSubscribed = false;
        }
        #endregion

        #if UNITY_WEBGL
                
                [DllImport("__Internal")]
                private static extern void ExternConnectWallet(string walletName,Action<string> callback);

                [DllImport("__Internal")]
                private static extern void ExternSignTransactionWallet(string walletName, string transaction, Action<string> callback);
                
                [DllImport("__Internal")]
                private static extern void ExternSignAllTransactionsWallet(string walletName, string transactions, Action<string> callback);

                [DllImport("__Internal")]
                private static extern void ExternSignMessageWallet(string walletName, string messageBase64, Action<string> callback);
        
                
                [DllImport("__Internal")]
                private static extern string  ExternGetWallets(Action<string> callback);

                [DllImport("__Internal")]
                private static extern void InitWalletAdapter(Action<bool> callback, string clusterName, int allowXnftDetect);

                [DllImport("__Internal")]
                private static extern void ExternSubscribeWalletEvents(string walletName, Action<string> callback);

                [DllImport("__Internal")]
                private static extern void ExternUnsubscribeWalletEvents(string walletName);

                [DllImport("__Internal")]
                private static extern void ExternDisconnectWallet(string walletName);
                
                
        #else
                private static void ExternConnectWallet(string walletName, Action<string> callback){}
                private static void ExternSignTransactionWallet(string walletName, string transaction, Action<string> callback){}
                private static void ExternSignAllTransactionsWallet(string walletName, string transactions, Action<string> callback){}
                private static void ExternSignMessageWallet(string walletName, string messageBase64, Action<string> callback){}
                private static string ExternGetWallets(Action<string> callback){return null;}
                private static void InitWalletAdapter(Action<bool> callback, string clusterName, int allowXnftDetect){}
                private static void ExternSubscribeWalletEvents(string walletName, Action<string> callback){}
                private static void ExternUnsubscribeWalletEvents(string walletName){}
                private static void ExternDisconnectWallet(string walletName){}
                
        #endif
    }
}











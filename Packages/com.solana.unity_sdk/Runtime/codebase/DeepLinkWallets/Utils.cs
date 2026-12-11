using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Chaos.NaCl;
using Org.BouncyCastle.Security;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet.Utilities;
using UnityEngine;
using UnityEngine.Networking;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    public static class Utils
    {
        /// <summary>
        /// Create random byte of the specified size
        /// </summary>
        private static byte[] GenerateRandomBytes(int size)
        {
            var buffer = new byte[size];
            new SecureRandom().NextBytes(buffer);
            return buffer;
        }

        // The wallet-side method names, camelCase exactly as Phantom's and Backpack's docs spell
        // them — a lower-cased variant 404s and the universal link falls back into a browser.
        internal const string MethodConnect = "connect";
        internal const string MethodSignMessage = "signMessage";
        internal const string MethodSignTransaction = "signTransaction";
        internal const string MethodSignAllTransactions = "signAllTransactions";

        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). The <c>{baseUrl}/ul/{version}/{method}</c>
        /// head every request shares, so Backpack rides the same builders as Phantom.</summary>
        internal static string RequestUrlPrefix(string baseUrl, string apiVersion, string method)
            => $"{baseUrl}/ul/{apiVersion}/{method}";

        /// <summary>LOCAL PATCH (PATCHES.md #31, #41): rides the operation's random token back in
        /// the redirect PATH, so only the callback answering THIS request is accepted. Phantom
        /// appends its own "?..." after this, and no android:host is declared, so both survive.</summary>
        private static string WithOperationToken(string redirectUri, string operationToken)
            => string.IsNullOrEmpty(operationToken) ? redirectUri : $"{redirectUri}/{operationToken}";

        /// <summary>
        /// Create DeepLink URL for logging in to Phantom and redirect to the game
        /// </summary>
        public static string CreateLoginDeepLink(string baseUrl, string redirectScheme, string metadataUrl,
            string apiVersion,
            string connectionPublicKey, RpcCluster cluster, string operationToken = null)
        {
            var redirectUri = UnityWebRequest.EscapeURL(
                WithOperationToken($"{redirectScheme}://onPhantomConnected", operationToken));
            return $"{RequestUrlPrefix(baseUrl, apiVersion, MethodConnect)}?app_url=" +
                   $"{metadataUrl}&dapp_encryption_public_key=" +
                   $"{connectionPublicKey}" +
                   $"&redirect_link={redirectUri}&cluster={GetClusterString(cluster)}";
        }
        
        
        /// <summary>
        /// Create DeepLink URL for signing a transaction with Phantom and redirect to the game
        /// </summary>
        public static string CreateSignTransactionDeepLink(
            Transaction transaction, 
            byte[] phantomEncryptionPubKey, byte[] phantomConnectionAccountPrivateKey, 
            string sessionId, string baseUrl, string redirectScheme, string apiVersion,
            string connectionPublicKey, RpcCluster cluster, string operationToken = null)
        {
            
            var redirectUri = WithOperationToken($"{redirectScheme}://transactionSigned", operationToken);
            var base58Transaction = Encoders.Base58.EncodeData(transaction.Serialize());
            var transactionPayload = new PhantomTransactionPayload(base58Transaction, sessionId);
            var transactionPayloadJson = JsonUtility.ToJson(transactionPayload);
            var bytesJson = Encoding.UTF8.GetBytes(transactionPayloadJson);
            var randomNonce = GenerateRandomBytes(24);
            var k = MontgomeryCurve25519.KeyExchange(phantomEncryptionPubKey, phantomConnectionAccountPrivateKey);
            var encryptedMessage = XSalsa20Poly1305.Encrypt(bytesJson, k, randomNonce);
            var base58Payload = Encoders.Base58.EncodeData(encryptedMessage);
            return $"{RequestUrlPrefix(baseUrl, apiVersion, MethodSignTransaction)}?d" +
                   $"app_encryption_public_key={connectionPublicKey}" +
                   $"&redirect_link={redirectUri}" +
                   $"&nonce={Encoders.Base58.EncodeData(randomNonce)}" +
                   $"&payload={base58Payload}" +
                   $"&cluster={GetClusterString(cluster)}";
        }
        
        public static string CreateSignAllTransactionsDeepLink(Transaction[] transactions,
            byte[] phantomEncryptionPubKey, byte[] phantomConnectionAccountPrivateKey,
            string sessionId, string baseUrl ,string redirectScheme, string apiVersion,
            string connectionPublicKey, RpcCluster cluster, string operationToken = null)
        {
            var redirectUri = WithOperationToken($"{redirectScheme}://allTransactionsSigned", operationToken);
            var base58Transactions = transactions
                .Select(transaction => Encoders.Base58.EncodeData(transaction.Serialize())).ToList();
            var transactionPayload = new PhantomTransactionsPayload(base58Transactions, sessionId);
            var transactionPayloadJson = JsonUtility.ToJson(transactionPayload);
            var bytesJson = Encoding.UTF8.GetBytes(transactionPayloadJson);
            var randomNonce = GenerateRandomBytes(24);
            var k = MontgomeryCurve25519.KeyExchange(phantomEncryptionPubKey, phantomConnectionAccountPrivateKey);
            var encryptedMessage = XSalsa20Poly1305.Encrypt(bytesJson, k, randomNonce);
            var base58Payload = Encoders.Base58.EncodeData(encryptedMessage);
            return $"{RequestUrlPrefix(baseUrl, apiVersion, MethodSignAllTransactions)}?d" +
                   $"app_encryption_public_key={connectionPublicKey}" +
                   $"&redirect_link={redirectUri}" +
                   $"&nonce={Encoders.Base58.EncodeData(randomNonce)}" +
                   $"&payload={base58Payload}" +
                   $"&cluster={GetClusterString(cluster)}";
        }

        /// <summary>
        /// Create DeepLink URL for signing a message with Phantom and redirect to the game
        /// </summary>
        public static string CreateSignMessageDeepLink(
            byte[] message, 
            byte[] phantomEncryptionPubKey, byte[] phantomConnectionAccountPrivateKey, 
            string sessionId, string baseUrl, string redirectScheme, string apiVersion,
            string connectionPublicKey, RpcCluster cluster, string operationToken = null)
        {
            
            var redirectUri = WithOperationToken($"{redirectScheme}://messageSigned", operationToken);
            var base58Message = Encoders.Base58.EncodeData(message);
            var messagePayload = new PhantomMessagePayload(base58Message, sessionId, "utf8");
            var messagePayloadJson = JsonUtility.ToJson(messagePayload);
            var bytesJson = Encoding.UTF8.GetBytes(messagePayloadJson);
            var randomNonce = GenerateRandomBytes(24);
            var k = MontgomeryCurve25519.KeyExchange(phantomEncryptionPubKey, phantomConnectionAccountPrivateKey);
            var encryptedMessage = XSalsa20Poly1305.Encrypt(bytesJson, k, randomNonce);
            var base58Payload = Encoders.Base58.EncodeData(encryptedMessage);
            return $"{RequestUrlPrefix(baseUrl, apiVersion, MethodSignMessage)}?d" +
                   $"app_encryption_public_key={connectionPublicKey}" +
                   $"&redirect_link={redirectUri}" +
                   $"&nonce={Encoders.Base58.EncodeData(randomNonce)}" +
                   $"&payload={base58Payload}" +
                   $"&cluster={GetClusterString(cluster)}";
        }

        private static string GetClusterString(RpcCluster rpcCluster)
        {
            return rpcCluster switch
            {
                RpcCluster.MainNet => "mainnet-beta",
                RpcCluster.DevNet => "devnet",
                RpcCluster.TestNet => "testnet",
                RpcCluster.LocalNet => "localnet",
                _ => "mainnet-beta"
            };
        }
    }
    
    [Serializable]
    public class PhantomWalletError
    {
        public string errorCode;
        public string errorMessage;
    }

    [Serializable]
    public class PhantomWalletConnectSuccess
    {
        public string public_key;
        public string session;
    }

    [Serializable]
    public class PhantomWalletTransactionSuccessful
    {
        public string signature;
    }
        
    [Serializable]
    public class PhantomWalletTransactionSignedSuccessfully
    {
        public string transaction;
    }
    
    [Serializable]
    public class PhantomWalletAllTransactionsSignedSuccessfully
    {
        public List<string> transactions;
    }

    [Serializable]
    public class PhantomWalletMessageSignedSuccessfully
    {
        public string signature;
    }

        [Serializable]
    public class PhantomWalletOptions
    {
        [SerializeField]
        private string apiVersion = "v1";
        public virtual string ApiVersion
        {
            get => apiVersion;
            set => apiVersion = value;
        }

        [SerializeField]
        private string appMetaDataUrl = "https://github.com/magicblock-labs/Solana.Unity-SDK";
        public virtual string AppMetaDataUrl
        {
            get => appMetaDataUrl;
            set => appMetaDataUrl = value;
        }

        [SerializeField]
        private string deeplinkUrlScheme = "unitydl";
        public virtual string DeeplinkUrlScheme
        {
            get => deeplinkUrlScheme;
            set => deeplinkUrlScheme = value;
        }

        [SerializeField]
        private string sessionEncryptionPassword = "use a strong password";
        public virtual string SessionEncryptionPassword
        {
            get => sessionEncryptionPassword;
            set => sessionEncryptionPassword = value;
        }

        [SerializeField]
        private string baseUrl = "https://phantom.app";
        public virtual string BaseUrl
        {
            get => baseUrl;
            set => baseUrl = value;
        }

        [SerializeField]
        private string walletName = "phantom";
        public virtual string WalletName
        {
            get => walletName;
            set => walletName = value;
        }

        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). Namespaces this wallet's stored session in
        /// PlayerPrefs. A separate option from <see cref="WalletName"/> on purpose: Backpack must
        /// keep walletName="wallet" to parse its connect response, but must NOT share Phantom's
        /// session keys — and "phantom" here has to stay byte-identical or every existing user is
        /// logged out on update.</summary>
        [SerializeField]
        private string sessionKeyPrefix = PhantomDeepLink.DefaultSessionKeyPrefix;
        public virtual string SessionKeyPrefix
        {
            get => sessionKeyPrefix;
            set => sessionKeyPrefix = value;
        }
    }

}
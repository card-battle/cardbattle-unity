using System;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (see PATCHES.md "P16"). Backpack's deeplink protocol is Phantom's,
    /// parameter for parameter, with ONE difference: the connect response names its key
    /// <c>wallet_encryption_public_key</c>. That is why <see cref="WalletName"/> is "wallet" —
    /// it is the response-parsing prefix, NOT a display name and NOT the session namespace.</summary>
    [Serializable]
    public class BackpackWalletOptions : PhantomWalletOptions
    {
        [SerializeField]
        private string backpackApiVersion = "v1";
        public override string ApiVersion
        {
            get => backpackApiVersion;
            set => backpackApiVersion = value;
        }

        [SerializeField]
        private string backpackAppMetaDataUrl = "https://b05-dev.thecollector.fun/";
        public override string AppMetaDataUrl
        {
            get => backpackAppMetaDataUrl;
            set => backpackAppMetaDataUrl = value;
        }

        [SerializeField]
        private string backpackDeeplinkUrlScheme = "thecollector";
        public override string DeeplinkUrlScheme
        {
            get => backpackDeeplinkUrlScheme;
            set => backpackDeeplinkUrlScheme = value;
        }

        [SerializeField]
        private string backpackSessionEncryptionPassword = "b05-collector-phantom-session-v1";
        public override string SessionEncryptionPassword
        {
            get => backpackSessionEncryptionPassword;
            set => backpackSessionEncryptionPassword = value;
        }

        [SerializeField]
        private string backpackBaseUrl = "https://backpack.app";
        public override string BaseUrl
        {
            get => backpackBaseUrl;
            set => backpackBaseUrl = value;
        }

        [SerializeField]
        private string backpackWalletName = "wallet";
        public override string WalletName
        {
            get => backpackWalletName;
            set => backpackWalletName = value;
        }

        [SerializeField]
        private string backpackSessionKeyPrefix = "backpack";
        public override string SessionKeyPrefix
        {
            get => backpackSessionKeyPrefix;
            set => backpackSessionKeyPrefix = value;
        }
    }

    /// <summary>Everything is inherited: the crypto, the callback guards, the watchdogs. Only the
    /// options differ (see <see cref="BackpackWalletOptions"/>).</summary>
    public class BackpackDeepLink : PhantomDeepLink
    {
        public BackpackDeepLink(BackpackWalletOptions deepLinksWalletOptions,
            RpcCluster rpcCluster = RpcCluster.DevNet,
            string customRpcUri = null,
            string customStreamingRpcUri = null,
            bool autoConnectOnStartup = false,
            bool allowInteractiveConnect = true)
            : base(deepLinksWalletOptions, rpcCluster, customRpcUri, customStreamingRpcUri,
                autoConnectOnStartup, allowInteractiveConnect)
        {
        }
    }
}

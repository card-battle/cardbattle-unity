using Solana.Unity.SDK;
using UnityEngine;

public enum WalletProvider
{
    Helius,
    SolanaSdk,
}

/// <summary>
/// Single source of truth for both wallet-data backends — which one is active
/// (WalletAssetService.Active), Helius DAS API settings for HeliusService (cluster/API
/// key/collection filter), and the bits SolanaNft needs (USDC mint) so both
/// classes read from one asset instead of each keeping their own. Mirrors
/// ServerEnvironmentConfig's pattern: flip the dropdowns in the Inspector, no code changes
/// needed. The off-chain "Insured Value" price trait is hardcoded in HeliusService/SolanaNft
/// directly (like every other trait_type lookup there), not configured here — see
/// HeliusService.FromHeliusAsset/SolanaNft.FetchNftsViaSdk.
///
/// Create an instance via Assets > Create > The Collector > Wallet Provider Config.
/// </summary>
[CreateAssetMenu(fileName = "WalletProviderConfig", menuName = "The Collector/Wallet Provider Config")]
public class WalletProviderConfig : ScriptableObject
{
    [Tooltip("Dev-selectable target; flip this to switch which backend WalletAssetService.Active resolves to.")]
    [SerializeField] private WalletProvider _provider = WalletProvider.Helius;

    [Header("Cluster / API keys")]
    [Tooltip("Dev-selectable target; flip this to switch which cluster both HeliusService's DAS/RPC calls and SolanaNft's Web3.Rpc go to (see SolanaNft.SyncWeb3Cluster) — same Solana.Unity.SDK.RpcCluster enum Web3.rpcCluster itself uses, so no mapping/conversion is needed between the two.")]
    [SerializeField] private RpcCluster _cluster = RpcCluster.DevNet;

    [Header("Helius URL")]
    [Tooltip("Helius API key for Devnet requests.")]
    [SerializeField] private string _devnetApiKey;

    [Tooltip("Helius API key for Mainnet-beta requests.")]
    [SerializeField] private string _mainnetApiKey;
    
    [Header("Solana SDK (SolanaNft) URL")]
    [Tooltip(
        "Optional custom RPC endpoint for Devnet — if set, SolanaNft points Web3.Instance.customRpc here " +
        "instead of the SDK's default public Devnet RPC (useful since the public endpoints are heavily " +
        "rate-limited). Leave blank to use the SDK's default public endpoint. Not Helius's URL — see RpcUrl.")]
    [SerializeField] private string _devnetCustomRpc;

    [Tooltip("Optional custom RPC endpoint for Mainnet-beta — same as _devnetCustomRpc, for Mainnet.")]
    [SerializeField] private string _mainnetCustomRpc;

    [Header("USDC")]
    [Tooltip("USDC SPL token mint address on Devnet — differs from mainnet, so it's configured separately. Used by both HeliusService and SolanaNft's GetUsdcBalance.")]
    [SerializeField] private string _devnetUsdcMint;

    [Tooltip("USDC SPL token mint address on Mainnet-beta.")]
    [SerializeField] private string _mainnetUsdcMint;

    public WalletProvider Provider => _provider;
    public RpcCluster Cluster => _cluster;

    /// <summary>USDC mint address for the currently selected cluster.</summary>
    public string UsdcMint => _cluster switch
    {
        RpcCluster.MainNet => _mainnetUsdcMint,
        _ => _devnetUsdcMint,
    };

    /// <summary>Helius RPC URL for the currently selected cluster, with the matching API key appended.</summary>
    public string RpcUrl => _cluster switch
    {
        RpcCluster.MainNet => $"https://mainnet.helius-rpc.com/?api-key={_mainnetApiKey}",
        _ => $"https://devnet.helius-rpc.com/?api-key={_devnetApiKey}",
    };

    /// <summary>Optional custom RPC endpoint for the currently selected cluster — empty means "use the SDK's default public endpoint for this cluster".</summary>
    public string CustomRpc => _cluster switch
    {
        RpcCluster.MainNet => _mainnetCustomRpc,
        _ => _devnetCustomRpc,
    };
}

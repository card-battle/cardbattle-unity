using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Shared contract for fetching wallet data, implemented by both HeliusService (Helius DAS
/// API) and SolanaNft (raw Solana SDK RPC, no Helius). This is an interface rather than a
/// literal common base class: HeliusService and SolanaNft each already extend
/// SingletonMono&lt;T&gt; with their own T (HeliusService.Instance / SolanaNft.Instance stay
/// valid and unchanged), and C# only allows one base class — a shared base class would force
/// picking one of them to lose its own singleton identity. An interface gets both classes
/// onto one contract without that conflict.
/// </summary>
public interface IWalletAssetService
{
    UniTask<List<CardTileData>> GetAssetsByOwner(string ownerAddress);
    /// <summary>Resolves a specific set of mints straight from this backend (no owner needed) — currently unused (CardDataCache.MapBagCards builds bag cards straight from bag:state's own payload instead), kept as API surface for a future caller that needs to resolve mints without an owner. Order of the returned list isn't guaranteed to match mints; callers should key results back off CardTileData.TokenId. A mint the backend can't resolve is simply omitted, not an error.</summary>
    UniTask<List<CardTileData>> GetAssetsByMints(List<string> mints);
    UniTask<double> GetSolBalance(string ownerAddress);
    UniTask<double> GetUsdcBalance(string ownerAddress);
}

/// <summary>
/// Resolves IWalletAssetService.Active to HeliusService or SolanaNft depending on
/// _config.Provider (Assets > Create > The Collector > Wallet Provider Config) — callers
/// that don't care which backend is active can go through WalletAssetService.Active instead
/// of naming HeliusService/SolanaNft directly.
///
/// The only place _config is dragged in the Inspector — Awake pushes it into
/// HeliusService/SolanaNft via Configure() so those don't each need their own copy of the
/// same asset wired up separately. [DefaultExecutionOrder(-100)] makes sure this Awake runs
/// before anything else that might read HeliusService/SolanaNft's _config.
/// </summary>
[DefaultExecutionOrder(-100)]
public class WalletAssetService : SingletonMono<WalletAssetService>
{
    [SerializeField] private WalletProviderConfig _config;

    protected override void Awake()
    {
        base.Awake();
        if (_config == null)
        {
            GameLog.LogError("[WalletAssetService] No WalletProviderConfig assigned.");
            return;
        }

        HeliusService.Instance.Configure(_config);
        SolanaNft.Instance.Configure(_config);
    }

    /// <summary>The shared WalletProviderConfig asset — exposed so UI (e.g. PocketViewUI's collection-filter dropdown) can read config without needing its own copy of the asset wired up. The collection address list itself lives on GameManager.ServerConfig (GET /config's allowedCollections), not here.</summary>
    public WalletProviderConfig Config => _config;

    public static IWalletAssetService Active
    {
        get
        {
            var config = Instance._config;
            if (config == null)
            {
                GameLog.LogError("[WalletAssetService] No WalletProviderConfig assigned — defaulting to SolanaSdk.");
                return SolanaNft.Instance;
            }

            return config.Provider == WalletProvider.SolanaSdk
                ? SolanaNft.Instance
                : HeliusService.Instance;
        }
    }
}

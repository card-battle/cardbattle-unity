using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using Solana.Unity.Programs;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Rpc.Types;
using Solana.Unity.SDK;
using Solana.Unity.SDK.Nft;
using Solana.Unity.Wallet;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Manual QA harness — fetches a wallet's NFT data (name/image/price-trait) using
/// ONLY Solana.Unity.SDK (Web3.Rpc.GetTokenAccountsByOwnerAsync + Nft.TryGetNftData),
/// no Helius DAS API calls involved. Takes a wallet address directly rather than reading
/// Web3.Wallet, so it works for any address (not just the locally connected wallet)
/// and only needs Web3.Rpc to be up. Doesn't touch HeliusService/MyCardPopup/CardTile
/// directly itself — but it does implement IWalletAssetService alongside HeliusService, so
/// if WalletProviderConfig.Provider is set to SolanaSdk, LoginScene.StartWalletAssetsStep (the
/// only caller of WalletAssetService.Active.GetAssetsByOwner) caches THIS class's results
/// into CardDataCache.WalletCardData same as it would HeliusService's — this class just never
/// does that caching itself.
/// It does share HeliusService's WalletProviderConfig asset for UsdcMint
/// (single source of truth for both backends), even though the network calls themselves
/// stay Helius-free. That asset arrives via Configure(), called once from
/// WalletAssetService.Awake ([DefaultExecutionOrder(-100)], so it runs before this class's
/// GameObject gets created) — not a serialized field of its own.
///
/// SingletonMono — no manual scene wiring needed, just call
/// SolanaNft.Instance.FetchNftsViaSdk(walletAddress) once a Web3 component
/// exists in the scene (Web3.Rpc only needs Web3.Instance, not a connected
/// wallet — see Web3.cs's Rpc property). Results log to the Console as
/// CardTileData-shaped entries (Name/ImageUrl, price via CardDetailData.InsuredValue) for an apples-to-apples
/// comparison against LoginScene's Helius-based GetAssetsByOwner output.
///
/// KNOWN LIMITATION: only finds regular SPL-token NFTs (decimals=0, amount=1) via
/// GetTokenAccountsByOwner. Compressed NFTs (Bubblegum/Merkle-tree, likely what
/// Collector Crypt vaulted cards use) are NOT SPL token accounts and will NOT show
/// up here even though Helius's getAssetsByOwner finds them fine — if this harness
/// logs 0 results for a wallet LoginScene's Helius fetch finds assets for, that's
/// the answer: raw Solana SDK alone can't replace Helius for this collection.
/// </summary>
public class SolanaNft : SingletonMono<SolanaNft>, IWalletAssetService
{
    private WalletProviderConfig _config;

    /// <summary>Set once by WalletAssetService.Awake — see its doc comment. Also points
    /// Web3.Instance.rpcCluster/customRpc at config.Cluster/config.CustomRpc so this class's
    /// calls hit the same network HeliusService is configured for instead of the SDK's own
    /// Inspector defaults silently drifting out of sync. _config.Cluster is already a
    /// Solana.Unity.SDK.RpcCluster (same enum Web3.rpcCluster uses), so this is a direct
    /// assignment, no mapping needed. _config.CustomRpc is empty by default, meaning "use the
    /// SDK's default public endpoint" — it's for pointing at a non-Helius custom RPC provider
    /// (e.g. QuickNode), not Helius's URL, which would blur this class's "Helius-free"
    /// comparison purpose.</summary>
    public void Configure(WalletProviderConfig config)
    {
        _config = config;

        if (Web3.Instance == null)
        {
            // On a cold boot this is the branch that ALWAYS runs: WalletAssetService (this
            // method's only caller) is [DefaultExecutionOrder(-100)] and Web3 declares no
            // execution order of its own, so Web3.Awake — which is what assigns Web3.Instance —
            // has not run yet. Returning here left the sync undone for the entire session, and
            // every wallet then silently took the scene's own Inspector cluster/RPC instead of
            // this config's. Wait for the instance rather than giving up: Web3 raises
            // OnWalletInstance from the same Awake that assigns Instance, which is still ahead
            // of Web3.Start() building its first WalletBase, and far ahead of any login path
            // (WalletConnect's connect ceremony, LoginScene's post-auth wallet reconnect, the
            // Editor test wallet) — all of which read these two fields when the wallet is
            // CONSTRUCTED, so they must be right before that happens, not merely before use.
            GameLog.Log("[SolanaNft] Web3.Instance isn't up yet — deferring the cluster sync to Web3's Awake.");
            Web3.OnWalletInstance -= ApplyClusterToWeb3;
            Web3.OnWalletInstance += ApplyClusterToWeb3;
            return;
        }

        ApplyClusterToWeb3();
    }

    /// <summary>The sync itself, so both the "Web3 was already there" and the deferred path
    /// run identical code. Unsubscribes first: it must apply exactly once per Configure, and a
    /// second Configure (or a Bootstrap reload) would otherwise stack handlers.</summary>
    private void ApplyClusterToWeb3()
    {
        Web3.OnWalletInstance -= ApplyClusterToWeb3;

        if (_config == null || Web3.Instance == null)
        {
            GameLog.LogWarning("[SolanaNft] Skipped Web3 cluster sync — " +
                               $"config={(_config == null ? "<null>" : "ok")}, " +
                               $"Web3.Instance={(Web3.Instance == null ? "<null>" : "ok")}.");
            return;
        }

        Web3.Instance.rpcCluster = _config.Cluster;
        Web3.Instance.customRpc = _config.CustomRpc ?? string.Empty;
        GameLog.Log($"[SolanaNft] Web3 cluster synced to {_config.Cluster}, customRpc=" +
                    $"{(string.IsNullOrEmpty(Web3.Instance.customRpc) ? "<SDK default endpoint>" : Web3.Instance.customRpc)}.");
    }

    /// <summary>A deferred sync that never fired would otherwise keep a destroyed instance
    /// alive on Web3's static event.</summary>
    protected override void OnDestroy()
    {
        Web3.OnWalletInstance -= ApplyClusterToWeb3;
        base.OnDestroy();
    }

    /// <summary>
    /// Fetches the wallet's native SOL balance via Web3.Rpc.GetBalanceAsync (Solana SDK, no
    /// Helius), converted from lamports to SOL. Throws on any failure instead of swallowing into
    /// a 0 return — see GetUsdcBalance's doc comment for why a real zero balance must stay
    /// distinguishable from "couldn't fetch it."
    /// </summary>
    public async UniTask<double> GetSolBalance(string walletAddress)
    {
        if (string.IsNullOrEmpty(walletAddress)) throw new ArgumentException("[SolanaNft] No wallet address provided.");
        if (Web3.Rpc == null) throw new InvalidOperationException("[SolanaNft] No Web3.Rpc client available — Web3 must be initialized before this runs.");

        var response = await Web3.Rpc.GetBalanceAsync(walletAddress, Commitment.Confirmed);
        if (!response.WasSuccessful)
            throw new Exception($"[SolanaNft] GetBalanceAsync failed: {response.Reason}");

        return response.Result.Value / 1_000_000_000.0;
    }

    /// <summary>
    /// Fetches the wallet's USDC balance via Web3.Rpc.GetTokenAccountsByOwnerAsync filtered by
    /// _usdcMint (Solana SDK, no Helius), summing across every matching token account (normally
    /// just one). Throws on any failure instead of swallowing into a 0 return — see
    /// HeliusService.GetUsdcBalance's doc comment for why a real zero balance must stay
    /// distinguishable from "couldn't fetch it."
    /// </summary>
    public async UniTask<double> GetUsdcBalance(string walletAddress)
    {
        if (string.IsNullOrEmpty(walletAddress)) throw new ArgumentException("[SolanaNft] No wallet address provided.");
        if (Web3.Rpc == null) throw new InvalidOperationException("[SolanaNft] No Web3.Rpc client available — Web3 must be initialized before this runs.");
        if (_config == null || string.IsNullOrEmpty(_config.UsdcMint)) throw new InvalidOperationException("[SolanaNft] No USDC mint configured.");

        var ownerPublicKey = new PublicKey(walletAddress);
        var mintPublicKey = new PublicKey(_config.UsdcMint);
        var response = await Web3.Rpc.GetTokenAccountsByOwnerAsync(
            ownerPublicKey,
            mintPublicKey,
            null,
            Commitment.Confirmed);

        if (!response.WasSuccessful)
            throw new Exception($"[SolanaNft] GetTokenAccountsByOwnerAsync failed: {response.Reason}");

        var tokenAccounts = response.Result?.Value;
        if (tokenAccounts == null || tokenAccounts.Count == 0) return 0;

        double total = 0;
        foreach (var account in tokenAccounts)
        {
            var amount = account.Account?.Data?.Parsed?.Info?.TokenAmount;
            if (amount == null) continue;
            total += amount.AmountUlong / Math.Pow(10, amount.Decimals);
        }

        return total;
    }

    /// <summary>IWalletAssetService.GetAssetsByOwner — just forwards to FetchNftsViaSdk so this can stand in for HeliusService via WalletAssetService.Active.</summary>
    public UniTask<List<CardTileData>> GetAssetsByOwner(string ownerAddress) => FetchNftsViaSdk(ownerAddress);

    public async UniTask<List<CardTileData>> FetchNftsViaSdk(string walletAddress)
    {
        var results = new List<CardTileData>();

        if (string.IsNullOrEmpty(walletAddress))
        {
            GameLog.LogError("[SolanaNft] No wallet address provided.");
            return results;
        }

        if (Web3.Rpc == null)
        {
            GameLog.LogError("[SolanaNft] No Web3.Rpc client available — Web3 must be initialized before this runs.");
            return results;
        }

        GameLog.Log($"[SolanaNft] Fetching token accounts for {walletAddress} via Solana SDK (no Helius)...");

        // Throws rather than swallowing into an empty results return — same reasoning as
        // GetSolBalance/GetUsdcBalance's own "distinguishable from a real zero" rule (see their
        // doc comments): a caller (LoginScene.StartWalletAssetsStep, CardDataCache.
        // RefetchWalletAssetsAsync) that catches this and shows a retry must be able to tell a
        // failed fetch apart from a wallet that genuinely owns zero cards.
        TokenAccount[] tokenAccounts;
        try
        {
            var ownerPublicKey = new PublicKey(walletAddress);
            var response = await Web3.Rpc.GetTokenAccountsByOwnerAsync(
                ownerPublicKey,
                null,
                TokenProgram.ProgramIdKey,
                Commitment.Confirmed);
            if (!response.WasSuccessful)
                throw new Exception($"[SolanaNft] GetTokenAccountsByOwnerAsync failed: {response.Reason}");
            tokenAccounts = response.Result?.Value?.ToArray();
        }
        catch (Exception e)
        {
            GameLog.LogError($"[SolanaNft] GetTokenAccountsByOwnerAsync failed: {e.Message}");
            throw;
        }

        if (tokenAccounts == null || tokenAccounts.Length == 0)
        {
            GameLog.Log("[SolanaNft] No token accounts found for this wallet.");
            return results;
        }

        var nftMints = tokenAccounts
            .Where(t => t.Account?.Data?.Parsed?.Info?.TokenAmount != null)
            .Where(t => t.Account.Data.Parsed.Info.TokenAmount.Decimals == 0
                        && t.Account.Data.Parsed.Info.TokenAmount.AmountUlong == 1)
            .Select(t => t.Account.Data.Parsed.Info.Mint)
            .ToList();

        GameLog.Log(
            $"[SolanaNft] {tokenAccounts.Length} token account(s) total, {nftMints.Count} look NFT-shaped (decimals=0, amount=1).");

        // Reuse each card's previous instance for the same mint instead of always allocating
        // fresh CardTileData/CardDetailData objects — as-is if nothing actually changed since
        // the last call, or updated in place otherwise (see CardTileData.ReuseOrUpdate), so
        // the instance's identity survives a data update. Reads straight from CardDataCache
        // rather than a private _lastResults field — WalletProviderConfig.Provider is a
        // build-time Inspector setting, never switched mid-session (see class doc), so
        // there's only ever this backend's own data in there to begin with.
        var previousByTokenId = CardDataCache.Instance.AllCards;

        foreach (var mint in nftMints)
        {
            var data = await FetchOneNft(mint, previousByTokenId);
            if (data != null) results.Add(data);
        }

        GameLog.Log(
            $"[SolanaNft] Done. {results.Count}/{nftMints.Count} NFT-shaped token account(s) resolved to Metaplex off-chain metadata via Solana SDK alone.");
        return results;
    }

    /// <summary>
    /// IWalletAssetService.GetAssetsByMints — resolves a specific mint list, no owner/token-
    /// account scan needed since a mint identifies the asset on its own. Unlike Helius's
    /// getAssetBatch, Solana.Unity.SDK's Nft helper has no true batch RPC, so this fetches every
    /// mint concurrently via FetchOneNft instead of one request per mint sequentially. Currently
    /// unused — see IWalletAssetService.GetAssetsByMints's doc comment.
    /// </summary>
    public async UniTask<List<CardTileData>> GetAssetsByMints(List<string> mints)
    {
        if (mints == null || mints.Count == 0) return new List<CardTileData>();

        if (Web3.Rpc == null)
        {
            GameLog.LogError("[SolanaNft] No Web3.Rpc client available — Web3 must be initialized before this runs.");
            return new List<CardTileData>();
        }

        var previousByTokenId = CardDataCache.Instance.AllCards;
        var fetched = await UniTask.WhenAll(mints.Select(mint => FetchOneNft(mint, previousByTokenId)));
        return fetched.Where(data => data != null).ToList();
    }

    /// <summary>
    /// Resolves one mint's on-chain Metaplex metadata into a CardTileData, or null if it isn't
    /// a (readable) Metaplex NFT / doesn't match the configured collection scope — shared by
    /// FetchNftsViaSdk's per-owned-mint loop and GetAssetsByMints' concurrent per-mint fetch, so
    /// the parsing logic (and its FilteredByCollection/reuse-by-mint rules) only lives once.
    /// </summary>
    private async UniTask<CardTileData> FetchOneNft(string mint, IReadOnlyDictionary<string, CardTileData> previousByTokenId)
    {
        Nft nft;
        try
        {
            nft = await Nft.TryGetNftData(mint, Web3.Rpc, loadTexture: false, tryUseLocalContent: false);
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[SolanaNft] TryGetNftData threw for mint {mint}: {e.Message}");
            return null;
        }

        var offchain = nft?.metaplexData?.data?.offchainData;
        if (offchain == null)
        {
            GameLog.LogWarning(
                $"[SolanaNft] No on-chain Metaplex metadata for mint {mint} — not a Metaplex NFT, or it's compressed (not queryable this way).");
            return null;
        }

        if (!IsInConfiguredCollection(nft))
            return null;

        // Indexed once per NFT instead of a linear FirstOrDefault scan on every field
        // CardDetailData.FromAttributeLookup below reads (O(attributes) instead of
        // O(fields * attributes) per card) — same reasoning as
        // HeliusService.BuildAttributeLookup. Built here rather than in a shared helper
        // because Metaplex's offchainData.attributes is this SDK's own type (distinct
        // from HeliusAssetAttribute); CardDetailData.FromAttributeLookup itself is shared
        // once both backends have normalized down to this same Dictionary<string,string>
        // shape.
        var attributeLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (offchain.attributes != null)
        {
            foreach (var attribute in offchain.attributes)
            {
                if (!string.IsNullOrEmpty(attribute.trait_type) &&
                    !attributeLookup.ContainsKey(attribute.trait_type))
                    attributeLookup[attribute.trait_type] = attribute.value;
            }
        }

        // Same source IsInConfiguredCollection checks above, captured regardless of its
        // verified flag (that flag only matters for the fetch-scope check above, not for
        // recording what collection an already-fetched NFT belongs to).
        var collectionAddress = nft?.metaplexData?.data?.metadata?.collectionLink?.key?.ToString();

        var candidate = new CardTileData
        {
            // offchain.name is the off-chain metadata JSON's own "name" field (this SDK
            // fetches and parses that JSON directly from the on-chain URI) — equivalent to
            // HeliusService.FromHeliusAsset's asset.Content.Metadata.JsonName, not to that
            // method's Metadata.Name (the on-chain account's own, commonly generic, name),
            // which this SDK path never surfaces at all. Deliberately not the "Card Name"
            // off-chain trait — verified against a live devnet asset that its value can be
            // an unrelated/mismatched string, not a reliable source for the tile's name.
            Name = offchain.name ?? mint,
            ImageUrl = offchain.default_image,
            // Mirrors HeliusService.FromHeliusAsset's BackImageUrl — Collector Crypt cards'
            // off-chain properties.files carries exactly two entries (front, then back) with no
            // type/purpose field distinguishing them, so index 1 is the back image purely by
            // that positional convention.
            BackImageUrl = offchain.properties?.files?.Count > 1 ? offchain.properties.files[1].uri : null,
            TokenId = mint,
            CollectionAddress = collectionAddress,
            CardDetailData = CardDetailData.FromAttributeLookup(attributeLookup, "Solana"),
        };

        return previousByTokenId.TryGetValue(mint, out var previous)
            ? CardTileData.ReuseOrUpdate(previous, candidate)
            : candidate;
    }

    /// <summary>Mirrors HeliusService's collection-filtered fetch on the raw-SDK side — true if the NFT's on-chain Metaplex collectionLink.key matches any address in GameManager.ServerConfig.AllowedCollections. An NFT with no collection set never matches. Doesn't require collection.verified: HeliusService's DAS-based grouping filter/CollectionAddress has no notion of verified vs unverified either (the DAS API's grouping response is just {group_key, group_value}, no verified flag — checked directly against a live asset), so requiring it here would make this backend stricter than HeliusService for no real reason on a dev/test collection where verification is routinely skipped at mint time.</summary>
    private bool IsInConfiguredCollection(Nft nft)
    {
        var collection = nft?.metaplexData?.data?.metadata?.collectionLink;
        if (collection == null) return false;

        var collectionKey = collection.key?.ToString();
        if (string.IsNullOrEmpty(collectionKey)) return false;

        var collectionAddresses = GameManager.Instance.ServerConfig?.AllowedCollections ?? new List<string>();
        return collectionAddresses.Contains(collectionKey);
    }
}
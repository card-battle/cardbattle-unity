using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Direct client-side calls to Helius's DAS (Digital Asset Standard) API — a JSON-RPC
/// extension on top of the standard Solana RPC endpoint, so this posts raw JSON-RPC
/// via UnityWebRequest rather than going through Solana.Unity.Rpc's IRpcClient (which
/// only models the standard Solana RPC method set, not Helius-specific DAS methods).
///
/// Reads cluster/API key/scope from a shared WalletProviderConfig asset (Assets > Create >
/// The Collector > Wallet Provider Config), same asset SolanaNft reads its own fields
/// from — same pattern as ServerEnvironmentConfig. Pushed in via Configure() by
/// WalletAssetService.Awake rather than serialized here directly, so the asset only needs
/// to be wired up in the Inspector once.
///
/// Persistent (SingletonMono), not scene-scoped: more than one scene (Home, Lobby)
/// needs to fetch a wallet's assets, so this survives scene loads like GameManager/
/// NetworkManager rather than being re-wired per scene like WalletConnect.
/// </summary>
public class HeliusService : SingletonMono<HeliusService>, IWalletAssetService
{
    /// <summary>Max page size the DAS API accepts — used to page through the full result set in as few requests as possible.</summary>
    private const int PageSize = 1000;

    private WalletProviderConfig _config;

    protected override void Awake()
    {
        base.Awake();
    }

    /// <summary>Set once by WalletAssetService.Awake — see its doc comment.</summary>
    public void Configure(WalletProviderConfig config) => _config = config;

    /// <summary>
    /// Fetches every asset owned by the given wallet address, paging through the DAS API
    /// internally (PageSize per request) until a short page signals the end. Runs one
    /// searchAssets sweep per address in GameManager.ServerConfig.AllowedCollections (the DAS
    /// API's grouping filter only accepts a single collection value per call, so multiple
    /// collections means multiple sweeps), merging every collection's results together.
    /// Always hits the network — doesn't itself write to CardDataCache.Instance.WalletCardData
    /// or check it for a cached result first; that's the caller's job (see LoginScene
    /// .StartWalletAssetsStep, the only caller of WalletAssetService.Active.GetAssetsByOwner),
    /// so the same CardDataCache side effect applies uniformly whichever IWalletAssetService
    /// backend Provider selects. Reuses unchanged cards' instances straight out of
    /// CardDataCache.Instance.AllCards (the previous fetch's results, whichever backend
    /// produced them — WalletProviderConfig.Provider is a build-time Inspector setting, never
    /// switched mid-session, so there's only ever one backend's data in there to begin with)
    /// for the reuse-if-unchanged optimization.
    /// </summary>
    public async UniTask<List<CardTileData>> GetAssetsByOwner(string ownerAddress)
    {
        if (_config == null)
        {
            GameLog.LogError("[HeliusService] No WalletProviderConfig assigned.");
            return new List<CardTileData>();
        }

        if (string.IsNullOrEmpty(ownerAddress))
        {
            GameLog.LogError("[HeliusService] ownerAddress is required.");
            return new List<CardTileData>();
        }

        var allItems = new List<HeliusAsset>();

        var collectionAddresses = GameManager.Instance.ServerConfig?.AllowedCollections ?? new List<string>();
        foreach (var collectionAddress in collectionAddresses)
        {
            if (string.IsNullOrEmpty(collectionAddress)) continue;
            await FetchAllPages(
                allItems,
                "searchAssets",
                page => new SearchAssetsParams
                {
                    OwnerAddress = ownerAddress,
                    TokenType = "all",
                    Grouping = new List<string> { "collection", collectionAddress },
                    Page = page,
                    Limit = PageSize,
                });
        }

        // Reuse each card's previous instance when nothing actually changed (see
        // FromHeliusAsset/CardTileData.DeepEqual) instead of always allocating fresh
        // CardTileData/CardDetailData objects — keeps PocketViewUI.RebuildCardGrid's
        // DeepEqual-based skip check working past its own ReferenceEquals fast path.
        var previousByTokenId = CardDataCache.Instance.AllCards;
        var cardData = allItems.Select(asset => FromHeliusAsset(asset, previousByTokenId)).ToList();
        return cardData;
    }

    /// <summary>
    /// Pages through one DAS method call (getAssetsByOwner, or searchAssets for one collection)
    /// until a short page signals the end, appending every item found into allItems. Throws on
    /// any page failure (DAS error or request exception) instead of returning whatever pages
    /// already succeeded — GetAssetsByOwner has no way to tell a partial result from a complete
    /// one otherwise, and would silently cache/report a truncated wallet as a full success.
    /// </summary>
    private async UniTask FetchAllPages(List<HeliusAsset> allItems, string method, Func<int, object> buildParams)
    {
        int page = 1;
        while (true)
        {
            var request = new DasRequest
            {
                Method = method,
                Params = buildParams(page),
            };

            var response = await RestHelper.PostJson<DasResponse>(_config.RpcUrl, request);
            if (response.Error != null)
            {
                throw new Exception($"[HeliusService] {method} failed: {response.Error.Message}");
            }

            var items = response.Result?.Items ?? new List<HeliusAsset>();
            allItems.AddRange(items);

            if (items.Count < PageSize) return;
            page++;
        }
    }

    /// <summary>
    /// IWalletAssetService.GetAssetsByMints — resolves a specific mint list via DAS's
    /// getAssetBatch (one request for up to 1000 ids, per Helius's documented limit; this game
    /// never hands it a bag anywhere near that size, so no paging/chunking here). Currently
    /// unused — see IWalletAssetService.GetAssetsByMints's doc comment — unlike GetAssetsByOwner,
    /// doesn't need an owner address since a mint identifies the asset on its own.
    /// </summary>
    public async UniTask<List<CardTileData>> GetAssetsByMints(List<string> mints)
    {
        if (_config == null)
        {
            GameLog.LogError("[HeliusService] No WalletProviderConfig assigned.");
            return new List<CardTileData>();
        }

        if (mints == null || mints.Count == 0) return new List<CardTileData>();

        var request = new DasRequest
        {
            Method = "getAssetBatch",
            Params = new GetAssetBatchParams { Ids = mints },
        };

        var response = await RestHelper.PostJson<DasBatchResponse>(_config.RpcUrl, request);
        if (response.Error != null)
        {
            GameLog.LogError($"[HeliusService] getAssetBatch failed: {response.Error.Message}");
            return new List<CardTileData>();
        }

        var previousByTokenId = CardDataCache.Instance.AllCards;
        var items = response.Result ?? new List<HeliusAsset>();
        return items.Where(asset => asset != null).Select(asset => FromHeliusAsset(asset, previousByTokenId)).ToList();
    }

    /// <summary>
    /// Fetches the wallet's native SOL balance via the standard Solana RPC getBalance method
    /// (also served by the Helius RPC endpoint), converted from lamports to SOL. Throws on any
    /// failure (bad config, RPC error, request exception) rather than swallowing into a 0 return
    /// — see GetUsdcBalance's doc comment for why a real zero balance must stay distinguishable
    /// from "couldn't fetch it."
    /// </summary>
    public async UniTask<double> GetSolBalance(string ownerAddress)
    {
        if (_config == null) throw new InvalidOperationException("[HeliusService] No WalletProviderConfig assigned.");
        if (string.IsNullOrEmpty(ownerAddress)) throw new ArgumentException("[HeliusService] ownerAddress is required.");

        var request = new RpcRequest
        {
            Method = "getBalance",
            Params = new object[] { ownerAddress },
        };

        var response = await RestHelper.PostJson<BalanceResponse>(_config.RpcUrl, request);
        if (response.Error != null)
            throw new Exception($"[HeliusService] getBalance failed: {response.Error.Message}");
        if (response.Result == null)
            throw new Exception("[HeliusService] getBalance returned no result.");

        return response.Result.Value / 1_000_000_000.0;
    }

    /// <summary>
    /// Fetches the wallet's USDC balance by summing tokenAmount.uiAmount across every SPL
    /// token account it holds for _config.UsdcMint (getTokenAccountsByOwner, jsonParsed).
    /// Normally a wallet has at most one associated token account per mint, but this sums
    /// in case more than one exists. Throws on any failure (bad config, RPC error, request
    /// exception) rather than swallowing into a 0 return — a real zero balance must stay
    /// distinguishable from "couldn't fetch it," since callers (see GameManager
    /// .FetchAndCacheUsdcBalance) use that to decide whether to trust the cached balance
    /// for things like ClaimDetailViewUI's insufficient-funds check.
    /// </summary>
    public async UniTask<double> GetUsdcBalance(string ownerAddress)
    {
        if (_config == null) throw new InvalidOperationException("[HeliusService] No WalletProviderConfig assigned.");
        if (string.IsNullOrEmpty(ownerAddress)) throw new ArgumentException("[HeliusService] ownerAddress is required.");
        if (string.IsNullOrEmpty(_config.UsdcMint)) throw new InvalidOperationException("[HeliusService] No USDC mint configured for the current cluster.");

        var request = new RpcRequest
        {
            Method = "getTokenAccountsByOwner",
            Params = new object[]
            {
                ownerAddress,
                new Dictionary<string, string> { { "mint", _config.UsdcMint } },
                new Dictionary<string, string> { { "encoding", "jsonParsed" } },
            },
        };

        var response = await RestHelper.PostJson<TokenAccountsResponse>(_config.RpcUrl, request);
        if (response.Error != null)
            throw new Exception($"[HeliusService] getTokenAccountsByOwner failed: {response.Error.Message}");
        if (response.Result?.Value == null)
            throw new Exception("[HeliusService] getTokenAccountsByOwner returned no result.");

        return response.Result.Value.Sum(a => a.Account?.Data?.Parsed?.Info?.TokenAmount?.UiAmount ?? 0);
    }

    /// <summary>Builds a CardTileData from a raw Helius DAS asset. CardDetailData.InsuredValue reads the "Insured Value" off-chain attribute and doubles as the card's displayed price (CardTile/HomeScene read it off CardDetailData — there's no separate CardTileData.Price) — Collector Crypt's vaulted/graded cards have no live marketplace price trait, just what the card is insured for. CardDetailData's other fields read the remaining Grading/Metadata/Population/Vault details off-chain traits, matched by trait_type name (see the CardDetails.prefab labels). CardTileData.TokenId is the asset's own on-chain id (not a trait); CardDetailData.Blockchain is constant since this service only ever talks to Solana's DAS API. If asset.Id matches a card in previousByTokenId, reuses that previous instance instead of the freshly-built candidate — unchanged as-is if nothing actually differs (CardTileData.DeepEqual), or with its fields updated in place otherwise (see CardTileData.ReuseOrUpdate) — see GetAssetsByOwner.</summary>
    private CardTileData FromHeliusAsset(HeliusAsset asset, IReadOnlyDictionary<string, CardTileData> previousByTokenId)
    {
        // Built once per asset instead of GetAttributeValue linearly scanning the full
        // attribute list on every one of the ~26 calls below (O(attributes) instead of
        // O(fields * attributes) per card) — this cost is paid unconditionally, even for
        // cards later discarded as unchanged, since the candidate must be fully built first.
        var attributes = BuildAttributeLookup(asset);
        // asset.Content.Metadata.Name is the on-chain Metaplex account's name, which is
        // commonly a generic vault-asset label (e.g. "The Collection Demo #9"), not the
        // actual card's name — prefer JsonName (the off-chain metadata JSON's own "name"
        // field) instead. Deliberately NOT the "Card Name" off-chain trait (CardDetailData.
        // CardName reads that separately, for the detail popup's Metadata row): verified
        // against a live devnet asset that its value can be an unrelated/mismatched string,
        // not a reliable source for the tile's display name.
        var candidate = new CardTileData
        {
            Name = asset.Content?.Metadata?.JsonName ?? asset.Content?.Metadata?.Name ?? asset.Id,
            ImageUrl = asset.Content?.Links?.Image,
            // Collector Crypt cards' off-chain properties.files carries exactly two entries per
            // the minted metadata (front, then back) with no type/purpose field distinguishing
            // them — index 1 is the back image purely by that positional convention.
            BackImageUrl = asset.Content?.Files?.Count > 1 ? asset.Content.Files[1].Uri : null,
            TokenId = asset.Id,
            CollectionAddress = asset.Grouping?.FirstOrDefault(g => string.Equals(g.GroupKey, "collection", StringComparison.OrdinalIgnoreCase))?.GroupValue,
            CardDetailData = CardDetailData.FromAttributeLookup(attributes, "Solana"),
        };

        return previousByTokenId.TryGetValue(asset.Id, out var previous)
            ? CardTileData.ReuseOrUpdate(previous, candidate)
            : candidate;
    }

    /// <summary>Indexes asset's off-chain attributes by trait_type (case-insensitive), first occurrence wins — same semantics as the old linear-scan GetAttributeValue(asset, traitType), just paid once per asset instead of once per field.</summary>
    private static Dictionary<string, string> BuildAttributeLookup(HeliusAsset asset)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var attributes = asset.Content?.Metadata?.Attributes;
        if (attributes == null) return lookup;

        foreach (var attribute in attributes)
        {
            if (!string.IsNullOrEmpty(attribute.TraitType) && !lookup.ContainsKey(attribute.TraitType))
                lookup[attribute.TraitType] = attribute.Value;
        }

        return lookup;
    }

    // ---------------- Request DTOs ----------------

    private class DasRequest
    {
        [JsonProperty("jsonrpc")] public string JsonRpc = "2.0";
        [JsonProperty("id")] public string Id = "the-collector";
        [JsonProperty("method")] public string Method;
        [JsonProperty("params")] public object Params;
    }

    /// <summary>Standard Solana JSON-RPC request — unlike DasRequest, params here is a positional array (the standard RPC convention), not a single named object.</summary>
    private class RpcRequest
    {
        [JsonProperty("jsonrpc")] public string JsonRpc = "2.0";
        [JsonProperty("id")] public string Id = "the-collector";
        [JsonProperty("method")] public string Method;
        [JsonProperty("params")] public object[] Params;
    }

    private class GetAssetBatchParams
    {
        [JsonProperty("ids")] public List<string> Ids;
        [JsonProperty("displayOptions")] public DisplayOptions DisplayOptions = new DisplayOptions();
    }

    private class SearchAssetsParams
    {
        [JsonProperty("ownerAddress")] public string OwnerAddress;
        [JsonProperty("tokenType")] public string TokenType;
        [JsonProperty("grouping")] public List<string> Grouping;
        [JsonProperty("page")] public int Page;
        [JsonProperty("limit")] public int Limit;
        [JsonProperty("displayOptions")] public DisplayOptions DisplayOptions = new DisplayOptions();
    }

    /// <summary>Defaults to including unverified collection groupings — Helius's DAS API excludes them from the "grouping" response field by default, which was making CardTileData.CollectionAddress silently null for real (but unverified) collection cards — confirmed empirically: the same asset shows grouping: [] without this and a real {group_key: "collection", group_value, verified: false} entry with it.</summary>
    private class DisplayOptions
    {
        [JsonProperty("showUnverifiedCollections")] public bool ShowUnverifiedCollections = true;
    }

    // ---------------- Response DTOs ----------------

    private class DasResponse
    {
        [JsonProperty("result")] public DasResult Result;
        [JsonProperty("error")] public DasError Error;
    }

    private class DasResult
    {
        [JsonProperty("total")] public int Total;
        [JsonProperty("limit")] public int Limit;
        [JsonProperty("page")] public int Page;
        [JsonProperty("items")] public List<HeliusAsset> Items;
    }

    private class DasError
    {
        [JsonProperty("message")] public string Message;
    }

    /// <summary>getAssetBatch's result is a flat array of assets, unlike getAssetsByOwner/searchAssets' paged {total/limit/page/items} shape — DasResult doesn't fit it.</summary>
    private class DasBatchResponse
    {
        [JsonProperty("result")] public List<HeliusAsset> Result;
        [JsonProperty("error")] public DasError Error;
    }

    private class BalanceResponse
    {
        [JsonProperty("result")] public BalanceResult Result;
        [JsonProperty("error")] public DasError Error;
    }

    private class BalanceResult
    {
        [JsonProperty("value")] public long Value;
    }

    private class TokenAccountsResponse
    {
        [JsonProperty("result")] public TokenAccountsResult Result;
        [JsonProperty("error")] public DasError Error;
    }

    private class TokenAccountsResult
    {
        [JsonProperty("value")] public List<TokenAccountEntry> Value;
    }

    private class TokenAccountEntry
    {
        [JsonProperty("account")] public TokenAccountInfo Account;
    }

    private class TokenAccountInfo
    {
        [JsonProperty("data")] public TokenAccountData Data;
    }

    private class TokenAccountData
    {
        [JsonProperty("parsed")] public TokenAccountParsed Parsed;
    }

    private class TokenAccountParsed
    {
        [JsonProperty("info")] public TokenAccountParsedInfo Info;
    }

    private class TokenAccountParsedInfo
    {
        [JsonProperty("tokenAmount")] public TokenAmount TokenAmount;
    }

    private class TokenAmount
    {
        [JsonProperty("uiAmount")] public double? UiAmount;
    }
}

/// <summary>One item from a DAS getAssetsByOwner/searchAssets response.</summary>
[Serializable]
public class HeliusAsset
{
    [JsonProperty("id")] public string Id;
    [JsonProperty("interface")] public string Interface;
    [JsonProperty("content")] public HeliusAssetContent Content;
    [JsonProperty("grouping")] public List<HeliusGrouping> Grouping;
    [JsonProperty("ownership")] public HeliusOwnership Ownership;
}

[Serializable]
public class HeliusAssetContent
{
    [JsonProperty("json_uri")] public string JsonUri;
    [JsonProperty("files")] public List<HeliusAssetFile> Files;
    [JsonProperty("metadata")] public HeliusAssetMetadata Metadata;
    [JsonProperty("links")] public HeliusAssetLinks Links;
}

[Serializable]
public class HeliusAssetMetadata
{
    [JsonProperty("name")] public string Name;

    // The off-chain metadata JSON's own top-level "name" field — distinct from Name above,
    // which is the on-chain Metaplex account's name (commonly truncated/generic, e.g. "The
    // Collection Demo #9"). Helius's DAS API surfaces both under this same "metadata" object
    // using this key to avoid colliding with the on-chain one. This is the real card title
    // (e.g. "2021 #101 Gengar VMAX PSA 10 Fusion Strike Pokemon") — verified against a live
    // devnet asset via getAsset, where the "Card Name" trait (Attributes below) held an
    // unrelated/mismatched value instead, so that trait is not a reliable source for this.
    [JsonProperty("json_name")] public string JsonName;
    [JsonProperty("symbol")] public string Symbol;
    [JsonProperty("attributes")] public List<HeliusAssetAttribute> Attributes;
}

/// <summary>One off-chain NFT trait (e.g. { trait_type: "Price", value: "0.5 SOL" }) from content.metadata.attributes.</summary>
[Serializable]
public class HeliusAssetAttribute
{
    [JsonProperty("trait_type")] public string TraitType;
    [JsonProperty("value")] public string Value;
}

[Serializable]
public class HeliusAssetFile
{
    [JsonProperty("uri")] public string Uri;
    [JsonProperty("mime")] public string Mime;
}

/// <summary>Convenience direct links Helius provides alongside the raw files list — Image is the primary image URL to use for display, more reliable than picking an entry out of Files.</summary>
[Serializable]
public class HeliusAssetLinks
{
    [JsonProperty("image")] public string Image;
    [JsonProperty("external_url")] public string ExternalUrl;
}

[Serializable]
public class HeliusGrouping
{
    [JsonProperty("group_key")] public string GroupKey;
    [JsonProperty("group_value")] public string GroupValue;
}

[Serializable]
public class HeliusOwnership
{
    [JsonProperty("owner")] public string Owner;
}

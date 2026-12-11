using System;

/// <summary>Which of CardDataCache's two lists (WalletCardData/BagCardData) a card currently belongs to — see CardTileData.ListType. Named "Type", not "Location", to avoid colliding with CardDetailData.Location (an unrelated physical vault-location trait).</summary>
public enum CardListType
{
    Wallet,
    Bag,
}

/// <summary>
/// Plain data backing a single CardTile — one field per UI element the tile
/// displays (_nameText, _priceText, _image). This is the trimmed-down shape
/// CardDataCache.WalletCardData caches, since the game only ever needs these three
/// fields out of a full HeliusAsset. Building one from a HeliusAsset is
/// HeliusService's job (HeliusService.FromHeliusAsset) — that mapping knows
/// Helius's DAS response shape, not just this plain DTO's fields.
/// </summary>
[Serializable]
public class CardTileData
{
    public string Name;
    public string ImageUrl;
    public string BackImageUrl;
    // The asset's on-chain id (mint) — lives here rather than nested in CardDetailData so
    // HeliusService/SolanaNft/CardDataCache can key their previous-fetch matching on it
    // directly, without a null-conditional chain through CardDetailData. CardDetailUI still
    // displays it in the Contract info section, just reads it off the CardTileData passed to
    // Show() rather than off CardDetailData.
    public string TokenId;
    // The collection this card belongs to — HeliusService reads it off asset.Grouping
    // (group_key "collection"), SolanaNft off the on-chain Metaplex collectionLink (same
    // value IsInConfiguredCollection already checks). Null if the asset has no collection set.
    // Meant for filtering the already-fetched WalletCardData client-side by a collection
    // dropdown (see FilterHelper.FilterByCollection/PopulateCollectionDropdown, used by both
    // PocketViewUI and TableCardViewUI) — GameManager.ServerConfig.AllowedCollections instead
    // controls what gets fetched over the network.
    public string CollectionAddress;
    // Raw bag:state per-card status ("available" | "in_table" | "pending_deposit" |
    // "pending_withdraw" | "invalid" — see BagCard.Status), null for most wallet cards (e.g.
    // WalletViewUI's wallet cards) since that status only means anything for a card that's in
    // (or, for "pending_deposit", mid-transfer into) the bag — see CardDataCache.SetBagCardData,
    // which deliberately keeps a depositing card's "pending_deposit" status set even while it's
    // still sitting on WalletCardData rather than BagCardData. "claimable" is also recognized by
    // CardTile.SetState(string)
    // but isn't part of BagCard.Status's own confirmed set — set by whichever caller has its own
    // claimable-card source, not bag:state itself. Kept as the server's raw string rather than
    // CardTile's CardTileState enum so this Data-layer class doesn't depend on that UI-layer
    // type; CardTile.SetState(string) owns parsing it. Consumed by PocketViewUI.RebuildCardGrid,
    // same "SetData resets to a default, caller applies the real per-render value afterward"
    // pattern already used for IsCardChecked/SetChecked.
    public string Status;
    
    //Storing queue state in data so every card which has queue state override status to show correct queue
    public CardTileQueueState QueueState;

    // pve:vault's own lock state (PveVaultCard.Locked/LockedByMe/LockedByName) — set by
    // VaultManager.ToCardTileData, consumed by QuickTableGroup1UI.ApplyCardToTile to drive
    // CardTile.ShowLock()/SetChecked. Meaningless (always false/null) for any card built from a
    // non-vault source (wallet/bag/claim/history), same as Status being null there.
    public bool Lock;
    public bool LockByMe;
    // Display name of whoever holds the lock — null unless Lock is true and it isn't LockByMe
    // (see ShowLock's own "locked but not by me" guard); passed straight through as ShowLock's
    // lockedBy text.
    public string LockedByName;

    // Per-card claim lifecycle from GET /pvp/claimable's PvpClaimStateCard.Status (CLAIM |
    // IN_TABLE | LOST_IN_MATCH | RETURNED | FEE_OFFSET | WITHDRAWN — see Docs/PostmanDoc/
    // Endpoint-Design.xlsx's "Claim API (REST)" sheet). Unrelated to the bag Status above —
    // only ClaimElementUI.ToCardTileData sets this (for ClaimDetailViewUI's pot/own-stake
    // cards); every other CardTileData source leaves it null. Consumed by CardTile.ShowClaimState.
    public string ClaimStatus;

    // PvpClaimStateCard.Claimable — whether this specific pot/own-stake card is actually
    // actionable right now (per the sheet: "enable a card action only when claimable=true";
    // e.g. an already-claimed pot card stays ClaimStatus=="CLAIM" but Claimable==false, so the
    // badge alone can't distinguish them). Same "only ClaimElementUI.ToCardTileData sets this"
    // scope as ClaimStatus above. ClaimDetailViewUI gates its FMV grid's checkbox/tap off this.
    public bool Claimable;

    // Which of CardDataCache's two lists this card currently sits in — set directly by
    // SetWalletCardData/SetBagCardData as a card moves between the two (replaces what used to be
    // mint-set diffing between the wallet and bag lists — see SetBagCardData's own doc comment).
    // Null for a card that isn't in either yet: freshly Merge()d but never handed to
    // SetWalletCardData/SetBagCardData (e.g. an opponent's card once LobbyTable's P1/P2 stacks
    // read via CardDataCache.AllCards), or a "claimable" pot card, which belongs to neither list.
    // Deliberately independent of Status: a card mid-deposit is ListType == Wallet even though
    // its Status is "pending_deposit" (see SetBagCardData) — ListType says which list renders it,
    // Status says what badge it renders with.
    public CardListType? ListType;

    public CardDetailData CardDetailData;

    // Set from BagCard.MetadataUrl by CardDataCache.MapBagCards when this bag card's
    // CardDetailData hasn't been enriched from its off-chain metadata JSON yet (Grading/
    // Population/Vault/etc. — bag:state's own payload only carries InsuredValue/Category).
    // Null for every wallet card (HeliusService/SolanaNft already fully populate
    // CardDetailData at fetch time) and cleared back to null by ApplyMetadataDetail once the
    // fetch actually succeeds. CardDetailUI.Show() checks this to fetch at most once per
    // card, only when its detail view is actually opened — see
    // CardDataCache.FetchBagCardMetadataDetail.
    public string MetadataUrl;

    // Bumped by ReuseOrUpdate whenever it actually mutates this instance (never on a
    // no-op/unchanged reuse) — lets a UI grid detect "did this specific object's content
    // change since I last rendered it" via a cheap int compare instead of re-running
    // DeepEqual (which recurses into CardDetailData) on every render pass. Only meaningful
    // relative to a previously-recorded value for this same reference; two different
    // CardTileData instances having equal Version numbers implies nothing.
    public int Version { get; private set; }

    // No Equals override: an Equals/GetHashCode override would affect any code that puts
    // CardTileData in a dictionary/HashSet or compares it elsewhere, which nothing here
    // currently needs or has been checked against — kept as an explicit named comparison
    // instead. PocketViewUI.RebuildCardGrid uses this (DeepEqual) directly to skip re-SetData
    // on unchanged tiles.

    /// <summary>Full field-by-field value comparison of the on-chain-sourced fields only (Name/ImageUrl/TokenId/CollectionAddress + all of CardDetailData, which covers price via InsuredValue) — used by HeliusService/SolanaNft right after building a freshly-parsed candidate, to decide whether to keep using it or discard it in favor of the previous fetch's instance (see CardDataCache.AllCards). Deliberately excludes Status/ListType: a chain-fetch candidate never sets either (HeliusService.FromHeliusAsset/SolanaNft's asset-to-CardTileData mapping has no concept of bag status), so comparing them here would always read as "different" for any card CardDataCache itself has tagged (e.g. "pending_deposit") — spuriously forcing ReuseOrUpdate's update branch (and its Version bump) on every single refetch for as long as that tag lasts, even though nothing about the actual card data changed.</summary>
    public static bool DeepEqual(CardTileData a, CardTileData b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;

        return a.Name == b.Name && a.ImageUrl == b.ImageUrl && a.BackImageUrl == b.BackImageUrl
               && a.TokenId == b.TokenId
               && a.CollectionAddress == b.CollectionAddress
               && CardDetailData.DeepEqual(a.CardDetailData, b.CardDetailData);
    }

    /// <summary>
    /// Called by HeliusService.FromHeliusAsset/SolanaNft after building a freshly-parsed
    /// candidate for the same TokenId as previous: if nothing actually changed (DeepEqual),
    /// returns previous as-is; otherwise updates previous's fields in place to match candidate,
    /// bumps Version, and returns previous rather than candidate. Same TokenId means it's
    /// still the same card, just with updated data (e.g. a re-graded InsuredValue) — reusing
    /// the instance keeps its identity stable across a refetch, which anything tracking a
    /// selection by reference (e.g. PocketViewUI/BagViewUI's _selectedCards) relies on to
    /// survive an unrelated data update instead of silently losing the card. The Version bump
    /// is what lets a render-side cache (see PocketViewUI/TableCardViewUI's _lastCards) detect
    /// that this reused reference's content changed, since ReferenceEquals alone can't tell —
    /// mutating in place means the "before" state is gone by the time anything compares it.
    ///
    /// Deliberately never touches Status/ListType — those are CardDataCache's own bag-domain
    /// bookkeeping (see SetBagCardData/MapBagCards), not on-chain asset data, so a chain refetch
    /// has no business resetting them. A wallet refetch racing with an in-flight deposit (e.g. the
    /// resume-triggered background refetch in CardDataCache.RefetchWalletAssetsIfBackgroundStale)
    /// would otherwise wipe the card's "pending_deposit" tag the instant this reused the same
    /// registry instance, since HeliusService/SolanaNft's own candidate never sets either field.
    /// </summary>
    public static CardTileData ReuseOrUpdate(CardTileData previous, CardTileData candidate)
    {
        if (previous == null) return candidate;
        if (DeepEqual(previous, candidate)) return previous;

        previous.Name = candidate.Name;
        previous.ImageUrl = candidate.ImageUrl;
        previous.BackImageUrl = candidate.BackImageUrl;
        previous.TokenId = candidate.TokenId;
        previous.CollectionAddress = candidate.CollectionAddress;
        previous.CardDetailData = candidate.CardDetailData;
        previous.Version++;
        return previous;
    }

    /// <summary>
    /// Updates just Status in place and bumps Version, but only if it actually changed — used by
    /// CardDataCache.MapBagCards, which (unlike ReuseOrUpdate) deliberately leaves every other
    /// field alone for an already-known mint instead of overwriting them from a bag:state
    /// payload (see that method's doc comment for why).
    /// </summary>
    public void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        Version++;
    }

    /// <summary>
    /// Updates just QueueState in place and bumps Version, but only if it actually changed —
    /// mirrors SetStatus above. Lets a caller driving an in-flight deposit/withdraw
    /// (TransferProgressContentUI.ReportItemStatus/HandleBagCardDataChanged) push the queue
    /// badge onto the shared CardTileData instance itself, rather than just the one CardTile it
    /// happens to be showing on right now — any other view rendering this same card (e.g.
    /// BagViewUI's own grid underneath the transfer overlay) picks it up the next time it
    /// re-renders this card, the same way PocketViewUI.RebuildCardGrid already re-applies Status
    /// via CardTile.SetState(string) every pass.
    /// </summary>
    public void SetQueueState(CardTileQueueState state)
    {
        if (QueueState == state) return;
        QueueState = state;
        Version++;
    }

    /// <summary>
    /// Merges a freshly-fetched off-chain metadata detail (CardDataCache.FetchBagCardMetadataDetail,
    /// called from CardDetailUI.Show() the first time this bag card's detail view opens — see
    /// MetadataUrl) into CardDetailData in place, bumping Version so a render-side cache (see
    /// PocketViewUI/TableCardViewUI's _lastCards) notices, and clears MetadataUrl so this only
    /// ever applies once per successful fetch (a failed fetch leaves MetadataUrl set so the next
    /// open retries — see the caller). InsuredValue/Category are carried over from whatever
    /// CardDetailData already has (BagCard's own live fields — see CardDataCache.MapBagCards)
    /// rather than detail's, since those are considered more current than a value baked into an
    /// off-chain metadata JSON fetched once. No-op if detail is null (fetch failed).
    /// </summary>
    public void ApplyMetadataDetail(CardDetailData detail)
    {
        if (detail == null) return;

        detail.InsuredValue = CardDetailData?.InsuredValue ?? detail.InsuredValue;
        detail.Category = CardDetailData?.Category ?? detail.Category;
        MetadataUrl = null;

        if (CardDetailData.DeepEqual(CardDetailData, detail)) return;

        CardDetailData = detail;
        Version++;
    }
}

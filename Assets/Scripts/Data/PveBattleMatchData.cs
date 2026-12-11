using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/// <summary>
/// PvE's own BattleMatchData — subclasses rather than duplicates it, since BattleMatchData is a
/// plain, non-sealed class with public mutable fields, and BattleMainUI.RefreshFromSnapshot/
/// PopupFairness.Show/ShowResult render off it using only BottomIsP2 + precomputed
/// BottomDisplayName/TopDisplayName + wallet-string matching for the win banner — no card-render
/// coupling to PvP's own p1/p2 wallets at all. That means QuickPlay's own battle screen can reuse
/// BattleMainUI/PopupFairness completely unchanged, fed an instance of this class instead.
///
/// Bottom is always this player, Top is always the House — fixed once in MergeState, unlike
/// PvP's own FromGameStateSnapshot which has to resolve p1IsMine/p2IsMine by wallet match. The
/// House has no real wallet, so TopWalletDisplay is set to HouseWalletSentinel (not null/empty)
/// specifically so BattleMainUI.ShowResult's own LobbyTableData.IsMyWallet(Winner.WalletAddress,
/// TopWalletDisplay) check can still resolve a House win correctly — IsMyWallet treats a null/
/// empty wallet as never matching anything, so a real (if fake) sentinel string is required, not
/// null, to make the win-banner logic work unmodified. See MergeResult's own use of the same
/// sentinel on Winner.WalletAddress for a House win.
///
/// MergeFrom(PveGameEvent) is the per-push entry point (mirrors BattleMatchData.MergeFrom's own
/// per-Type guarded-overwrite shape, keyed off PveGameEvent.Type instead of GameStateEvent.Type):
/// "state" is the actual seeding point — pve:game has no pre-match handoff to smuggle mint lists
/// through, the state push alone carries UserCardsRaw/HouseCardsRaw (see PveGameEvent's own doc
/// comment for why those are raw JToken, not a fixed-shape list). "countdown"/"elimination"/
/// "result" mirror PvP's own cases; "voided" is new (PvP has no equivalent — see Voided).
/// </summary>
public class PveBattleMatchData : BattleMatchData
{
    private const string HouseWalletSentinel = "HOUSE";

    /// <summary>Set true on a "voided" push (operator cancelled the game because EOS/oracle data never landed in time — cards return to Available, no winner, no rake) — PvP has no equivalent state, so this is a new field rather than reusing any inherited one.</summary>
    public bool Voided;

    // Dedup guards, per Docs/PostmanDoc/quick-play-pve-client-integration.md §7.2/§7.3:
    // elimination/countdown can be redelivered at-least-once (dedupe by Wave); result MUST be
    // deduped by EventId specifically, since a retry resends the identical payload.
    private readonly HashSet<int> _appliedWaves = new();
    private string _lastResultEventId;

    /// <summary>Per-push entry point — see class doc comment for the Type-by-Type breakdown. Call this for every PveMatchManager.OnPveGameEvent push, not just "state".</summary>
    public void MergeFrom(PveGameEvent evt)
    {
        if (evt == null) return;

        Type = evt.Type;
        if (!string.IsNullOrEmpty(evt.GameId)) GameId = evt.GameId;
        if (!string.IsNullOrEmpty(evt.GameNumber)) MatchNumberId = evt.GameNumber;

        switch (evt.Type)
        {
            case "state":
                MergeState(evt);
                break;
            case "countdown":
                SecondsRemaining = evt.SecondsRemaining;
                StartsAt = evt.StartsAt;
                if (evt.AnimationTiming != null) AnimationTiming = evt.AnimationTiming;
                Wave = evt.Wave ?? 0;
                break;
            case "elimination":
                MergeElimination(evt);
                break;
            case "result":
                MergeResult(evt.EventId, evt.Winner, evt.ServerSeed, evt.FinalSeed, evt.EliminationLog);
                break;
            case "voided":
                Voided = true;
                break;
        }
    }

    /// <summary>Full snapshot merge for a "state" push — the only place BottomCards/TopCards (and this player's/House's identity fields) actually get seeded, mirroring BattleMatchData.FromGameStateSnapshot's own role for PvP's "state" push. Also applies an already-embedded Result if this snapshot arrived well after the match actually finished (e.g. a reconnect) — still gated by MergeResult's own eventId dedupe.</summary>
    private void MergeState(PveGameEvent evt)
    {
        Mode = "PVE";
        Status = evt.Status;
        Phase = evt.Phase;
        Wave = evt.CurrentWave ?? Wave;

        BottomIsMine = true;
        BottomIsP2 = true; // Bottom (this player) is the p2-equivalent; House (Top) is p1-equivalent.
        BottomPresent = true;
        TopPresent = true;
        if (string.IsNullOrEmpty(BottomWalletDisplay))
        {
            BottomUsername = GameManager.HasInstance ? GameManager.Instance.UserProfile?.Username : null;
            BottomWalletDisplay = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;
        }

        if (string.IsNullOrEmpty(TopUsername)) TopUsername = "The Collector";
        TopWalletDisplay =
            HouseWalletSentinel; // see class doc comment — must be non-null for ShowResult's own wallet match to work

        if (evt.UserCardsRaw != null)
        {
            BottomCards = evt.UserCardsRaw.ToObject<List<PveGameHandCard>>()
                ?.Select(c => ResolveMintToTableCard(c?.Mint, c?.Fmv, c?.Name, c?.ImageUrl,
                    c?.Files, c?.MetadataUrl, c?.Category, c?.CollectionAddress, c?.Alive)).ToList();
            BottomFMV = FilterHelper.SumInsuredValue(BottomCards);
        }

        if (evt.HouseCardsRaw != null)
        {
            TopCards = evt.HouseCardsRaw.ToObject<List<PveGameHandCard>>()
                ?.Select(c => ResolveMintToTableCard(c?.Mint, c?.Fmv, c?.Name, c?.ImageUrl,
                    c?.Files, c?.MetadataUrl, c?.Category, c?.CollectionAddress, c?.Alive)).ToList();
            TopFMV = FilterHelper.SumInsuredValue(TopCards);
        }

        if (evt.StateEliminatedCards != null)
        {
            EliminatedCards = evt.StateEliminatedCards
                .Where(e => e != null)
                .Select(e => new GameEliminatedCard { Mint = e.Mint, Owner = SideToOwner(e.Side) })
                .ToList();
        }

        // Inherited from BattleMatchData (PopupFairness's own gameAddress/EosBlockNumber/
        // EosBlockHash render fields — see BattleMatchData.FromGameStateSnapshot's own PvP
        // equivalent assignment). Both are already decimal/hex strings on the wire here, unlike
        // GameStateEvent's own EosBlockNumber (a JSON number, converted to string at
        // FromGameStateSnapshot) — so this is a direct assignment, no parsing needed.
        if (evt.EosBlockNumber != null) EosBlockNumber = evt.EosBlockNumber;
        if (evt.EosBlockHash != null) EosBlockHash = evt.EosBlockHash;
        if (evt.OnchainGameAddress != null) OnchainGameAddress = evt.OnchainGameAddress;
        if (evt.ServerSeedHash != null) HashedServerSeed = evt.ServerSeedHash;

        // PR #90's own Waves[] carries the full per-wave fairness log (draw/totalWeight) as of
        // this snapshot — rebuilt wholesale here (same "snapshot replaces" reasoning as
        // EliminatedCards above) so PopupFairness has complete rows immediately on (re)subscribe
        // instead of only what's accumulated from live "elimination" pushes since (whose own
        // Draw/TotalWeight PR #90 dropped — see PveGameEvent.Draw's own doc comment). Marking
        // each wave as already-applied prevents a later live "elimination" push for the same wave
        // from appending a duplicate row.
        if (evt.Waves != null)
        {
            _appliedWaves.Clear();
            Waves = evt.Waves
                .Select(w => new GameWaveHistoryEntry
                {
                    WaveNumber = w.WaveNumber,
                    RollValue = w.Draw,
                    TotalWeight = w.TotalWeight,
                    EliminatedCardMint = w.EliminatedCardMint,
                    Side = SideToOwner(w.EliminatedSide),
                })
                .ToList();
            foreach (var w in evt.Waves) _appliedWaves.Add(w.WaveNumber);
        }

        if (evt.WinChance != null) WinChance = new PvpWinChance { P1 = evt.WinChance.House, P2 = evt.WinChance.User };

        if (evt.Result != null)
        {
            MergeResult(evt.Result.EventId, evt.Result.Winner, evt.Result.ServerSeed, evt.Result.FinalSeed,
                evt.Result.EliminationLog);
        }
    }

    /// <summary>Per-wave merge for an "elimination" push — dedupes by Wave first (at-least-once redelivery; also skips a wave MergeState's own Waves[] already seeded, see its own comment), then resolves the eliminated mint's Name/ImageUrl via FindTableCard (BottomCards/TopCards, already seeded by MergeState) and its owning side via set membership rather than trusting any wire side-tag, same reasoning as BattleMatchData.EliminatedMints() elsewhere. Appends a GameWaveHistoryEntry so PopupFairness gets a live log for free — evt.Draw/evt.TotalWeight are null as of PR #90 (see PveGameEvent.Draw's own doc comment), so a live-appended entry's RollValue/TotalWeight stay blank until the next "state" snapshot backfills them via MergeState's own Waves rebuild.</summary>
    private void MergeElimination(PveGameEvent evt)
    {
        int wave = evt.Wave ?? 0;
        if (!_appliedWaves.Add(wave)) return;

        if (evt.AnimationTiming != null) AnimationTiming = evt.AnimationTiming;
        Wave = wave;
        if (evt.WinChance != null) WinChance = new PvpWinChance { P1 = evt.WinChance.House, P2 = evt.WinChance.User };

        string mint = evt.EliminatedCard?.Mint;
        var card = FindTableCard(mint);
        bool mintIsBottom = BottomCards?.Any(c => c?.CardMint == mint) == true;
        string
            owner = mintIsBottom
                ? "p2"
                : "p1"; // Bottom is always the user (p2-equivalent), Top always the House (p1-equivalent)

        EliminatedCard = new GameEliminatedCard
        {
            Mint = mint,
            Name = card?.Name,
            ImageUrl = card?.ImageUrl,
            Owner = owner,
        };

        Waves ??= new List<GameWaveHistoryEntry>();
        Waves.Add(new GameWaveHistoryEntry
        {
            WaveNumber = wave,
            RollValue = evt.Draw,
            TotalWeight = evt.TotalWeight,
            EliminatedCardMint = mint,
            Side = owner,
        });
    }

    /// <summary>Shared by MergeFrom's "result" case and MergeState's own embedded-result case (a snapshot arriving after the match already finished) — dedupes by eventId (mandatory per the doc, not just at-least-once) before applying anything. Winner/Loser.WalletAddress use BottomWalletDisplay/HouseWalletSentinel rather than "USER"/"HOUSE" directly, so BattleMainUI.ShowResult's own unmodified IsMyWallet check resolves the correct side — see class doc comment.</summary>
    private void MergeResult(string eventId, string winner, string serverSeed, string finalSeed,
        List<PveEliminationLogEntry> eliminationLog)
    {
        if (string.IsNullOrEmpty(eventId) || eventId == _lastResultEventId) return;
        _lastResultEventId = eventId;

        if (winner == "USER")
        {
            Winner = new GameResultWinner { WalletAddress = BottomWalletDisplay };
            Loser = new GameResultLoser { WalletAddress = TopWalletDisplay };
        }
        else if (winner == "HOUSE")
        {
            Winner = new GameResultWinner { WalletAddress = TopWalletDisplay };
            Loser = new GameResultLoser { WalletAddress = BottomWalletDisplay };
        }

        Status = "FINISHED"; //hard set since server won't return more
        ServerSeed = serverSeed;
        FinalSeed = finalSeed;
        EliminationLog = eliminationLog?
            .Where(e => e != null)
            .Select(e => (JToken)JObject.FromObject(new { wave = e.Wave, cardMint = e.CardMint }))
            .ToList();
    }

    // Case-insensitive since "state"'s own eliminatedCards[].side is lowercase ("user"/"house")
    // but waves[].eliminatedSide is uppercase ("USER"/"HOUSE") — see PveGameEliminatedCardEntry/
    // PveGameWaveEntry's own doc comments for why both are modeled as-is rather than normalized
    // at the wire layer.
    private static string SideToOwner(string side) =>
        string.Equals(side, "house", System.StringComparison.OrdinalIgnoreCase) ? "p1" : "p2";

    /// <summary>Resolves a bare mint into the same PvpTableCard shape BattleMainUI already knows how to render. name/imageUrl (PR #90's own "state" userCards/houseCards addition — see PveGameHandCard's doc comment) are preferred when non-empty; otherwise falls back to VaultManager.Cards (House-side mints) then CardDataCache.AllCards (this player's own mints), same as before PR #90. fmv is the snapshot's own fallback insured value, used only if the mint isn't found in either cache (e.g. it's since left the vault/bag). files/metadataUrl/category/collectionAddress/alive are the newer PveGameHandCard fields (see its own doc comment) passed straight through — no cache fallback for these since VaultManager's PveVaultCard doesn't carry them at all, and only metadataUrl/collectionAddress/category (nested) exist on CardDataCache's CardTileData.</summary>
    private static PvpTableCard ResolveMintToTableCard(string mint, string fmv, string name = null,
        string imageUrl = null,
        List<string> files = null, string metadataUrl = null, string category = null, string collectionAddress = null,
        bool? alive = null)
    {
        if (string.IsNullOrEmpty(mint)) return null;

        if (VaultManager.Instance.Cards.TryGetValue(mint, out var houseCard))
        {
            return new PvpTableCard
            {
                CardMint = mint,
                Name = !string.IsNullOrEmpty(name) ? name : houseCard.Name,
                ImageUrl = !string.IsNullOrEmpty(imageUrl) ? imageUrl : houseCard.ImageUrl,
                InsuredValue = houseCard.InsuredValue ?? fmv,
                Files = files,
                MetadataUrl = metadataUrl,
                Category = category,
                CollectionAddress = collectionAddress,
                Alive = alive,
            };
        }

        if (CardDataCache.HasInstance && CardDataCache.Instance.AllCards.TryGetValue(mint, out var userCard))
        {
            return new PvpTableCard
            {
                CardMint = mint,
                Name = !string.IsNullOrEmpty(name) ? name : userCard.Name,
                ImageUrl = !string.IsNullOrEmpty(imageUrl) ? imageUrl : userCard.ImageUrl,
                InsuredValue = userCard.CardDetailData?.InsuredValue ?? fmv,
                Files = files,
                MetadataUrl = !string.IsNullOrEmpty(metadataUrl) ? metadataUrl : userCard.MetadataUrl,
                Category = !string.IsNullOrEmpty(category) ? category : userCard.CardDetailData?.Category,
                CollectionAddress = !string.IsNullOrEmpty(collectionAddress)
                    ? collectionAddress
                    : userCard.CollectionAddress,
                Alive = alive,
            };
        }

        return new PvpTableCard
        {
            CardMint = mint, Name = name, ImageUrl = imageUrl, InsuredValue = fmv,
            Files = files, MetadataUrl = metadataUrl, Category = category, CollectionAddress = collectionAddress,
            Alive = alive,
        };
    }
}
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

/// <summary>
/// Plain data backing BattleMainUI, built from GameStateEvent (see PvpMatchSocketModels.cs's
/// GameStateEvent/GamePlayerSlot — game:state's own push, multiplexing 6 distinct payload
/// shapes onto one event name). Mirrors GameStateEvent's own "flatten every
/// variant's fields onto one class" approach (see its doc comment) rather than one nested type
/// per Type, since a caller tracking the current match wants one object it can keep reading from
/// regardless of which push last arrived.
///
/// Unlike GameStateEvent's raw P1/P2-by-Side shape (state pushes only), Bottom/Top here is
/// player-perspective: Bottom is always "my" side (matched against GamePlayerSlot.WalletAddress
/// via LobbyTableData.IsMyWallet), Top is always the other side — mirroring BattleMainUI.
/// InitFromTable's equivalent split for the pre-match LobbyTableData path. Defaults Bottom to
/// whichever slot has Side=="p1" when myWalletAddress matches neither (e.g. spectating a live
/// match, not a participant). Cards is GamePlayerSlot.Cards straight through — same
/// cardMint/name/imageUrl/insuredValue shape (PvpTableCard) as the pre-match Room/Table
/// equivalent, so BattleMainUI.UpdateMatchCards can resolve these into CardTileData the same way
/// LobbyTableData.FromPvpTableState's own ResolveCards does.
///
/// FromGameStateSnapshot (name kept from before this held more than the "state" push) builds a
/// fresh, single-push snapshot of just the fields that push's Type actually carries — everything
/// else comes back null/default, exactly like GameStateEvent itself leaves unrelated fields
/// unset. MergeFrom is the actual per-push entry point for a tracked match: it layers that
/// snapshot onto an existing instance, only overwriting fields the incoming push set, so e.g. an
/// "elimination" push's EliminatedCard survives a later "countdown" push that doesn't mention it.
/// </summary>
[Serializable]
public class BattleMatchData
{
    /// <summary>Last push's Type ("state" | "unsubscribed" | "countdown" | "elimination" | "result" | "claim_progress") — GameSceneUI/BattleMainUI can branch on this the same way GameStateEvent's own consumers must.</summary>
    public string Type;

    public string GameId;
    public string TableId;

    /// <summary>GameStateEvent.MatchNumberId (the short display number of the match) — tracked the same way as GameId/TableId above: direct passthrough on "state" pushes, top-level-fallback on every other Type.</summary>
    public string MatchNumberId;

    /// <summary>Carried by "claim_progress" and "result" pushes — see GameStateEvent.MatchId.</summary>
    public string MatchId;

    /// <summary>GameStateEvent.OnchainGameAddress — only carried by "state" pushes, the on-chain game PDA address (as opposed to the internal GameId above). No top-level fallback on other Types (unlike GameId/TableId/MatchNumberId), since game:state has no equivalent key for it outside "state".</summary>
    public string OnchainGameAddress;

    public string Mode; // "PVP"; Quick Play sheet also shows "BOT"
    public string Status; // starting | started | eliminating | finished
    public int Wave;

    /// <summary>Mirrors GameStateEvent.KeepUntilHostLoses (the table's own "keep table after win" setting) — only carried by "state" pushes, same as Mode/Status/Wave above.</summary>
    public bool KeepUntilHostLoses;

    /// <summary>GameStateEvent.HashedServerSeed/Nonce — only carried by "state" pushes. No UI consumer yet (see GameStateEvent's own doc comment).</summary>
    public string HashedServerSeed;
    public string Nonce;

    /// <summary>GameStateEvent.Waves — fairness history of every wave revealed so far. A "state" push replaces this outright with its own full waves[] (the server's authoritative history); an "elimination" push instead appends one freshly-built entry from that push's own wave/rollValue/totalWeight/eliminatedCard/weights fields (see MergeFrom), since the wire only sends the running list on "state", not per-wave.</summary>
    public List<GameWaveHistoryEntry> Waves;

    // Dedup guard for the "elimination" append in MergeFrom, mirroring PveBattleMatchData's own
    // _appliedWaves (see its doc comment: elimination pushes can be redelivered at-least-once).
    // Reseeded from a "state" push's own full Waves[] whenever one arrives, so a live
    // "elimination" for a wave that "state" already resynced doesn't get appended twice either.
    private readonly HashSet<int> _appliedWaves = new();

    /// <summary>GameStateEvent.ClaimState — only carried by "state" pushes, null until there's a claim flow.</summary>
    public GameClaimStateSnapshot ClaimStateSnapshot;

    public string BottomWalletDisplay;

    /// <summary>GamePlayerSlot.Username — only carried by "state" pushes. Prefer BottomDisplayName over this/BottomWalletDisplay directly when rendering, same Username-else-shortened-wallet fallback as UserProfile.ShortWalletAddress.</summary>
    public string BottomUsername;

    public bool BottomPresent;
    public List<PvpTableCard> BottomCards;

    /// <summary>GamePlayerSlot.Avatar — a real per-player avatar URL, unlike the pre-match LobbyTableData.P1/P2AvatarUrl this otherwise mirrors. May be null (player has no avatar set), in which case BattleMainUI falls back to GameManager.UserProfile.Avatar for whichever side is BottomIsMine.</summary>
    public string BottomAvatarUrl;

    /// <summary>Sum of BottomCards' InsuredValue — there's no dedicated bet-amount field on GamePlayerSlot itself, only per-card insuredValue, so this is a client-side derivation, same reasoning as LobbyTableData.SumInsuredValue (its pre-match equivalent). Null (not "0") when BottomCards itself is null, i.e. whenever this push's Type isn't "state".</summary>
    public string BottomFMV;

    public bool BottomIsMine;

    /// <summary>Whether Bottom is p2 (vs p1) — lets a consumer map a raw p1/p2 field (EliminatedCard.Owner, WinChance.P1/P2, both only ever carried by non-"state" pushes) back onto Bottom/Top without redoing the wallet match FromGameStateSnapshot already did.</summary>
    public bool BottomIsP2;

    public string TopWalletDisplay;

    /// <summary>See BottomUsername's own doc comment — same fallback, other side.</summary>
    public string TopUsername;

    public bool TopPresent;
    public List<PvpTableCard> TopCards;

    /// <summary>See BottomAvatarUrl's own doc comment — Top is never "mine", so there's no local-profile fallback for this one.</summary>
    public string TopAvatarUrl;

    /// <summary>Sum of TopCards' InsuredValue — see BottomFMV's own doc comment, same derivation for the other side.</summary>
    public string TopFMV;

    /// <summary>Bottom's display name for UI: BottomUsername if the server sent one, else BottomWalletDisplay shortened — same Username-else-shortened-wallet fallback as UserProfile.ShortWalletAddress.</summary>
    public string BottomDisplayName =>
        !string.IsNullOrEmpty(BottomUsername) ? BottomUsername : StringFormat.ShortenWallet(BottomWalletDisplay);

    /// <summary>See BottomDisplayName's own doc comment — same fallback, other side.</summary>
    public string TopDisplayName =>
        !string.IsNullOrEmpty(TopUsername) ? TopUsername : StringFormat.ShortenWallet(TopWalletDisplay);

    /// <summary>Cumulative list of every card eliminated so far this match (GameStateEvent.EliminatedCards) — only ever carried by a "state" push, grows wave over wave, unlike EliminatedCard below (the single newest one, only on "elimination").</summary>
    public List<GameEliminatedCard> EliminatedCards;

    // type == "countdown"
    public string Phase; // "game_start" observed
    public int? SecondsRemaining;
    public string StartsAt;

    // type == "elimination"
    public GameEliminatedCard EliminatedCard;
    public List<JToken> RemainingCards;
    public PvpWinChance WinChance;
    public List<GameCardWeight> Weights;
    public string RollValue;
    public string TotalWeight;
    public GameAnimationTiming AnimationTiming;
    public GameEliminationPlayer P1;
    public GameEliminationPlayer P2;

    // type == "result"
    public string SettleTxSignature;
    public GameResultWinner Winner;
    public GameResultLoser Loser;
    public GameResultFee Fee;
    public string ClaimDestination; // "bag"
    public string EosBlockNumber; // decimal string — GameStateEvent's own field is also a string now (both were long? until the wire switched to a decimal string), and PveGameEvent's is already a decimal string too, see PveBattleMatchData.MergeState
    public string EosBlockHash;
    public string ServerSeed;
    public string FinalSeed;
    public string P1PlayerSeed;
    public string P2PlayerSeed;
    public List<JToken> EliminationLog;

    // type == "claim_progress" (To-Do server-side)
    public List<string> ClaimedMints;
    public string FeeSettlement;

    /// <summary>
    /// Builds a single-push snapshot: Bottom/Top/Mode/Status/EliminatedCards only get populated
    /// when evt.Type=="state" (the only push carrying Players) — for every other Type, GameId/
    /// TableId fall back to the event's own top-level fields (present on "result"/
    /// "claim_progress" per GameStateEvent's doc comment) and Wave falls back to the event's own
    /// top-level Wave (present on countdown/elimination). Every other field is a direct
    /// passthrough of that Type's own fields, left null/default when this push isn't that Type —
    /// same multiplexing GameStateEvent itself does. Use MergeFrom, not this directly, to track a
    /// match across multiple pushes without losing earlier-arrived fields.
    /// </summary>
    public static BattleMatchData FromGameStateSnapshot(GameStateEvent evt, string myWalletAddress)
    {
        if (evt == null) return null;

        var result = new BattleMatchData
        {
            Type = evt.Type,
            Phase = evt.Phase,
            SecondsRemaining = evt.SecondsRemaining,
            StartsAt = evt.StartsAt,
            EliminatedCard = evt.EliminatedCard,
            RemainingCards = evt.RemainingCards,
            WinChance = evt.WinChance,
            Weights = evt.Weights,
            RollValue = evt.RollValue,
            TotalWeight = evt.TotalWeight,
            AnimationTiming = evt.AnimationTiming,
            P1 = evt.P1,
            P2 = evt.P2,
            SettleTxSignature = evt.SettleTxSignature,
            Winner = evt.Winner,
            Loser = evt.Loser,
            Fee = evt.Fee,
            ClaimDestination = evt.ClaimDestination,
            EosBlockNumber = evt.EosBlockNumber,
            EosBlockHash = evt.EosBlockHash,
            ServerSeed = evt.ServerSeed,
            FinalSeed = evt.FinalSeed,
            P1PlayerSeed = evt.P1PlayerSeed,
            P2PlayerSeed = evt.P2PlayerSeed,
            EliminationLog = evt.EliminationLog,
            MatchId = evt.MatchId,
            // ClaimedMints = evt.ClaimedMints,
            // FeeSettlement = evt.FeeSettlement,
        };

        if (evt.Type != "state")
        {
            result.GameId = evt.GameId;
            result.TableId = evt.TableId;
            result.MatchNumberId = evt.MatchNumberId;
            result.Wave = evt.Wave ?? 0;
            return result;
        }

        GamePlayerSlot p1 = null, p2 = null;
        if (evt.Players != null)
        {
            foreach (var player in evt.Players)
            {
                if (player == null) continue;
                if (player.Side == "p1") p1 = player;
                else if (player.Side == "p2") p2 = player;
            }
        }

        bool p1IsMine = LobbyTableData.IsMyWallet(p1?.WalletAddress, myWalletAddress);
        bool p2IsMine = LobbyTableData.IsMyWallet(p2?.WalletAddress, myWalletAddress);
        bool bottomIsP2 = p2IsMine && !p1IsMine;

        GamePlayerSlot bottom = bottomIsP2 ? p2 : p1;
        GamePlayerSlot top = bottomIsP2 ? p1 : p2;

        result.GameId = evt.GameId;
        result.TableId = evt.TableId;
        result.MatchNumberId = evt.MatchNumberId;
        result.OnchainGameAddress = evt.OnchainGameAddress;
        result.Mode = evt.Mode;
        result.Status = evt.Status;
        result.Wave = evt.Wave ?? 0;
        result.KeepUntilHostLoses = evt.KeepUntilHostLoses ?? false;
        result.HashedServerSeed = evt.HashedServerSeed;
        result.Nonce = evt.Nonce;
        result.Waves = evt.Waves;
        result.ClaimStateSnapshot = evt.ClaimState;
        result.BottomWalletDisplay = bottom?.WalletAddress;
        result.BottomUsername = bottom?.Username;
        result.BottomPresent = !string.IsNullOrEmpty(bottom?.WalletAddress);
        result.BottomCards = bottom?.Cards;
        result.BottomFMV = FilterHelper.SumInsuredValue(result.BottomCards);
        result.BottomAvatarUrl = bottom?.Avatar;
        result.BottomIsMine = p1IsMine || p2IsMine;
        result.BottomIsP2 = bottomIsP2;
        result.TopWalletDisplay = top?.WalletAddress;
        result.TopUsername = top?.Username;
        result.TopPresent = !string.IsNullOrEmpty(top?.WalletAddress);
        result.TopCards = top?.Cards;
        result.TopFMV = FilterHelper.SumInsuredValue(result.TopCards);
        result.TopAvatarUrl = top?.Avatar;
        result.EliminatedCards = evt.EliminatedCards;

        return result;
    }

    /// <summary>
    /// Layers a fresh FromGameStateSnapshot(evt) reading onto this instance, only overwriting
    /// fields the incoming push actually set — the frequent, per-push update path for a tracked
    /// match (call this on every MatchManager.OnGameStateEvent, not just "state" pushes).
    /// GameId/TableId/MatchNumberId/Wave use whichever source that Type carries (state's own vs
    /// the event's top-level fallback — see FromGameStateSnapshot) rather than blanking to empty
    /// on a push that doesn't carry them.
    /// </summary>
    public void MergeFrom(GameStateEvent evt, string myWalletAddress)
    {
        var fresh = FromGameStateSnapshot(evt, myWalletAddress);
        if (fresh == null) return;

        Type = fresh.Type;

        if (evt.Type == "state")
        {
            GameId = fresh.GameId;
            TableId = fresh.TableId;
            MatchNumberId = fresh.MatchNumberId;
            // Guarded (not a blind overwrite like GameId/TableId/MatchNumberId above) — mirrors
            // BottomCards/BottomFMV/BottomAvatarUrl below: a trailing "state" push has been
            // observed omitting fields a still-live match already established, so don't blank an
            // already-known on-chain address just because one particular push left it out.
            if (fresh.OnchainGameAddress != null) OnchainGameAddress = fresh.OnchainGameAddress;
            Mode = fresh.Mode;
            Status = fresh.Status;
            Wave = fresh.Wave;
            KeepUntilHostLoses = fresh.KeepUntilHostLoses;
            HashedServerSeed = fresh.HashedServerSeed;
            Nonce = fresh.Nonce;
            // Guarded like OnchainGameAddress/BottomCards/TopCards below — the same observed
            // trailing "state" push (status "finished", reduced payload) that drops Cards could
            // just as plausibly omit waves[] too, and blanking the fairness history right as the
            // match ends would be worse than keeping the last full "state" resync's copy.
            if (fresh.Waves != null)
            {
                Waves = fresh.Waves;
                // Reseed the dedup guard from this authoritative full history so a live
                // "elimination" redelivered for a wave "state" already resynced doesn't get
                // appended a second time below.
                _appliedWaves.Clear();
                foreach (var w in fresh.Waves)
                    if (w.WaveNumber.HasValue) _appliedWaves.Add(w.WaveNumber.Value);
            }
            ClaimStateSnapshot = fresh.ClaimStateSnapshot;
            BottomWalletDisplay = fresh.BottomWalletDisplay;
            BottomUsername = fresh.BottomUsername;
            BottomPresent = fresh.BottomPresent;
            // Cards (and their derived FMV) only ever come from this push's own Players — but a
            // trailing "state" push (e.g. status "finished", which can land within
            // GameSceneUI's post-result delay) has been observed carrying a Players entry with no
            // Cards for a wallet that's still legitimately present. Keep the last-known hand
            // instead of blanking it, same guarded-merge shape as every other push-specific field
            // below rather than this branch's own blind overwrite.
            if (fresh.BottomCards != null) BottomCards = fresh.BottomCards;
            if (fresh.BottomFMV != null) BottomFMV = fresh.BottomFMV;
            if (fresh.BottomAvatarUrl != null) BottomAvatarUrl = fresh.BottomAvatarUrl;
            BottomIsMine = fresh.BottomIsMine;
            BottomIsP2 = fresh.BottomIsP2;
            TopWalletDisplay = fresh.TopWalletDisplay;
            TopUsername = fresh.TopUsername;
            TopPresent = fresh.TopPresent;
            if (fresh.TopCards != null) TopCards = fresh.TopCards;
            if (fresh.TopFMV != null) TopFMV = fresh.TopFMV;
            if (fresh.TopAvatarUrl != null) TopAvatarUrl = fresh.TopAvatarUrl;
            // Same guard reasoning as Waves above — don't blank the cumulative eliminated-cards
            // list just because this particular "state" push left it out.
            if (fresh.EliminatedCards != null) EliminatedCards = fresh.EliminatedCards;
        }
        else
        {
            if (!string.IsNullOrEmpty(fresh.GameId)) GameId = fresh.GameId;
            if (!string.IsNullOrEmpty(fresh.TableId)) TableId = fresh.TableId;
            if (!string.IsNullOrEmpty(fresh.MatchNumberId)) MatchNumberId = fresh.MatchNumberId;
            if (evt.Wave.HasValue) Wave = fresh.Wave;
        }

        if (fresh.Phase != null) Phase = fresh.Phase;
        if (fresh.SecondsRemaining.HasValue) SecondsRemaining = fresh.SecondsRemaining;
        if (fresh.StartsAt != null) StartsAt = fresh.StartsAt;

        if (fresh.EliminatedCard != null) EliminatedCard = fresh.EliminatedCard;
        if (fresh.RemainingCards != null) RemainingCards = fresh.RemainingCards;
        if (fresh.WinChance != null) WinChance = fresh.WinChance;
        if (fresh.Weights != null) Weights = fresh.Weights;
        if (fresh.RollValue != null) RollValue = fresh.RollValue;
        if (fresh.TotalWeight != null) TotalWeight = fresh.TotalWeight;
        if (fresh.AnimationTiming != null) AnimationTiming = fresh.AnimationTiming;
        if (fresh.P1 != null) P1 = fresh.P1;
        if (fresh.P2 != null) P2 = fresh.P2;

        // Shared verbatim across "state" and "result" (same key, one field — see
        // GameStateEvent.EosBlockNumber/EosBlockHash's own doc comment), so — unlike
        // Winner/Loser/Fee/etc. right below, which are genuinely "result"-only on the wire —
        // these merge off whichever push actually carried them, not gated to evt.Type == "result".
        if (fresh.EosBlockNumber != null) EosBlockNumber = fresh.EosBlockNumber;
        if (fresh.EosBlockHash != null) EosBlockHash = fresh.EosBlockHash;

        // A "state" push's own waves[] (set unconditionally above) is always the full history,
        // but "elimination" pushes only ever carry that one wave's own roll/weights, not the
        // running list — so append it here instead, the same shape as the sheet's "state"
        // waves[] entries (waveNumber/rollValue/totalWeight/eliminatedCardMint/side/weights),
        // keeping Waves current in between "state" resyncs. Deduped by wave via _appliedWaves —
        // same "at-least-once redelivery" precaution PveBattleMatchData.MergeElimination already
        // takes, since an elimination push getting redelivered would otherwise append a second,
        // duplicate row into the fairness history for the same wave.
        if (evt.Type == "elimination" && _appliedWaves.Add(fresh.Wave))
        {
            Waves ??= new List<GameWaveHistoryEntry>();
            Waves.Add(new GameWaveHistoryEntry
            {
                WaveNumber = fresh.Wave,
                RollValue = fresh.RollValue,
                TotalWeight = fresh.TotalWeight,
                EliminatedCardMint = fresh.EliminatedCard?.Mint,
                Side = fresh.EliminatedCard?.Owner,
                Weights = ToWaveWeights(fresh.Weights),
            });
        }

        // Winner/Loser/etc. are "result"-only fields on the wire — a match only ever gets one
        // real "result" push. A later "state" push (e.g. status "finished") can incidentally
        // carry its own differently-shaped "winner"/no "loser" at all, so only trust this whole
        // block from an actual "result" push rather than merging it in off any Type that happens
        // to carry a non-null value.
        if (evt.Type == "result")
        {
            if (fresh.SettleTxSignature != null) SettleTxSignature = fresh.SettleTxSignature;
            if (fresh.Winner != null) Winner = fresh.Winner;
            if (fresh.Loser != null) Loser = fresh.Loser;
            if (fresh.Fee != null) Fee = fresh.Fee;
            if (fresh.ClaimDestination != null) ClaimDestination = fresh.ClaimDestination;
            if (fresh.ServerSeed != null) ServerSeed = fresh.ServerSeed;
            if (fresh.FinalSeed != null) FinalSeed = fresh.FinalSeed;
            if (fresh.P1PlayerSeed != null) P1PlayerSeed = fresh.P1PlayerSeed;
            if (fresh.P2PlayerSeed != null) P2PlayerSeed = fresh.P2PlayerSeed;
            if (fresh.EliminationLog != null) EliminationLog = fresh.EliminationLog;
        }

        if (fresh.MatchId != null) MatchId = fresh.MatchId;
        if (fresh.ClaimedMints != null) ClaimedMints = fresh.ClaimedMints;
        if (fresh.FeeSettlement != null) FeeSettlement = fresh.FeeSettlement;
    }

    /// <summary>Converts an "elimination" push's own top-level weights[] (GameCardWeight) into the "state" waves[] entry shape (GameWaveWeight) used by Waves — same cardMint/weight fields, just two separate wire-distinct types (see each class's own doc comment) rather than one shared DTO.</summary>
    private static List<GameWaveWeight> ToWaveWeights(List<GameCardWeight> weights)
    {
        if (weights == null) return null;

        var result = new List<GameWaveWeight>(weights.Count);
        foreach (var weight in weights)
        {
            if (weight == null) continue;
            result.Add(new GameWaveWeight { Mint = weight.Mint, Weight = weight.Weight });
        }

        return result;
    }

    /// <summary>
    /// All mints eliminated so far, from EliminatedCards (cumulative, but only refreshed on
    /// "state" pushes — can lag one card behind mid-wave) plus EliminatedCard (this "elimination"
    /// push's own newest card, covering that gap). Matched by mint rather than by Owner/side, so
    /// counting a hand's survivors doesn't depend on trusting the side tag on every eliminated
    /// card. Deliberately doesn't use RemainingCards for any of this — that field is raw JToken
    /// because its per-item shape has never been confirmed against a real captured payload, and
    /// the whole elimination/result push contract is still gated on server Phase 4, not live yet
    /// (see Docs/unity-socket-connection.md).
    /// </summary>
    private HashSet<string> EliminatedMints()
    {
        var mints = new HashSet<string>();
        if (EliminatedCards != null)
        {
            foreach (var card in EliminatedCards)
            {
                if (card?.Mint != null) mints.Add(card.Mint);
            }
        }

        if (EliminatedCard?.Mint != null) mints.Add(EliminatedCard.Mint);
        return mints;
    }

    private static int CountRemaining(List<PvpTableCard> hand, HashSet<string> eliminatedMints)
    {
        if (hand == null) return 0;

        int count = 0;
        foreach (var card in hand)
        {
            if (card?.CardMint != null && !eliminatedMints.Contains(card.CardMint)) count++;
        }

        return count;
    }

    private static PvpTableCard FindRemainingCard(List<PvpTableCard> hand, HashSet<string> eliminatedMints)
    {
        if (hand == null) return null;

        foreach (var card in hand)
        {
            if (card?.CardMint != null && !eliminatedMints.Contains(card.CardMint)) return card;
        }

        return null;
    }

    private static PvpTableCard FindCardByMint(List<PvpTableCard> hand, string mint)
    {
        if (hand == null || string.IsNullOrEmpty(mint)) return null;

        foreach (var card in hand)
        {
            if (card?.CardMint == mint) return card;
        }

        return null;
    }

    /// <summary>Looks up a mint (e.g. a Waves entry's EliminatedCardMint, which carries no name/value of its own — see GameWaveHistoryEntry's doc comment) against BottomCards/TopCards, the match's own full starting hands, so callers can recover Name/InsuredValue/ImageUrl regardless of whether that card is still alive or which side owned it. Null if mint is empty or belongs to neither hand.</summary>
    public PvpTableCard FindTableCard(string mint)
    {
        return FindCardByMint(BottomCards, mint) ?? FindCardByMint(TopCards, mint);
    }

    /// <summary>Counts each side's still-alive cards: original hand size (BottomCards/TopCards) minus eliminated mints — see EliminatedMints' own doc comment.</summary>
    public (int Bottom, int Top) GetRemainingCardCounts()
    {
        var eliminatedMints = EliminatedMints();
        return (CountRemaining(BottomCards, eliminatedMints), CountRemaining(TopCards, eliminatedMints));
    }

    /// <summary>
    /// Outs the display name (BottomDisplayName/TopDisplayName — username if the server sent
    /// one, else shortened wallet, see those properties' own doc comments) and card name for a
    /// "last_card" mascot trigger — true only when the side owning EliminatedCard (this wave's
    /// own newest elimination) was just reduced to exactly one remaining card. Deliberately
    /// scoped to that owner rather than "is either side currently at one": a side already
    /// parked at one from an earlier wave isn't re-announced on a later wave that eliminates a
    /// card from the OTHER side, and the wave that finally reduces the other side to zero
    /// (ending the match) can't accidentally re-trigger this for a winner who happened to
    /// already be at one — that moment belongs to "result"'s own game_result line instead (see
    /// PlayEliminationEffectAsync's doc comment). False (with null outs) if EliminatedCard is
    /// unset or its owner's remaining count isn't exactly one (including zero, i.e. the match
    /// just ended).
    /// </summary>
    public bool TryGetLastCardInfo(out string displayName, out string cardName)
    {
        displayName = null;
        cardName = null;
        if (EliminatedCard?.Owner == null) return false;

        var eliminatedMints = EliminatedMints();
        bool ownerIsBottom = EliminatedCardOwnerIsBottom();
        var ownerHand = ownerIsBottom ? BottomCards : TopCards;

        if (CountRemaining(ownerHand, eliminatedMints) != 1) return false;

        displayName = ownerIsBottom ? BottomDisplayName : TopDisplayName;
        cardName = FindRemainingCard(ownerHand, eliminatedMints)?.Name;
        return true;
    }

    /// <summary>Display name (BottomDisplayName/TopDisplayName) of whichever side owns EliminatedCard — for the "card_out" mascot trigger, the fallback case when TryGetLastCardInfo finds nobody down to exactly one card. Side resolved by EliminatedCardOwnerIsBottom (mint first, Owner fallback). Null if EliminatedCard is unset.</summary>
    public string EliminatedCardOwnerDisplayName()
    {
        if (EliminatedCard == null) return null;

        return EliminatedCardOwnerIsBottom() ? BottomDisplayName : TopDisplayName;
    }

    /// <summary>Whether EliminatedCard belongs to Bottom — resolved by which hand (BottomCards/TopCards) actually holds its mint, so a malformed/mismatched Owner can't point at the wrong side; falls back to the Owner (p1/p2) mapping via BottomIsP2 only when the mint is in neither hand.</summary>
    private bool EliminatedCardOwnerIsBottom()
    {
        var mint = EliminatedCard?.Mint;
        if (FindCardByMint(BottomCards, mint) != null) return true;
        if (FindCardByMint(TopCards, mint) != null) return false;
        return (EliminatedCard?.Owner == "p2") == BottomIsP2;
    }
}

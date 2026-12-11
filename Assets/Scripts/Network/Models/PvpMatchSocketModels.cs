using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the PvP Match / Gameplay group (SocketEvents.GameState/GameError) — the actual
/// match once a table has started: countdown, card eliminations, final result. Uses
/// PvpWinChance/PvpErrorPayload from SocketSharedModels.cs, PvpClaimStateCard from
/// RestModels.cs. Source: Docs/PostmanDoc/Endpoint-Design.xlsx, "Game Realtime" sheet.
/// </summary>

public class GameStateRequest
{
    [JsonProperty("action")] public string Action = "subscribe"; // "subscribe" | "unsubscribe"
    [JsonProperty("gameId")] public string GameId;
}

/// <summary>
/// game:state multiplexes 6 distinct payload shapes onto one event name — clients must
/// branch on Type, per the sheet's explicit warning ("FE must branch on payload.type ===
/// countdown, not on event name"). Rather than a bare discriminator + Extra bag, all
/// variants' fields are flattened onto this one class (Newtonsoft leaves unmatched
/// properties at their default/null, so this works cleanly): Mode/Status/Players/Wave/
/// RemainingCards/EliminatedCards/Winner/ClaimState/HashedServerSeed/Nonce/Waves/
/// OnchainGameAddress/EosBlockNumber/EosBlockHash for type=="state" (OnchainGameAddress/
/// EosBlockNumber/EosBlockHash mirror PveGameEvent's own "state" fields of the same name —
/// EosBlockNumber/EosBlockHash are shared verbatim with "result" below, same one-field-per-key
/// convention as Wave/MatchId) — the sheet's own example nests these under a "data" key, but a real
/// captured "state" push had them flat at the top level (no "data" wrapper at all), matching
/// every other Type on this class; trust the real payload over the sheet here.
/// Phase/SecondsRemaining/StartsAt for "countdown"; EliminatedCard/RemainingCards/WinChance/
/// Weights/RollValue/TotalWeight/AnimationTiming/P1/P2 for "elimination" (the sheet's prior
/// revision also carried hmacWaveInput here; the current sheet explicitly says
/// roundHashHex/target/hmacWaveInput are no longer in the payload, so that field has been
/// removed rather than kept as a dead shim); TableId/SettleTxSignature/Winner/Loser/Fee/
/// ClaimDestination/EosBlockNumber/EosBlockHash/ServerSeed/FinalSeed/EliminationLog/MatchId/
/// P1PlayerSeed/P2PlayerSeed for "result"; TableId/GameId/MatchId/Status (reused from
/// "state" — CLAIMABLE|BLOCKED|PENDING|COMPLETED here instead)/BlockedReason/TotalPotCards/
/// CardsClaimed/PotCards/OwnStakeCards/WinnerIsHost/FeeMicroUsdc/RateBps/RakePaid/
/// ClaimDeadline/RequiresStopTableForStake for "claim_progress" (Phase 5: Implemented —
/// pushed after the chain confirms CardsClaimed, to the whole game room, not just the winner;
/// fields mirror RestModels.cs's PvpClaimState 1:1, see GET /pvp/matches/:matchId/claim).
/// "unsubscribed" populates nothing beyond Type. Winner and Loser were both unconfirmed by
/// the sheet (Winner shown only as "{ ... }" on the "result" row, Loser absent from that
/// example entirely) but are now confirmed correct by a real captured "result" push — see
/// GameResultWinner/GameResultLoser's own doc comments; the current sheet's "state" row shows
/// its own abbreviated Winner example with a singular "winningCard" instead of the
/// real-capture-confirmed plural "winningCards" — since both Types share the one "winner" key
/// and therefore one C# field, the real-capture shape (GameResultWinner) wins per that same
/// trust-the-payload-over-the-sheet rule, so a non-null "state" snapshot Winner is untested
/// against this shape but treated as consistent until proven otherwise. MatchId isn't
/// claim_progress-only as its own comment below used to claim — the same "result" push also
/// carried it. HashedServerSeed/Nonce and the fairness Waves array were previously
/// unconfirmed/unmodeled (falling into Extra) but the current sheet's "state" example now
/// shows both explicitly, so they're typed fields now.
/// </summary>
public class GameStateEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "unsubscribed" | "countdown" | "elimination" | "result" | "claim_progress"

    [JsonProperty("gameId", NullValueHandling = NullValueHandling.Ignore)]
    public string GameId; // present on every Type except "unsubscribed"

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId; // present on "state", "result", and "claim_progress"
    
    [JsonProperty("matchNumberId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchNumberId; // the short number of match

    // type == "state" — same on-chain game address PveGameEvent exposes under this same key for
    // the PvE side (see its own OnchainGameAddress doc comment); not the internal GameId above.
    [JsonProperty("onchainGameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string OnchainGameAddress;

    // type == "state"
    [JsonProperty("hashedServerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string HashedServerSeed; // sha256 of the real server seed, doesn't reveal it

    [JsonProperty("nonce", NullValueHandling = NullValueHandling.Ignore)]
    public string Nonce;

    [JsonProperty("mode", NullValueHandling = NullValueHandling.Ignore)]
    public string Mode; // "PVP"; Quick Play sheet also shows "BOT"

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "state": starting | started | eliminating | finished. Also reused as-is by "claim_progress" (CLAIMABLE | BLOCKED | PENDING | COMPLETED) — Newtonsoft throws JsonSerializationException on two members mapped to the same JSON property name ("status"), so this couldn't be a separate ClaimStatus field the way other fields are shared verbatim across Types; check Type to know which enum applies.

    [JsonProperty("players", NullValueHandling = NullValueHandling.Ignore)]
    public List<GamePlayerSlot> Players;

    [JsonProperty("eliminatedCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<GameEliminatedCard> EliminatedCards; // cumulative list this match has eliminated so far, grows wave over wave — unlike the singular EliminatedCard below (an "elimination" push's single newest one)

    [JsonProperty("claimState", NullValueHandling = NullValueHandling.Ignore)]
    public GameClaimStateSnapshot ClaimState; // null until there's a claim flow; shape now confirmed by the sheet — see GameClaimStateSnapshot

    /// <summary>Fairness history of every wave already revealed this match, oldest first — present on "state" (subscribe snapshot and reconnect-mid-match alike), empty if no wave has revealed yet. Doesn't include a wave still in flight. Same rollValue/totalWeight fields as History API's PvpHistoryWave, but the per-wave weights[] key is "cardMint" here vs History API's "mint" — see GameWaveWeight's own doc comment — so this can't reuse PvpHistoryWaveWeight directly.</summary>
    [JsonProperty("waves", NullValueHandling = NullValueHandling.Ignore)]
    public List<GameWaveHistoryEntry> Waves;

    /// <summary>Mirrors the table's own PvpCreateTableRequest.KeepUntilHostLoses setting — not in the sheet's example, but present on a real captured "state" push. Unlike HashedServerSeed/Nonce above (typed now that the sheet confirms their shape, but still no UI consumer), this one has a confirmed use: WinPopup only offers a manual "Close Table" action when the table would otherwise stay open, i.e. this is true.</summary>
    [JsonProperty("keepUntilHostLoses", NullValueHandling = NullValueHandling.Ignore)]
    public bool? KeepUntilHostLoses;

    // type == "countdown"
    [JsonProperty("phase", NullValueHandling = NullValueHandling.Ignore)]
    public string Phase; // "game_start" observed

    [JsonProperty("secondsRemaining", NullValueHandling = NullValueHandling.Ignore)]
    public int? SecondsRemaining;

    // Shared verbatim across "state" (current wave number), "countdown" (wave about to start),
    // and "elimination" (wave just resolved) — same field name/meaning on all three.
    [JsonProperty("wave", NullValueHandling = NullValueHandling.Ignore)]
    public int? Wave;

    [JsonProperty("startsAt", NullValueHandling = NullValueHandling.Ignore)]
    public string StartsAt;

    // type == "elimination"
    [JsonProperty("eliminatedCard", NullValueHandling = NullValueHandling.Ignore)]
    public GameEliminatedCard EliminatedCard;

    [JsonProperty("remainingCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> RemainingCards;

    [JsonProperty("winChance", NullValueHandling = NullValueHandling.Ignore)]
    public PvpWinChance WinChance;

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<GameCardWeight> Weights;

    [JsonProperty("rollValue", NullValueHandling = NullValueHandling.Ignore)]
    public string RollValue; // decimal string, same field as History API's PvpHistoryWave.RollValue

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight; // decimal string, same field as History API's PvpHistoryWave.TotalWeight

    [JsonProperty("animationTiming", NullValueHandling = NullValueHandling.Ignore)]
    public GameAnimationTiming AnimationTiming;

    [JsonProperty("p1", NullValueHandling = NullValueHandling.Ignore)]
    public GameEliminationPlayer P1;

    [JsonProperty("p2", NullValueHandling = NullValueHandling.Ignore)]
    public GameEliminationPlayer P2; // null | absent until P2 joins

    // type == "result"
    [JsonProperty("settleTxSignature", NullValueHandling = NullValueHandling.Ignore)]
    public string SettleTxSignature;

    [JsonProperty("winner", NullValueHandling = NullValueHandling.Ignore)]
    public GameResultWinner Winner;

    [JsonProperty("loser", NullValueHandling = NullValueHandling.Ignore)]
    public GameResultLoser Loser;

    [JsonProperty("fee", NullValueHandling = NullValueHandling.Ignore)]
    public GameResultFee Fee;

    [JsonProperty("claimDestination", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimDestination; // "bag"

    // Shared verbatim with "state" too (same key, one field, same convention as Wave/MatchId
    // above) — mirrors PveGameEvent.EosBlockNumber/EosBlockHash, which are likewise populated on
    // both "state" and the EOS-commit push once the round's block has landed, not just the
    // terminal push.
    [JsonProperty("eosBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockNumber;

    [JsonProperty("eosBlockHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockHash;

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed;

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("eliminationLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> EliminationLog; // per-item shape differs from EliminatedCard/RemainingCards: a real capture showed just {wave, cardMint, owner} — no name/imageUrl/insuredValue/side, so left as raw JToken rather than forcing GameEliminatedCard onto it

    [JsonProperty("p1PlayerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string P1PlayerSeed; // not in the sheet's own "result" example — confirmed by a real captured push, alongside ServerSeed/FinalSeed above

    [JsonProperty("p2PlayerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string P2PlayerSeed;

    // type == "claim_progress" (Phase 5: Implemented) — fields mirror RestModels.cs's
    // PvpClaimState 1:1 (see GET /pvp/matches/:matchId/claim), flattened here instead of
    // nested, matching every other Type on this class.
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId; // shared with "result" (confirmed by a real captured push) and "state" (present once a match exists per the sheet's own "state" example) — not claim_progress-exclusive

    // "claim_progress" reuses Status above for its own CLAIMABLE|BLOCKED|PENDING|COMPLETED value
    // — Newtonsoft's default contract resolver throws JsonSerializationException on two members
    // bound to the same JSON property name ("status"), so this can't be a second ClaimStatus
    // field the way MatchId/Wave/etc. are otherwise shared verbatim across Types; callers on the
    // "claim_progress" path must read Status and know which enum applies from Type.

    [JsonProperty("blockedReason", NullValueHandling = NullValueHandling.Ignore)]
    public string BlockedReason; // "GAME_NOT_SETTLED" | "NOT_WINNER" | "CLAIM_DEADLINE_MISSING" | "NOTHING_TO_CLAIM" | "TABLE_HAS_LIVE_GAME"

    [JsonProperty("totalPotCards", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalPotCards;

    [JsonProperty("cardsClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public int? CardsClaimed;

    [JsonProperty("potCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpClaimStateCard> PotCards;

    [JsonProperty("ownStakeCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpClaimStateCard> OwnStakeCards;

    [JsonProperty("winnerIsHost", NullValueHandling = NullValueHandling.Ignore)]
    public bool? WinnerIsHost;

    [JsonProperty("feeMicroUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string FeeMicroUsdc;

    [JsonProperty("rateBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? RateBps;

    [JsonProperty("rakePaid", NullValueHandling = NullValueHandling.Ignore)]
    public bool? RakePaid;

    [JsonProperty("claimDeadline", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimDeadline;

    [JsonProperty("requiresStopTableForStake", NullValueHandling = NullValueHandling.Ignore)]
    public bool? RequiresStopTableForStake;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>Fee block on the "result" push. Maker 2.5% / taker 5% × total FMV per the sheet.</summary>
public class GameResultFee
{
    [JsonProperty("role", NullValueHandling = NullValueHandling.Ignore)]
    public string Role; // "maker" | "taker"

    [JsonProperty("bps", NullValueHandling = NullValueHandling.Ignore)]
    public int Bps; // 250 = 2.5%

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public JToken TotalFmv; // "string | number"

    [JsonProperty("feeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public JToken FeeUsdc; // "string | number"

    [JsonProperty("feeCardMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> FeeCardMints;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class GamePlayerSlot
{
    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    /// <summary>Player display name — new field per the current sheet, not previously modeled.</summary>
    [JsonProperty("username", NullValueHandling = NullValueHandling.Ignore)]
    public string Username;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Side; // "p1" | "p2"

    // Same cardMint/name/imageUrl/insuredValue shape as PvpPlayerSlot.Cards (PvpTableCard) — the
    // pre-match Room/Table equivalent of this live-match player slot.
    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpTableCard> Cards;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar; // URL, may be null

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// A real captured "elimination" push's eliminatedCard used "cardMint"/"side", not the sheet's
/// "mint"/"owner" — those two were silently never populating (Newtonsoft leaves an unmatched
/// property at default/null instead of erroring), which broke BattleMainUI.MarkDead's mint
/// lookup on every real push. Kept the C# field names (Mint/Owner) since BattleMainUI already
/// reads them that way; only the [JsonProperty] keys needed fixing. ImageUrl/OwnerUserId/
/// Status/Position are additional fields the real payload carries that the sheet's example
/// doesn't show — same per-card shape confirmed on RemainingCards' and GameResultWinner.
/// WinningCards' items too, which is why GameResultWinner.WinningCards is typed as
/// List&lt;GameEliminatedCard&gt; below rather than duplicating this shape under a "winning
/// card" name — RemainingCards is left as raw JToken still, no consumer needs it typed yet.
/// </summary>
public class GameEliminatedCard
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken InsuredValue; // "string | number" per sheet

    [JsonProperty("ownerUserId", NullValueHandling = NullValueHandling.Ignore)]
    public string OwnerUserId;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "eliminated" observed here; "alive" observed on the identically-shaped RemainingCards/WinningCards items

    [JsonProperty("position", NullValueHandling = NullValueHandling.Ignore)]
    public int? Position;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Owner; // "p1" | "p2" — sheet called this "owner"; the real payload's key is "side"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One weighted-roll entry of an "elimination" push's top-level weights[]. The sheet's key here is "cardMint", not History API's "mint" (see GameWaveWeight, the equivalent entry inside "state"'s waves[] — same key). Weight is a decimal string per the sheet, not a number.</summary>
public class GameCardWeight
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("weight", NullValueHandling = NullValueHandling.Ignore)]
    public string Weight;
}

/// <summary>walletAddress/avatar pair carried by an "elimination" push's p1/p2 fields — avatar may be null, and p2 itself is absent/null until P2 joins.</summary>
public class GameEliminationPlayer
{
    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar;
}

/// <summary>One weighted-roll entry of GameWaveHistoryEntry.Weights — the "state" push's waves[].weights[] shape. Keyed "cardMint" on the wire, unlike History API's PvpHistoryWaveWeight ("mint") — can't reuse that REST DTO here without silently losing this field.</summary>
public class GameWaveWeight
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("weight", NullValueHandling = NullValueHandling.Ignore)]
    public string Weight;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One already-revealed wave of GameStateEvent.Waves ("state" push's fairness history). Same rollValue/totalWeight fields as History API's PvpHistoryWave, but unlike that REST DTO's full nested EliminatedCard object, this only carries the eliminated card's mint + side flat.</summary>
public class GameWaveHistoryEntry
{
    [JsonProperty("waveNumber", NullValueHandling = NullValueHandling.Ignore)]
    public int? WaveNumber;

    [JsonProperty("rollValue", NullValueHandling = NullValueHandling.Ignore)]
    public string RollValue;

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight;

    [JsonProperty("eliminatedCardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminatedCardMint;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Side; // "p1" | "p2"

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<GameWaveWeight> Weights;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>GameStateEvent.ClaimState — the "state" push's nested claim summary, null until there's a claim flow. Distinct from the "claim_progress" Type's own flattened claim fields on GameStateEvent itself (different, richer shape — potCards/ownStakeCards/fee/etc.) and from RestModels.cs's PvpClaimState (REST claim detail) — this is just the compact subscribe-snapshot summary.</summary>
public class GameClaimStateSnapshot
{
    [JsonProperty("claimAltAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimAltAddress;

    [JsonProperty("claimedCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? ClaimedCount;

    [JsonProperty("totalCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalCount;

    [JsonProperty("claimedMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> ClaimedMints;

    [JsonProperty("allClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public bool? AllClaimed;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class GameAnimationTiming
{
    [JsonProperty("durationMs", NullValueHandling = NullValueHandling.Ignore)]
    public int DurationMs;

    [JsonProperty("nextWaveDelayMs", NullValueHandling = NullValueHandling.Ignore)]
    public int NextWaveDelayMs;

    [JsonProperty("nextWaveAt", NullValueHandling = NullValueHandling.Ignore)]
    public string NextWaveAt;

    [JsonProperty("easing", NullValueHandling = NullValueHandling.Ignore)]
    public string Easing;
}

/// <summary>WalletAddress/WinningCards/TotalPoolValue/NetWinnings/RakeEstimate are now confirmed by a real captured "result" push (a prior revision of this doc comment said Winner's shape wasn't reconfirmed — it is now). WinnerUserId is an additional field the real payload carries that the sheet's example doesn't show.</summary>
public class GameResultWinner
{
    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("winningCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<GameEliminatedCard> WinningCards; // same cardMint/name/imageUrl/insuredValue/ownerUserId/status/position/side shape as GameEliminatedCard — see its doc comment

    [JsonProperty("totalPoolValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken TotalPoolValue; // "string | number"

    [JsonProperty("netWinnings", NullValueHandling = NullValueHandling.Ignore)]
    public JToken NetWinnings; // "string | number"

    [JsonProperty("rakeEstimate", NullValueHandling = NullValueHandling.Ignore)]
    public JToken RakeEstimate; // "string | number"

    [JsonProperty("winnerUserId", NullValueHandling = NullValueHandling.Ignore)]
    public string WinnerUserId;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>Not in the sheet's own "result" example at all, but a real captured push confirmed this exact shape — see GameStateEvent's own doc comment.</summary>
public class GameResultLoser
{
    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;
}

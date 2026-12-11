using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Solana.Unity.Wallet;

/// <summary>
/// DTOs for plain REST (non-socket) calls made via RestHelper.PostJson/GetJson —
/// RestService's /auth/nonce, /auth/verify (source: Docs/PostmanDoc/create-auth-jwt.ts),
/// /users/me, the Phase 5 Claim API, and the History API (source: Docs/PostmanDoc/
/// Endpoint-Design.xlsx, "Claim API (REST)" and "History API (REST)" sheets). Add new
/// request/response types here as more REST endpoints come online.
/// </summary>

public class NonceRequest
{
    [JsonProperty("walletAddress")] public string WalletAddress;

    [JsonProperty("chainId", NullValueHandling = NullValueHandling.Ignore)]
    public string ChainId;
}

public class NonceResponse
{
    [JsonProperty("nonce")] public string Nonce;
}

public class SiwsVerifyAccount
{
    [JsonProperty("address")] public string Address;
    [JsonProperty("publicKey")] public string PublicKey;
}

public class SiwsVerifyOutput
{
    [JsonProperty("account")] public SiwsVerifyAccount Account;
    [JsonProperty("signedMessage")] public string SignedMessage;
    [JsonProperty("signature")] public string Signature;
    [JsonProperty("signatureType")] public string SignatureType;
}

public class SiwsVerifyRequest
{
    [JsonProperty("input")] public SignInPayload Input;
    [JsonProperty("output")] public SiwsVerifyOutput Output;
}

public class AuthUser
{
    [JsonProperty("id")] public string Id;
    [JsonProperty("walletAddress")] public string WalletAddress;
    [JsonProperty("username")] public string Username;
    [JsonProperty("avatar")] public string Avatar;
    [JsonProperty("createdAt")] public string CreatedAt;
}

public class AuthResponse
{
    [JsonProperty("accessToken")] public string AccessToken;
    [JsonProperty("user")] public AuthUser User;
}

public class UserBag
{
    [JsonProperty("cardCount")] public int CardCount;
    [JsonProperty("totalFmv")] public string TotalFmv;
}

public class UserStats
{
    [JsonProperty("plays")] public int Plays;
    [JsonProperty("vol")] public string Vol;
    [JsonProperty("bag")] public UserBag Bag;
}

public class UserProfileResponse
{
    [JsonProperty("id")] public string Id;
    [JsonProperty("walletAddress")] public string WalletAddress;
    [JsonProperty("username")] public string Username;
    [JsonProperty("avatar")] public string Avatar;
    [JsonProperty("displayName")] public string DisplayName;
    [JsonProperty("stats")] public UserStats Stats;
}

/// <summary>GET /config response — server-wide fee/limit constants and the collection allowlist.</summary>
public class ConfigResponse
{
    [JsonProperty("pvpMakerBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? PvpMakerBps;

    [JsonProperty("pvpTakerBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? PvpTakerBps;

    [JsonProperty("pveMakerBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? PveMakerBps;

    [JsonProperty("pveTakerBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? PveTakerBps;

    // the-collector-smart-contract PR #22: valueFloorBps/defaultMaxBps renamed (now enforced as
    // real create_table rails); defaultMinBps was a dead field the contract never read and is gone.
    [JsonProperty("minBpsFloor", NullValueHandling = NullValueHandling.Ignore)]
    public int? MinBpsFloor;

    [JsonProperty("maxBpsCeiling", NullValueHandling = NullValueHandling.Ignore)]
    public int? MaxBpsCeiling;

    [JsonProperty("tableMinBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? TableMinBps;

    [JsonProperty("tableMaxBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? TableMaxBps;

    [JsonProperty("settleWindow", NullValueHandling = NullValueHandling.Ignore)]
    public string SettleWindow; // seconds, as a numeric string

    [JsonProperty("claimWindow", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimWindow; // seconds, as a numeric string

    [JsonProperty("allowedCollections", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> AllowedCollections;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ================ Claim API (Phase 5, Implemented) ================
// Docs/PostmanDoc/Endpoint-Design.xlsx, "Claim API (REST)" sheet. Claiming is REST-only —
// the server never submits a transaction, it only prepares an unsigned claim_game
// instruction for the winner to sign + broadcast themselves. The chain-confirm push after
// that lands on the existing game:state {type:"claim_progress"} socket channel (see
// PvpMatchSocketModels.cs's GameStateEvent), whose claim fields mirror PvpClaimState below.
// Error codes arrive as the ApiException's ResponseCode/ResponseBody, not a dedicated DTO:
// 404 MATCH_NOT_FOUND, 403 NOT_WINNER, 409 CLAIM_ALREADY_PENDING/GAME_NOT_SETTLED/
// CLAIM_DEADLINE_MISSING/TABLE_HAS_LIVE_GAME/NOTHING_TO_CLAIM/CLAIM_IDEMPOTENCY_CONFLICT,
// 422 MINT_NOT_RELEASABLE/OFFSET_NOT_ALLOWED/OFFSET_MINT_INVALID/OFFSET_EXCEEDS_FEE,
// 503 RPC_UNAVAILABLE, 429 rate limit (POST /claims, 5 req/30s/user).

/// <summary>One entry of PvpClaimState.PotCards/OwnStakeCards. Files/MetadataUrl/Category/CollectionAddress not yet in Endpoint-Design.xlsx's sheet but confirmed by a real captured GET /pvp/claimable response — same BagCard-style catalog fields PveClaimStateCard/PveHistoryCard/PvpHistoryCard were all widened to carry.</summary>
public class PvpClaimStateCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files;

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl;

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken InsuredValue; // "string | number" per sheet

    [JsonProperty("claimed", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimed;

    // GET /pvp/claimable only — whether the card has already landed back in Bag Available.
    [JsonProperty("inBag", NullValueHandling = NullValueHandling.Ignore)]
    public bool? InBag;

    // Whether this specific card can actually be claimed right now — a match's own
    // PvpClaimState.Status can be CLAIMABLE while individual cards aren't (e.g. an already
    // claimed pot card stays Status=="CLAIM" but Claimable==false). Enable a card's claim
    // action only when this is true, per the "Claim API (REST)" sheet.
    [JsonProperty("claimable", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimable;

    // Per-card claim lifecycle, independent of the match-level PvpClaimState.Status above:
    // CLAIM (still locked in this match, belongs to caller) | IN_TABLE (locked in another
    // table/match) | LOST_IN_MATCH (no longer owned after a loss) | RETURNED (already back in
    // Bag Available) | FEE_OFFSET (moved to SystemMarker as a rake offset) | WITHDRAWN
    // (historical BagCard PDA no longer exists on chain) — see the sheet's "PvpClaimCard.status"
    // enum table.
    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status;

    // Links an IN_TABLE/LOST_IN_MATCH/FEE_OFFSET card to its source match's display number —
    // null for CLAIM/RETURNED/WITHDRAWN (see the sheet's enum table, "relatedMatchNumberId" column).
    [JsonProperty("relatedMatchNumberId", NullValueHandling = NullValueHandling.Ignore)]
    public string RelatedMatchNumberId;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// GET /pvp/matches/:matchId/claim response. Each GET /pvp/claimable list item is this same
/// shape with TableId additionally populated. game:state's {type:"claim_progress"} push
/// carries the identical fields flattened directly onto GameStateEvent instead of nesting
/// this class — see GameStateEvent's doc comment.
/// </summary>
public class PvpClaimState
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId; // only populated by GET /pvp/claimable
    
    [JsonProperty("matchNumberId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchNumberId;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "CLAIMABLE" | "BLOCKED" | "PENDING" | "COMPLETED"

    [JsonProperty("blockedReason", NullValueHandling = NullValueHandling.Ignore)]
    public string BlockedReason; // "GAME_NOT_SETTLED" | "NOT_WINNER" | "CLAIM_DEADLINE_MISSING" | "NOTHING_TO_CLAIM" | "TABLE_HAS_LIVE_GAME"

    [JsonProperty("totalPotCards", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalPotCards;

    [JsonProperty("cardsClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public int? CardsClaimed;

    [JsonProperty("potCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpClaimStateCard> PotCards;

    [JsonProperty("ownStakeCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpClaimStateCard> OwnStakeCards; // populated only when the winner is the host

    [JsonProperty("winnerIsHost", NullValueHandling = NullValueHandling.Ignore)]
    public bool? WinnerIsHost;

    // Endpoint-Design.xlsx and the game:state "claim_progress" push (PvpMatchSocketModels.cs's
    // GameStateEvent.FeeMicroUsdc) still document/use this as a micro-USDC integer string, but a
    // real captured GET /pvp/claimable response sends "feeUsdc" as a USDC decimal string instead —
    // same PR #90-style rename already documented for PvE's rakeMicroUsdc → rakeUsdc.
    [JsonProperty("feeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string FeeUsdc;

    [JsonProperty("rateBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? RateBps;

    [JsonProperty("rakePaid", NullValueHandling = NullValueHandling.Ignore)]
    public bool? RakePaid;

    [JsonProperty("claimDeadline", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimDeadline; // ISO datetime, nullable

    [JsonProperty("requiresStopTableForStake", NullValueHandling = NullValueHandling.Ignore)]
    public bool? RequiresStopTableForStake;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One item of GET /pvp/claims' cursor-paginated history list.</summary>
public class PvpClaimHistoryItem
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;
    
    [JsonProperty("matchNumberId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchNumberId;

    [JsonProperty("matchIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? MatchIndex;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "NONE" | "PENDING" | "COMPLETED" — raw DB status, not PvpClaimState's derived one

    [JsonProperty("totalPotCards", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalPotCards;

    [JsonProperty("cardsClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public int? CardsClaimed;

    [JsonProperty("rakeMicroUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeMicroUsdc;

    [JsonProperty("rakePaidMicroUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakePaidMicroUsdc;

    [JsonProperty("lastClaimTxSignature", NullValueHandling = NullValueHandling.Ignore)]
    public string LastClaimTxSignature;

    [JsonProperty("completedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CompletedAt;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>GET /pvp/claims response — cursor = the id of the last item, sorted id desc.</summary>
public class PvpClaimHistoryResponse
{
    [JsonProperty("items", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpClaimHistoryItem> Items;

    [JsonProperty("nextCursor", NullValueHandling = NullValueHandling.Ignore)]
    public string NextCursor;
}

/// <summary>
/// One item of GET /pvp/tables/:tableId/claims — DB-only (no on-chain read), so cheaper than
/// PvpClaimState but with a narrower, un-derived Status.
/// </summary>
public class PvpTableClaimSummary
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("matchIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? MatchIndex;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "NONE" | "PENDING" | "COMPLETED"

    [JsonProperty("totalPotCards", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalPotCards;

    [JsonProperty("cardsClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public int? CardsClaimed;

    [JsonProperty("rakeMicroUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeMicroUsdc;

    [JsonProperty("rakePaidMicroUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakePaidMicroUsdc;

    [JsonProperty("claimDeadline", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimDeadline;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>POST /pvp/matches/:matchId/claims request body.</summary>
public class PvpPrepareClaimRequest
{
    [JsonProperty("idempotencyKey")] public string IdempotencyKey; // 1..64 chars

    [JsonProperty("offsetMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> OffsetMints; // <=16, default [] — pay rake by offsetting cards instead of USDC

    [JsonProperty("mints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Mints; // <=16, default = every releasable mint
}

/// <summary>Compute budget the client must prepend when building the claim_game tx from PvpPrepareClaimResponse.Instructions.</summary>
public class PvpClaimComputeBudget
{
    [JsonProperty("unitLimit")] public int UnitLimit; // 1_400_000
    [JsonProperty("heapFrameBytes")] public int HeapFrameBytes; // 262144
}

/// <summary>
/// POST /pvp/matches/:matchId/claims response — server never submits the tx, it only builds
/// the unsigned claim_game instruction(s) for the caller to sign + broadcast. Idempotent per
/// IdempotencyKey within the pending window (replays return the same result, not an error).
/// </summary>
public class PvpPrepareClaimResponse
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "PENDING"

    [JsonProperty("instructions", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChainInstructionDescriptor> Instructions;

    [JsonProperty("usdcDueMicro", NullValueHandling = NullValueHandling.Ignore)]
    public string UsdcDueMicro;

    [JsonProperty("offsetMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> OffsetMints;

    [JsonProperty("mints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Mints;

    [JsonProperty("willCloseTable", NullValueHandling = NullValueHandling.Ignore)]
    public bool? WillCloseTable;

    [JsonProperty("computeBudget", NullValueHandling = NullValueHandling.Ignore)]
    public PvpClaimComputeBudget ComputeBudget;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// POST /pvp/matches/:matchId/claims/cancel response — abandons a stale unsigned PENDING claim
/// (wallet rejected/timed out, or the caller wants different offsetMints/mints) without waiting
/// for claimDeadline. Wipes the pending offsetMints/idempotencyKey/requestedAt selection only —
/// on-chain cardsClaimed/rake already paid are untouched. 409 CLAIM_NOT_PENDING when there's no
/// PENDING claim; 409 CLAIM_ALREADY_PROGRESSED when cardsClaimed advanced past the DB snapshot
/// (a submit already landed — refresh claim state instead); 404 MATCH_NOT_FOUND.
/// </summary>
public class PvpCancelClaimResponse
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "NONE"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ================ Claim API (PvE Quick Play, New — PR #90 bug #47) ================
// Docs/PostmanDoc/Endpoint-Design.xlsx, "Claim API (REST)" sheet, "Claim API (REST) — PvE
// Quick Play" section. PvE's claim fields are already USDC decimal strings (PR #90) — unlike
// the PvpClaimState family above, which still predates that rename — so don't copy its
// FeeMicroUsdc-style naming here. Error codes arrive as the ApiException's ResponseCode/
// ResponseBody, not a dedicated DTO: 404 (game not found or not caller's), 403 NOT_WINNER,
// 409 CLAIM_NOT_PENDING (cancel only, new in PR #90), 503 RPC_UNAVAILABLE, 429 rate limit
// (cancel, 5 req/30s/user).

/// <summary>One entry of PveClaimState.PotCards/OwnStakeCards. Endpoint-Design.xlsx's "Claim API (REST) — PvE Quick Play" section still only documents potCards as {mint, insuredValue, claimed} and a scalar ownStakeMint, but a real captured GET /pve/claimable response carries the same BagCard-style catalog fields (name/imageUrl/files/metadataUrl/category/collectionAddress) PveHistoryCard was widened to on both potCards and ownStakeCards items — PotCards entries mostly arrive with those fields empty in practice, OwnStakeCards entries fully populated. Claimable/Status/RelatedMatchNumberId are likewise a live-capture-only addition (not in the sheet) — PvE does carry the identical per-card claim lifecycle PvpClaimStateCard's own Status enum documents (CLAIM/RETURNED/WITHDRAWN seen so far), this class just hadn't been widened for it yet.</summary>
public class PveClaimStateCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files;

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl;

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public string InsuredValue; // USDC decimal string, e.g. "23.000000"

    [JsonProperty("claimed", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimed;

    // See PvpClaimStateCard's own Claimable/Status/RelatedMatchNumberId doc comments — same
    // per-card claim-lifecycle shape, just confirmed here by a live GET /pve/claimable capture
    // rather than the sheet.
    [JsonProperty("claimable", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimable;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // CLAIM | IN_TABLE | LOST_IN_MATCH | RETURNED | FEE_OFFSET | WITHDRAWN

    [JsonProperty("relatedMatchNumberId", NullValueHandling = NullValueHandling.Ignore)]
    public string RelatedMatchNumberId;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// GET /pve/games/:gameAddress/claim response shape. Each GET /pve/claimable list item is this
/// same shape per the sheet ("each item has the same shape as GET /pve/games/:gameAddress/claim").
/// </summary>
public class PveClaimState
{
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    // Not documented in Endpoint-Design.xlsx yet, but present on a real captured
    // GET /pve/claimable response — PvE's analog of PvpClaimState.MatchNumberId (a short
    // display number, unlike GameAddress which is a full wallet-length address).
    [JsonProperty("gameNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string GameNumber;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "CLAIMABLE" | "BLOCKED" | "PENDING" | "COMPLETED"

    [JsonProperty("blockedReason", NullValueHandling = NullValueHandling.Ignore)]
    public string BlockedReason; // e.g. "NOT_WINNER"

    [JsonProperty("totalPotCards", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalPotCards;

    [JsonProperty("cardsClaimed", NullValueHandling = NullValueHandling.Ignore)]
    public int? CardsClaimed;

    [JsonProperty("potCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveClaimStateCard> PotCards;

    // Endpoint-Design.xlsx still documents this as a scalar "ownStakeMint" string, but a real
    // captured response sends a plural "ownStakeCards" array of full card objects instead
    // (PvE does have per-game own-stake cards after all — see PveClaimStateCard's doc comment).
    [JsonProperty("ownStakeCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveClaimStateCard> OwnStakeCards;

    [JsonProperty("rakeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeUsdc; // USDC decimal string

    [JsonProperty("rateBps", NullValueHandling = NullValueHandling.Ignore)]
    public int? RateBps;

    [JsonProperty("rakePaid", NullValueHandling = NullValueHandling.Ignore)]
    public bool? RakePaid;

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalFmv; // USDC decimal string

    [JsonProperty("usdcDue", NullValueHandling = NullValueHandling.Ignore)]
    public string UsdcDue; // USDC decimal string

    [JsonProperty("offsetCandidates", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> OffsetCandidates; // pot mints eligible to offset rake by card

    [JsonProperty("claimDeadline", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimDeadline; // ISO datetime, nullable

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>POST /pve/games/:gameAddress/claims request — same shape as PvpPrepareClaimRequest (idempotencyKey/offsetMints/mints), just against a gameAddress instead of a matchId.</summary>
public class PvePrepareClaimRequest
{
    [JsonProperty("idempotencyKey")] public string IdempotencyKey; // 1..64 chars

    [JsonProperty("offsetMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> OffsetMints; // <=16, default [] — pay rake by offsetting cards instead of USDC

    [JsonProperty("mints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Mints; // <=16, default = every releasable mint
}

/// <summary>
/// POST /pve/games/:gameAddress/claims response — server never submits the tx, it only builds
/// the unsigned claim_game instruction(s) for the caller to sign + broadcast, same shape as
/// PvpPrepareClaimResponse minus WillCloseTable (no host/table concept in PvE Quick Play) and
/// with UsdcDue already a USDC decimal string (unlike PvpPrepareClaimResponse.UsdcDueMicro,
/// which predates PR #90's rename — see this file's PvE section doc comment for why PvE's own
/// DTOs don't copy that stale naming). Reuses PvpClaimComputeBudget/ChainInstructionDescriptor,
/// which are already shape-agnostic between PvP/PvE.
/// </summary>
public class PvePrepareClaimResponse
{
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "PENDING"

    [JsonProperty("instructions", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChainInstructionDescriptor> Instructions;

    [JsonProperty("usdcDue", NullValueHandling = NullValueHandling.Ignore)]
    public string UsdcDue; // USDC decimal string (PR #90, was usdcDueMicro)

    [JsonProperty("offsetMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> OffsetMints;

    [JsonProperty("mints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Mints;

    [JsonProperty("computeBudget", NullValueHandling = NullValueHandling.Ignore)]
    public PvpClaimComputeBudget ComputeBudget;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// POST /pve/games/:gameAddress/claims/cancel response — same shape/semantics as PVP's
/// PvpCancelClaimResponse: cancels only an unsigned PENDING plan, never rolls back on-chain
/// state (cardsClaimed/rake already paid are untouched), and can't cancel a transaction already
/// sent to Solana.
/// </summary>
public class PveCancelClaimResponse
{
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "NONE"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ================ History API (PvE & PvP, REST, read-only) ================
// Docs/PostmanDoc/Endpoint-Design.xlsx, "History API (REST)" sheet — new sheet, not present in
// earlier revisions of this workbook. Read-only match/game history; no client on-chain
// interaction. PvE exposes a paginated list plus a dedicated provably-fair /verify endpoint;
// PvP exposes a paginated list plus a full match detail (cards, waves, seeds) with no separate
// verify endpoint of its own.

/// <summary>One card entry in PveHistoryItem.UserCards/HouseCards — confirmed by a real captured GET /pve/history response (not yet reflected in Endpoint-Design.xlsx's own example, which still only shows mint+fmv): mint/fmv plus the same BagCard-style catalog fields PveGameHandCard was widened to carry (Files[0] front/redundant with ImageUrl, Files[1] back/shiny variant) — unlike PveGameHandCard there's no Alive here, since every card in a finished history item is by definition already settled.</summary>
public class PveHistoryCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files;

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl;

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("fmv", NullValueHandling = NullValueHandling.Ignore)]
    public string Fmv;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One item of GET /pve/history's cursor-paginated list.</summary>
public class PveHistoryItem
{
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    // Confirmed by a real captured response — renamed from "gameIndex" (parity with PveGameEvent's
    // own GameNumber, itself renamed from matchNumberId in PR #90; see that field's doc comment).
    [JsonProperty("gameNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string GameNumber;

    [JsonProperty("mode", NullValueHandling = NullValueHandling.Ignore)]
    public string Mode; // "PVE_QUICK_PLAY"

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "STARTING" | "IN_PROGRESS" | "FINISHED" | "EOS_COMMIT_BLOCKED" | "VOIDED"

    [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)]
    public string Result; // "WIN" | "LOSE" | "PENDING" | "VOID"

    [JsonProperty("winner", NullValueHandling = NullValueHandling.Ignore)]
    public string Winner; // "USER" | "HOUSE" | null

    [JsonProperty("claimStatus", NullValueHandling = NullValueHandling.Ignore)]
    public string ClaimStatus; // "NONE" | "PENDING" | "COMPLETED" | "NOT_APPLICABLE" — NOT_APPLICABLE unless status=FINISHED && winner=USER

    // Confirmed by a real captured response — renamed from "rakeMicroUsdc"/"rakePaidMicroUsdc"
    // (same PR #90 micro-USDC-to-decimal-string rename already applied to PveGameEvent's own
    // RakeUsdc/TotalFmv — see that field's doc comment).
    [JsonProperty("rakeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeUsdc;

    [JsonProperty("rakePaidUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakePaidUsdc;

    [JsonProperty("potCardCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? PotCardCount;

    [JsonProperty("userCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryCard> UserCards;

    [JsonProperty("houseCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryCard> HouseCards;

    [JsonProperty("userFmvTotal", NullValueHandling = NullValueHandling.Ignore)]
    public string UserFmvTotal;

    [JsonProperty("houseFmvTotal", NullValueHandling = NullValueHandling.Ignore)]
    public string HouseFmvTotal;

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash;

    [JsonProperty("eosBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockNumber; // wire is a string, not a JSON number — see quick-play-pve-client-integration.md §9.1

    [JsonProperty("eosBlockHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockHash;

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("eliminationLogHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminationLogHash;

    [JsonProperty("settledAt", NullValueHandling = NullValueHandling.Ignore)]
    public string SettledAt;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>GET /pve/history response. Keyset cursor = `${createdAt_ms}_${id}`, ordered createdAt desc; limit clamped server-side to [1,100], default 20.</summary>
public class PveHistoryResponse
{
    [JsonProperty("items", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryItem> Items;

    [JsonProperty("nextCursor", NullValueHandling = NullValueHandling.Ignore)]
    public string NextCursor;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// GET /pve/history/:gameAddress/verify response — recomputes settlement via predictSettlement()
/// from the decrypted server seed + stored EOS entropy + nonce + both player seeds, then compares
/// against the persisted result. VerificationStatus=="UNAVAILABLE" is a soft 200 (entropy or
/// server seed missing/undecryptable) — only "VERIFIED"/"FAILED" populate the Recomputed* fields.
/// Reuses PveEliminationLogEntry (PveSocketModels.cs) for EliminationLog — same {wave,cardMint} shape.
/// </summary>
public class PveHistoryVerifyResponse
{
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash;

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed; // revealed once decrypted

    [JsonProperty("userPlayerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string UserPlayerSeed;

    [JsonProperty("houseSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string HouseSeed;

    [JsonProperty("nonce", NullValueHandling = NullValueHandling.Ignore)]
    public string Nonce;

    [JsonProperty("eosBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockNumber; // wire is a string, not a JSON number — see quick-play-pve-client-integration.md §9.2

    [JsonProperty("eosBlockHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockHash;

    [JsonProperty("userCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryCard> UserCards; // {mint, fmv} objects, same shape as PveHistoryItem.UserCards — not bare mint strings

    [JsonProperty("houseCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryCard> HouseCards; // {mint, fmv} objects, same shape as PveHistoryItem.HouseCards — not bare mint strings

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("eliminationLogHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminationLogHash;

    [JsonProperty("eliminationLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveEliminationLogEntry> EliminationLog;

    // Confirmed by a real captured response — richer per-wave fairness log (draw/totalWeight/weights)
    // than EliminationLog's bare {wave, cardMint}, under a separate sibling array rather than folded
    // into EliminationLog itself. Not in Endpoint-Design.xlsx's own example yet.
    [JsonProperty("waves", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryWave> Waves;

    [JsonProperty("winner", NullValueHandling = NullValueHandling.Ignore)]
    public string Winner;

    [JsonProperty("verificationStatus", NullValueHandling = NullValueHandling.Ignore)]
    public string VerificationStatus; // "VERIFIED" | "FAILED" | "UNAVAILABLE"

    [JsonProperty("verificationReason", NullValueHandling = NullValueHandling.Ignore)]
    public string VerificationReason;

    [JsonProperty("recomputedWinner", NullValueHandling = NullValueHandling.Ignore)]
    public string RecomputedWinner; // VERIFIED/FAILED only

    [JsonProperty("recomputedFinalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string RecomputedFinalSeed; // VERIFIED/FAILED only

    [JsonProperty("recomputedEliminationLogHash", NullValueHandling = NullValueHandling.Ignore)]
    public string RecomputedEliminationLogHash; // VERIFIED/FAILED only

    [JsonProperty("recomputedEliminationLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveEliminationLogEntry> RecomputedEliminationLog; // VERIFIED/FAILED only

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One weighted-roll entry of PveHistoryWave.Weights — same {cardMint, weight} shape as the wire, distinct from PvpHistoryWaveWeight's "mint" key.</summary>
public class PveHistoryWaveWeight
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string CardMint;

    [JsonProperty("weight", NullValueHandling = NullValueHandling.Ignore)]
    public string Weight;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One entry of PveHistoryVerifyResponse.Waves — PvE counterpart to PvpHistoryWave, confirmed by a real captured response. Field names match PveGameWaveEntry (PveSocketModels.cs)'s "state" snapshot shape, but unlike that one's Weights (documented there as always [] on the socket channel) this REST channel's Weights come back populated.</summary>
public class PveHistoryWave
{
    [JsonProperty("waveNumber", NullValueHandling = NullValueHandling.Ignore)]
    public int? WaveNumber;

    [JsonProperty("eliminatedCardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminatedCardMint;

    [JsonProperty("eliminatedSide", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminatedSide; // "USER" | "HOUSE"

    [JsonProperty("draw", NullValueHandling = NullValueHandling.Ignore)]
    public string Draw;

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight;

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveHistoryWaveWeight> Weights;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One card entry in PvpHistoryItem/PvpHistoryDetail.Cards. Files/MetadataUrl/Category/CollectionAddress confirmed by a real captured GET /pvp/history response (not yet reflected in Endpoint-Design.xlsx's own example) — same BagCard-style fields PveHistoryCard/PveGameHandCard/PvpTableCard were all widened to carry (Files[0] front/redundant with ImageUrl, Files[1] back/shiny variant).</summary>
public class PvpHistoryCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files;

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl;

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Side; // "P1" | "P2"

    [JsonProperty("position", NullValueHandling = NullValueHandling.Ignore)]
    public int? Position;

    [JsonProperty("entryValue", NullValueHandling = NullValueHandling.Ignore)]
    public string EntryValue;

    [JsonProperty("eliminatedAtWave", NullValueHandling = NullValueHandling.Ignore)]
    public int? EliminatedAtWave;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>P1/P2 player info on PvpHistoryItem.</summary>
public class PvpHistoryPlayer
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One item of GET /pvp/history's cursor-paginated list.</summary>
public class PvpHistoryItem
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("matchIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? MatchIndex;

    [JsonProperty("matchMode", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchMode; // "PVP" | "PVE"

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "PENDING" | "STARTING" | "IN_PROGRESS" | "FINISHED" | "CANCELLED" | "EOS_COMMIT_BLOCKED"

    [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)]
    public string Result; // "WIN" | "LOSE" | "PENDING" | "CANCELLED"

    [JsonProperty("mySide", NullValueHandling = NullValueHandling.Ignore)]
    public string MySide; // "P1" | "P2"

    [JsonProperty("winnerUserId", NullValueHandling = NullValueHandling.Ignore)]
    public string WinnerUserId;

    [JsonProperty("startedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string StartedAt;

    [JsonProperty("finishedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string FinishedAt;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt;

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpHistoryCard> Cards;

    [JsonProperty("p1", NullValueHandling = NullValueHandling.Ignore)]
    public PvpHistoryPlayer P1;

    [JsonProperty("p2", NullValueHandling = NullValueHandling.Ignore)]
    public PvpHistoryPlayer P2;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>GET /pvp/history response. Same keyset cursor shape/ordering as PveHistoryResponse (createdAt desc, id tiebreak). Includes matches where the caller is either p1UserId or p2UserId.</summary>
public class PvpHistoryResponse
{
    [JsonProperty("items", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpHistoryItem> Items;

    [JsonProperty("nextCursor", NullValueHandling = NullValueHandling.Ignore)]
    public string NextCursor;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One weighted-roll entry of PvpHistoryWave.Weights.</summary>
public class PvpHistoryWaveWeight
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("weight", NullValueHandling = NullValueHandling.Ignore)]
    public string Weight;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One elimination roll of PvpHistoryDetail.Waves — walk in order against Weights/TotalWeight to reconstruct, then compare against EliminatedCard.</summary>
public class PvpHistoryWave
{
    [JsonProperty("waveNumber", NullValueHandling = NullValueHandling.Ignore)]
    public int? WaveNumber;

    [JsonProperty("rollValue", NullValueHandling = NullValueHandling.Ignore)]
    public string RollValue;

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight;

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpHistoryWaveWeight> Weights;

    // Sheet doesn't show a full example for this array — confirmed by a real captured response to
    // be a full PvpHistoryCard-shaped object (mint/name/imageUrl/side/position/entryValue/
    // eliminatedAtWave), not a bare mint string like PveEliminationLogEntry.CardMint.
    [JsonProperty("eliminatedCard", NullValueHandling = NullValueHandling.Ignore)]
    public PvpHistoryCard EliminatedCard;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// GET /pvp/history/:matchId response — full match detail for a replay/fairness screen.
/// Unlike PvE, there's no separate /verify endpoint: ServerSeed/P1PlayerSeed/P2PlayerSeed/Nonce/
/// EosTargetBlockNumber are exposed directly here for client-side recomputation. 404 (both
/// "not found" and "caller isn't p1UserId/p2UserId") return the same code — no participant probing.
/// </summary>
public class PvpHistoryDetail
{
    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    [JsonProperty("matchIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? MatchIndex;

    [JsonProperty("matchMode", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchMode;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status;

    [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)]
    public string Result;

    [JsonProperty("mySide", NullValueHandling = NullValueHandling.Ignore)]
    public string MySide;

    [JsonProperty("winnerUserId", NullValueHandling = NullValueHandling.Ignore)]
    public string WinnerUserId;

    [JsonProperty("onchainGameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string OnchainGameAddress;

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash;

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed;

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("p1PlayerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string P1PlayerSeed;

    [JsonProperty("p2PlayerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string P2PlayerSeed;

    [JsonProperty("nonce", NullValueHandling = NullValueHandling.Ignore)]
    public string Nonce;

    [JsonProperty("eosTargetBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosTargetBlockNumber; // wire is a string, not a JSON number — same convention as PveHistoryItem/PveHistoryVerifyResponse's eosBlockNumber
    
    [JsonProperty("eosBlockHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockHash;

    [JsonProperty("startedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string StartedAt;

    [JsonProperty("finishedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string FinishedAt;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt;

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpHistoryCard> Cards;

    [JsonProperty("waves", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpHistoryWave> Waves;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

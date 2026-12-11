using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Room / Table (Lobby) group (SocketEvents.PvpJoinRoom/PvpTableUpdate/
/// PvpCreateTable/PvpSitdown/PvpStandup/PvpJoinTable/PvpCancelTable/PvpCloseTable/PvpError/
/// PvpNewGame/PvpP2Joined) — getting into a PvP match. Uses PvpTableState/PvpSeat/
/// PvpErrorPayload/ChainInstructionDescriptor from SocketSharedModels.cs. Source: Docs/
/// PostmanDoc/Endpoint-Design.xlsx, "PvP Flow" sheet (PvpNewGame/PvpP2Joined are
/// documented on the "Supporting Events" sheet instead, but grouped here by function per
/// SocketEvents.cs's own convention).
/// </summary>

/// <summary>
/// Response for pvp:join-room. Auth is NOT required for this event per the sheet (unlike every
/// other PvP event). Confirmed by a real captured push (not yet in Endpoint-Design.xlsx's PvP
/// Flow sheet, which still documents a single flat "tables" list) — the snapshot is now split
/// into "live" (in_progress+ tables) and "waiting" (open, no P2 yet) plus a "nextCursor" for
/// pagination.
/// </summary>
public class PvpJoinRoomState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "unsubscribed"

    [JsonProperty("live", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpTableState> Live;

    [JsonProperty("waiting", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpTableState> Waiting;

    [JsonProperty("nextCursor", NullValueHandling = NullValueHandling.Ignore)]
    public string NextCursor;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// pvp:table-update — the lobby's push for every table lifecycle change. "change" is the
/// discriminator: created | sitdown | standup | joined | started | finished | updated |
/// closed | onchain-sync (per the sheet's Implementation Note).
/// </summary>
public class PvpTableUpdateEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "table_update"

    [JsonProperty("change", NullValueHandling = NullValueHandling.Ignore)]
    public string Change;

    [JsonProperty("table", NullValueHandling = NullValueHandling.Ignore)]
    public PvpTableState Table; // nullable

    [JsonProperty("seat", NullValueHandling = NullValueHandling.Ignore)]
    public PvpSeat Seat; // nullable, top-level (distinct from table.seat)

    [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)]
    public string Reason; // HOST_LOSE | KEEP_OFF | SELF_CLOSE | USER_CANCEL | SITDOWN_TIMEOUT | JOIN_TIMEOUT | null

    [JsonProperty("gameId", NullValueHandling = NullValueHandling.Ignore)]
    public string GameId; // nullable

    // Confirmed by a real captured "eos_committed" push (not yet in Endpoint-Design.xlsx's PvP
    // Flow sheet) — same secondsRemaining/startsAt shape game:state's own "countdown" push uses
    // (see GameStateEvent). Seeds JoinTableViewUI's countdown deadline (see
    // JoinTableViewUI.HandleTableUpdate).
    [JsonProperty("secondsRemaining", NullValueHandling = NullValueHandling.Ignore)]
    public int? SecondsRemaining;

    [JsonProperty("startsAt", NullValueHandling = NullValueHandling.Ignore)]
    public string StartsAt; // ISO datetime

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:create-table (P1) ----------------

/// <summary>
/// pvp:create-table now goes through a single-call prepare/resume flow instead of one flat
/// request — action="prepare" starts a new preparation (server mints a nonce + serverSeedHash
/// + Ed25519 oracle signature); action="resume" re-fetches an existing one by preparationId
/// (e.g. after reconnect, before the client has submitted the on-chain tx yet).
/// </summary>
public class PvpCreateTableRequest
{
    [JsonProperty("action")] public string Action = "prepare"; // "prepare" | "resume"

    [JsonProperty("clientRequestId", NullValueHandling = NullValueHandling.Ignore)]
    public string ClientRequestId; // uuid, action == "prepare" only

    [JsonProperty("cardMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> CardMints; // 1..8 unique mints, action == "prepare" only

    // Nullable + Ignore (not a non-nullable bool/int) so EmitPvpCreateTableResume's all-default
    // "resume" request omits these entirely instead of always sending keepUntilHostLoses:true/
    // limitPct:0 for an action they're documented as not applying to — same reasoning as
    // BagStateRequest's own doc comment about the server's Zod schema. EmitPvpCreateTablePrepare
    // always sets both explicitly, so "prepare" requests are unaffected.
    [JsonProperty("keepUntilHostLoses", NullValueHandling = NullValueHandling.Ignore)]
    public bool? KeepUntilHostLoses; // default true, action == "prepare" only

    [JsonProperty("limitPct", NullValueHandling = NullValueHandling.Ignore)]
    public int? LimitPct; // P2 band floor (server also enforces a 10% absolute floor), action == "prepare" only

    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId; // action == "resume" only
}

/// <summary>
/// pvp:create-table's response — one call (prepare) returns everything the client needs to
/// build create_table itself: type="prepared" carries the field data (tableNonce, hostFmvs,
/// expiry, minBps, maxBps, keepAfterWin) plus an Ed25519 signature descriptor — NOT a full
/// instruction list. minBps/maxBps/keepAfterWin echo back the values the server
/// validated/derived from the prepare request (keepUntilHostLoses/minValuePct converted to
/// bps) — use these rather than re-deriving from client-side UI state, since the server is the
/// source of truth for what it actually signed into the oracle message. No serverSeedHash here
/// — the-collector-smart-contract PR #24 moved the per-game seed commitment to
/// pvp:join-table's response instead (create_table's own arg for it was dropped); see
/// PvpJoinTableResponse.ServerSeedHash. Client responsibility (per the sheet,
/// scripts/lib/game.ts):
///   1. Build createTableIx(host, mints, {tableNonce, keepAfterWin, minBps, maxBps,
///      nCards: hostFmvs.Length, hostFmvs, expiry}).
///   2. Prepend [ComputeBudget SetComputeUnitLimit(1_400_000), RequestHeapFrame(256KB)].
///   3. Prepend the Ed25519 instruction built from this response's Ed25519 field — it MUST
///      sit immediately before the create_table instruction.
///   4. Set fee payer + blockhash, sign, submit.
/// After the chain webhook (TableCreated) fires, a second push on this same event arrives
/// with type="confirmed" (TableId/TableAddress only) — that's also when pvp:table-update
/// change="created" fires in the lobby room. resume (action="resume", same preparationId)
/// returns another type="prepared" with the same data if the client needs to rebuild/re-sign.
/// PREPARATION_TTL_SECONDS = 600; ORACLE_EXPIRY_SECONDS = 60.
/// </summary>
public class PvpCreateTableResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared" | "confirmed" | "error"

    // type == "prepared"
    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId;

    [JsonProperty("tableAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string TableAddress;

    [JsonProperty("tableNonce", NullValueHandling = NullValueHandling.Ignore)]
    public string TableNonce; // u64 as decimal string

    [JsonProperty("hostFmvs", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HostFmvs; // one per card mint, in cardMints order

    [JsonProperty("expiry", NullValueHandling = NullValueHandling.Ignore)]
    public string Expiry; // unix seconds as string

    [JsonProperty("minBps", NullValueHandling = NullValueHandling.Ignore)]
    public int MinBps;

    [JsonProperty("maxBps", NullValueHandling = NullValueHandling.Ignore)]
    public int MaxBps;

    [JsonProperty("keepAfterWin", NullValueHandling = NullValueHandling.Ignore)]
    public bool KeepAfterWin;

    [JsonProperty("ed25519", NullValueHandling = NullValueHandling.Ignore)]
    public ChainInstructionDescriptor Ed25519; // signature + message only — no create_table ix inside

    /// <summary>
    /// ALT registry addition (issue #101): ALT entries for the host's own cardMints (orderedMints
    /// at prepare time). create_table itself has no card-PDA accounts (only writes nCards/hostFmvs
    /// to data, confirmed via the ed25519 attestation) — cache this on the host side until a later
    /// instruction that *does* touch host BagCard PDAs needs it (see join_game's own doc comment,
    /// §5.3 of the handoff doc — host-card lookups, if ever added to join_game's remaining
    /// accounts, must come from here, not be re-derived).
    /// </summary>
    [JsonProperty("cardLookups", NullValueHandling = NullValueHandling.Ignore)]
    public List<CardLookup> CardLookups;

    [JsonProperty("globalAlt", NullValueHandling = NullValueHandling.Ignore)]
    public string GlobalAlt;

    // type == "confirmed" (also carries PreparationId above)
    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    // type == "error"
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:sitdown / pvp:standup (P2) ----------------

/// <summary>Response for both pvp:sitdown ("table.seat" populated) and pvp:standup ("table.seat" null) — sheet confirms both use this same {type:"ok", table} shape.</summary>
public class PvpSitdownResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "ok"

    [JsonProperty("table", NullValueHandling = NullValueHandling.Ignore)]
    public PvpTableState Table;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:join-table (P2) ----------------

/// <summary>Same prepare/resume shape as PvpCreateTableRequest, scoped to an existing table.</summary>
public class PvpJoinTableRequest
{
    [JsonProperty("action")] public string Action = "prepare"; // "prepare" | "resume"

    [JsonProperty("clientRequestId", NullValueHandling = NullValueHandling.Ignore)]
    public string ClientRequestId; // uuid, action == "prepare" only

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId; // action == "prepare" only

    [JsonProperty("cardMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> CardMints; // 1..8 unique mints, action == "prepare" only

    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId; // action == "resume" only
}

/// <summary>
/// pvp:join-table's response — target shape per the sheet (server ⚠️ NOTE: as of this sheet
/// revision the join_table code path itself hasn't been switched over yet and still returns
/// the older full-instructions descriptor shape used before pvp:create-table's own equivalent
/// migration; treat this as the contract to build against once that lands, but verify the
/// live shape first). type="prepared": field data (gameIndex, hostFmvs, joinerFmvs,
/// serverSeedHash, expiry) + Ed25519 descriptor — client builds joinGameIx() the same way
/// create-table builds createTableIx() (CU limit + heap frame + Ed25519 prepended, Ed25519
/// immediately before join_game). serverSeedHash is the per-game commitment (a fresh CSPRNG
/// seed per join, hex 64 chars) — the-collector-smart-contract PR #24 moved it here from
/// create_table; it's the actual on-chain Game.server_seed_hash for this match, NOT the same
/// value as Table.last_server_seed_hash (which now records the *previous* game's commitment,
/// used only as an on-chain reuse tripwire). type="confirmed": after webhook GameJoined,
/// status="awaiting_eos_commit" (no EOS fields yet — Phase 4 resolves those at P2 join + 6
/// blocks). type="eos_commit_blocked": host FMV snapshot no longer matches on-chain truth
/// (TRUSTED_STATE_MISMATCH).
/// </summary>
public class PvpJoinTableResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared" | "confirmed" | "eos_commit_blocked" | "error"

    // type == "prepared"
    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId;

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    [JsonProperty("tableAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string TableAddress;

    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    [JsonProperty("gameIndex", NullValueHandling = NullValueHandling.Ignore)]
    public string GameIndex; // table.game_counter at join time

    [JsonProperty("hostFmvs", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HostFmvs; // immutable snapshot taken at create time

    [JsonProperty("joinerFmvs", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> JoinerFmvs;

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash; // hex 64 chars, matches /^[0-9a-f]{64}$/i — per-game commitment (PR #24)

    [JsonProperty("expiry", NullValueHandling = NullValueHandling.Ignore)]
    public string Expiry;

    [JsonProperty("ed25519", NullValueHandling = NullValueHandling.Ignore)]
    public ChainInstructionDescriptor Ed25519;

    /// <summary>
    /// ALT registry addition (issue #101): ALT entries for the JOINER's own cardMints
    /// (orderedJoinerMints) only — does NOT include the host's mints (see PvpCreateTableResponse's
    /// CardLookups doc comment). Client builds join_game with each joiner BagCard PDA present here
    /// resolved via lookup; any PDA missing from this list falls back to a plain account (normal —
    /// ALT registration is async right after deposit, not an error, no retry/block).
    /// </summary>
    [JsonProperty("cardLookups", NullValueHandling = NullValueHandling.Ignore)]
    public List<CardLookup> CardLookups;

    [JsonProperty("globalAlt", NullValueHandling = NullValueHandling.Ignore)]
    public string GlobalAlt;

    // type == "confirmed" | "eos_commit_blocked"
    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "awaiting_eos_commit" | "eos_commit_blocked"

    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId;

    [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)]
    public string Reason; // "TRUSTED_STATE_MISMATCH", type == "eos_commit_blocked" only

    // type == "error"
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:cancel-table (P1) ----------------
// Phase 5: Implemented. Host-only; works both pre-join (table Open, no P2 yet) and post-match
// (table Closed — reads from DB so it still works after the runtime table object is evicted
// 60s post-match). Rate limit 5 req/30s/user; redis lock 5s/table guards against double-submit.
// Errors arrive on pvp:error: NOT_HOST, TABLE_NOT_FOUND, TABLE_NOT_CANCELLABLE,
// TABLE_CANCELLING, ONCHAIN_STATE_MISMATCH.

/// <summary>Host cancels/closes a table. Unlocks Bag cards once the resulting stop_table/release_stake tx confirms.</summary>
public class PvpCancelTableRequest
{
    [JsonProperty("tableId")] public string TableId;
}

/// <summary>
/// Immediate ack for pvp:cancel-table — server hands back an unsigned stop_table +
/// release_stake instruction pair the host must sign and broadcast together in ONE atomic
/// transaction, signed/sent by ContractManager.SubmitCancelTableAsync (see
/// LobbySceneUI.HandleCancelTableResponse). Once the chain
/// confirms HostStopped, the actual table closure arrives as a normal
/// pvp:table-update {change:"closed", reason:"SELF_CLOSE", table:null} push (see
/// PvpTableUpdateEvent) — not a second push on this event — plus a bag:state update if a
/// stake was released.
/// </summary>
public class PvpCancelTableResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared"

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    [JsonProperty("instructions", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChainInstructionDescriptor> Instructions; // exactly 2: stop_table, release_stake

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:close-table (P1) ----------------
// To-Do server-side: the gateway currently always replies with pvp:error
// {code:"ONCHAIN_ACTION_REQUIRED"} because close_table on-chain wiring isn't shipped yet
// (unlike pvp:cancel-table above, which Phase 5 already implemented). The request/response
// shapes below are the sheet's documented target, not what a live server returns today — see
// SocketEvents.PvpCloseTable.

/// <summary>Host closes a table after a win when keepUntilHostLoses is ON (or anytime Open with no seat).</summary>
public class PvpCloseTableRequest
{
    [JsonProperty("tableId")] public string TableId;
}

public class PvpCloseTableResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "closed"

    [JsonProperty("table", NullValueHandling = NullValueHandling.Ignore)]
    public PvpTableState Table;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:new-game (listen only, global) ----------------

/// <summary>
/// pvp:new-game — global toast pushed to every connected socket (no room, no auth) the moment a
/// new PvP table is confirmed on-chain and opens for an opponent. Source: Docs/PostmanDoc/
/// Endpoint-Design.xlsx, "Supporting Events" sheet, row "PvP table created". "change" is always
/// "created" and table.status is always "open" here — the server only emits this event for that
/// one case (see SocketEvents.PvpNewGame); use OnPvpTableUpdate for every other lifecycle change.
/// </summary>
public class PvpNewGameEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "table_update"

    [JsonProperty("change", NullValueHandling = NullValueHandling.Ignore)]
    public string Change; // "created"

    [JsonProperty("table", NullValueHandling = NullValueHandling.Ignore)]
    public PvpTableState Table;

    [JsonProperty("seat", NullValueHandling = NullValueHandling.Ignore)]
    public PvpSeat Seat; // null — this push always fires before anyone has joined/seated

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pvp:p2-joined (listen only, host-personal) ----------------

/// <summary>
/// pvp:p2-joined — private push to the table host (P1) alone, once P2's join transaction is
/// confirmed on-chain and the projection DB commit succeeds (not at sitdown/seat-hold time, and
/// not for a rejected/blocked join). Source: Docs/PostmanDoc/Endpoint-Design.xlsx, "Supporting
/// Events" sheet, row "PvP P2 joined". Room user:{hostUserId} — no subscribe needed, JWT-authed
/// sockets auto-join their personal room at handshake; hostUserId itself is stripped from the
/// payload before it reaches the client (routing only). Replaces pvp:host-table-sitdown outright
/// (no old alias — see PvpP2JoinedJoiner). No matchNumberId yet (PvpMatch is only created after
/// the join tx confirms on-chain). Not a "table_update"-style envelope — this event carries a
/// flat payload with no "type" discriminator.
/// </summary>
public class PvpP2JoinedEvent
{
    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalFmv; // combined P1+P2 FMV of the confirmed join (was host-only under the old event) — decimal 6dp, same format as insuredValue

    [JsonProperty("joiner", NullValueHandling = NullValueHandling.Ignore)]
    public PvpP2JoinedJoiner Joiner;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>No expiresAt/timeoutSec here (unlike the old pvp:host-table-sitdown's joiner) — by the time this fires the join is already confirmed, so there's no seat-hold deadline left to carry.</summary>
public class PvpP2JoinedJoiner
{
    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId;

    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("displayName", NullValueHandling = NullValueHandling.Ignore)]
    public string DisplayName; // username, falls back to truncated wallet (e.g. "7xKX...gAsU") if unset

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar; // nullable

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs shared across more than one socket event group (e.g. PvpTableState is used by both
/// Room/Table and, via PvpWinChance, PvP Match). Group-specific DTOs live in each group's
/// own *SocketModels.cs file instead — see SocketEvents.cs for the full group list.
///
/// See SocketEvents.cs's doc comment for sourcing/confidence notes that apply to every DTO
/// in this project: built from Docs/PostmanDoc/Endpoint-Design.xlsx examples, not
/// live-tested, [JsonExtensionData] bags catch anything unmodeled.
/// </summary>

public class SubscribeRequest
{
    [JsonProperty("action")] public string Action = "subscribe"; // "subscribe" | "unsubscribe"
}

public class TableIdRequest
{
    [JsonProperty("tableId")] public string TableId;
}

/// <summary>A reserved-but-not-yet-joined table seat. 300s TTL confirmed by the PvP Flow sheet.</summary>
public class PvpSeat
{
    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId;

    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("expiresAt", NullValueHandling = NullValueHandling.Ignore)]
    public string ExpiresAt; // ISO datetime

    [JsonProperty("timeoutSec")] public int TimeoutSec;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar; // path, resolve via AvatarLoader

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>The p1/p2 slot embedded in a table object.</summary>
public class PvpPlayerSlot
{
    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PvpTableCard> Cards;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar; // path, resolve via AvatarLoader

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One of PvpPlayerSlot.Cards' entries — confirmed against a live server response (previously undocumented). Enough to build a CardTileData directly (see LobbyTableData.ResolveCards) without needing CardDataCache to have already seen the mint. Files/MetadataUrl/Category/CollectionAddress mirror the richer shape PveSocketModels.cs's PveGameHandCard was widened to carry (BagCard-style: Files[0] front/redundant with ImageUrl, Files[1] back/shiny variant) — every one of these (including Files/MetadataUrl/Category/CollectionAddress) is now confirmed by a live pvp:join-room capture, though not every card in a given push carries all of them (e.g. a card with no off-chain metadata yet only sends cardMint/name/imageUrl/files/insuredValue).</summary>
public class PvpTableCard
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string CardMint;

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
    public string InsuredValue;

    [JsonProperty("alive", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Alive; // parity with PveGameHandCard.Alive — PvP tracks elimination separately (GameEliminatedCard/EliminatedMints), so nothing currently reads this

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>Used by both Room/Table (PvpTableState) and PvP Match (elimination push).</summary>
public class PvpWinChance
{
    [JsonProperty("p1", NullValueHandling = NullValueHandling.Ignore)]
    public int? P1;

    [JsonProperty("p2", NullValueHandling = NullValueHandling.Ignore)]
    public int? P2;
}

/// <summary>
/// The "table" object shared by pvp:join-room, pvp:table-update, pvp:sitdown, and
/// pvp:standup responses. Note pvp:create-table/pvp:join-table no longer echo this shape on
/// their own ack — those two now go through a prepare/resume flow that returns flat
/// tableNonce/serverSeedHash/ed25519 fields instead (see RoomTableSocketModels.cs's
/// PvpCreateTableResponse/PvpJoinTableResponse). Not every field is present on every
/// response — e.g. Seat is null once nobody has sat down.
/// </summary>
public class PvpTableState
{
    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId;

    [JsonProperty("mode", NullValueHandling = NullValueHandling.Ignore)]
    public string Mode; // "AUTO" (lobby snapshot) | "PVP" | "BOT" (Quick Play, on game snapshots)

    [JsonProperty("matchId", NullValueHandling = NullValueHandling.Ignore)]
    public string MatchId; // nullable — set once a match (PvpMatch) exists for this table

    [JsonProperty("matchIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? MatchIndex; // table.game_counter at match creation time

    [JsonProperty("onchainState", NullValueHandling = NullValueHandling.Ignore)]
    public string OnchainState; // P1Setup | P1Ready | P2Setup | P2Ready | InProgress | Settled | Cancelled (Game State Machine sheet)

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // open | seated | starting | in_progress | finished | cancelled | closed (+ p2_sitting/eliminating/claimable/claimed per the UI-status table)

    [JsonProperty("keepUntilHostLoses", NullValueHandling = NullValueHandling.Ignore)]
    public bool? KeepUntilHostLoses; // default true at create; nullable since not every push carries it — see MergeFrom

    [JsonProperty("minValuePct", NullValueHandling = NullValueHandling.Ignore)]
    public double? MinValuePct; // P2 band floor, 1..100 — server can send fractional percentages (e.g. 111.11), not just whole numbers

    [JsonProperty("maxValuePct", NullValueHandling = NullValueHandling.Ignore)]
    public double? MaxValuePct; // P2 band ceiling, 1..200 — server can send fractional percentages (e.g. 111.11), not just whole numbers

    [JsonProperty("p1", NullValueHandling = NullValueHandling.Ignore)]
    public PvpPlayerSlot P1;

    [JsonProperty("p2", NullValueHandling = NullValueHandling.Ignore)]
    public PvpPlayerSlot P2;

    [JsonProperty("seat", NullValueHandling = NullValueHandling.Ignore)]
    public PvpSeat Seat;

    [JsonProperty("winChance", NullValueHandling = NullValueHandling.Ignore)]
    public PvpWinChance WinChance; // null until p2 exists

    [JsonProperty("hostWin", NullValueHandling = NullValueHandling.Ignore)]
    public bool? HostWin; // not shown in this sheet revision's examples, but relied on by LobbyTableData/LobbyTable UI — kept; nullable since not every push carries it — see MergeFrom

    // Confirmed by a live pvp:join-room capture, "waiting" list only: an AUTO-mode table already
    // sitting P1Ready (status "open", no P2 yet) can carry its own pre-computed elimination
    // countdown, same fields PveGameEvent's own "state" snapshot carries (EosBlockNumber/
    // TotalWaves — see PveSocketModels.cs) but named/shaped slightly differently here, so kept as
    // their own fields rather than reusing that class. Null on every "live" (already-matched)
    // table seen so far.
    [JsonProperty("eosTargetBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosTargetBlockNumber; // u64 as decimal string — same string-not-number wire convention as RestModels.cs's PvpHistoryDetail.EosTargetBlockNumber

    [JsonProperty("eosEliminationStartsAt", NullValueHandling = NullValueHandling.Ignore)]
    public string EosEliminationStartsAt; // ISO datetime

    [JsonProperty("secondsUntilStart", NullValueHandling = NullValueHandling.Ignore)]
    public int? SecondsUntilStart;

    [JsonProperty("totalWaves", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalWaves;

    [JsonProperty("waveIntervalMs", NullValueHandling = NullValueHandling.Ignore)]
    public int? WaveIntervalMs;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;

    /// <summary>
    /// Layers fresh (a newly-deserialized push) onto this instance, only overwriting fields fresh
    /// actually carries — mirrors BattleMatchData.MergeFrom's shape/reasoning. Needed because this
    /// class's own doc comment already admits "not every field is present on every response", but
    /// LobbyManager.HandleTableUpdate used to do a wholesale `_tables[id] = evt.Table` replace: a
    /// sparse push (e.g. a "sitdown" change that only re-sends Seat) would silently blank out
    /// P1/P2/WinChance/etc. from the cached table and regress the live lobby list.
    ///
    /// P2/Seat/WinChance are the exception: unlike the other fields, going back to null is a
    /// real state for these three (P2 stands up, a reserved seat expires/clears, WinChance
    /// resets once P2 is gone) — so they're always replaced with fresh's value, null included,
    /// instead of guarded like the sparse-safe fields above.
    /// </summary>
    public void MergeFrom(PvpTableState fresh)
    {
        if (fresh == null) return;

        if (fresh.Mode != null) Mode = fresh.Mode;
        if (fresh.MatchId != null) MatchId = fresh.MatchId;
        if (fresh.MatchIndex.HasValue) MatchIndex = fresh.MatchIndex;
        if (fresh.OnchainState != null) OnchainState = fresh.OnchainState;
        if (fresh.Status != null) Status = fresh.Status;
        if (fresh.KeepUntilHostLoses.HasValue) KeepUntilHostLoses = fresh.KeepUntilHostLoses;
        if (fresh.MinValuePct.HasValue) MinValuePct = fresh.MinValuePct;
        if (fresh.MaxValuePct.HasValue) MaxValuePct = fresh.MaxValuePct;
        if (fresh.P1 != null) P1 = fresh.P1;
        P2 = fresh.P2;
        Seat = fresh.Seat;
        WinChance = fresh.WinChance;
        if (fresh.HostWin.HasValue) HostWin = fresh.HostWin;
        if (fresh.EosTargetBlockNumber != null) EosTargetBlockNumber = fresh.EosTargetBlockNumber;
        if (fresh.EosEliminationStartsAt != null) EosEliminationStartsAt = fresh.EosEliminationStartsAt;
        if (fresh.SecondsUntilStart.HasValue) SecondsUntilStart = fresh.SecondsUntilStart;
        if (fresh.TotalWaves.HasValue) TotalWaves = fresh.TotalWaves;
        if (fresh.WaveIntervalMs.HasValue) WaveIntervalMs = fresh.WaveIntervalMs;
    }
}

/// <summary>
/// An unsigned transaction instruction descriptor the client must incorporate when building
/// and signing a Solana transaction — shared shape across Bag's deposit/withdraw
/// transactions and PvP's create-table/join-table ed25519 pre-instruction (see
/// BagSocketModels.cs's BagTransaction/BagDepositPlayerAccount and
/// RoomTableSocketModels.cs's PvpCreateTableResponse/PvpJoinTableResponse). "accounts" isn't
/// pinned down further in any example seen so far (shown as "[]" or "[...]").
/// </summary>
public class ChainInstructionDescriptor
{
    [JsonProperty("programAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string ProgramAddress;

    [JsonProperty("dataBase64", NullValueHandling = NullValueHandling.Ignore)]
    public string DataBase64;

    [JsonProperty("accounts", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> Accounts;

    /// <summary>
    /// ALT registry addition (issue #101): every distinct Address Lookup Table this
    /// instruction's "accounts" reference via a {lookup:{...}} entry. Merge/dedupe across every
    /// instruction in a transaction before compiling — don't just take the first instruction's
    /// list (see ChainInstructionBridge and CollectorVersionedTransaction).
    /// </summary>
    [JsonProperty("addressLookupTables", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> AddressLookupTables;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// ALT registry addition (issue #101): a mint that already has a permanent Address Lookup Table
/// entry registered (registration runs async right after deposit, so a just-deposited mint may
/// not appear here yet — that's expected, not an error; the client falls back to a plain account
/// for any mint missing from the list it was given).
/// </summary>
public class CardLookup
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("altAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string AltAddress;

    [JsonProperty("altIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int AltIndex;
}

/// <summary>
/// Shared by pvp:error and game:error — the sheet states they use the identical PvpSocketError
/// shape. Known codes per the sheet (21 total): VALIDATION_ERROR, BAG_CARD_NOT_AVAILABLE,
/// TABLE_NOT_FOUND, TABLE_NOT_JOINABLE, INVALID_JOIN, SEAT_REQUIRED, TABLE_TAKEN,
/// VALUE_RANGE_VIOLATION, VALUE_FLOOR_VIOLATION, FMV_UNAVAILABLE, FMV_INVALID,
/// FMV_OUT_OF_RANGE, PLAYER_ACCOUNT_MISMATCH, ORACLE_UNAVAILABLE, PREPARATION_NOT_FOUND,
/// PREPARATION_PAYLOAD_MISMATCH, PREPARATION_EXPIRED, PREPARATION_STATE_CONFLICT,
/// ONCHAIN_STATE_MISMATCH, ONCHAIN_ACTION_REQUIRED, INTERNAL_ERROR.
/// </summary>
public class PvpErrorPayload
{
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("tableId", NullValueHandling = NullValueHandling.Ignore)]
    public string TableId; // optional

    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId; // optional — set when the error relates to an in-flight pvp:create-table/pvp:join-table prepare/resume

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

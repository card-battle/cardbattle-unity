using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the PvE group (SocketEvents.PveVault/PveCardLock/PveQuote/PveCreate/PveGame/
/// PveError) — playing against the House instead of another player. Replaces the old
/// speculative "Quick Play / Bot Vault" design (bot:vault/bot:quote/bot:card-lock/bot:select/
/// bot:error, all Status=To-Do and never implemented) — the sheet renamed the whole flow to
/// pve:* and every row is now Status=Implemented. Source: Docs/PostmanDoc/Endpoint-Design.xlsx,
/// "PvE Flow" sheet. The Gameplay Overview sheet's own flow narrative and Event Index both
/// still describe the old bot:* design (To-Do) — that's stale prose lagging this detail sheet
/// (same "trust the detailed sheet" call as BagErrorPayload's/SocketEvents.GameState's doc
/// comments), not a live contradiction to reconcile.
///
/// Client on-chain responsibility after pve:create's "prepared" response mirrors pvp:create-table:
/// build the QuickPlay instruction (Assets/Scripts/Network/Blockchain/TheCollector/Instructions/
/// CollectorGameInstructions.cs's QuickPlay/QuickPlayArgs, game PDA = CollectorPda.QuickGame),
/// prepend the Ed25519 descriptor from this response immediately before it, sign, submit — same
/// shape as RoomTableSocketModels.cs's PvpCreateTableResponse, just a different on-chain ix.
/// </summary>

// ---------------- pve:vault ----------------

/// <summary>
/// pve:vault's response envelope. type="state": full snapshot on subscribe (Sets). type="update":
/// broadcast to pve-vault-room on any lock/release/cancel/TTL-expire/disconnect-release
/// (occupancy-gated — only sent while someone is in the room), carrying just the changed Cards
/// (mint/locked/lockedByMe — LockedByMe is computed per-recipient socket, true only for whoever
/// holds the lock). type="unsubscribed": the unsubscribe ack. Subscribing also starts tracking
/// the connection for cleanup-on-disconnect; unsubscribing does NOT release any lock already
/// held (locks only end via release/cancel/TTL-expire/disconnect).
/// </summary>
public class PveVaultEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "update" | "unsubscribed"

    [JsonProperty("sets", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveVaultSet> Sets; // type == "state" only

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveVaultCard> Cards; // type == "update" only (delta — mint/locked/lockedByMe)

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One House card set (e.g. "House Set 1") — Active gates whether its cards are currently offerable.</summary>
public class PveVaultSet
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id; // uuid

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("active")] public bool Active;

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveVaultCard> Cards;

    [JsonProperty("packs", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveVaultPack> Packs;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>A House card — same identity/value fields as PvpClaimStateCard/BagCard, plus soft-lock state. InsuredValue is a micro-USDC decimal string per the sheet. Files/MetadataUrl/Category/CollectionAddress are confirmed by a real captured {type:"state"} push (not yet reflected in Endpoint-Design.xlsx's PvE Flow sheet example, which still only shows mint/name/imageUrl/insuredValue/locked/lockedByMe) — same BagCard-style shape PveGameHandCard was already widened to carry (see that class's doc comment), Files[0] is the front image (redundant with ImageUrl), Files[1] the back/shiny variant.</summary>
public class PveVaultCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files; // see class doc comment — not yet in the sheet's example

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl; // see class doc comment — not yet in the sheet's example

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category; // see class doc comment — not yet in the sheet's example

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress; // see class doc comment — not yet in the sheet's example

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public string InsuredValue;

    [JsonProperty("locked", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Locked;

    [JsonProperty("lockedByMe", NullValueHandling = NullValueHandling.Ignore)]
    public bool? LockedByMe; // computed per-recipient socket — only true for the locking user

    [JsonProperty("lockedByName", NullValueHandling = NullValueHandling.Ignore)]
    public string LockedByName; // default null — display name of whoever holds the lock, meaningful only when Locked is true and LockedByMe isn't

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>A pre-bundled group of House mints the user can pick as a single playable unit — shape beyond these fields not detailed further by the sheet.</summary>
public class PveVaultPack
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("mintList", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> MintList;

    [JsonProperty("playable")] public bool Playable;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pve:card-lock ----------------

/// <summary>
/// Soft-lock (or release, or release-all) one House mint while picking cards — first writer
/// wins. TTL 300s; any valid lock/release refreshes the caller's *entire* selection to the same
/// new expiry. Max 8 mints/user. Mint is omitted for action=="cancel" (releases every lock the
/// caller currently holds in one call — same code path as a socket disconnect).
/// </summary>
public class PveCardLockRequest
{
    [JsonProperty("action")] public string Action; // "lock" | "release" | "cancel"

    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint; // action == "lock" | "release" only
}

/// <summary>
/// pve:card-lock's direct ack — type="locked"/"released" echo Mint, type="cancelled" carries
/// nothing else. The lock-state delta itself (for this card and every other socket watching) is
/// a separate PveVaultEvent {type:"update"} broadcast to pve-vault-room, not part of this ack.
/// </summary>
public class PveCardLockAck
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "locked" | "released" | "cancelled"

    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint; // type == "locked" | "released" only

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pve:quote ----------------

/// <summary>Read-only win-chance preview before creating a game — no on-chain state created.</summary>
public class PveQuoteRequest
{
    [JsonProperty("userMints")] public List<string> UserMints;
    [JsonProperty("houseMints")] public List<string> HouseMints;
}

/// <summary>Complement-elimination win chance: userWinProb = userFmvTotal / totalFmv (and houseWinProb = the complement), from each side's real insuredValue.</summary>
public class PveQuoteResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "quote"

    [JsonProperty("userWinProb")] public double UserWinProb;
    [JsonProperty("houseWinProb")] public double HouseWinProb;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pve:create ----------------

/// <summary>
/// Single call that does everything pvp:create-table's prepare does, but for a PvE game:
/// validates both sides (userMints must be the caller's own Bag Available cards; houseMints
/// must already be soft-locked by the caller), snapshots FMV, derives the game PDA, and gets an
/// Ed25519 oracle proof (tag "collector:fmv-quickplay:v1"). action=="resume" replays an
/// unexpired preparation's exact saved response rather than re-deriving it.
/// </summary>
public class PveCreateRequest
{
    [JsonProperty("action")] public string Action = "prepare"; // "prepare" | "resume"

    [JsonProperty("userMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> UserMints; // action == "prepare" only

    [JsonProperty("houseMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HouseMints; // action == "prepare" only

    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId; // action == "resume" only
}

/// <summary>
/// pve:create's response. type=="prepared": field data + Ed25519 descriptor for the client to
/// build/sign/submit the QuickPlay instruction itself (see this file's class doc comment) — the
/// server never submits anything on-chain. There's no separate "confirmed" push on this event
/// afterward (unlike pvp:create-table) — confirmation instead arrives as PveGameEvent
/// {type:"joined"} on SocketEvents.PveGame, in the pve-user:{userId} room the client should join
/// right after receiving "prepared" (before signing) since that room doesn't exist yet once
/// GameJoined lands. The sheet's error example for this event has no "type" field at all (just
/// bare {code,message,details}) — Code/Message/Details below cover that case too; check Code !=
/// null when Type is empty to detect it, same ambiguity as PvpCreateTableResponse callers should
/// already be prepared for on other events. ORACLE_EXPIRY_SECONDS=180.
/// </summary>
public class PveCreateResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared" (no explicit "error" type observed — see class doc comment)

    [JsonProperty("preparationId", NullValueHandling = NullValueHandling.Ignore)]
    public string PreparationId;

    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    [JsonProperty("gameIndex", NullValueHandling = NullValueHandling.Ignore)]
    public string GameIndex; // quick_play_counter at prepare time, as a decimal string

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash;

    [JsonProperty("userMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> UserMints;

    [JsonProperty("houseMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HouseMints;

    [JsonProperty("userFmvs", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> UserFmvs; // one per userMints entry, in order

    [JsonProperty("houseFmvs", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HouseFmvs; // one per houseMints entry, in order

    [JsonProperty("userFmvTotal", NullValueHandling = NullValueHandling.Ignore)]
    public string UserFmvTotal;

    [JsonProperty("houseFmvTotal", NullValueHandling = NullValueHandling.Ignore)]
    public string HouseFmvTotal;

    [JsonProperty("expiry", NullValueHandling = NullValueHandling.Ignore)]
    public string Expiry; // unix seconds as string

    [JsonProperty("ed25519", NullValueHandling = NullValueHandling.Ignore)]
    public ChainInstructionDescriptor Ed25519; // signature + message only — no QuickPlay ix inside

    [JsonProperty("oracleMessageHex", NullValueHandling = NullValueHandling.Ignore)]
    public string OracleMessageHex;

    /// <summary>
    /// ALT registry addition (issue #101): ALT entries covering both userMints and houseMints that
    /// already have a registered lookup entry. Client builds QuickPlay's remaining accounts (user
    /// cards then house cards) resolving each PDA present here via lookup; any mint missing from
    /// this list falls back to a plain account (normal, not an error).
    /// </summary>
    [JsonProperty("cardLookups", NullValueHandling = NullValueHandling.Ignore)]
    public List<CardLookup> CardLookups;

    [JsonProperty("globalAlt", NullValueHandling = NullValueHandling.Ignore)]
    public string GlobalAlt;

    // Error — see class doc comment for why there's no confirmed "type" value alongside these.
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pve:game ----------------

public class PveGameSubscribeRequest
{
    [JsonProperty("action")] public string Action; // "subscribe" | "unsubscribe"

    // PR #90: schema is now .strict() with NO gameAddress field — subscribe is owner-only,
    // resolved from the caller's JWT (findActiveGameByUser), not the mint/address they send.
    // Including gameAddress here throws VALIDATION_ERROR.
}

/// <summary>
/// pve:game multiplexes 8 payload shapes onto one event name (mirrors GameStateEvent's own
/// multiplexing rationale): type=="joined" is a one-time S→C push (in pve-user:{userId}, joined
/// right after pve:create's "prepared" response) confirming the client's just-submitted
/// QuickPlay tx landed on-chain — always arrives before any of the others, so the client can
/// switch off a "waiting for confirmation" screen. type=="eos_committed" (NEW in PR #90) fires
/// once the oracle commits the EOS block for a game still STARTING, forwarded to
/// pve-game:{gameId} (a reconnect that missed it instead sees the same signal via a "state"
/// snapshot's own Phase=="EOS_COMMITTED"). type=="unsubscribed" is the C→S unsubscribe ack.
/// type=="state" is now returned DIRECTLY as the subscribe response itself (PR #90 removed the
/// old separate {type:"subscribed"} ack — subscribing IS receiving the full snapshot), and is
/// also resent on-demand any time the client re-subscribes (e.g. reconnect) — critical since
/// Winner/Result stay null here until the server's own reveal animation completes, even if the DB
/// already says FINISHED (see Docs/PostmanDoc/quick-play-pve-spec-implement.md RULE-17). Reusing
/// this class for "state" isn't wire-accurate for every field: its own userCards/houseCards carry
/// {mint,name,imageUrl,fmv,alive}[], not the bare mint strings "result" sends under the same key
/// — see UserCardsRaw/HouseCardsRaw below.
///
/// type=="countdown"/"elimination"/"result" are the realtime pushes in pve-game:{gameId}
/// afterward — 10s fixed countdown, then one elimination wave every 7s, finally a terminal
/// result. Result (state's own nested field) is now wire-identical to a live "result" push's flat
/// fields — see PveGameResultEvent's own doc comment. type=="voided" fires (to both
/// pve-game:{gameId} and the caller's own pve-user:{userId} room, in case voiding happens before
/// the client even subscribes) when the operator cancels a game that couldn't settle due to
/// missing EOS/oracle data in time — cards return to Available, no winner, no rake.
///
/// elimination/countdown can be redelivered at-least-once — dedupe by Wave. result MUST be
/// deduped by EventId specifically (not GameId or arrival order), since a retry resends the
/// identical payload (see Docs/PostmanDoc/quick-play-pve-client-integration.md §7.3).
///
/// Card metadata (name/imageUrl) appears only in "state"'s own userCards/houseCards (PR #90,
/// fail-soft: empty string when the catalog lookup misses, snapshot never fails outright) — every
/// other card reference on this channel (EliminatedCard/RemainingCards/"result"'s own mint
/// strings) stays bare-mint-only, look up display data elsewhere (e.g. PveVaultCard/BagCard
/// caches) same as before. Subscribing is now owner-only and addressless (PR #90) — a user with
/// no active Quick Play game gets no room joined at all, instead PveErrorPayload
/// {code:"GAME_NOT_FOUND", message:"No active Quick Play game"} on SocketEvents.PveError; there is
/// no more spectator-by-gameAddress role.
/// </summary>
public class PveGameEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "joined" | "eos_committed" | "unsubscribed" | "state" | "countdown" | "elimination" | "result" | "voided"

    [JsonProperty("gameId", NullValueHandling = NullValueHandling.Ignore)]
    public string GameId; // internal id — present on every Type except "unsubscribed"

    [JsonProperty("gameNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string GameNumber; // "state" only (PR #90, renamed from matchNumberId) — system-wide autoincrement, parity with GameStateEvent.MatchNumberId for PvP

    // type == "joined" | "eos_committed" only — "state" carries the same on-chain address under
    // a differently-named key, OnchainGameAddress below (inconsistent wire naming, not a typo).
    [JsonProperty("gameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string GameAddress;

    // type == "state" (full snapshot on subscribe) — also type == "eos_committed" for EosBlockNumber alone.
    [JsonProperty("onchainGameAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string OnchainGameAddress; // PR #90 — same on-chain address as GameAddress above, just under this key for "state"

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "STARTING" | "IN_PROGRESS" | "FINISHED" | "EOS_COMMIT_BLOCKED" | "VOIDED"

    [JsonProperty("phase", NullValueHandling = NullValueHandling.Ignore)]
    public string Phase; // "PREPARING" | "EOS_COMMITTED" | "COUNTDOWN" | "IN_PROGRESS" | "FINISHED" | "VOIDED" — EOS_COMMITTED added PR #90

    [JsonProperty("currentWave", NullValueHandling = NullValueHandling.Ignore)]
    public int? CurrentWave; // 0 == no card eliminated yet

    [JsonProperty("totalWaves", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalWaves;

    [JsonProperty("eliminatedCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveGameEliminatedCardEntry> StateEliminatedCards; // the running history as of this snapshot — distinct from EliminatedCard below (an "elimination" push's own single newest card)

    [JsonProperty("waves", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveGameWaveEntry> Waves; // "state" only (PR #90) — full per-wave fairness log (draw/totalWeight/weights) as of this snapshot, available immediately on (re)subscribe instead of only accumulating from live "elimination" pushes

    [JsonProperty("serverSeedHash", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeedHash; // "state" only (PR #90) — provably-fair commitment, revealed as ServerSeed once terminal (Result/ServerSeed below)

    [JsonProperty("nonce", NullValueHandling = NullValueHandling.Ignore)]
    public string Nonce; // "state" only (PR #90)

    [JsonProperty("eosBlockNumber", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockNumber; // "state" and "eos_committed"

    [JsonProperty("eosBlockHash", NullValueHandling = NullValueHandling.Ignore)]
    public string EosBlockHash; // "state" only (PR #90)

    [JsonProperty("nextWaveAt", NullValueHandling = NullValueHandling.Ignore)]
    public string NextWaveAt; // ISO timestamp, null once finished/voided

    [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)]
    public PveGameResultEvent Result; // non-null only once the reveal animation has completed server-side, even for a game that's actually long finished — PR #90: wire-identical shape to a live "result" push, see PveGameResultEvent

    // type == "countdown". Also confirmed by a real captured "eos_committed" push (not yet in
    // Endpoint-Design.xlsx) — same secondsRemaining/startsAt shape pvp:table-update's own
    // "eos_committed" uses (see PvpTableUpdateEvent). Seeds QuickTableGroup2UI's countdown
    // deadline (see HandlePveGameEvent).
    [JsonProperty("secondsRemaining", NullValueHandling = NullValueHandling.Ignore)]
    public int? SecondsRemaining;

    [JsonProperty("wave", NullValueHandling = NullValueHandling.Ignore)]
    public int? Wave; // "countdown": always 0. "elimination": 1-indexed.

    [JsonProperty("startsAt", NullValueHandling = NullValueHandling.Ignore)]
    public string StartsAt;

    // type == "elimination"
    [JsonProperty("eliminatedCard", NullValueHandling = NullValueHandling.Ignore)]
    public PveGameCardRef EliminatedCard;

    [JsonProperty("remainingCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveGameCardRef> RemainingCards; // Side populated here ("house" | "user"), unlike EliminatedCard

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> Weights; // documented as {cardMint, weight}[] but the scheduler always returns [] currently — don't rely on this field

    [JsonProperty("draw", NullValueHandling = NullValueHandling.Ignore)]
    public string Draw; // PR #90's own "elimination" example no longer shows this at the push's top level (moved into "state"'s own StateEliminatedCards/Waves entries instead) — left modeled in case a live push still sends it, but don't rely on it; prefer the next "state" snapshot's Waves for confirmed per-wave draw/totalWeight

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight; // see Draw's own doc comment

    [JsonProperty("winChance", NullValueHandling = NullValueHandling.Ignore)]
    public PveWinChance WinChance; // "state" (current) and "elimination" (post-wave) — percent, by cards still alive

    [JsonProperty("animationTiming", NullValueHandling = NullValueHandling.Ignore)]
    public GameAnimationTiming AnimationTiming; // reuses PvpMatchSocketModels.cs's class — same durationMs/nextWaveDelayMs/nextWaveAt shape, this sheet's example just omits "easing"

    // type == "result" (flat top-level fields — see class doc comment for why "state"'s own
    // nested Result above is a separate type instead of reusing these)
    [JsonProperty("eventId", NullValueHandling = NullValueHandling.Ignore)]
    public string EventId; // stable per-game id — MUST dedupe by this, not GameId/arrival order (server can retry-resend the identical payload)

    [JsonProperty("winner", NullValueHandling = NullValueHandling.Ignore)]
    public string Winner; // "USER" | "HOUSE" — also present at "state"'s own top level (null until terminal), not just on a live "result" push

    [JsonProperty("userCards", NullValueHandling = NullValueHandling.Ignore)]
    public JToken UserCardsRaw; // "result": mint strings[]. Raw JToken (not List<string>) only because "state" sends a differently-shaped {mint,name,imageUrl,fmv,alive}[] under this same wire key — see UserCards's own doc comment on PveGameEliminatedCardEntry's sibling type PveGameHandCard. Call .ToObject<List<string>>() for a "result" push.

    [JsonProperty("houseCards", NullValueHandling = NullValueHandling.Ignore)]
    public JToken HouseCardsRaw; // see UserCardsRaw's own doc comment, other side

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed; // revealed post-settle, for verify:game

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("eliminationLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveEliminationLogEntry> EliminationLog;

    [JsonProperty("claimable", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimable; // true only when Winner=="USER" — cards just stay in Bag, there's no separate PvE claim step; Winner=="HOUSE" already moved every user card to House in the same settle_game tx

    [JsonProperty("potMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> PotMints; // winning mints the client can claim — empty when House wins

    [JsonProperty("rakeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeUsdc; // USDC decimal string the winner owes (PR #90, renamed from rakeMicroUsdc — no longer micro-USDC); null when not yet computable (e.g. RPC error) or when House won

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalFmv; // USDC decimal string — both sides' combined FMV (PR #90, renamed from totalFmvMicro)

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>The result payload nested inside a "state" snapshot's own Result field once the reveal animation has completed for an already-terminal game (e.g. reconnecting well after a match finished) — PR #90 made this wire-identical to a live top-level "result" push's own flat fields, just bundled under one key here instead. Kept as its own class rather than reused/shared (this codebase's own convention, see GameStateEvent/PveGameEvent's class doc comments, is to flatten each push's own fields directly rather than share DTOs across differently-shaped pushes) even though the two shapes now happen to match exactly.</summary>
public class PveGameResultEvent
{
    [JsonProperty("eventId", NullValueHandling = NullValueHandling.Ignore)]
    public string EventId;

    [JsonProperty("winner", NullValueHandling = NullValueHandling.Ignore)]
    public string Winner; // "USER" | "HOUSE"

    [JsonProperty("userCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> UserCards; // mints only — unlike PveGameEvent.UserCardsRaw, this nested object only ever carries the "result" shape, so a plain typed list is safe here

    [JsonProperty("houseCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> HouseCards; // mints only

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed;

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("eliminationLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<PveEliminationLogEntry> EliminationLog;

    [JsonProperty("claimable", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Claimable;

    [JsonProperty("potMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> PotMints;

    [JsonProperty("rakeUsdc", NullValueHandling = NullValueHandling.Ignore)]
    public string RakeUsdc; // USDC decimal string (PR #90, renamed from rakeMicroUsdc)

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalFmv; // USDC decimal string (PR #90, renamed from totalFmvMicro)

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One card entry of a "state" snapshot's own userCards/houseCards ({mint,name,imageUrl,files,metadataUrl,category,collectionAddress,fmv,alive}[]) — the shape PveGameEvent.UserCardsRaw/HouseCardsRaw resolve to via .ToObject&lt;List&lt;PveGameHandCard&gt;&gt;() for that Type. Alive lets a late-subscribing/reconnecting client know which cards are already eliminated without replaying every wave. Name/ImageUrl are PR #90 additions — fail-soft empty string when the server's own catalog lookup misses (the snapshot itself never fails), so treat an empty value the same as missing, not as "this card really has no name". Files/MetadataUrl/Category/CollectionAddress are confirmed by a real captured "state" push (not yet reflected in Endpoint-Design.xlsx's PvE Flow sheet example, which still only shows mint/name/imageUrl/fmv/alive) — same BagCard-style shape (see BagSocketModels.cs's BagCard), Files[0] is the front image (redundant with ImageUrl), Files[1] the back/shiny variant.</summary>
public class PveGameHandCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name; // PR #90 — fail-soft empty string, see class doc comment

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl; // PR #90 — fail-soft empty string, see class doc comment

    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files; // see class doc comment — not yet in the sheet's example

    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl; // see class doc comment — not yet in the sheet's example

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category; // see class doc comment — not yet in the sheet's example

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress; // see class doc comment — not yet in the sheet's example

    [JsonProperty("fmv", NullValueHandling = NullValueHandling.Ignore)]
    public string Fmv; // USDC decimal string

    [JsonProperty("alive", NullValueHandling = NullValueHandling.Ignore)]
    public bool? Alive;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One entry of a "state" snapshot's own eliminatedCards[] (the running history as of that snapshot) — distinct from PveGameEvent.EliminatedCard (an "elimination" push's own single newest card, which as of PR #90 no longer carries its own Draw/TotalWeight — see PveGameWaveEntry for the equivalent per-wave fairness detail).</summary>
public class PveGameEliminatedCardEntry
{
    [JsonProperty("wave")] public int Wave;

    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Side; // "user" | "house" (lowercase — contrast PveGameWaveEntry.EliminatedSide's "USER"/"HOUSE")

    [JsonProperty("draw", NullValueHandling = NullValueHandling.Ignore)]
    public string Draw;

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One entry of a "state" snapshot's own waves[] (PR #90) — the full per-wave fairness log (draw/totalWeight/weights) as of this snapshot, available immediately on (re)subscribe. Overlaps StateEliminatedCards (same wave/mint/draw/totalWeight data) but under different field names and with EliminatedSide uppercase ("USER"/"HOUSE") rather than PveGameEliminatedCardEntry.Side's lowercase — both are modeled as-is rather than normalized into one shape, matching the wire.</summary>
public class PveGameWaveEntry
{
    [JsonProperty("waveNumber")] public int WaveNumber;

    [JsonProperty("eliminatedCardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminatedCardMint;

    [JsonProperty("eliminatedSide", NullValueHandling = NullValueHandling.Ignore)]
    public string EliminatedSide; // "USER" | "HOUSE" — uppercase, unlike PveGameEliminatedCardEntry.Side

    [JsonProperty("draw", NullValueHandling = NullValueHandling.Ignore)]
    public string Draw;

    [JsonProperty("totalWeight", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalWeight;

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> Weights; // documented as {cardMint, weight}[] but the scheduler always returns [] currently — don't rely on this field

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>"state"/"elimination"'s own win-chance-by-cards-still-alive pair — percent, not 0..1 (unlike pve:quote's PveQuoteResponse, a pre-game FMV-ratio estimate). Named distinctly from SocketSharedModels.cs's PvpWinChance since that one's wire keys are "p1"/"p2", not "user"/"house".</summary>
public class PveWinChance
{
    [JsonProperty("user", NullValueHandling = NullValueHandling.Ignore)]
    public int? User;

    [JsonProperty("house", NullValueHandling = NullValueHandling.Ignore)]
    public int? House;
}

/// <summary>Bare mint reference used by EliminatedCard (no Side) and RemainingCards (Side populated) — no name/imageUrl/insuredValue on this channel at all, unlike GameEliminatedCard's PvP equivalent.</summary>
public class PveGameCardRef
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("side", NullValueHandling = NullValueHandling.Ignore)]
    public string Side; // "house" | "user" — RemainingCards only

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class PveEliminationLogEntry
{
    [JsonProperty("wave")] public int Wave;

    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string CardMint;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- pve:error (listen only) ----------------

/// <summary>
/// Shared error shape for every pve:* handler (pve:vault/pve:card-lock/pve:quote/pve:create/
/// pve:game). Known codes per the sheet: CARD_NOT_AVAILABLE, CARD_LOCKED_BY_OTHER,
/// MAX_CARDS_EXCEEDED, MISSING_INSURED_VALUE, ACTIVE_QUICK_PLAY_EXISTS, HOUSE_CARD_LOCKED,
/// PREPARATION_EXPIRED, PREPARATION_NOT_FOUND, PREPARATION_STATE_CONFLICT, GAME_NOT_FOUND,
/// USER_CARD_UNAVAILABLE, ORACLE_UNAVAILABLE, REQUEST_CONFLICT, VALIDATION_ERROR,
/// INTERNAL_ERROR. Rate-limit (pve:card-lock/pve:create) and concurrent-lock (pve:create)
/// rejections happen BEFORE the handler runs, so they never arrive here — they surface on
/// Socket.IO's own built-in "exception" event instead ({status:"error", message}), which
/// NetworkManager doesn't currently have a typed listener for.
/// </summary>
public class PveErrorPayload
{
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

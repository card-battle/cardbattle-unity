using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Bag group (SocketEvents.BagState/BagDeposit/BagWithdraw/BagCardUpdated) — the
/// single wallet-like card inventory that replaced the old Desk staging-area concept. Cards
/// move between pending_deposit|available|in_table|pending_withdraw|fee_escrow|deposit_failed|
/// invalid via deposit/withdraw operations; "Bag Available" (status == available) is what
/// create/join/Quick Play card pickers (me:card) draw from. Source:
/// Docs/PostmanDoc/Endpoint-Design.xlsx, "Bag Flow" sheet.
///
/// There's no dedicated bag:error channel — BagGateway returns errors on whichever event was
/// just emitted (toOperationError for bag:deposit/bag:withdraw, already their own Type ==
/// "error" branch; toStateError for bag:state, BagStatePayload's own Type == "error" branch
/// below). Known BagErrorCode values (20 total) per the sheet: VALIDATION_ERROR, NOT_OWNED,
/// COLLECTION_NOT_ALLOWED, INVALID_STATUS, CARD_LOCKED, CARD_IN_TABLE, DUPLICATE_MINT,
/// DEPOSIT_FAILED, WITHDRAW_FAILED, CHAIN_TIMEOUT, CHAIN_REJECTED, INTERNAL_ERROR,
/// BAG_OPERATION_ACTIVE, OPERATION_NOT_FOUND, STALE_OPERATION,
/// OPERATION_CONFLICT_RETRY_EXHAUSTED, PLAYER_ACCOUNT_MISMATCH, ORACLE_UNAVAILABLE,
/// UNSUPPORTED_AUTH_RULE_SET.
///
/// bag:deposit/bag:withdraw are single-call batch operations: emit action="create" with the
/// mints, get back unsigned transaction descriptors to sign + submit; a chain webhook is the
/// only source of terminal confirmation (there's no separate bag:deposit-confirm/
/// bag:withdraw-confirm — those were removed). action="resume" re-fetches an in-flight
/// operation's descriptors (e.g. after reconnect); action="cancel" cancels it.
/// </summary>

/// <summary>
/// The server's Zod schema validates "subscribe"/"unsubscribe" as a discriminated union where
/// the unused optional fields must be omitted, not sent as an explicit JSON null — hence
/// NullValueHandling.Ignore on all four (same fix as BagOperationRequest's Cards/OperationId).
/// Without it, EmitBagStateSubscribe()'s all-default call serializes every unset field as
/// null, which fails validation against both union arms at once (VALIDATION_ERROR).
/// </summary>
public class BagStateRequest
{
    [JsonProperty("action")] public string Action = "subscribe"; // "subscribe" | "unsubscribe"

    [JsonProperty("cursor", NullValueHandling = NullValueHandling.Ignore)]
    public string Cursor; // optional

    [JsonProperty("limit", NullValueHandling = NullValueHandling.Ignore)]
    public int? Limit; // default 50, cap 100

    [JsonProperty("sort", NullValueHandling = NullValueHandling.Ignore)]
    public string Sort; // fmv_asc (default) | fmv_desc | name | updated

    [JsonProperty("filter", NullValueHandling = NullValueHandling.Ignore)]
    public BagStateFilter Filter;
}

public class BagStateFilter
{
    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // pending_deposit | available | in_table | pending_withdraw | fee_escrow | deposit_failed | invalid

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress; // optional
}

/// <summary>
/// bag:state's response envelope. Multiplexes the subscribe snapshot (type="state"), the
/// server push on any card/operation change (type="update", reason discriminates why —
/// operation_started | deposit_confirmed | withdraw_confirmed | operation_completed |
/// operation_cancelled | player_account_reconciled — with ChangedCards/RemovedMints instead
/// of a full Cards re-send), the unsubscribe ack (type="unsubscribed"), and BagGateway.
/// toStateError's error response (type="error", Action is "subscribe"|"unsubscribe" — there's
/// no separate bag:error channel, see this file's own doc comment). Only the fields matching
/// Type are populated on any given instance. Per the sheet, there's no separate
/// bag:card-updated event — per-card deltas always arrive here.
/// </summary>
public class BagStatePayload
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "update" | "unsubscribed" | "error"

    [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)]
    public string Reason; // type == "update" only

    [JsonProperty("playerAccount", NullValueHandling = NullValueHandling.Ignore)]
    public BagPlayerAccount PlayerAccount;

    [JsonProperty("activeOperation", NullValueHandling = NullValueHandling.Ignore)]
    public BagOperation ActiveOperation; // null if none in flight

    [JsonProperty("totalCards")] public int TotalCards; // type == "state" only

    [JsonProperty("totalFmv", NullValueHandling = NullValueHandling.Ignore)]
    public string TotalFmv; // type == "state" only

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<BagCard> Cards; // type == "state" only (full snapshot)

    [JsonProperty("changedCards", NullValueHandling = NullValueHandling.Ignore)]
    public List<BagCard> ChangedCards; // type == "update" only (delta)

    [JsonProperty("removedMints", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> RemovedMints; // type == "update" only

    [JsonProperty("nextCursor", NullValueHandling = NullValueHandling.Ignore)]
    public string NextCursor; // nullable, type == "state" only

    [JsonProperty("updatedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string UpdatedAt; // ISO-8601

    // type == "error"
    [JsonProperty("action", NullValueHandling = NullValueHandling.Ignore)]
    public string Action; // "subscribe" | "unsubscribe"

    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>The caller's on-chain Bag account, echoed on every bag:state/bag:deposit/bag:withdraw response.</summary>
public class BagPlayerAccount
{
    [JsonProperty("address", NullValueHandling = NullValueHandling.Ignore)]
    public string Address;

    [JsonProperty("needsCreateAccount")] public bool NeedsCreateAccount;
    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>An in-flight (or just-finished) deposit/withdraw operation — bag:state's activeOperation, and the operation echoed back by bag:deposit/bag:withdraw themselves.</summary>
public class BagOperation
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id; // uuid

    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "deposit" | "withdraw"

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "pending" observed

    [JsonProperty("total")] public int Total;
    [JsonProperty("pending")] public int Pending;
    [JsonProperty("succeeded")] public int Succeeded;

    [JsonProperty("items", NullValueHandling = NullValueHandling.Ignore)]
    public List<BagOperationItem> Items;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt; // ISO-8601

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class BagOperationItem
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("position")] public int Position;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "pending" | "success"

    [JsonProperty("confirmedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string ConfirmedAt; // ISO-8601 | null

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class BagCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public string InsuredValue; // nullable
    
    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // pending_deposit | available | in_table | pending_withdraw | fee_escrow | deposit_failed | invalid (BagCardWireStatus)

    [JsonProperty("lockedTableId", NullValueHandling = NullValueHandling.Ignore)]
    public string LockedTableId; // nullable

    [JsonProperty("updatedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string UpdatedAt; // ISO-8601
    
    [JsonProperty("metadataUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string MetadataUrl;

    // Synced server-side from metadata.properties.files[].uri (absolute URIs only; empty when
    // metadata is missing/invalid — see Endpoint-Design.xlsx's bag:state note). Index 0 is the
    // front image (already covered by ImageUrl), index 1 the back — same positional convention
    // HeliusService/SolanaNft use for on-chain assets' Content.Files[1].
    [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Files;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- bag:deposit ----------------

/// <summary>
/// Shared by bag:deposit and bag:withdraw's create/resume/cancel actions — only the fields
/// matching Action are meaningful. Cards/OperationId are NullValueHandling.Ignore'd so the
/// unused one is omitted from the wire payload entirely (not sent as an explicit null) for
/// whichever action isn't "create" (Cards) or "resume"/"cancel" (OperationId).
/// </summary>
public class BagOperationRequest
{
    [JsonProperty("action")] public string Action; // "create" | "resume" | "cancel"

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> Cards; // action == "create" only; unique mints, >= 1

    [JsonProperty("operationId", NullValueHandling = NullValueHandling.Ignore)]
    public string OperationId; // action == "resume" | "cancel" only
}

/// <summary>
/// bag:deposit's response. type="prepared": unsigned tx descriptors to sign + submit — the
/// first transaction bundles create_account + deposit if PlayerAccount.Status == "prepare"
/// (PDA doesn't exist yet), otherwise every transaction is just "deposit". type="cancelled":
/// only OperationId. type="error": Action names which action failed (create|resume|cancel).
/// The webhook-confirmed terminal state arrives later via bag:state, not here.
/// </summary>
public class BagDepositResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared" | "cancelled" | "error"

    [JsonProperty("operation", NullValueHandling = NullValueHandling.Ignore)]
    public BagOperation Operation; // type == "prepared" only

    [JsonProperty("playerAccount", NullValueHandling = NullValueHandling.Ignore)]
    public BagDepositPlayerAccount PlayerAccount; // type == "prepared" only

    [JsonProperty("transactions", NullValueHandling = NullValueHandling.Ignore)]
    public List<BagTransaction> Transactions; // type == "prepared" only

    [JsonProperty("operationId", NullValueHandling = NullValueHandling.Ignore)]
    public string OperationId; // type == "cancelled" only

    // type == "error"
    [JsonProperty("action", NullValueHandling = NullValueHandling.Ignore)]
    public string Action; // "create" | "resume" | "cancel"

    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// bag:deposit's playerAccount field has two shapes depending on Status: "existing" (just
/// Address) or "prepare" (the on-chain Account PDA doesn't exist yet — carries the
/// player-seed oracle signature the client must include in its first transaction).
/// </summary>
public class BagDepositPlayerAccount
{
    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string Status; // "existing" | "prepare"

    [JsonProperty("address", NullValueHandling = NullValueHandling.Ignore)]
    public string Address;

    [JsonProperty("playerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string PlayerSeed; // status == "prepare" only, hex64

    [JsonProperty("expiry", NullValueHandling = NullValueHandling.Ignore)]
    public string Expiry; // status == "prepare" only

    [JsonProperty("ed25519Instruction", NullValueHandling = NullValueHandling.Ignore)]
    public ChainInstructionDescriptor Ed25519Instruction; // status == "prepare" only

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One unsigned transaction the client must sign + submit, keyed to a single card (deposit) or the whole batch (withdraw doesn't use Position beyond bookkeeping).</summary>
public class BagTransaction
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("position")] public int Position;

    [JsonProperty("kind", NullValueHandling = NullValueHandling.Ignore)]
    public string Kind; // "create_account_and_deposit" | "deposit" | "withdraw"

    [JsonProperty("instructions", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChainInstructionDescriptor> Instructions;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- bag:withdraw ----------------

/// <summary>
/// bag:withdraw's response — same operation/prepared/cancelled/error shape as bag:deposit,
/// minus the create_account branch (only available|invalid cards are withdrawable, so the
/// Account PDA is guaranteed to already exist); Destination replaces PlayerAccount.
/// </summary>
public class BagWithdrawResponse
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "prepared" | "cancelled" | "error"

    [JsonProperty("operation", NullValueHandling = NullValueHandling.Ignore)]
    public BagOperation Operation; // type == "prepared" only

    [JsonProperty("destination", NullValueHandling = NullValueHandling.Ignore)]
    public string Destination; // type == "prepared" only, the caller's wallet address

    [JsonProperty("transactions", NullValueHandling = NullValueHandling.Ignore)]
    public List<BagTransaction> Transactions; // type == "prepared" only

    [JsonProperty("operationId", NullValueHandling = NullValueHandling.Ignore)]
    public string OperationId; // type == "cancelled" only

    // type == "error"
    [JsonProperty("action", NullValueHandling = NullValueHandling.Ignore)]
    public string Action; // "create" | "resume" | "cancel"

    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- bag:card-updated (not a distinct emitted event — see SocketEvents.BagCardUpdated) ----------------

/// <summary>
/// Kept only for the sheet's Event Index reference to bag:card-updated. Not actually wired to
/// any Emit/On method — real per-card deltas arrive via BagStatePayload's ChangedCards/
/// RemovedMints (type == "update"). Don't call NetworkManager.On(SocketEvents.BagCardUpdated,
/// ...) expecting this to ever fire.
/// </summary>
public class BagCardUpdatedEvent
{
    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId;

    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string CardMint;

    [JsonProperty("field", NullValueHandling = NullValueHandling.Ignore)]
    public string Field; // "status" | "insuredValue" | "metadata" | "lockedTableId"

    [JsonProperty("oldValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken OldValue;

    [JsonProperty("newValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken NewValue;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}


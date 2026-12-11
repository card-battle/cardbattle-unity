using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using Solana.Unity.Programs;
using Solana.Unity.Rpc.Core.Http;
using Solana.Unity.Rpc.Models;
using Solana.Unity.SDK;
using Solana.Unity.Wallet;
using UnityEngine;
using AGame.Core;

/// <summary>Which step of <see cref="ContractManager.SubmitDepositAsync"/> failed — lets the caller pick the right user-facing message without re-deriving it from an exception/reason string.</summary>
public enum TransferFailureStage
{
    /// <summary>BuildDepositInstructions threw (bad/missing playerAccount data, malformed mint, etc.) — nothing was sent.</summary>
    Build,

    /// <summary>CollectorClient.SendAsync itself threw (wallet/RPC layer) before returning a result.</summary>
    Send,

    /// <summary>The send completed but the wallet/RPC rejected it (RequestResult.WasSuccessful == false).</summary>
    Rejected,
}

/// <summary>
/// Per-item outcome reported by <see cref="ContractManager.SubmitDepositAsync"/>/
/// <see cref="ContractManager.SubmitWithdrawAsync"/>'s optional onItemProcessed callback, as the
/// submit loop works through each item — lets a caller (e.g. TransferProgressContentUI) drive a
/// live per-card status display without this class knowing anything about UI.
/// </summary>
public enum TransferItemStatus
{
    /// <summary>The loop is about to build/sign/send this item — fired once per item, right before attempting it.</summary>
    Started,

    /// <summary>Signed and sent successfully.</summary>
    Submitted,

    /// <summary>The user declined this item's sign prompt, declined a reauthorize attempted as part of it, backed out of the native wallet-chooser dialog before any wallet opened, or closed/backgrounded the wallet app mid-approval without it sending a proper decline (MwaRpcException.NotSigned, .AuthorizationFailed, .ChooserAborted, or .SessionClosed — see WalletConnect.ConnectWallet/SignMessage's own doc comments) — the loop moves on to the next item.</summary>
    Skipped,

    /// <summary>A hard Build/Send/Rejected failure on this item — same as Skipped, the loop moves on to the next item rather than aborting the whole batch; TransferProgressContentUI just shows this one Failed instead of Cancelled.</summary>
    Failed,
}

/// <summary>
/// Outcome of submitting a full bag:deposit operation. Every item is attempted — a hard
/// Build/Send/Rejected failure on one no longer aborts the rest (see SubmitDepositAsync's own
/// doc comment), it's just recorded in <see cref="FailedMints"/> the same way a declined sign
/// prompt is recorded in <see cref="SkippedMints"/> instead of stopping the loop. <see
/// cref="Signatures"/> holds every item that actually succeeded, in submission order. Both
/// Skipped and Failed mints are never submitted on-chain, so the caller still needs to
/// bag:deposit-cancel the operation for either (see <see cref="AnySkipped"/>/<see
/// cref="AnyFailed"/>) so they don't stay stuck "pending" server-side forever, and can use the
/// mint lists to know precisely which mint(s) will never confirm rather than waiting
/// indefinitely on all of them.
/// </summary>
public class DepositSubmitResult
{
    public List<string> Signatures;

    /// <summary>True if 1+ items were skipped because the user declined that item's sign prompt — those items are still "pending" server-side (never submitted), so the caller must still tell the backend to cancel the operation. Equivalent to SkippedMints.Count > 0.</summary>
    public bool AnySkipped;

    /// <summary>Mint of every item skipped because the user declined that item's sign prompt, in the order they were skipped — empty (never null) if AnySkipped is false. These will never appear as confirmed in the bag (never submitted on-chain), so a caller waiting on bag:state confirmation for a batch should stop waiting on these specific mints rather than the whole batch.</summary>
    public List<string> SkippedMints;

    /// <summary>True if 1+ items hit a hard Build/Send/Rejected failure — same "still pending server-side, needs a cancel" reasoning as AnySkipped. Equivalent to FailedMints.Count > 0.</summary>
    public bool AnyFailed;

    /// <summary>Mint of every item that hit a hard Build/Send/Rejected failure, in the order they failed — empty (never null) if AnyFailed is false. Same never-will-confirm reasoning as SkippedMints; the specific Build/Send/Rejected stage and error is only logged (see SubmitDepositAsync), not carried on this result, since nothing downstream shows it beyond TransferProgressContentUI's per-card Failed state.</summary>
    public List<string> FailedMints;

    public static DepositSubmitResult Create(List<string> signatures, List<string> skippedMints, List<string> failedMints) => new()
    {
        Signatures = signatures,
        AnySkipped = skippedMints.Count > 0,
        SkippedMints = skippedMints,
        AnyFailed = failedMints.Count > 0,
        FailedMints = failedMints,
    };
}

/// <summary>
/// Outcome of submitting a full bag:withdraw operation — mirrors <see cref="DepositSubmitResult"/>,
/// including skip-past-cancelled-sign and continue-past-hard-failure behavior. <see
/// cref="Signatures"/> holds every item that actually succeeded, in submission order. No
/// FailedMints list (unlike DepositSubmitResult) since no caller needs the individual withdraw
/// mints beyond deciding whether to cancel the operation at all — see AnyFailed.
/// </summary>
public class WithdrawSubmitResult
{
    public List<string> Signatures;

    /// <summary>True if 1+ items were skipped because the user declined that item's sign prompt — those items are still "pending" server-side (never submitted), so the caller must still tell the backend to cancel the operation.</summary>
    public bool AnySkipped;

    /// <summary>True if 1+ items hit a hard Build/Send/Rejected failure — same "still pending server-side, needs a cancel" reasoning as AnySkipped.</summary>
    public bool AnyFailed;

    public static WithdrawSubmitResult Create(List<string> signatures, bool anySkipped, bool anyFailed) => new()
    {
        Signatures = signatures,
        AnySkipped = anySkipped,
        AnyFailed = anyFailed,
    };
}

/// <summary>
/// Outcome of a single build→sign→send call for a one-shot on-chain instruction (create_table,
/// join_game) — unlike <see cref="DepositSubmitResult"/>/<see cref="WithdrawSubmitResult"/> there's
/// no per-item loop and no skip-past-cancelled-sign behavior: declining the wallet prompt here is
/// a real failure (FailureStage.Send), since there's no next item to fall through to.
/// </summary>
public class ChainSubmitResult
{
    public bool Success;
    public string Signature;

    // Populated only when Success == false.
    public TransferFailureStage FailureStage;
    public string ErrorMessage;

    public static ChainSubmitResult Ok(string signature) => new() { Success = true, Signature = signature };

    public static ChainSubmitResult Failed(TransferFailureStage stage, string errorMessage) => new()
    {
        Success = false,
        FailureStage = stage,
        ErrorMessage = errorMessage,
    };
}

/// <summary>
/// Persistent facade over the_collector's client-side instruction builders
/// (Network/Blockchain/TheCollector/Instructions/*.cs) — owns the one
/// <see cref="CollectorProgramConfig"/> reference every builder needs, so callers don't each
/// carry their own serialized reference to it. Also owns the actual build→sign→send loop for a
/// bag:deposit/bag:withdraw operation (<see cref="SubmitDepositAsync"/>/
/// <see cref="SubmitWithdrawAsync"/>) so that logic is reusable (e.g. a resumed operation) and
/// stays UI-agnostic — no UIManager/popup references here, only GameLog and the chain calls
/// themselves. Sending goes through <see cref="CollectorClient"/>.
/// </summary>
public class ContractManager : SingletonMono<ContractManager>
{
    [SerializeField] private CollectorProgramConfig _collectorConfig;

    protected override void Awake()
    {
        base.Awake();
    }

    /// <summary>
    /// Builds, signs, and submits one locally-built transaction per bag:deposit operation item,
    /// in Position order, attempting every item regardless of an earlier one's outcome. Ignores
    /// BagDepositResponse.Transactions entirely — every transaction comes from
    /// BuildDepositInstructions instead, driven only by `operation.items` (mint/position) and
    /// `playerAccount`. This only waits for each RPC send to be accepted, not for on-chain
    /// confirmation — the per-card confirmed state arrives later via bag:state's
    /// "update"/deposit_confirmed push.
    ///
    /// Neither the user declining a sign prompt (MwaRpcException.NotSigned, .AuthorizationFailed, .ChooserAborted, or .SessionClosed) nor a hard
    /// Build/Send/Rejected failure stops the loop — both just move on to the next item (the
    /// former recorded in skippedMints, the latter in failedMints; see DepositSubmitResult). If
    /// the item that didn't go through was carrying the bundled create_account (needed once, when
    /// the on-chain PlayerAccount doesn't exist yet), that bundle isn't dropped — it rolls forward
    /// onto the next attempted item until one of them actually lands, since every later item's
    /// deposit_cards depends on that account existing.
    ///
    /// <paramref name="onItemProcessed"/> is optional (default null, existing callers unaffected)
    /// — fired with (mint, TransferItemStatus.Started) right before this item's build/sign/send is
    /// attempted, then again with whatever it resolved to (Submitted/Skipped/Failed) once it's
    /// known — every item in `items` gets exactly one Started and one terminal callback, since the
    /// loop never stops early. Lets a caller drive a live per-card progress view keyed by mint,
    /// since `items`' order (server-assigned Position) isn't guaranteed to match whatever order
    /// the caller's own card list is in.
    /// </summary>
    public async UniTask<DepositSubmitResult> SubmitDepositAsync(
        BagDepositResponse payload, Action<string, TransferItemStatus> onItemProcessed = null)
    {
        var items = payload.Operation?.Items ?? new List<BagOperationItem>();
        items.Sort((a, b) => a.Position.CompareTo(b.Position));

        var player = Web3.Account.PublicKey;
        var pendingCreateAccount = payload.PlayerAccount?.Status == "prepare";
        var signatures = new List<string>();
        var skippedMints = new List<string>();
        var failedMints = new List<string>();

        foreach (var item in items)
        {
            onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Started);

            List<TransactionInstruction> instructions;
            try
            {
                instructions = BuildDepositInstructions(item, pendingCreateAccount, payload.PlayerAccount, player);
            }
            catch (Exception e)
            {
                GameLog.LogError($"[ContractManager] Failed to build deposit tx for mint {item.Mint}: {e}");
                failedMints.Add(item.Mint);
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            RequestResult<string> result;
            try
            {
                result = await CollectorClient.SendAsync(instructions);
            }
            catch (MwaRpcException e) when (e.Code is MwaErrorCodes.NotSigned or MwaErrorCodes.AuthorizationFailed or MwaErrorCodes.ChooserAborted or MwaErrorCodes.SessionClosed)
            {
                GameLog.Log($"[ContractManager] Deposit tx for mint {item.Mint} cancelled by user; skipping to next item.");
                skippedMints.Add(item.Mint);
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Skipped);
                continue;
            }
            catch (Exception e)
            {
                GameLog.LogError($"[ContractManager] Failed to send deposit tx for mint {item.Mint}: {e}");
                failedMints.Add(item.Mint);
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            if (!result.WasSuccessful)
            {
                GameLog.LogWarning($"[ContractManager] Deposit tx for mint {item.Mint} failed: {result.Reason}");
                failedMints.Add(item.Mint);
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            GameLog.Log($"[ContractManager] Deposit tx for mint {item.Mint} submitted: {result.Result}");
            signatures.Add(result.Result);
            pendingCreateAccount = false;
            onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Submitted);
        }

        return DepositSubmitResult.Create(signatures, skippedMints, failedMints);
    }

    /// <summary>
    /// Builds one bag:deposit operation item's transaction instructions entirely client-side —
    /// the response's `transactions` field is never read (see ProcessPocketViewUI). The only
    /// piece this client can't produce itself is the oracle's Ed25519 signature over the
    /// player-seed message (playerAccount.Ed25519Instruction, present only when
    /// playerAccount.status == "prepare"), decoded via ChainInstructionBridge. Everything else
    /// (create_account, deposit_cards) is built with CollectorAccountInstructions/
    /// CollectorBagInstructions from just the wallet's own key and the item's mint —
    /// bundleCreateAccount bolts the PlayerAccount-creation pair onto whichever item the caller
    /// picked as "first" (e.g. position-order index 0), matching the backend's stated "first
    /// item in the bundle" behavior when the on-chain PlayerAccount PDA doesn't exist yet.
    /// </summary>
    public List<TransactionInstruction> BuildDepositInstructions(
        BagOperationItem item, bool bundleCreateAccount, BagDepositPlayerAccount playerAccount, PublicKey player)
    {
        var instructions = new List<TransactionInstruction>();

        if (bundleCreateAccount)
        {
            if (playerAccount == null || playerAccount.Status != "prepare" || playerAccount.Ed25519Instruction == null)
            {
                throw new InvalidOperationException(
                    $"Expected playerAccount.status == \"prepare\" with an ed25519Instruction " +
                    $"to bundle create_account (mint {item.Mint}).");
            }

            if (!long.TryParse(playerAccount.Expiry, out var expiry))
                throw new FormatException($"playerAccount.expiry is not a valid integer: {playerAccount.Expiry}");

            // Must be the instruction immediately before CreateAccount — the program reads the
            // sysvar's (current_index - 1) instruction as the oracle signature (see
            // CollectorAccountInstructions' doc comment).
            instructions.Add(ChainInstructionBridge.ToTransactionInstruction(playerAccount.Ed25519Instruction));
            instructions.Add(CollectorAccountInstructions.CreateAccount(
                _collectorConfig, player, HexToBytes(playerAccount.PlayerSeed), expiry));
        }

        var mint = new PublicKey(item.Mint);
        var card = CollectorBagInstructions.DeriveDepositCard(_collectorConfig, player, mint);
        instructions.Add(CollectorBagInstructions.DepositCards(
            _collectorConfig, player, new List<CollectorBagInstructions.DepositCardAccounts> { card }));

        return instructions;
    }

    /// <summary>
    /// Builds, signs, and submits one locally-built transaction per bag:withdraw operation item,
    /// in Position order, attempting every item regardless of an earlier one's outcome. Ignores
    /// BagWithdrawResponse.Transactions entirely — every transaction comes from
    /// BuildWithdrawInstructions instead, driven only by `operation.items` (mint/position) and
    /// `destination`. Unlike deposit there's no create_account branch: only available|invalid
    /// bag cards are withdrawable, so the on-chain PlayerAccount PDA is guaranteed to already
    /// exist (see BagWithdrawResponse's doc comment). This only waits for each RPC send to be
    /// accepted, not for on-chain confirmation — the per-card confirmed state arrives later via
    /// bag:state's "update"/withdraw_confirmed push.
    ///
    /// Neither the user declining a sign prompt (MwaRpcException.NotSigned, .AuthorizationFailed, .ChooserAborted, or .SessionClosed) nor a hard
    /// Build/Send/Rejected failure stops the loop — both just move on to the next item (mirrors
    /// SubmitDepositAsync; no create_account bundle to carry forward here since withdraw items
    /// are independent).
    ///
    /// <paramref name="onItemProcessed"/> — see SubmitDepositAsync's own doc comment; same
    /// optional per-item (mint, TransferItemStatus) callback, same reasoning.
    /// </summary>
    public async UniTask<WithdrawSubmitResult> SubmitWithdrawAsync(
        BagWithdrawResponse payload, Action<string, TransferItemStatus> onItemProcessed = null)
    {
        var items = payload.Operation?.Items ?? new List<BagOperationItem>();
        items.Sort((a, b) => a.Position.CompareTo(b.Position));

        var authority = Web3.Account.PublicKey;
        var signatures = new List<string>();
        var anySkipped = false;
        var anyFailed = false;

        foreach (var item in items)
        {
            onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Started);

            List<TransactionInstruction> instructions;
            try
            {
                instructions = BuildWithdrawInstructions(item, authority, payload.Destination);
            }
            catch (Exception e)
            {
                GameLog.LogError($"[ContractManager] Failed to build withdraw tx for mint {item.Mint}: {e}");
                anyFailed = true;
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            RequestResult<string> result;
            try
            {
                result = await CollectorClient.SendAsync(instructions);
            }
            catch (MwaRpcException e) when (e.Code is MwaErrorCodes.NotSigned or MwaErrorCodes.AuthorizationFailed or MwaErrorCodes.ChooserAborted or MwaErrorCodes.SessionClosed)
            {
                GameLog.Log($"[ContractManager] Withdraw tx for mint {item.Mint} cancelled by user; skipping to next item.");
                anySkipped = true;
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Skipped);
                continue;
            }
            catch (Exception e)
            {
                GameLog.LogError($"[ContractManager] Failed to send withdraw tx for mint {item.Mint}: {e}");
                anyFailed = true;
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            if (!result.WasSuccessful)
            {
                GameLog.LogWarning($"[ContractManager] Withdraw tx for mint {item.Mint} failed: {result.Reason}");
                anyFailed = true;
                onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Failed);
                continue;
            }

            GameLog.Log($"[ContractManager] Withdraw tx for mint {item.Mint} submitted: {result.Result}");
            signatures.Add(result.Result);
            onItemProcessed?.Invoke(item.Mint, TransferItemStatus.Submitted);
        }

        return WithdrawSubmitResult.Create(signatures, anySkipped, anyFailed);
    }

    /// <summary>
    /// Builds one bag:withdraw operation item's transaction instructions entirely client-side —
    /// the response's `transactions` field is never read (mirrors BuildDepositInstructions).
    /// No oracle pre-instruction is needed here (withdraw_cards isn't oracle-gated — see
    /// TheCollector/README.md's instruction table), so this is just
    /// CollectorBagInstructions.WithdrawCards from the wallet's own key (authority) and
    /// the response's echoed destination wallet.
    /// </summary>
    public List<TransactionInstruction> BuildWithdrawInstructions(
        BagOperationItem item, PublicKey authority, string destinationAddress)
    {
        var destination = new PublicKey(destinationAddress);
        var mint = new PublicKey(item.Mint);
        var card = CollectorBagInstructions.DeriveWithdrawCard(_collectorConfig, destination, mint);
        return new List<TransactionInstruction>
        {
            CollectorBagInstructions.WithdrawCards(
                _collectorConfig, authority, destination, new List<CollectorBagInstructions.WithdrawCardAccounts> { card }),
        };
    }

    /// <summary>
    /// Builds, signs, and submits create_table from pvp:create-table's "prepared" response
    /// (RoomTableSocketModels.PvpCreateTableResponse) — mirrors SubmitDepositAsync/
    /// SubmitWithdrawAsync's role but for a single one-shot instruction, so a declined sign
    /// prompt (MwaRpcException.NotSigned) is a real Send failure here, not a skip.
    /// </summary>
    public async UniTask<ChainSubmitResult> SubmitCreateTableAsync(
        PvpCreateTableResponse response,
        PublicKey host,
        IReadOnlyList<PublicKey> hostCardMints)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildCreateTableInstructions(response, host, hostCardMints);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build create_table tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            // Always v0 (ALT registry, issue #101, handoff doc §4) — even with zero cardLookups
            // resolved today, so a later ALT registration for this mint benefits without a client
            // update, and so there's one code path instead of two for the same endpoint.
            result = await CollectorClient.SendVersionedAsync(instructions);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send create_table tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] create_table tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] create_table tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>
    /// Builds create_table's transaction instructions entirely client-side from pvp:create-table's
    /// "prepared" response — the response never carries a full instruction, only the field data
    /// (tableNonce, hostFmvs, expiry, minBps, maxBps, keepAfterWin) plus the oracle's Ed25519
    /// signature descriptor (see PvpCreateTableResponse's doc comment). The response no longer
    /// carries a server-seed hash at all — the-collector-smart-contract PR #24 moved that
    /// commitment to join_game (see BuildJoinGameInstructions). minBps/maxBps/keepAfterWin are read straight from the
    /// response — it echoes back what the server validated/signed, so this must match the oracle
    /// message exactly; don't re-derive from client-side UI state. The Ed25519 instruction must
    /// sit immediately before create_table (the program reads the sysvar's (current_index - 1)
    /// instruction as the oracle signature) — CollectorClient.SendVersionedAsync's default
    /// prependComputeBudget:true adds the required ComputeBudget pair ahead of both, so this
    /// method doesn't add them itself.
    /// </summary>
    public async Task<List<CollectorInstruction>> BuildCreateTableInstructions(
        PvpCreateTableResponse response,
        PublicKey host,
        IReadOnlyList<PublicKey> hostCardMints)
    {
        if (response?.Ed25519 == null)
            throw new InvalidOperationException("PvpCreateTableResponse.Ed25519 is required to build create_table.");

        if (!ulong.TryParse(response.TableNonce, out var tableNonce))
            throw new FormatException($"tableNonce is not a valid integer: {response.TableNonce}");
        if (!long.TryParse(response.Expiry, out var expiry))
            throw new FormatException($"expiry is not a valid integer: {response.Expiry}");

        var hostFmvs = ParseFmvs(response.HostFmvs);

        var args = new CollectorTableInstructions.CreateTableArgs
        {
            TableNonce = tableNonce,
            KeepAfterWin = response.KeepAfterWin,
            MinBps = (uint)response.MinBps,
            MaxBps = (uint)response.MaxBps,
            NCards = (byte)hostFmvs.Count,
            HostFmvs = hostFmvs,
            Expiry = expiry,
        };

        var lookupLocations = await ResolveLookupLocationsAsync(response.CardLookups, response.GlobalAlt);
        var createTableIx = CollectorTableInstructions.CreateTable(_collectorConfig, host, hostCardMints, args);

        return new List<CollectorInstruction>
        {
            CollectorInstruction.FromPlain(ChainInstructionBridge.ToTransactionInstruction(response.Ed25519)),
            CollectorInstruction.FromPlainWithLookups(createTableIx, lookupLocations),
        };
    }

    /// <summary>
    /// Builds, signs, and submits join_game from pvp:join-table's "prepared" response
    /// (RoomTableSocketModels.PvpJoinTableResponse) — mirrors SubmitCreateTableAsync.
    /// </summary>
    public async UniTask<ChainSubmitResult> SubmitJoinGameAsync(
        PvpJoinTableResponse response,
        PublicKey joiner,
        PublicKey host,
        IReadOnlyList<PublicKey> joinerCardMints)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildJoinGameInstructions(response, joiner, host, joinerCardMints);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build join_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            // Always v0 — this is the actual bug fix (join_game at n_cards=8 is 1272B, over
            // Solana's 1232B packet limit as a legacy tx). See BuildCreateTableInstructions' doc
            // comment for why "always", not just when cardLookups is non-empty.
            result = await CollectorClient.SendVersionedAsync(instructions);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send join_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] join_game tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] join_game tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>
    /// Builds join_game's transaction instructions entirely client-side from pvp:join-table's
    /// "prepared" response — unlike CollectorGameInstructions' own doc comment (written for the
    /// general case), this client never reads Table.game_counter/derives the Game PDA itself: the
    /// response already echoes tableAddress/gameAddress, computed server-side at prepare time.
    /// n_cards is the per-side card count (host_fmvs.Length == joiner_fmvs.Length — join_game
    /// pairs cards 1:1 across both sides), so joinerFmvs/hostFmvs counts must match.
    /// response.ServerSeedHash is the per-game commitment (the-collector-smart-contract PR #24
    /// moved it here from create_table) — a fresh CSPRNG seed the backend generated and had the
    /// oracle sign into this same prepare call's Ed25519 message; this method just forwards it,
    /// it doesn't generate or verify it client-side.
    /// </summary>
    public async Task<List<CollectorInstruction>> BuildJoinGameInstructions(
        PvpJoinTableResponse response,
        PublicKey joiner,
        PublicKey host,
        IReadOnlyList<PublicKey> joinerCardMints)
    {
        if (response?.Ed25519 == null)
            throw new InvalidOperationException("PvpJoinTableResponse.Ed25519 is required to build join_game.");
        if (string.IsNullOrEmpty(response.TableAddress))
            throw new InvalidOperationException("PvpJoinTableResponse.TableAddress is required to build join_game.");
        if (string.IsNullOrEmpty(response.GameAddress))
            throw new InvalidOperationException("PvpJoinTableResponse.GameAddress is required to build join_game.");
        if (string.IsNullOrEmpty(response.ServerSeedHash))
            throw new InvalidOperationException("PvpJoinTableResponse.ServerSeedHash is required to build join_game.");

        if (!long.TryParse(response.Expiry, out var expiry))
            throw new FormatException($"expiry is not a valid integer: {response.Expiry}");

        var hostFmvs = ParseFmvs(response.HostFmvs);
        var joinerFmvs = ParseFmvs(response.JoinerFmvs);

        var args = new CollectorGameInstructions.JoinGameArgs
        {
            NCards = (byte)joinerFmvs.Count,
            HostFmvs = hostFmvs,
            JoinerFmvs = joinerFmvs,
            ServerSeedHash = HexToBytes(response.ServerSeedHash),
            Expiry = expiry,
        };

        var table = new PublicKey(response.TableAddress);
        var game = new PublicKey(response.GameAddress);

        // CardLookups here only cover the joiner's mints (see PvpJoinTableResponse's own doc
        // comment) — handoff doc §5.3. join_game doesn't currently build host BagCard PDAs at
        // all (joinerCardMints only), so there's nothing host-side to look up yet.
        var lookupLocations = await ResolveLookupLocationsAsync(response.CardLookups, response.GlobalAlt);
        var joinGameIx = CollectorGameInstructions.JoinGame(_collectorConfig, joiner, host, table, game, joinerCardMints, args);

        return new List<CollectorInstruction>
        {
            CollectorInstruction.FromPlain(ChainInstructionBridge.ToTransactionInstruction(response.Ed25519)),
            CollectorInstruction.FromPlainWithLookups(joinGameIx, lookupLocations),
        };
    }

    /// <summary>
    /// Builds, signs, and submits quick_play from pve:create's "prepared" response
    /// (PveCreateResponse) — mirrors SubmitJoinGameAsync, just PvE's shape (no host account; the
    /// House side is CollectorPda.HouseMarker, already baked into CollectorGameInstructions.QuickPlay).
    /// </summary>
    public async UniTask<ChainSubmitResult> SubmitQuickPlayAsync(
        PveCreateResponse response,
        PublicKey user,
        IReadOnlyList<PublicKey> userCardMints,
        IReadOnlyList<PublicKey> houseCardMints)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildQuickPlayInstructions(response, user, userCardMints, houseCardMints);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build quick_play tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            // Always v0 — same rationale as join_game (quick_play's own worst-case is 1475B, also
            // over the legacy 1232B limit). See BuildCreateTableInstructions' doc comment.
            result = await CollectorClient.SendVersionedAsync(instructions);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send quick_play tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] quick_play tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] quick_play tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>
    /// Builds quick_play's transaction instructions entirely client-side from pve:create's
    /// "prepared" response — response.GameAddress is already server-derived (game_index =
    /// quick_play_counter at prepare time), same as BuildJoinGameInstructions never re-derives the
    /// Game PDA itself. remaining_accounts order matters: user cards first, then house cards (see
    /// CollectorGameInstructions.QuickPlay's own doc comment).
    /// </summary>
    public async Task<List<CollectorInstruction>> BuildQuickPlayInstructions(
        PveCreateResponse response,
        PublicKey user,
        IReadOnlyList<PublicKey> userCardMints,
        IReadOnlyList<PublicKey> houseCardMints)
    {
        if (response?.Ed25519 == null)
            throw new InvalidOperationException("PveCreateResponse.Ed25519 is required to build quick_play.");
        if (string.IsNullOrEmpty(response.GameAddress))
            throw new InvalidOperationException("PveCreateResponse.GameAddress is required to build quick_play.");

        if (!long.TryParse(response.Expiry, out var expiry))
            throw new FormatException($"expiry is not a valid integer: {response.Expiry}");

        var userFmvs = ParseFmvs(response.UserFmvs);
        var houseFmvs = ParseFmvs(response.HouseFmvs);

        var args = new CollectorGameInstructions.QuickPlayArgs
        {
            NUser = (byte)userFmvs.Count,
            UserFmvs = userFmvs,
            NHouse = (byte)houseFmvs.Count,
            HouseFmvs = houseFmvs,
            ServerSeedHash = HexToBytes(response.ServerSeedHash),
            Expiry = expiry,
        };

        var game = new PublicKey(response.GameAddress);

        // CardLookups covers both userMints and houseMints (see PveCreateResponse's own doc
        // comment) — one map covers both halves of QuickPlay's remaining accounts.
        var lookupLocations = await ResolveLookupLocationsAsync(response.CardLookups, response.GlobalAlt);
        var quickPlayIx = CollectorGameInstructions.QuickPlay(_collectorConfig, user, game, userCardMints, houseCardMints, args);

        return new List<CollectorInstruction>
        {
            CollectorInstruction.FromPlain(ChainInstructionBridge.ToTransactionInstruction(response.Ed25519)),
            CollectorInstruction.FromPlainWithLookups(quickPlayIx, lookupLocations),
        };
    }

    /// <summary>
    /// Builds, signs, and submits pvp:cancel-table's ack (RoomTableSocketModels.PvpCancelTableResponse)
    /// — mirrors SubmitCreateTableAsync/SubmitJoinGameAsync's one-shot shape (a declined sign
    /// prompt is a real Send failure, not a skip), but there's no local Collector*Instructions
    /// call: both stop_table and release_stake already arrive as full ChainInstructionDescriptors
    /// from the server (see PvpCancelTableResponse's own doc comment — "must sign and broadcast
    /// together in ONE atomic transaction"), so BuildCancelTableInstructions is just
    /// ChainInstructionBridge over each one.
    /// </summary>
    public async UniTask<ChainSubmitResult> SubmitCancelTableAsync(PvpCancelTableResponse response)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildCancelTableInstructions(response);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build cancel_table tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            // v0 only when the server actually resolved a lookup account (ALT registry, issue
            // #101, handoff doc §4) — unlike create_table/join_game/quick_play, these instructions
            // are server-built, so this is just reflecting what the server sent, not a client
            // policy choice.
            result = await SendAutoAsync(instructions);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send cancel_table tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] cancel_table tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] cancel_table tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>
    /// Builds cancel_table's transaction instructions straight off pvp:cancel-table's ack — unlike
    /// BuildCreateTableInstructions/BuildJoinGameInstructions (where only the oracle Ed25519
    /// pre-instruction comes this way, and the real create_table/join_game instruction is built
    /// locally from CollectorTableInstructions/CollectorGameInstructions), both instructions here
    /// already arrive fully-formed, in the exact order (stop_table, release_stake) they must be
    /// signed together in.
    /// </summary>
    public async Task<List<CollectorInstruction>> BuildCancelTableInstructions(PvpCancelTableResponse response)
    {
        if (response?.Instructions == null || response.Instructions.Count == 0)
            throw new InvalidOperationException("PvpCancelTableResponse.Instructions is required to build cancel_table.");

        return await ResolveDescriptorInstructionsAsync(response.Instructions);
    }

    /// <summary>
    /// Builds, signs, and submits claim_game from POST /pvp/matches/:matchId/claims' "prepared"
    /// response (RestModels.PvpPrepareClaimResponse) — mirrors SubmitCancelTableAsync's shape
    /// (one-shot, declining the sign prompt is a real Send failure), since the server never
    /// submits the tx itself, only builds the unsigned claim_game instruction(s) for this client
    /// to sign + broadcast (see that response's own doc comment).
    /// </summary>
    public async UniTask<ChainSubmitResult> SubmitClaimGameAsync(PvpPrepareClaimResponse response)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildClaimGameInstructions(response);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build claim_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            // response.ComputeBudget (when present) is already folded into `instructions` above —
            // don't let Send*Async prepend a second, possibly mismatched, ComputeBudget pair on
            // top. v0 only when the server actually resolved a lookup account (ALT registry, issue
            // #101, handoff doc §4).
            result = await SendAutoAsync(instructions, prependComputeBudget: response.ComputeBudget == null);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send claim_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] claim_game tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] claim_game tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>PvE Quick Play overload of SubmitClaimGameAsync — same build/sign/submit shape off POST /pve/games/:gameAddress/claims' response instead of PvP's matchId-scoped one.</summary>
    public async UniTask<ChainSubmitResult> SubmitClaimGameAsync(PvePrepareClaimResponse response)
    {
        List<CollectorInstruction> instructions;
        try
        {
            instructions = await BuildClaimGameInstructions(response);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to build claim_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Build, e.Message);
        }

        RequestResult<string> result;
        try
        {
            result = await SendAutoAsync(instructions, prependComputeBudget: response.ComputeBudget == null);
        }
        catch (Exception e)
        {
            GameLog.LogError($"[ContractManager] Failed to send claim_game tx: {e}");
            return ChainSubmitResult.Failed(TransferFailureStage.Send, e.Message);
        }

        if (!result.WasSuccessful)
        {
            GameLog.LogWarning($"[ContractManager] claim_game tx failed: {result.Reason}");
            return ChainSubmitResult.Failed(TransferFailureStage.Rejected, CollectorErrorCodes.TryDescribe(result.Reason) ?? result.Reason);
        }

        GameLog.Log($"[ContractManager] claim_game tx submitted: {result.Result}");
        return ChainSubmitResult.Ok(result.Result);
    }

    /// <summary>
    /// Builds claim_game's transaction instructions straight off POST /pvp/matches/:matchId/claims'
    /// response — unlike BuildCreateTableInstructions/BuildJoinGameInstructions (where only the
    /// oracle Ed25519 pre-instruction comes this way and the real instruction is built locally from
    /// CollectorGameInstructions), the whole claim_game instruction already arrives fully-formed
    /// here, so this is just ChainInstructionBridge over each descriptor, mirroring
    /// BuildCancelTableInstructions. response.ComputeBudget echoes the unitLimit/heapFrameBytes this
    /// specific claim needs (it can vary with how many cards are being claimed), so when present it's
    /// built explicitly here instead of trusting CollectorClient's hardcoded default.
    /// </summary>
    public async Task<List<CollectorInstruction>> BuildClaimGameInstructions(PvpPrepareClaimResponse response)
    {
        if (response?.Instructions == null || response.Instructions.Count == 0)
            throw new InvalidOperationException("PvpPrepareClaimResponse.Instructions is required to build claim_game.");

        return await BuildClaimGameInstructions(response.Instructions, response.ComputeBudget);
    }

    /// <summary>PvE Quick Play overload of BuildClaimGameInstructions — POST /pve/games/:gameAddress/claims' response (RestModels.PvePrepareClaimResponse) carries the identical Instructions/ComputeBudget shape as PvP's, just under a gameAddress instead of a matchId, so this shares the same instruction-building below rather than duplicating it.</summary>
    public async Task<List<CollectorInstruction>> BuildClaimGameInstructions(PvePrepareClaimResponse response)
    {
        if (response?.Instructions == null || response.Instructions.Count == 0)
            throw new InvalidOperationException("PvePrepareClaimResponse.Instructions is required to build claim_game.");

        return await BuildClaimGameInstructions(response.Instructions, response.ComputeBudget);
    }

    private static async Task<List<CollectorInstruction>> BuildClaimGameInstructions(
        List<ChainInstructionDescriptor> descriptors, PvpClaimComputeBudget computeBudget)
    {
        var instructions = new List<CollectorInstruction>();
        if (computeBudget != null)
        {
            instructions.Add(CollectorInstruction.FromPlain(ComputeBudgetProgram.SetComputeUnitLimit((uint)computeBudget.UnitLimit)));
            // Not echoed by the server (it only sends unitLimit/heapFrameBytes) but added on the
            // same terms CollectorClient adds it — this branch bypasses that prepend entirely, and
            // the wallet-side reason for sending a priority fee applies to claims just as much.
            instructions.Add(CollectorInstruction.FromPlain(ComputeBudgetProgram.SetComputeUnitPrice(CollectorClient.ComputeUnitPriceMicroLamports)));
            instructions.Add(CollectorInstruction.FromPlain(CollectorComputeBudget.RequestHeapFrame((uint)computeBudget.HeapFrameBytes)));
        }
        instructions.AddRange(await ResolveDescriptorInstructionsAsync(descriptors));
        return instructions;
    }

    /// <summary>
    /// Builds every descriptor all-plain via <see cref="ChainInstructionBridge.ToCollectorInstruction"/>,
    /// then resolves and applies real ALT lookups as a second pass — see that method's own doc
    /// comment and <see cref="CollectorAddressLookupTable"/>'s for why a server-declared
    /// <c>lookup.altIndex</c> is never trusted directly. Shared by BuildCancelTableInstructions
    /// and BuildClaimGameInstructions (both server-built-descriptor flows).
    /// </summary>
    private static async Task<List<CollectorInstruction>> ResolveDescriptorInstructionsAsync(List<ChainInstructionDescriptor> descriptors)
    {
        var plainInstructions = descriptors.Select(ChainInstructionBridge.ToCollectorInstruction).ToList();
        var altAddresses = ChainInstructionBridge.CollectAltAddresses(descriptors);
        var lookupLocations = await ResolveLookupLocationsAsync(altAddresses);
        return plainInstructions.Select(ix => ix.WithLookups(lookupLocations)).ToList();
    }

    /// <summary>
    /// Merges card ALT entries (mint -> its BagCard PDA's lookup, always writable — every
    /// TheCollector/Instructions/*.cs builder that touches a card PDA does so as writable) with
    /// the global ALT's fixed-index accounts (handoff doc §5.1, only added when the response
    /// actually carries one) into a single pubkey-keyed map for
    /// <see cref="CollectorInstruction.FromPlainWithLookups"/>.
    /// </summary>
    /// <summary>
    /// Resolves which of a client-built instruction's accounts are covered by an Address Lookup
    /// Table, by fetching each table's real content and matching on pubkey —
    /// <see cref="CollectorAddressLookupTable"/>'s own doc comment has the full rationale: a
    /// live devnet check found the backend's declared <c>cardLookups[].altIndex</c> drifting
    /// from a table's actual content, and the-collector-smart-contract's own reference scripts
    /// (commit 770b3be) never trust that index for building the transaction either — only for an
    /// optional sanity-check warning, which this port skips (the resolve-from-chain step already
    /// can't produce a wrong index). <c>cardLookups[].mint</c>/<c>altIndex</c> are therefore
    /// unused here; only the set of table addresses (<c>globalAlt</c> + each distinct
    /// <c>cardLookups[].altAddress</c>) matters, with <c>globalAlt</c> given priority when the
    /// same account (e.g. a global fixed account) happens to appear in more than one table.
    /// </summary>
    private static async Task<Dictionary<string, AltLocation>> ResolveLookupLocationsAsync(List<CardLookup> cardLookups, string globalAlt)
    {
        var altAddresses = new List<string>();
        if (globalAlt != null) altAddresses.Add(globalAlt);
        if (cardLookups != null)
        {
            foreach (var lookup in cardLookups)
                if (!altAddresses.Contains(lookup.AltAddress))
                    altAddresses.Add(lookup.AltAddress);
        }

        return await ResolveLookupLocationsAsync(altAddresses);
    }

    /// <summary>
    /// Same resolution as the <c>cardLookups</c>/<c>globalAlt</c> overload above, but for
    /// server-built claim/cancel descriptors — <see cref="ChainInstructionBridge.CollectAltAddresses"/>
    /// already extracted the ALT addresses those descriptors reference, so there's no per-account
    /// hint to merge here.
    /// </summary>
    private static async Task<Dictionary<string, AltLocation>> ResolveLookupLocationsAsync(List<string> altAddresses)
    {
        if (altAddresses == null || altAddresses.Count == 0)
            return new Dictionary<string, AltLocation>();

        return await CollectorAddressLookupTable.ResolveLocationsAsync(Web3.Wallet.ActiveRpcClient, altAddresses);
    }

    /// <summary>
    /// Dispatches to <see cref="CollectorClient.SendVersionedAsync"/> when any instruction ended
    /// up with a lookup account (server-built claim/cancel descriptors — see those Submit*
    /// methods' own comments for why "always v0" doesn't apply here), otherwise the legacy
    /// <see cref="CollectorClient.SendAsync"/>, unchanged from before the ALT registry.
    /// </summary>
    private static Task<RequestResult<string>> SendAutoAsync(List<CollectorInstruction> instructions, bool prependComputeBudget = true)
    {
        return instructions.Any(ix => ix.HasLookups)
            ? CollectorClient.SendVersionedAsync(instructions, prependComputeBudget: prependComputeBudget)
            : CollectorClient.SendAsync(instructions.Select(ix => ix.ToPlainTransactionInstruction()).ToList(), prependComputeBudget: prependComputeBudget);
    }

    private static List<ulong> ParseFmvs(List<string> fmvs)
    {
        var result = new List<ulong>();
        foreach (var fmv in fmvs ?? new List<string>())
        {
            if (!ulong.TryParse(fmv, out var value))
                throw new FormatException($"fmv entry is not a valid integer: {fmv}");
            result.Add(value);
        }
        return result;
    }

    private static byte[] HexToBytes(string hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0)
            throw new FormatException($"Invalid hex string: {hex}");

        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }
}

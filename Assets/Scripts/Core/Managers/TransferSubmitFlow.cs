using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using AGame.Core;

/// <summary>
/// Shared bag:deposit/bag:withdraw "prepared"-response handling. The deposit half is shared by
/// ProcessPocketViewUI, BagViewUI, and TableCardViewUI — their own HandleBagDeposit/
/// ProcessPreparedDepositAsync used to be near-identical copies (same dispatch on payload.Type,
/// same loading→_transferProgressUI swap, same ContractManager.SubmitDepositAsync call +
/// bag:deposit-cancel emits), differing only in what each view does with its own state once an
/// outcome is known (ProcessPocketViewUI closes its popup via HandleCancelClicked/Hide;
/// TableCardViewUI has no popup to close and instead drops mints from _pendingDepositCards) —
/// those differences are exactly the onErrorCleanup/onFailure/onAnySkipped/onSuccess callbacks
/// below. onFailure only ever fires for a genuinely unexpected exception now (see
/// ProcessPreparedDepositAsync's own doc comment) — a per-item Build/Send/Rejected failure no
/// longer aborts the batch, so it flows through onSuccess like everything else instead. The
/// withdraw half is shared by ProcessPocketViewUI and BagViewUI (TableCardViewUI never
/// withdraws); it lives here anyway so both halves of the bag:deposit/bag:withdraw pair —
/// mirrors of each other in the wire protocol and in ContractManager's own Submit*Async shape —
/// stay next to each other in one place instead of splitting the pair across two files for no
/// reason other than "one happens to be reused."
/// </summary>
public static class TransferSubmitFlow
{
    /// <summary>
    /// Call this straight from HandleBagDeposit with whatever payload BagManager.OnBagDeposit just
    /// handed you — dispatches on payload.Type exactly like each view's own handler used to.
    /// logTag is just this caller's class name, for log-line parity with before.
    /// </summary>
    /// <param name="onErrorCleanup">Extra cleanup for the "error" response (the create request itself was rejected, so the prepared-response path below never even runs) — null for ProcessPocketViewUI (its popup teardown isn't needed since nothing was ever attempted), TableCardViewUI's own DropSkippedPendingDeposits for the rest.</param>
    /// <param name="onFailure">Only fires if ContractManager.SubmitDepositAsync itself throws unexpectedly (fired with every card the "prepared" response's own operation.items names — see ResolveOperationCards — since nothing in the batch got a chance to resolve) — a per-item Build/Send/Rejected failure no longer aborts the batch, so that no longer reaches this callback (see ProcessPreparedDepositAsync). ProcessPocketViewUI treats this the same as onSuccess's leftover Failed/Cancelled cards (offers a retry); TableCardViewUI ignores the list and just DropSkippedPendingDeposits(every requested mint).</param>
    /// <param name="onAnySkipped">Invoked whenever 1+ items didn't go through — either declined by the user or a hard Build/Send/Rejected failure (see DepositSubmitResult.SkippedMints/FailedMints) — null for ProcessPocketViewUI/BagViewUI (nothing further to do beyond the shared bag:deposit-cancel emit below), TableCardViewUI's DropSkippedPendingDeposits for the rest.</param>
    /// <param name="onSuccess">Fired with every card transferProgressUI.WaitForConfirmAsync reports as Failed/Cancelled (empty if none, e.g. no transferProgressUI wired) once the player dismisses the progress overlay — this is the normal outcome path even when 1+ items were skipped/failed, not just a fully-clean batch. ProcessPocketViewUI/BagViewUI clear their selection/close/fire OnDepositSucceeded; TableCardViewUI just fires its own OnDepositSucceeded (CommitConfirmedDeposits handles the rest reactively off bag:state).</param>
    public static void HandleBagDepositResponse(
        BagDepositResponse payload,
        string logTag,
        TransferProgressContentUI transferProgressUI,
        Action onErrorCleanup,
        Action<List<CardTileData>> onFailure,
        Action<List<string>> onAnySkipped,
        Action<List<CardTileData>> onSuccess)
    {
        if (payload == null) return;

        GameLog.Log($"[{logTag}] {SocketEvents.BagDeposit} <- {JsonConvert.SerializeObject(payload)}");

        switch (payload.Type)
        {
            case "prepared":
                ProcessPreparedDepositAsync(payload, logTag, transferProgressUI, onFailure, onAnySkipped, onSuccess)
                    .Forget();
                break;
            case "cancelled":
                GameLog.Log($"[{logTag}] {SocketEvents.BagDeposit} operation {payload.OperationId} cancelled.");
                break;
            case "error":
                transferProgressUI?.Hide();
                UIManager.Instance.HideLoading();
                GameLog.LogWarning(
                    $"[{logTag}] {SocketEvents.BagDeposit} error ({payload.Action}): {payload.Code} {payload.Message}");
                UIManager.Instance.ShowToast(payload.Message ?? LanguageManager.Localized(LanguageManager.StringTableId.Message,
                    "POCKET_DEPOSIT_FAILED", "We couldn't deposit your cards. Please try again."), ToastMessage.ToastType.Error);
                onErrorCleanup?.Invoke();
                break;
        }
    }

    /// <summary>
    /// Runs bag:deposit's "prepared" response through ContractManager.SubmitDepositAsync and
    /// reacts to the outcome. The caller's own generic UIManager loading only covers the wait for
    /// this "prepared" response itself — the moment it arrives, the actual build→sign→send work
    /// is about to start, so this swaps that spinner for transferProgressUI (the per-card view) up
    /// front. SubmitDepositAsync always attempts every item — a declined sign prompt or a hard
    /// Build/Send/Rejected failure on one item no longer stops the rest (see its own doc
    /// comment), so there's nothing here for onFailure to catch anymore short of the call itself
    /// throwing unexpectedly (network/RPC layer blowing up outside the loop's own per-item
    /// try/catches) — that's the only remaining error popup. Every other outcome, including 1+
    /// skipped/failed items, flows through the same success path: this awaits
    /// transferProgressUI.WaitForConfirmAsync (a no-op wait, immediate hide, if there's no
    /// transferProgressUI wired) so the final per-card result (already showing each skipped/failed
    /// card distinctly — see TransferProgressContentUI) stays on screen until the player dismisses
    /// it, rather than this overlay vanishing the instant the submit call returns. Any item that
    /// never got submitted (skipped or failed) is still "pending" in this operation server-side,
    /// so bag:deposit-cancel is emitted to release it rather than leaving those cards stuck in
    /// processing. Cards shown in transferProgressUI (and handed to onFailure on an unexpected
    /// exception) come from payload.Operation.Items via ResolveOperationCards — the server's own
    /// record of what this operation covers — rather than any caller's client-side selection,
    /// since a resumed operation (see ResumeDeposit) answers here exactly like a fresh create but
    /// has no client-side selection to speak of at all.
    /// </summary>
    /// <summary>Shows the "Deposit Failed" popup from LanguageManager's Message_Strings table (POCKET_DEPOSIT_FAILED* keys) — falls back to a plain hardcoded copy if the key isn't available, same pattern as LoginSceneUI.HandleLoginError/JoinTableViewUI.ShowJoinTableFailedPopup.</summary>
    private static void ShowDepositFailedPopup()
    {
        UIManager.Instance.ShowPopupConfirm(
            LanguageManager.Localized(LanguageManager.StringTableId.Message, "POCKET_DEPOSIT_FAILED",
                "Deposit failed unexpectedly."),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "POCKET_DEPOSIT_FAILED_TITLE",
                "Deposit Error"));
    }

    /// <summary>Withdraw's counterpart to ShowDepositFailedPopup, backed by POCKET_WITHDRAW_FAILED.</summary>
    private static void ShowWithdrawFailedPopup()
    {
        UIManager.Instance.ShowPopupConfirm(
            LanguageManager.Localized(LanguageManager.StringTableId.Message, "POCKET_WITHDRAW_FAILED",
                "Withdraw failed unexpectedly."),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "POCKET_WITHDRAW_FAILED_TITLE",
                "Withdraw Error"));
    }

    private static async UniTaskVoid ProcessPreparedDepositAsync(
        BagDepositResponse payload,
        string logTag,
        TransferProgressContentUI transferProgressUI,
        Action<List<CardTileData>> onFailure,
        Action<List<string>> onAnySkipped,
        Action<List<CardTileData>> onSuccess)
    {
        UIManager.Instance.HideLoading();
        var progressCards = ResolveOperationCards(payload.Operation);
        transferProgressUI?.Show(progressCards);

        DepositSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitDepositAsync(
                payload, TransferProgressContentUI.ProgressCallback(transferProgressUI));
        }
        catch (Exception e)
        {
            transferProgressUI?.Hide();
            GameLog.LogError($"[{logTag}] Deposit submission threw unexpectedly: {e}");
            BagSocketClient.EmitBagDepositCancel(payload.Operation?.Id);
            ShowDepositFailedPopup();
            onFailure?.Invoke(new List<CardTileData>(progressCards));
            return;
        }

        if (result.AnySkipped || result.AnyFailed)
        {
            BagSocketClient.EmitBagDepositCancel(payload.Operation?.Id);
            var unresolvedMints = new List<string>(result.SkippedMints);
            unresolvedMints.AddRange(result.FailedMints);
            onAnySkipped?.Invoke(unresolvedMints);
        }

        var unresolvedCards = transferProgressUI != null
            ? await transferProgressUI.WaitForConfirmAsync()
            : new List<CardTileData>();
        onSuccess?.Invoke(unresolvedCards);
    }

    /// <summary>
    /// Withdraw's counterpart to HandleBagDepositResponse — same dispatch-on-payload.Type shape,
    /// just mirroring bag:withdraw instead of bag:deposit. ProcessPocketViewUI and BagViewUI both
    /// submit withdraws (TableCardViewUI has no withdraw flow), so onFailure/onSuccess are the only
    /// callbacks this half needs — no onErrorCleanup/onAnySkipped, since neither caller's own
    /// withdraw handling does anything beyond the shared cancel-emit for either case (see
    /// ProcessPreparedWithdrawAsync below). Kept as real parameters rather than assumed no-ops so a
    /// future caller can plug in its own cleanup the same way TableCardViewUI does for deposit,
    /// without changing this signature again.
    /// </summary>
    public static void HandleBagWithdrawResponse(
        BagWithdrawResponse payload,
        string logTag,
        TransferProgressContentUI transferProgressUI,
        Action<List<CardTileData>> onFailure,
        Action<List<CardTileData>> onSuccess)
    {
        if (payload == null) return;

        GameLog.Log($"[{logTag}] {SocketEvents.BagWithdraw} <- {JsonConvert.SerializeObject(payload)}");

        switch (payload.Type)
        {
            case "prepared":
                ProcessPreparedWithdrawAsync(payload, logTag, transferProgressUI, onFailure, onSuccess).Forget();
                break;
            case "cancelled":
                GameLog.Log($"[{logTag}] {SocketEvents.BagWithdraw} operation {payload.OperationId} cancelled.");
                break;
            case "error":
                transferProgressUI?.Hide();
                UIManager.Instance.HideLoading();
                GameLog.LogWarning(
                    $"[{logTag}] {SocketEvents.BagWithdraw} error ({payload.Action}): {payload.Code} {payload.Message}");
                UIManager.Instance.ShowToast(payload.Message ?? LanguageManager.Localized(LanguageManager.StringTableId.Message,
                    "POCKET_WITHDRAW_FAILED", "We couldn't withdraw your cards. Please try again."), ToastMessage.ToastType.Error);
                break;
        }
    }

    /// <summary>
    /// Runs bag:withdraw's "prepared" response through ContractManager.SubmitWithdrawAsync and
    /// reacts to the outcome — same swap-from-generic-loading-to-progress-view approach as
    /// ProcessPreparedDepositAsync (see its own doc comment, including why onFailure only fires
    /// for a genuinely unexpected exception now, and the wait-for-Confirm-before-hiding success
    /// path), just for withdraw's own event names/wording. WithdrawSubmitResult has no
    /// FailedMints list (unlike DepositSubmitResult) — nothing here needs the individual mints
    /// beyond the shared bag:withdraw-cancel emit. Cards shown in transferProgressUI (and handed
    /// to onFailure on an unexpected exception) come from payload.Operation.Items via
    /// ResolveOperationCards, same reasoning as ProcessPreparedDepositAsync's own doc comment.
    /// </summary>
    private static async UniTaskVoid ProcessPreparedWithdrawAsync(
        BagWithdrawResponse payload,
        string logTag,
        TransferProgressContentUI transferProgressUI,
        Action<List<CardTileData>> onFailure,
        Action<List<CardTileData>> onSuccess)
    {
        UIManager.Instance.HideLoading();
        var progressCards = ResolveOperationCards(payload.Operation);
        transferProgressUI?.Show(progressCards, TransferKind.Withdraw);

        WithdrawSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitWithdrawAsync(
                payload, TransferProgressContentUI.ProgressCallback(transferProgressUI));
        }
        catch (Exception e)
        {
            transferProgressUI?.Hide();
            GameLog.LogError($"[{logTag}] Withdraw submission threw unexpectedly: {e}");
            BagSocketClient.EmitBagWithdrawCancel(payload.Operation?.Id);
            ShowWithdrawFailedPopup();
            onFailure?.Invoke(new List<CardTileData>(progressCards));
            return;
        }

        if (result.AnySkipped || result.AnyFailed)
        {
            BagSocketClient.EmitBagWithdrawCancel(payload.Operation?.Id);
        }

        var unresolvedCards = transferProgressUI != null
            ? await transferProgressUI.WaitForConfirmAsync()
            : new List<CardTileData>();
        onSuccess?.Invoke(unresolvedCards);
    }

    /// <summary>
    /// Builds the CardTileData list operation actually covers, purely from its own items' mints
    /// matched against CardDataCache.AllCards (session-wide, keyed by TokenId, merged across
    /// Wallet/Bag — the source of truth for what a "prepared" response is about) rather than
    /// whatever a specific view's own client-side selection currently holds. That client
    /// selection is right for a fresh create this same view just sent, but wrong entirely for an
    /// operation resumed via ResumeDeposit/ResumeWithdraw (started in a different view, possibly a
    /// different scene, with no client-side selection here to speak of) — this works identically
    /// either way. Ordered by each item's own Position; a mint CardDataCache hasn't seen yet is
    /// skipped rather than throwing (shouldn't normally happen — every item mint is one BagManager
    /// already pushed into CardDataCache before this operation could exist).
    /// </summary>
    private static List<CardTileData> ResolveOperationCards(BagOperation operation)
    {
        var result = new List<CardTileData>();
        if (operation?.Items == null) return result;

        var items = new List<BagOperationItem>(operation.Items);
        items.Sort((a, b) => a.Position.CompareTo(b.Position));

        foreach (var item in items)
        {
            if (item?.Mint != null && CardDataCache.Instance.AllCards.TryGetValue(item.Mint, out var card))
                result.Add(card);
        }

        return result;
    }

    /// <summary>
    /// Re-fetches an in-flight deposit operation's unsigned transaction descriptors (e.g. the app
    /// closed mid-sign last time) — the "prepared" response comes back through the same
    /// BagManager.OnBagDeposit passthrough every other deposit response does, so whichever view is
    /// currently subscribed (ProcessPocketViewUI, TableCardViewUI's Wallet-mode instance,
    /// CreateTableViewUI/JoinTableViewUI's own active-operation prompt) picks it up and runs it
    /// through the normal HandleBagDeposit/ProcessPreparedDepositAsync pipeline same as a fresh
    /// create. Shared here (rather than duplicated per caller) since it's just this one loading
    /// message + emit, with nothing view-specific about it.
    /// </summary>
    public static void ResumeDeposit(string operationId)
    {
        UIManager.Instance.ShowLoadingLogo();
        BagSocketClient.EmitBagDepositResume(operationId);
    }

    /// <summary>Withdraw's counterpart to ResumeDeposit — see its own doc comment.</summary>
    public static void ResumeWithdraw(string operationId)
    {
        UIManager.Instance.ShowLoadingLogo();
        BagSocketClient.EmitBagWithdrawResume(operationId);
    }

    /// <summary>
    /// If BagManager.ActiveOperation is already running, shows a Resume/Cancel confirm for it —
    /// shared by every view that sits on top of the Bag socket domain (PocketPopup,
    /// CreateTableViewUI, JoinTableViewUI) so this exact prompt/wiring isn't copy-pasted per
    /// caller. Resume re-emits the same unsigned tx descriptors (see ResumeDeposit/ResumeWithdraw
    /// above); Cancel abandons it server-side (the resulting bag:state "update"/
    /// operation_cancelled push clears BagManager.ActiveOperation the same generic way every
    /// other delta does) — either way, whichever view is currently subscribed to
    /// BagManager.OnBagDeposit/OnBagWithdraw picks up what happens next reactively, same as a
    /// fresh create. Returns whether it found (and prompted for) one, so a caller that also wants
    /// to open its own picker/action when nothing's active knows whether to go ahead with that
    /// instead (see PocketPopup.OpenPickerOrConfirmActiveOperation). Callers should only invoke
    /// this once BagManager.OnActiveOperationRefreshed has actually fired for their own
    /// ResubscribeBagState call — ActiveOperation can't reflect a response that hasn't arrived
    /// yet (see PocketPopup.ShowAsync).
    /// </summary>
    public static bool TryPromptActiveOperation()
    {
        var activeOperation = BagManager.HasInstance ? BagManager.Instance.ActiveOperation : null;
        if (activeOperation == null) return false;

        var operationId = activeOperation.Id;
        bool isWithdraw = activeOperation.Type == "withdraw";
        GameLog.Log($"[TransferSubmitFlow] Prompting for active {activeOperation.Type} operation {operationId}.");

        // One key per type rather than a "Deposit"/"Withdraw" label slotted into one sentence —
        // that doesn't translate cleanly. The operation id is an internal value: logged above, not shown.
        UIManager.Instance.ShowPopupConfirm(
            isWithdraw
                ? LanguageManager.Localized(LanguageManager.StringTableId.Message, "OPERATION_IN_PROGRESS_WITHDRAW",
                    "You already have a withdrawal in progress. Resume signing it, or cancel it?")
                : LanguageManager.Localized(LanguageManager.StringTableId.Message, "OPERATION_IN_PROGRESS_DEPOSIT",
                    "You already have a deposit in progress. Resume signing it, or cancel it?"),
            title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "OPERATION_IN_PROGRESS_TITLE",
                "Operation In Progress"),
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "RESUME", "Resume"),
            onConfirm: () =>
            {
                if (isWithdraw) ResumeWithdraw(operationId);
                else ResumeDeposit(operationId);
            },
            confirmText2: LanguageManager.Localized(LanguageManager.StringTableId.Common, "CANCEL", "Cancel"),
            onConfirm2: () =>
            {
                if (isWithdraw) BagSocketClient.EmitBagWithdrawCancel(operationId);
                else BagSocketClient.EmitBagDepositCancel(operationId);
            },
            null,
            null,
            null,
            PopupConfirm.ButtonSpriteColor.Red);
        return true;
    }
}

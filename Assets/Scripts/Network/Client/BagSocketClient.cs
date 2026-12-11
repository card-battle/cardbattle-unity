using System;
using System.Collections.Generic;

/// <summary>Typed Emit/On wrapper for the Bag event group. See BagSocketModels.cs for the DTOs.</summary>
public static class BagSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- bag:state ----------------

    public static void EmitBagStateSubscribe(string cursor = null, int? limit = null, string sort = null, BagStateFilter filter = null) =>
        Net.Emit(SocketEvents.BagState, new BagStateRequest
        {
            Action = "subscribe",
            Cursor = cursor,
            Limit = limit,
            Sort = sort,
            Filter = filter,
        });

    public static void EmitBagStateUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.BagState, new BagStateRequest { Action = "unsubscribe" });

    /// <summary>Fires for the subscribe snapshot (Type=="state"), every push (Type=="update"), and the unsubscribe ack (Type=="unsubscribed") — branch on Type.</summary>
    public static void OnBagState(Action<BagStatePayload> callback) =>
        Net.On(SocketEvents.BagState, callback);

    // ---------------- bag:deposit ----------------

    public static void EmitBagDepositCreate(List<string> cards) =>
        Net.Emit(SocketEvents.BagDeposit, new BagOperationRequest { Action = "create", Cards = cards });

    /// <summary>Re-fetch an in-flight deposit's unsigned transaction descriptors (e.g. after reconnect).</summary>
    public static void EmitBagDepositResume(string operationId) =>
        Net.Emit(SocketEvents.BagDeposit, new BagOperationRequest { Action = "resume", OperationId = operationId });

    public static void EmitBagDepositCancel(string operationId) =>
        Net.Emit(SocketEvents.BagDeposit, new BagOperationRequest { Action = "cancel", OperationId = operationId });

    /// <summary>Fires for prepared/cancelled/error — branch on the callback's Type.</summary>
    public static void OnBagDeposit(Action<BagDepositResponse> callback) =>
        Net.On(SocketEvents.BagDeposit, callback);

    // ---------------- bag:withdraw ----------------

    public static void EmitBagWithdrawCreate(List<string> cards) =>
        Net.Emit(SocketEvents.BagWithdraw, new BagOperationRequest { Action = "create", Cards = cards });

    public static void EmitBagWithdrawResume(string operationId) =>
        Net.Emit(SocketEvents.BagWithdraw, new BagOperationRequest { Action = "resume", OperationId = operationId });

    public static void EmitBagWithdrawCancel(string operationId) =>
        Net.Emit(SocketEvents.BagWithdraw, new BagOperationRequest { Action = "cancel", OperationId = operationId });

    /// <summary>Fires for prepared/cancelled/error — branch on the callback's Type.</summary>
    public static void OnBagWithdraw(Action<BagWithdrawResponse> callback) =>
        Net.On(SocketEvents.BagWithdraw, callback);
}

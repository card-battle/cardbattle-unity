using System;
using System.Collections.Generic;

/// <summary>Typed Emit/On wrapper for the Room / Table (Lobby) event group. See RoomTableSocketModels.cs for the DTOs.</summary>
public static class RoomTableSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- pvp:join-room ----------------

    public static void EmitPvpJoinRoomSubscribe() =>
        Net.Emit(SocketEvents.PvpJoinRoom, new SubscribeRequest { Action = "subscribe" });

    public static void EmitPvpJoinRoomUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.PvpJoinRoom, new SubscribeRequest { Action = "unsubscribe" });

    public static void OnPvpJoinRoom(Action<PvpJoinRoomState> callback) =>
        Net.On(SocketEvents.PvpJoinRoom, callback);

    // ---------------- pvp:table-update (listen only) ----------------

    public static void OnPvpTableUpdate(Action<PvpTableUpdateEvent> callback) =>
        Net.On(SocketEvents.PvpTableUpdate, callback);

    // ---------------- pvp:create-table (P1) ----------------

    public static void EmitPvpCreateTablePrepare(string clientRequestId, List<string> cardMints, bool keepUntilHostLoses = true, int limitValuePct = 50) =>
        Net.Emit(SocketEvents.PvpCreateTable, new PvpCreateTableRequest
        {
            Action = "prepare",
            ClientRequestId = clientRequestId,
            CardMints = cardMints,
            KeepUntilHostLoses = keepUntilHostLoses,
            LimitPct = limitValuePct,
        });

    /// <summary>Re-fetch an in-flight create-table preparation's field data + Ed25519 signature (e.g. after reconnect, before submitting the on-chain tx).</summary>
    public static void EmitPvpCreateTableResume(string preparationId) =>
        Net.Emit(SocketEvents.PvpCreateTable, new PvpCreateTableRequest { Action = "resume", PreparationId = preparationId });

    /// <summary>Fires for prepared/confirmed/error — branch on the callback's Type.</summary>
    public static void OnPvpCreateTable(Action<PvpCreateTableResponse> callback) =>
        Net.On(SocketEvents.PvpCreateTable, callback);

    // ---------------- pvp:sitdown (P2) ----------------

    public static void EmitPvpSitdown(string tableId) =>
        Net.Emit(SocketEvents.PvpSitdown, new TableIdRequest { TableId = tableId });

    public static void OnPvpSitdown(Action<PvpSitdownResponse> callback) =>
        Net.On(SocketEvents.PvpSitdown, callback);

    // ---------------- pvp:standup (P2) ----------------

    public static void EmitPvpStandup(string tableId) =>
        Net.Emit(SocketEvents.PvpStandup, new TableIdRequest { TableId = tableId });

    public static void OnPvpStandup(Action<PvpSitdownResponse> callback) =>
        Net.On(SocketEvents.PvpStandup, callback);

    // ---------------- pvp:join-table (P2) ----------------

    public static void EmitPvpJoinTablePrepare(string clientRequestId, string tableId, List<string> cardMints) =>
        Net.Emit(SocketEvents.PvpJoinTable, new PvpJoinTableRequest
        {
            Action = "prepare",
            ClientRequestId = clientRequestId,
            TableId = tableId,
            CardMints = cardMints,
        });

    /// <summary>Re-fetch an in-flight join-table preparation's field data + Ed25519 signature (e.g. after reconnect, before submitting the on-chain tx).</summary>
    public static void EmitPvpJoinTableResume(string preparationId) =>
        Net.Emit(SocketEvents.PvpJoinTable, new PvpJoinTableRequest { Action = "resume", PreparationId = preparationId });

    /// <summary>Fires for prepared/confirmed/eos_commit_blocked/error — branch on the callback's Type.</summary>
    public static void OnPvpJoinTable(Action<PvpJoinTableResponse> callback) =>
        Net.On(SocketEvents.PvpJoinTable, callback);

    // ---------------- pvp:cancel-table (P1) ----------------

    /// <summary>
    /// Phase 5: Implemented. Ack carries an unsigned stop_table+release_stake instruction pair
    /// (PvpCancelTableResponse.Instructions) the host must sign together in one atomic tx — see
    /// ContractManager.SubmitCancelTableAsync (called from LobbySceneUI.HandleCancelTableResponse
    /// off LobbyManager.OnCancelTableResponse) for that signing/broadcast. Errors arrive on
    /// pvp:error (NOT_HOST, TABLE_NOT_FOUND, TABLE_NOT_CANCELLABLE, TABLE_CANCELLING,
    /// ONCHAIN_STATE_MISMATCH). See SocketEvents.PvpCancelTable.
    /// </summary>
    public static void EmitPvpCancelTable(string tableId) =>
        Net.Emit(SocketEvents.PvpCancelTable, new PvpCancelTableRequest { TableId = tableId });

    /// <summary>Fires only the immediate {type:"prepared", instructions} ack — the eventual table closure arrives on OnPvpTableUpdate instead, not a second push here.</summary>
    public static void OnPvpCancelTable(Action<PvpCancelTableResponse> callback) =>
        Net.On(SocketEvents.PvpCancelTable, callback);

    // ---------------- pvp:close-table (P1) ----------------

    /// <summary>Gateway currently always errors with ONCHAIN_ACTION_REQUIRED — see SocketEvents.PvpCloseTable.</summary>
    public static void EmitPvpCloseTable(string tableId) =>
        Net.Emit(SocketEvents.PvpCloseTable, new PvpCloseTableRequest { TableId = tableId });

    public static void OnPvpCloseTable(Action<PvpCloseTableResponse> callback) =>
        Net.On(SocketEvents.PvpCloseTable, callback);

    // ---------------- pvp:error (listen only) ----------------

    public static void OnPvpError(Action<PvpErrorPayload> callback) =>
        Net.On(SocketEvents.PvpError, callback);

    // ---------------- pvp:new-game (listen only, global) ----------------

    /// <summary>Global toast — every connected socket gets this the instant a new PvP table opens (no subscribe needed). See SocketEvents.PvpNewGame.</summary>
    public static void OnPvpNewGame(Action<PvpNewGameEvent> callback) =>
        Net.On(SocketEvents.PvpNewGame, callback);

    // ---------------- pvp:p2-joined (listen only, host-personal) ----------------

    /// <summary>Fires only for the table host (P1), once P2's join is confirmed on-chain. See SocketEvents.PvpP2Joined.</summary>
    public static void OnPvpP2Joined(Action<PvpP2JoinedEvent> callback) =>
        Net.On(SocketEvents.PvpP2Joined, callback);
}

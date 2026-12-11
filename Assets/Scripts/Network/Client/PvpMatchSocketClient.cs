using System;

/// <summary>Typed Emit/On wrapper for the PvP Match / Gameplay event group. See PvpMatchSocketModels.cs for the DTOs.</summary>
public static class PvpMatchSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- game:state ----------------

    public static void EmitGameStateSubscribe(string gameId) =>
        Net.Emit(SocketEvents.GameState, new GameStateRequest { Action = "subscribe", GameId = gameId });

    public static void EmitGameStateUnsubscribe(string gameId) =>
        Net.EmitIfConnected(SocketEvents.GameState, new GameStateRequest { Action = "unsubscribe", GameId = gameId });

    /// <summary>
    /// Fires for every payload.type on this channel (state/unsubscribed/countdown/
    /// elimination/result/claim_progress) — branch on callback's Type. See GameStateEvent's
    /// doc comment.
    /// </summary>
    public static void OnGameState(Action<GameStateEvent> callback) =>
        Net.On(SocketEvents.GameState, callback);

    // ---------------- game:error (listen only) ----------------

    public static void OnGameError(Action<PvpErrorPayload> callback) =>
        Net.On(SocketEvents.GameError, callback);
}

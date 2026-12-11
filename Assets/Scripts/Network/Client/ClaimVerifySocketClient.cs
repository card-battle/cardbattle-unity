using System;

/// <summary>
/// Typed Emit/On wrapper for the Verify (Settlement) event group. See ClaimVerifySocketModels.cs
/// for the DTOs. claim:state/claim:error's wrappers were removed here — that socket design is
/// Superseded by the REST claim endpoints (RestService.cs) — see SocketEvents.cs's doc comment.
/// </summary>
public static class ClaimVerifySocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- verify:game ----------------

    public static void EmitVerifyGameSubscribe(string gameId) =>
        Net.Emit(SocketEvents.VerifyGame, new VerifyGameRequest { Action = "subscribe", GameId = gameId });

    public static void OnVerifyGame(Action<VerifyGameState> callback) =>
        Net.On(SocketEvents.VerifyGame, callback);

    // ---------------- verify:error (listen only) ----------------

    public static void OnVerifyError(Action<VerifyErrorPayload> callback) =>
        Net.On(SocketEvents.VerifyError, callback);
}

using System;

/// <summary>
/// Typed Emit/On wrapper for the Leaderboard event group. See LeaderboardSocketModels.cs for
/// the DTOs. Subscribe/unsubscribe and the state snapshot are on leaderboard:weekly.
/// </summary>
public static class LeaderboardSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- leaderboard:weekly (top 100 + viewer rank; auth optional) ----------------

    public static void EmitWeeklySubscribe() =>
        Net.Emit(SocketEvents.LeaderboardWeekly, new SubscribeRequest { Action = "subscribe" });

    public static void EmitWeeklyUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.LeaderboardWeekly, new SubscribeRequest { Action = "unsubscribe" });

    /// <summary>Subscribe's state snapshot (plus unsubscribe ack / error) on leaderboard:weekly.</summary>
    public static void OnWeekly(Action<LeaderboardState> callback) =>
        Net.On(SocketEvents.LeaderboardWeekly, callback);
}

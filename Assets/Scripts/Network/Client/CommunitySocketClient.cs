using System;

/// <summary>Typed Emit/On wrapper for the Community / Live Feed event group. See CommunitySocketModels.cs for the DTOs.</summary>
public static class CommunitySocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- live:win (mock data server-side — 5 most recent wins) ----------------

    public static void EmitLiveWinSubscribe() =>
        Net.Emit(SocketEvents.LiveWin, new SubscribeRequest { Action = "subscribe" });

    public static void EmitLiveWinUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.LiveWin, new SubscribeRequest { Action = "unsubscribe" });

    public static void OnLiveWin(Action<LiveWinState> callback) =>
        Net.On(SocketEvents.LiveWin, callback);

    // ---------------- notification (server push only, no client emit) ----------------

    public static void OnNotification(Action<NotificationEvent> callback) =>
        Net.On(SocketEvents.Notification, callback);

    // ---------------- system:message (no subscribe — one-shot request + global broadcast) ----------------

    /// <summary>Fetch the current system message. Reply arrives on OnSystemMessage as type="state" (Data null if none is set).</summary>
    public static void EmitSystemMessage() =>
        Net.Emit(SocketEvents.SystemMessage, "{}");

    /// <summary>Also fires type="new" whenever an admin broadcasts a fresh message — same callback handles both.</summary>
    public static void OnSystemMessage(Action<SystemMessageEvent> callback) =>
        Net.On(SocketEvents.SystemMessage, callback);
}

using System;

/// <summary>
/// Typed Emit/On wrapper for the Chat event group. All of subscribe/unsubscribe/send/reply
/// share a single "global.chat" event (see SocketEvents.GlobalChat and
/// ChatSocketModels.cs) — there's only one On() registration to make, discriminated by the
/// incoming GlobalChatEvent.Type.
/// </summary>
public static class ChatSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    public static void EmitGlobalChatSubscribe() =>
        Net.Emit(SocketEvents.GlobalChat, new SubscribeRequest { Action = "subscribe" });

    public static void EmitGlobalChatUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.GlobalChat, new SubscribeRequest { Action = "unsubscribe" });

    public static void EmitGlobalChatSend(string content) =>
        Net.Emit(SocketEvents.GlobalChat, new GlobalChatSendRequest { Content = content });

    public static void OnGlobalChat(Action<GlobalChatEvent> callback) =>
        Net.On(SocketEvents.GlobalChat, callback);
}

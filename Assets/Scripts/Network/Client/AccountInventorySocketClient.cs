using System;

/// <summary>Typed Emit/On wrapper for the Account & Inventory event group. See AccountInventorySocketModels.cs for the DTOs.</summary>
public static class AccountInventorySocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- portfolio:list / portfolio:sync ----------------

    public static void EmitPortfolioListSubscribe() =>
        Net.Emit(SocketEvents.PortfolioList, new SubscribeRequest());

    public static void OnPortfolioList(Action<PortfolioListState> callback) =>
        Net.On(SocketEvents.PortfolioList, callback);

    /// <summary>Sheet lists Message Data as "—" (no payload). Response arrives on portfolio:list — subscribe to that separately.</summary>
    public static void EmitPortfolioSync() =>
        Net.Emit(SocketEvents.PortfolioSync, "{}");

    // ---------------- me:card ----------------

    public static void EmitMeCardSubscribe() =>
        Net.Emit(SocketEvents.MeCard, new MeCardRequest { Action = "subscribe" });

    public static void EmitMeCardUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.MeCard, new MeCardRequest { Action = "unsubscribe" });

    /// <summary>Fires for every me:card push — branch on the callback's Type ("state" | "error"), same pattern as BagDepositResponse/PveGameEvent's own combined-shape listeners.</summary>
    public static void OnMeCard(Action<MeCardState> callback) =>
        Net.On(SocketEvents.MeCard, callback);
}

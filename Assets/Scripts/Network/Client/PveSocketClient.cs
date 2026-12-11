using System;
using System.Collections.Generic;

/// <summary>Typed Emit/On wrapper for the PvE group (playing against the House). See PveSocketModels.cs for the DTOs.</summary>
public static class PveSocketClient
{
    private static NetworkManager Net => NetworkManager.Instance;

    // ---------------- pve:vault ----------------

    public static void EmitPveVaultSubscribe() =>
        Net.Emit(SocketEvents.PveVault, new SubscribeRequest { Action = "subscribe" });

    public static void EmitPveVaultUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.PveVault, new SubscribeRequest { Action = "unsubscribe" });

    /// <summary>Fires for state/update/unsubscribed — branch on the callback's Type.</summary>
    public static void OnPveVault(Action<PveVaultEvent> callback) =>
        Net.On(SocketEvents.PveVault, callback);

    // ---------------- pve:card-lock ----------------

    public static void EmitPveCardLock(string mint) =>
        Net.Emit(SocketEvents.PveCardLock, new PveCardLockRequest { Action = "lock", Mint = mint });

    public static void EmitPveCardRelease(string mint) =>
        Net.Emit(SocketEvents.PveCardLock, new PveCardLockRequest { Action = "release", Mint = mint });

    /// <summary>Releases every lock the caller currently holds in one call.</summary>
    public static void EmitPveCardLockCancel() =>
        Net.EmitIfConnected(SocketEvents.PveCardLock, new PveCardLockRequest { Action = "cancel" });

    /// <summary>Fires for locked/released/cancelled — branch on the callback's Type. The resulting lock-state delta for every watcher arrives separately via OnPveVault's {type:"update"}, not here.</summary>
    public static void OnPveCardLock(Action<PveCardLockAck> callback) =>
        Net.On(SocketEvents.PveCardLock, callback);

    // ---------------- pve:quote ----------------

    public static void EmitPveQuote(List<string> userMints, List<string> houseMints) =>
        Net.Emit(SocketEvents.PveQuote, new PveQuoteRequest { UserMints = userMints, HouseMints = houseMints });

    public static void OnPveQuote(Action<PveQuoteResponse> callback) =>
        Net.On(SocketEvents.PveQuote, callback);

    // ---------------- pve:create ----------------

    public static void EmitPveCreatePrepare(List<string> userMints, List<string> houseMints) =>
        Net.Emit(SocketEvents.PveCreate, new PveCreateRequest
        {
            Action = "prepare",
            UserMints = userMints,
            HouseMints = houseMints,
        });

    /// <summary>Re-fetch an in-flight preparation's exact saved field data + Ed25519 signature (e.g. after reconnect, before submitting the on-chain tx).</summary>
    public static void EmitPveCreateResume(string preparationId) =>
        Net.Emit(SocketEvents.PveCreate, new PveCreateRequest { Action = "resume", PreparationId = preparationId });

    /// <summary>Fires for "prepared" (and the error case — see PveCreateResponse's doc comment).</summary>
    public static void OnPveCreate(Action<PveCreateResponse> callback) =>
        Net.On(SocketEvents.PveCreate, callback);

    // ---------------- pve:game ----------------

    public static void EmitPveGameSubscribe() =>
        Net.Emit(SocketEvents.PveGame, new PveGameSubscribeRequest { Action = "subscribe" });

    public static void EmitPveGameUnsubscribe() =>
        Net.EmitIfConnected(SocketEvents.PveGame, new PveGameSubscribeRequest { Action = "unsubscribe" });

    /// <summary>Fires for every payload.type on this channel (joined/eos_committed/unsubscribed/state/countdown/elimination/result/voided) — branch on callback's Type. See PveGameEvent's doc comment.</summary>
    public static void OnPveGame(Action<PveGameEvent> callback) =>
        Net.On(SocketEvents.PveGame, callback);

    // ---------------- pve:error (listen only) ----------------

    public static void OnPveError(Action<PveErrorPayload> callback) =>
        Net.On(SocketEvents.PveError, callback);
}

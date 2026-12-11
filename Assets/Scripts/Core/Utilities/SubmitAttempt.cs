using UnityEngine;

/// <summary>
/// In-flight latch for an on-chain submit that goes request -> sign -> confirm (pvp:create-table,
/// pvp:join-table, pve:create) — what a Create/Join/Play button checks before sending again.
/// The loading overlay alone used to be the only double-submit guard, and it auto-hides after
/// PopupLoading.ExtendedMaxShowSeconds while the button underneath stays live, so a second tap
/// after a slow round trip sent a second prepare (and could sign the same cards twice).
///
/// Only the two server-wait phases expire by clock, after timeoutSeconds each:
///   - Requesting: prepare sent, no answer yet. Some rejections arrive with no answer this view
///     sees at all, so a stuck request must not block the button forever.
///   - Confirming: the tx was sent; waiting on the push that says the server saw it land.
/// Signing never expires: the wallet still holds the prepared package, and a fresh prepare
/// would supersede it server-side and orphan the tx the player is about to approve.
///
/// Uses Time.realtimeSinceStartup, which keeps counting while the app is backgrounded. That is
/// deliberate for the two expiring phases: neither involves a wallet hand-off.
/// </summary>
public sealed class SubmitAttempt
{
    public enum Phase
    {
        None,
        Requesting,
        Signing,
        Confirming,
    }

    private readonly float _timeoutSeconds;
    private float _phaseStartedAt;

    public SubmitAttempt(float timeoutSeconds)
    {
        _timeoutSeconds = timeoutSeconds;
    }

    public Phase Current { get; private set; } = Phase.None;

    /// <summary>True while a tap should be refused: signing, or a server-wait phase that hasn't
    /// timed out yet.</summary>
    public bool IsBusy => Current switch
    {
        Phase.Signing => true,
        Phase.Requesting or Phase.Confirming => Time.realtimeSinceStartup - _phaseStartedAt < _timeoutSeconds,
        _ => false,
    };

    /// <summary>Whether a response for phase is still wanted — e.g. a "prepared" that arrives
    /// after its request timed out (or after the view reset) must not be signed, since the player
    /// may already have sent a newer prepare that superseded it.</summary>
    public bool IsAwaiting(Phase phase) => Current == phase && IsBusy;

    /// <summary>Which attempt is current — bumped by Begin. A continuation that outlives its
    /// attempt (a submit still finishing after the popup was closed, reopened and tapped again)
    /// passes the id it started with to End(int)/Is so it can't end or re-arm the newer one.</summary>
    public int Id { get; private set; }

    /// <summary>Starts a new attempt in Requesting and returns its id.</summary>
    public int Begin()
    {
        Id++;
        Enter(Phase.Requesting);
        return Id;
    }

    /// <summary>Enters phase and restarts its clock, keeping the current attempt's id.</summary>
    public void Enter(Phase phase)
    {
        Current = phase;
        _phaseStartedAt = Time.realtimeSinceStartup;
    }

    /// <summary>Whether attempt id is still the current one and in phase.</summary>
    public bool Is(int id, Phase phase) => Id == id && Current == phase;

    public void End() => Current = Phase.None;

    /// <summary>Ends the attempt only if id is still the current one — for continuations that may
    /// finish after a newer attempt began.</summary>
    public void End(int id)
    {
        if (Id == id) End();
    }
}

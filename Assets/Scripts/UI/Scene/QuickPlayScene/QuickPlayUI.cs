using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;

/// <summary>
/// QuickPlayScene's own scene-level UI wiring — mirrors LobbySceneUI's shape, but much simpler:
/// this scene has exactly one thing to show (QuickTableViewUI's PvE wizard), so there's no
/// mode-switching/mutual-exclusivity logic to own, unlike LobbySceneUI's LobbyMainUI-vs-nothing
/// split. Just reacts to QuickTableViewUI's own OnBackToHomeRequested (its Group1 exit button —
/// it has no LobbyScene/QuickPlayScene reference to call LoadHome() itself), OnPveMatchJoined, and
/// OnCardClicked (opens _cardDetailUI — same passthrough shape as LobbySceneUI's own _cardDetailUI).
/// </summary>
public class QuickPlayUI : MonoBehaviour
{
    [SerializeField] private QuickPlayScene _quickPlayScene;
    [SerializeField] private QuickTableViewUI _quickTableViewUI;
    [SerializeField] private CardDetailUI _cardDetailUI;

    // Set once a scene change has started — BaseScene.LoadSceneAsync has no re-entrancy guard, and
    // two can race here: an "eos_committed" delivered twice (game room + personal room) would
    // LoadGame twice, and Back tapped while a join is completing would LoadHome alongside it.
    private bool _leaving;

    private void OnEnable()
    {
        if (_quickTableViewUI != null)
        {
            _quickTableViewUI.OnBackToHomeRequested += HandleBackToHomeRequested;
            _quickTableViewUI.OnPveMatchJoined += HandlePveMatchJoined;
            _quickTableViewUI.OnCardClicked += HandleCardClicked;
            _quickTableViewUI.Show();
        }
        else GameLog.LogError("[QuickPlayUI] No QuickTableViewUI assigned.");
    }

    private void OnDisable()
    {
        if (_quickTableViewUI != null)
        {
            _quickTableViewUI.OnBackToHomeRequested -= HandleBackToHomeRequested;
            _quickTableViewUI.OnPveMatchJoined -= HandlePveMatchJoined;
            _quickTableViewUI.OnCardClicked -= HandleCardClicked;
        }
    }

    /// <summary>QuickTableViewUI.OnCardClicked passthrough (ultimately either group's read-only _houseSelectedSlots review) — same "tap a tile to inspect it" behavior as LobbySceneUI.HandleCardClicked.</summary>
    private void HandleCardClicked(CardTileData data)
    {
        if (_cardDetailUI == null)
        {
            GameLog.LogError("[QuickPlayUI] No CardDetailUI assigned.");
            return;
        }

        _cardDetailUI.Show(data);
    }

    /// <summary>QuickTableViewUI.OnBackToHomeRequested fired — its own Group1 exit button.</summary>
    private void HandleBackToHomeRequested()
    {
        if (_quickPlayScene == null)
        {
            GameLog.LogError("[QuickPlayUI] No QuickPlayScene assigned.");
            return;
        }

        LeaveAsync(_quickPlayScene.LoadHome).Forget();
    }

    /// <summary>
    /// QuickTableViewUI.OnPveMatchJoined fired — pve:game's {type:"eos_committed"} push confirmed
    /// this player's quick_play attestation landed on-chain. Stashes gameId (and the client-clock-
    /// anchored startsAt deadline) on GameManager (the same plain-scene-load handoff role
    /// SetPendingMatch plays for LobbySceneUI's own match-joined flow — see
    /// GameManager.SetPendingPveMatch) then switches to GameScene, which picks it up in its own
    /// Start() and wires PveBattleUI instead of the PvP path.
    /// </summary>
    private void HandlePveMatchJoined(string gameId, DateTime? startsAt)
    {
        GameLog.Log($"[QuickPlayUI] PvE match joined — gameId={gameId}, startsAt={startsAt}");

        if (_quickPlayScene == null)
        {
            GameLog.LogError("[QuickPlayUI] No QuickPlayScene assigned — cannot switch to GameScene.");
            return;
        }

        // Checked before the handoff too, so a duplicate push can't overwrite the pending match
        // a load already in progress is about to pick up.
        if (_leaving)
        {
            GameLog.Log($"[QuickPlayUI] PvE match joined again (gameId={gameId}) while a scene change is already running — ignored.");
            return;
        }

        GameManager.Instance.SetPendingPveMatch(gameId, startsAt);
        LeaveAsync(_quickPlayScene.LoadGame).Forget();
    }

    /// <summary>Runs one scene change at a time (see _leaving). Clears the latch again if the load
    /// returns with this scene still alive — a failed preload/load leaves the player here, and they
    /// must be able to try again; on success this object is destroyed with the scene.</summary>
    private async UniTaskVoid LeaveAsync(Func<UniTask> load)
    {
        if (_leaving) return;
        _leaving = true;
        try
        {
            await load();
        }
        finally
        {
            if (this != null) _leaving = false;
        }
    }
}
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Quick Play (PvE — play vs. the House) popup — a sibling of JoinTableViewUI reusing whatever
/// of its shape the PvE backend actually shares, diverging where it doesn't. See QuickPlayUI's
/// class doc comment for how this gets opened/reacted to (QuickPlayScene's only content).
///
/// Coordinates the two wizard steps, each its own script (see each class's own doc comment for
/// what it owns): QuickTableGroup1UI (House vault picking) and QuickTableGroup2UI (this
/// player's own picking + review + Play). This class itself only owns switching which group
/// GameObject is active, wiring the small cross-group callbacks the split needs (House
/// card-toggle events flowing from Group1 into Group2's display, the free-slot gate flowing the
/// other way), and the external Show()/Hide()/OnPveMatchJoined/OnBackToHomeRequested contract
/// QuickPlayUI already depends on.
///
/// Also the sole subscriber of VaultManager.OnError — every pve:* rejection (a card-lock reject,
/// a quote/create failure with no dedicated error shape, etc.) surfaces here as one generic toast
/// rather than each group trying to react to it individually, same "shared error channel, no
/// per-mint correlation" reasoning as QuickTableGroup1UI's own doc comment, and the exact same
/// shape as LobbySceneUI.HandlePvpError/ExtractDetailsMessage for its own pvp:error.
///
/// Group1UI/Group2UI's own Activate()/Deactivate() — not Unity's OnEnable/OnDisable — are what
/// actually wire their subscriptions, called from this class's OnEnable/OnDisable instead. This
/// matters because ShowGroup1/ShowGroup2 SetActive(false) whichever group isn't showing on every
/// step transition, which must not tear down (or, for Group1's House locks, actively cancel)
/// state that needs to survive the whole popup's lifetime, not just one wizard step — only this
/// coordinator's own GameObject enable state actually matches the popup's true open/close.
/// </summary>
public class QuickTableViewUI : MonoBehaviour
{
    [SerializeField] private QuickTableGroup1UI _group1UI;
    [SerializeField] private QuickTableGroup2UI _group2UI;

    /// <summary>Fired once pve:game's {type:"eos_committed"} push lands (not the earlier {type:"joined"} — see QuickTableGroup2UI.HandlePveGameEvent) — carries the internal gameId plus the client-clock-anchored match-start deadline. Passed straight through from QuickTableGroup2UI's own event of the same name.</summary>
    public event Action<string, DateTime?> OnPveMatchJoined;

    /// <summary>Fired by Group1's own Back (exiting the whole popup, not just stepping back to Group1) — this class has no scene reference to call LoadHome() itself, so QuickPlayUI does that in response, mirroring how CreateTableViewUI fires its own OnBackClicked for the same reason.</summary>
    public event Action OnBackToHomeRequested;

    /// <summary>QuickTableGroup1UI.OnCardClicked/QuickTableGroup2UI.OnCardClicked passed straight through (each group's own read-only _houseSelectedSlots review) — QuickPlayUI opens CardDetailUI off it, same relay shape as OnPveMatchJoined.</summary>
    public event Action<CardTileData> OnCardClicked;

    /// <summary>Always resets to Group1 on open (a reopen after a previous session left it on Group2, e.g. the player backed out via Group1's Back mid-Group2, must not resume there).</summary>
    private void OnEnable()
    {
        ShowGroup1();

        _group1UI.Activate();
        _group2UI.Activate(Hide);

        _group1UI.OnNextClicked += HandleGroup1Next;
        _group1UI.OnBackClicked += HandleGroup1Back;
        _group1UI.OnHouseCardToggled += _group2UI.HandleHouseCardToggled;
        _group1UI.OnCardClicked += HandleGroup1CardClicked;
        _group1UI.CanSelectMore = _ => _group2UI.HasFreeHouseSlot();
        _group2UI.HouseSelectionSource = () => _group1UI.HouseSelection;

        _group2UI.OnBackClicked += HandleGroup2Back;
        _group2UI.OnPveMatchJoined += HandlePveMatchJoined;
        _group2UI.OnCardClicked += HandleGroup2CardClicked;

        VaultManager.Instance.OnError += HandlePveError;

        // Group1's own Deactivate (this class's own OnDisable, below) already released whatever
        // the previous visit left locked, so a fresh open has nothing left to cancel here.
        _group1UI.ResetSelections(releaseLocks: false);
        _group2UI.ResetSelections();
    }

    private void OnDisable()
    {
        _group1UI.Deactivate();
        _group2UI.Deactivate();

        _group1UI.OnNextClicked -= HandleGroup1Next;
        _group1UI.OnBackClicked -= HandleGroup1Back;
        _group1UI.OnHouseCardToggled -= _group2UI.HandleHouseCardToggled;
        _group1UI.OnCardClicked -= HandleGroup1CardClicked;
        _group1UI.CanSelectMore = null;
        _group2UI.HouseSelectionSource = null;

        _group2UI.OnBackClicked -= HandleGroup2Back;
        _group2UI.OnPveMatchJoined -= HandlePveMatchJoined;
        _group2UI.OnCardClicked -= HandleGroup2CardClicked;

        VaultManager.Instance.OnError -= HandlePveError;
    }

    /// <summary>Opens the popup — OnEnable resets it to Group1 (see its own doc comment) regardless of whether this or a direct gameObject.SetActive(true) call is what actually enabled it.</summary>
    public void Show()
    {
        gameObject.SetActive(true);
    }

    public void Hide() => gameObject.SetActive(false);

    private void ShowGroup1()
    {
        _group1UI.gameObject.SetActive(true);
        _group2UI.gameObject.SetActive(false);
    }

    private void ShowGroup2()
    {
        _group1UI.gameObject.SetActive(false);
        _group2UI.gameObject.SetActive(true);
    }

    /// <summary>Group1's own Next — the House side is picked there, so advancing just switches which group is visible; nothing to submit yet (that's Group2's own Play button).</summary>
    private void HandleGroup1Next() => ShowGroup2();

    /// <summary>Group1's own Back — exits the whole popup, abandoning the pick entirely (not just stepping back to review it, that's Group2's own Back). Asks QuickPlayUI to load Home; the scene unload disables this popup, and its OnDisable is what actually releases any House locks (via Group1.Deactivate). The popup isn't hidden here (the Hide() call is left commented out) — it stays up until the scene switch.</summary>
    private void HandleGroup1Back()
    {
        //Hide();
        OnBackToHomeRequested?.Invoke();
    }

    /// <summary>Group2's own Back — steps back to Group1 without touching the House selection.</summary>
    private void HandleGroup2Back() => ShowGroup1();

    /// <summary>QuickTableGroup2UI.OnPveMatchJoined — the match is confirmed; passed straight through for QuickPlayUI to load GameScene. The popup isn't hidden here (the Hide() call is left commented out) — it goes with the scene.</summary>
    private void HandlePveMatchJoined(string gameId, DateTime? startsAt)
    {
        //Hide();
        // Before the scene switch disables the popup: that disable runs Group1.Deactivate, which
        // would otherwise cancel the locks on House cards the game now owns.
        _group1UI.MarkHandedOff();
        OnPveMatchJoined?.Invoke(gameId, startsAt);
    }

    private void HandleGroup1CardClicked(CardTileData data) => OnCardClicked?.Invoke(data);
    private void HandleGroup2CardClicked(CardTileData data) => OnCardClicked?.Invoke(data);

    /// <summary>VaultManager.OnError — same shape as LobbySceneUI.HandlePvpError for pvp:error: hides any loading overlay a request in flight may have shown, then toasts the localized message for the error's code (ServerErrorMessages — generic for unknown codes; the server's own Details/Message is logged) rather than a blocking popup.</summary>
    private void HandlePveError(PveErrorPayload error)
    {
        // Server text is English and technical — logged, not shown; the player gets the localized
        // copy for the code (see ServerErrorMessages).
        string serverMessage = ExtractDetailsMessage(error?.Details);
        if (string.IsNullOrEmpty(serverMessage)) serverMessage = error?.Message;
        GameLog.LogWarning($"[QuickTableViewUI] {SocketEvents.PveError} {error?.Code}: {serverMessage}");

        if (!UIManager.HasInstance) return;
        UIManager.Instance.HideLoading();
        UIManager.Instance.ShowToast(ServerErrorMessages.ForOrGeneric(error?.Code), ToastMessage.ToastType.Error);
    }

    /// <summary>Pulls "message" out of PveErrorPayload.Details, which per the sheet is either a single object (most codes) or an array of zod issue objects (VALIDATION_ERROR) — joins all present messages by newline when it's an array. Same shape as LobbySceneUI.ExtractDetailsMessage for PvpErrorPayload.Details.</summary>
    private static string ExtractDetailsMessage(JToken details)
    {
        if (details == null) return null;

        if (details.Type == JTokenType.Array)
        {
            return string.Join("\n", details
                .Select(item => (string)item["message"])
                .Where(message => !string.IsNullOrEmpty(message)));
        }

        return details.Type == JTokenType.Object ? (string)details["message"] : null;
    }
}

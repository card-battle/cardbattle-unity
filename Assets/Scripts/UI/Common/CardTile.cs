using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>Mirrors bag:state's per-card status (Docs/PostmanDoc/socket-events.xlsx, "Bag Flow" sheet) — Available is the default/no-badge state, the other four each show one State badge in the prefab.</summary>
public enum CardTileState
{
    Available,
    InTable,
    Finalizing,
    Claimable,
    Invalid,
}

/// <summary>
/// A separate one-of-N badge group from CardTileState — shows a deposit/withdraw operation's
/// own transaction-processing progress for this card (Queue/Waiting/Finalizing/Failed/Cancelled/
/// Deposited under CardTile/Scale/Queue in the prefab), independent of and layered on top of
/// whatever CardTileState badge the card is already showing. None hides the whole group, same
/// as CardTileState.Available. No wire status is documented yet to drive this automatically
/// (unlike CardTileState's SetState(string)) — callers driving an in-flight operation set it
/// directly via SetQueueState(CardTileQueueState).
/// </summary>
public enum CardTileQueueState
{
    None,
    Waiting,
    Queued,
    Finalizing,
    Failed,
    Cancelled,
    Deposited,
    Withdrew,
}

/// <summary>
/// Single NFT/card tile in a pooled card grid (see PocketViewUI). Owns the name/price
/// text; image loading and the reload button live in CardTileBase (_base) — this class
/// forwards SetData/ReleaseImage to it.
///
/// Click/hold detection is implemented here rather than solely relying on CardTileBase's,
/// because CardTileBase only covers its own (image-sized) raycast area — CardBorder/
/// CardName/PriceTag/Check live outside it as CardTile's direct children instead (see
/// CardTile.prefab), so a tap there would never reach an IPointerClickHandler on
/// CardTileBase (Unity only walks up the ancestor chain from the hit Graphic, never into
/// a sibling subtree). Awake disables CardTileBase's own tap handling (SetTapEnabled(false)
/// — see its doc comment) so CardTile is unambiguously the sole handler for the whole tile,
/// image included, rather than splitting "which object saw the press" by tap location; the
/// _base.OnClicked/OnHeld subscriptions below are dead weight while tap is disabled but kept
/// as a no-cost fallback in case a caller ever re-enables it.
/// </summary>
public class CardTile : MonoBehaviour, IPointerClickHandler, IPointerDownHandler, IPointerUpHandler
{
    [SerializeField] private TextMeshProUGUI _priceText;
    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private Transform _scaleObject;
    [SerializeField] private CardTileBase _base;
    [SerializeField] private GameObject _checkImage;
    [SerializeField] private GameObject _checkNoneImage;

    // "Pick me"/"Sell me" call-to-action badges (CardTile/ScaleTile/Pick and .../Sell in the
    // prefab) — same slot as the Check/CheckNone pair, shown *instead of* the plain empty
    // CheckNone circle while the tile is unchecked. See SetPickVisible/SetSellVisible.
    [SerializeField] private GameObject _pickImage;
    [SerializeField] private GameObject _sellImage;

    // Badge objects under CardTile/Scale/State (see CardTile.prefab) — Available shows none
    // of them, every other state shows exactly one.
    [SerializeField] private GameObject _stateShow;
    [SerializeField] private GameObject _stateInTable;
    [SerializeField] private GameObject _stateFinalizing;
    [SerializeField] private TextMeshProUGUI _stateFinalizingText;
    [SerializeField] private GameObject _stateClaimable;
    [SerializeField] private GameObject _stateInvalid;

    // Badge objects under CardTile/Scale/Queue (see CardTile.prefab) — mirrors the _state*
    // group above but for CardTileQueueState; None shows none of them.
    [SerializeField] private GameObject _queueShow;
    [SerializeField] private GameObject _queueWaiting;
    [SerializeField] private GameObject _queueQueued;
    [SerializeField] private GameObject _queueFinalizing;
    [SerializeField] private GameObject _queueFailed;
    [SerializeField] private GameObject _queueCancelled;
    [SerializeField] private GameObject _queueDeposited;
    [SerializeField] private GameObject _queueWithdrew;
    
    [SerializeField] private GameObject _groupLock;
    [SerializeField] private TextMeshProUGUI _lockText;

    // ClaimState/Claim/Text in the prefab — see ShowClaimState's own doc comment.
    [SerializeField] private GameObject _groupClaimState;
    [SerializeField] private TextMeshProUGUI _claimStateText;

    [SerializeField] private float _holdDuration = 0.5f;

    // Set on every SetData — used for taps CardTileBase never sees (outside its own
    // raycast area), so this class needs its own copy rather than reading CardTileBase's.
    private CardTileData _data;

    /// <summary>The card this tile is currently showing — lets an owner (e.g. PocketViewUI) match a click's CardTileData back to the tile instance that fired it.</summary>
    public CardTileData Data => _data;

    private Coroutine _holdRoutine;

    // Mirrors CardTileBase's _holdTriggered — set once this tile's own hold timer fires,
    // read (and reset on the next OnPointerDown) by OnPointerClick to swallow the trailing
    // click. Independent of CardTileBase's flag: whichever of the two actually receives the
    // press/release for a given tap owns suppressing its own click.
    private bool _holdTriggered;

    /// <summary>Fires when this tile is tapped anywhere on it.</summary>
    public event Action<CardTileData> OnClicked;

    /// <summary>Fires when the pointer holds on this tile past the hold threshold, before it's released.</summary>
    public event Action<CardTileData> OnHeld;

    public bool IsChecked { get; private set; }

    public CardTileState State { get; private set; } = CardTileState.Available;

    public CardTileQueueState QueueState { get; private set; } = CardTileQueueState.None;

    // Off by default — most views (PocketViewUI, LeaderboardBillboardUI, etc.) never show a
    // checkbox at all. Only a view that actually needs card selection (e.g. CreateTableView's
    // card picker) should call SetCheckVisible(true), typically once when it sets up its pool
    // rather than per-card.
    private bool _checkVisible;

    // Same opt-in-per-view idea as _checkVisible, for the Pick/Sell prompts — off unless a view
    // explicitly asks for one (only TableCardViewUI's Bag-mode instance does, for Pick).
    private bool _pickVisible;
    private bool _sellVisible;

    private void Awake()
    {
        if (_base != null)
        {
            _base.OnClicked += HandleBaseClicked;
            _base.OnHeld += HandleBaseHeld;
            _base.SetTapEnabled(false);
        }
    }

    private void OnDestroy()
    {
        if (_base != null)
        {
            _base.OnClicked -= HandleBaseClicked;
            _base.OnHeld -= HandleBaseHeld;
        }
    }

    public void SetData(CardTileData data, float scale = 1f)
    {
        if (data == null) return;
        _data = data;

        SetScale(scale);
        if (_nameText != null) _nameText.text = data.Name;
        if (_priceText != null)
            _priceText.text = $"${NumberFormat.Shorten(data.CardDetailData?.InsuredValue)}";

        // Tiles are pooled/reused (see CardTileBase's class doc comment) — reset to
        // unchecked on every new card so a previous card's selection state can't carry over.
        SetChecked(false);

        // Same pooling concern as SetChecked above — a previous card's bag state (e.g.
        // Withdraw) must not carry over onto the next card shown by this reused tile. Callers
        // that know the incoming card's actual bag:state status call SetState afterward.
        SetState(CardTileState.Available);

        // Same pooling concern — a previous card's in-flight operation badge must not carry
        // over either. Callers driving an active deposit/withdraw call SetQueueState afterward.
        SetQueueState(CardTileQueueState.None);

        // Same pooling concern — a previous card's Locked-by badge must not carry over.
        // QuickTableGroup1UI.ApplyCardToTile (the only caller with a lock state to show) calls
        // ShowLock afterward, unconditionally, for every tile it touches.
        ShowLock(false);

        // Same pooling concern — a previous card's claim-lifecycle badge must not carry over.
        // ClaimDetailViewUI (the only caller with a claim status to show) calls ShowClaimState
        // afterward.
        ShowClaimState(null);

        if (_base != null) _base.SetData(data);
    }

    /// <summary>Shows the badge for state (none for Available) under State in the prefab — mirrors bag:state's per-card status.</summary>
    public void SetState(CardTileState state)
    {
        State = state;
        if (_stateShow != null) _stateShow.SetActive(state != CardTileState.Available);
        if (_stateInTable != null) _stateInTable.SetActive(state == CardTileState.InTable);
        if (_stateFinalizing != null) _stateFinalizing.SetActive(state == CardTileState.Finalizing);
        if (_stateClaimable != null) _stateClaimable.SetActive(state == CardTileState.Claimable);
        if (_stateInvalid != null) _stateInvalid.SetActive(state == CardTileState.Invalid);
    }

    /// <summary>Convenience for CardTileData.Lock — shows the Locked badge (a card someone, possibly this player, currently holds a pve:card-lock on; see QuickTableGroup1UI.ApplyCardToTile).</summary>
    public void ShowLock(bool isLocked = false, string lockedBy = "")
    {
        if (_groupLock != null) _groupLock.SetActive(isLocked);
        // lockedBy is another player's display name — escaped so rich-text tags in it render as
        // typed on every viewer's grid (see StringFormat.EscapeRichText).
        string name = StringFormat.EscapeRichText(lockedBy);
        if (_lockText != null) _lockText.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "SELECTED_BY", $"Selected by {name}", name);
    }

    /// <summary>Convenience for CardTileData.ClaimStatus — shows the ClaimState badge (under CardTile/ScaleTile/ClaimState in the prefab) for a pot/own-stake card's claim lifecycle from GET /pvp/claimable (CLAIM | IN_TABLE | LOST_IN_MATCH | RETURNED | FEE_OFFSET | WITHDRAWN — see PvpClaimStateCard.Status's own doc comment). Hidden for "CLAIM" (the card is still normally in this match, nothing to flag) and for null/empty (every non-claim CardTileData source); shown with its localized label (ToDisplayLabel) otherwise. Only ClaimDetailViewUI's tiles call this — ClaimElementUI's row uses CardTileBase, which has no such badge at all.</summary>
    public void ShowClaimState(string status)
    {
        bool show = !string.IsNullOrEmpty(status) && status != "CLAIM";
        if (_groupClaimState != null) _groupClaimState.SetActive(show);
        if (_claimStateText != null) _claimStateText.text = ToDisplayLabel(status);
    }

    /// <summary>The ClaimState badge's localized label for a wire status (see ShowClaimState) — each
    /// shown status has a Common key of the same name. Anything else (a status this client doesn't
    /// know yet) reads as Invalid rather than surfacing the raw server enum; CLAIM and null/empty
    /// land there too, but ShowClaimState keeps the badge hidden for those.</summary>
    private static string ToDisplayLabel(string status) => status switch
    {
        "IN_TABLE" => LocalizedCommon("IN_TABLE", "In Table"),
        "LOST_IN_MATCH" => LocalizedCommon("LOST_IN_MATCH", "Lost in Match"),
        "RETURNED" => LocalizedCommon("RETURNED", "Returned"),
        "FEE_OFFSET" => LocalizedCommon("FEE_OFFSET", "Fee Offset"),
        "WITHDRAWN" => LocalizedCommon("WITHDRAWN", "Withdrawn"),
        _ => LocalizedCommon("INVALID", "Invalid"),
    };

    /// <summary>Parses CardTileData.Status (bag:state's raw "available"|"in_table"|"depositing"|"withdrawing"|"claimable"|"invalid" string — see its doc comment) and applies it via SetState(CardTileState). Unrecognized/null/empty (e.g. WalletViewUI's wallet cards, which never carry a bag status) falls back to Available/no badge, same as SetData's own reset.</summary>
    public void SetState(string status)
    {
        SetState(ResolveState(status));
    }

    private static CardTileState ResolveState(string status) => status switch
    {
        "in_table" => CardTileState.InTable,
        "pending_deposit" => CardTileState.Finalizing,
        "pending_withdraw" => CardTileState.Finalizing,
        "claimable" => CardTileState.Claimable,
        "invalid" => CardTileState.Invalid,
        _ => CardTileState.Available,
    };

    /// <summary>
    /// Applies status via SetState(string) the normal way, unless queueState is anything but
    /// None — in that case it overrides entirely: forces the State badge to Finalizing and
    /// repurposes _stateFinalizingText as a generic label showing queueState's localized name
    /// (see ToQueueLabel), regardless of whatever the server's own Status says. An in-flight deposit/withdraw is a more relevant, higher-
    /// priority thing to show the player than the card's normal bag state, so this replaces
    /// rather than stacks alongside it (contrast SetQueueState below, which is its own separate
    /// badge group — still used by TransferProgressContentUI's own dedicated per-card row, just
    /// not by a grid rendering this same CardTileData elsewhere). Explicitly clears
    /// _stateFinalizingText on the plain-status path too (not just setting it on the override
    /// path) so a pooled tile that previously showed a queue name doesn't leak it onto the next
    /// card that merely happens to also land on CardTileState.Finalizing via "pending_deposit"/
    /// "pending_withdraw" (see SetState(string)) but has no active queueState of its own.
    /// PocketViewUI.RebuildCardGrid/TableCardViewUI.SetData call this instead of choosing between
    /// SetState(string) and a separate queue badge themselves.
    /// </summary>
    public void SetState(string status, CardTileQueueState queueState)
    {
        if (queueState != CardTileQueueState.None)
        {
            SetState(CardTileState.Finalizing);
            if (_stateFinalizingText != null) _stateFinalizingText.text = ToQueueLabel(queueState);
            return;
        }

        CardTileState resolved = ResolveState(status);

        // Finalizing via the raw status alone (no queueState of its own to name a step) has no
        // queue name to show — default to a generic label instead of leaving the badge blank.
        if (_stateFinalizingText != null)
        {
            _stateFinalizingText.text = resolved == CardTileState.Finalizing
                ? LanguageManager.Localized(LanguageManager.StringTableId.Common, "PROCESSING", "Processing")
                : string.Empty;
        }

        SetState(resolved);
    }

    /// <summary>queueState's display label — the same Common keys CardTile.prefab's own Queue
    /// badges localize with, so the Finalizing-badge override above reads identically to the
    /// dedicated badge TransferProgressContentUI shows for the same state.</summary>
    private static string ToQueueLabel(CardTileQueueState queueState) => queueState switch
    {
        CardTileQueueState.Queued => LocalizedCommon("IN_QUEUE", "In Queue"),
        CardTileQueueState.Waiting => LocalizedCommon("WAITING", "Waiting"),
        CardTileQueueState.Finalizing => LocalizedCommon("FINALIZING", "Finalizing"),
        CardTileQueueState.Failed => LocalizedCommon("TRANSACTION_FAILED", "Transaction failed"),
        CardTileQueueState.Cancelled => LocalizedCommon("CANCELED", "Canceled"),
        CardTileQueueState.Deposited => LocalizedCommon("DEPOSITED", "Deposited"),
        CardTileQueueState.Withdrew => LocalizedCommon("WITHDREW", "Withdrew"),
        _ => string.Empty,
    };

    private static string LocalizedCommon(string key, string fallback) =>
        LanguageManager.Localized(LanguageManager.StringTableId.Common, key, fallback);

    /// <summary>Shows the badge for state (none for None) under Queue in the prefab — an in-flight deposit/withdraw operation's own transaction-processing progress, independent of SetState's CardTileState badge.</summary>
    public void SetQueueState(CardTileQueueState state)
    {
        QueueState = state;
        if (_queueShow != null) _queueShow.SetActive(state != CardTileQueueState.None);
        if (_queueWaiting != null) _queueWaiting.SetActive(state == CardTileQueueState.Waiting);
        if (_queueQueued != null) _queueQueued.SetActive(state == CardTileQueueState.Queued);
        if (_queueFinalizing != null) _queueFinalizing.SetActive(state == CardTileQueueState.Finalizing);
        if (_queueFailed != null) _queueFailed.SetActive(state == CardTileQueueState.Failed);
        if (_queueCancelled != null) _queueCancelled.SetActive(state == CardTileQueueState.Cancelled);
        if (_queueDeposited != null) _queueDeposited.SetActive(state == CardTileQueueState.Deposited);
        if (_queueWithdrew != null) _queueWithdrew.SetActive(state == CardTileQueueState.Withdrew);
    }

    /// <summary>Toggles the Check/CheckNone visual pair — caller-driven (e.g. in response to OnClicked), this doesn't toggle itself on tap. No-op visually unless SetCheckVisible(true) was called.</summary>
    public void SetChecked(bool isChecked)
    {
        IsChecked = isChecked;
        ApplyCheckVisual();
    }

    /// <summary>Opts this tile into showing the Check/CheckNone pair at all — most views never call this, leaving both permanently hidden regardless of IsChecked.</summary>
    public void SetCheckVisible(bool visible)
    {
        _checkVisible = visible;
        ApplyCheckVisual();
    }

    /// <summary>Opts this tile into showing the "Pick me" prompt while it's unchecked, in place of the plain empty CheckNone circle — the Check ("Selected") badge still takes over the moment SetChecked(true) lands, same as without it. Independent of SetCheckVisible: a view that wants the prompt *and* the selected state calls both (see TableCardViewUI.SetData's Bag-mode tiles).</summary>
    public void SetPickVisible(bool visible)
    {
        _pickVisible = visible;
        ApplyCheckVisual();
    }

    /// <summary>The "Sell me" counterpart to SetPickVisible — same unchecked-state slot, and Pick wins if a view somehow opts into both. No view wires this yet; the badge exists in the prefab ahead of the sell flow it belongs to.</summary>
    public void SetSellVisible(bool visible)
    {
        _sellVisible = visible;
        ApplyCheckVisual();
    }

    private void ApplyCheckVisual()
    {
        bool showChecked = _checkVisible && IsChecked;

        // Pick/Sell are unchecked-state prompts — they occupy the same corner as CheckNone, so
        // exactly one of the three can be up, and none of them once the tile is checked.
        // Gated on IsChecked rather than showChecked so a checked tile never asks to be picked
        // even in the odd case of a view that opted into Pick/Sell but not SetCheckVisible.
        bool showPick = _pickVisible && !IsChecked;
        bool showSell = _sellVisible && !showPick && !IsChecked;

        if (_checkImage != null) _checkImage.SetActive(showChecked);
        if (_checkNoneImage != null) _checkNoneImage.SetActive(_checkVisible && !IsChecked && !showPick && !showSell);
        if (_pickImage != null) _pickImage.SetActive(showPick);
        if (_sellImage != null) _sellImage.SetActive(showSell);
    }

    private void SetScale(float scale)
    {
        _scaleObject.localScale = new Vector3(scale, scale, scale);
    }

    /// <summary>Releases whatever this tile is currently holding/loading — see CardTileBase.ReleaseImage.</summary>
    public void ReleaseImage()
    {
        if (_base != null) _base.ReleaseImage();
        CancelHold();
    }

    /// <summary>Switches this tile's image from _data.ImageUrl to _data.BackImageUrl — see CardTileBase.SetAsBack. Name/price text (this class's own fields) are left as-is, since the back of a card is still the same card.</summary>
    public void SetAsBack()
    {
        if (_base != null) _base.SetAsBack();
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_holdTriggered) return;
        OnClicked?.Invoke(_data);
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        _holdTriggered = false;
        if (_holdRoutine != null) StopCoroutine(_holdRoutine);
        _holdRoutine = StartCoroutine(HoldTimer(eventData));
    }

    public void OnPointerUp(PointerEventData eventData) => CancelHold();

    /// <summary>Stops any in-flight hold timer without firing OnHeld — used on pointer up (press ended before the threshold) and whenever this tile is handed back to its pool.</summary>
    private void CancelHold()
    {
        if (_holdRoutine == null) return;

        StopCoroutine(_holdRoutine);
        _holdRoutine = null;
    }

    /// <summary>pressEvent is the same PointerEventData the input module keeps updating for this
    /// press, so its dragging flag reflects whether the press has since turned into a drag — e.g.
    /// the player scrolling the grid this tile sits in (the parent ScrollRect gets the drag, since
    /// this class has no drag handler of its own). EventSystem already drops the trailing click
    /// for a press that became a drag; this does the same for hold, so a slow scroll that happens
    /// to last past _holdDuration doesn't fire OnHeld mid-scroll.</summary>
    private IEnumerator HoldTimer(PointerEventData pressEvent)
    {
        yield return new WaitForSeconds(_holdDuration);

        _holdRoutine = null;
        if (pressEvent != null && pressEvent.dragging) yield break;

        _holdTriggered = true;
        OnHeld?.Invoke(_data);
    }

    private void HandleBaseClicked(CardTileData data) => OnClicked?.Invoke(data);

    private void HandleBaseHeld(CardTileData data) => OnHeld?.Invoke(data);
}
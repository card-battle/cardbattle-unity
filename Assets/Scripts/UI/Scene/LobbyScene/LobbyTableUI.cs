using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Single row/card in LobbyMainUI's Open Tables / My Tables lists (also reused pooled by
/// LobbyMainUI itself for the carousel). Pooled and reused the same way CardTile is pooled
/// by MyCardPopup, so SetData must reset every piece of state it touches rather than relying
/// on the object being freshly instantiated.
///
/// Join fires OnJoinClicked (see TableViewUI/LobbyMainUI/LobbySceneUI, which forward it
/// up to show JoinTableViewUI — which sends a real pvp:join-table request and signs/sends
/// join_game via ContractManager.SubmitJoinGameAsync). Cancel sends pvp:cancel-table directly
/// (see HandleCancelClicked) — fire-and-forget from this row; the response's real unsigned
/// stop_table+release_stake instruction pair is signed/broadcast in
/// LobbySceneUI.HandleCancelTableResponse via ContractManager. Invite builds a join
/// deeplink and copies it to the clipboard (see HandleInviteClicked) — no native share sheet,
/// per product decision. On WebGL the link is built from Application.absoluteURL's scheme+host
/// (the page's real host) rather than GameManager.InviteDeeplinkBaseUrl (ServerConfig's "Deeplink"
/// entry), since that entry's domain is an Android App Links target with nothing actually hosted
/// at /join/ for a browser to load; other platforms still use InviteDeeplinkBaseUrl — gated by an
/// actual UNITY_WEBGL check, not Application.absoluteURL's emptiness, since that property is
/// also populated on Android/iOS (with whatever deeplink cold-started the app, see
/// DeepLinkManager) and would otherwise leak a stale/wrong URL into a freshly-built invite link.
/// Only the scheme+host is used, not the full absoluteURL — it's a WebGL SPA, so the URL bar (and
/// absoluteURL) keeps whatever path the page first loaded at, which would otherwise get echoed
/// into every invite link built by a player who themselves arrived via a "/join/table=X" link.
///
/// A tap anywhere else on the tile fires OnTableClicked, via its own
/// _tableButton (a dedicated Button, not IPointerClickHandler on the whole tile) — this needs
/// its own RectTransform in the prefab distinct from _joinButton/_cancelButton/_inviteButton's,
/// so its clickable range can be sized/positioned independently of the tile's full bounds.
/// </summary>
public class LobbyTableUI : MonoBehaviour
{
    [SerializeField] private GameObject[] _boardBG;
    [SerializeField] private GameObject _vsIcon;
    [SerializeField] private TextMeshProUGUI _stateChipText;

    [SerializeField] private GameObject _p1Side;
    [SerializeField] private TextMeshProUGUI _p1WalletText;
    [SerializeField] private TextMeshProUGUI _p1BetText;
    [SerializeField] private GameObject _p1ExtraBadge;
    [SerializeField] private TextMeshProUGUI _p1ExtraCountText;
    [SerializeField] private AvatarRect _p1AvatarRect;
    [SerializeField] private Transform _p1CardStackPlaceholder;

    // Highlighted variant of P1Side shown instead of it once P1 (host/blue) has won —
    // its own duplicate wallet/bet/extra-badge fields, see LobbyTable.prefab's
    // CardPanel > P1SideBlueWin.
    [SerializeField] private GameObject _p1SideBlueWin;
    [SerializeField] private TextMeshProUGUI _p1WalletTextBlueWin;
    [SerializeField] private TextMeshProUGUI _p1BetTextBlueWin;
    [SerializeField] private GameObject _p1ExtraBadgeBlueWin;
    [SerializeField] private TextMeshProUGUI _p1ExtraCountTextBlueWin;
    [SerializeField] private AvatarRect _p1AvatarBlueWinRect;
    [SerializeField] private Transform _p1CardStackPlaceholderBlueWin;

    [SerializeField] private GameObject _p2Side;
    [SerializeField] private GameObject _p2OccupiedGroup;
    [SerializeField] private TextMeshProUGUI _p2WalletText;
    [SerializeField] private TextMeshProUGUI _p2BetText;
    [SerializeField] private GameObject _p2ExtraBadge;
    [SerializeField] private TextMeshProUGUI _p2ExtraCountText;
    [SerializeField] private AvatarRect _p2AvatarRect;
    [SerializeField] private Transform _p2CardStackPlaceholder;

    // Highlighted variant of P2Side shown instead of it once P2 (red) has won — its own
    // duplicate occupied-group/wallet/bet/extra-badge fields, see LobbyTable.prefab's
    // CardPanel > P2SideRedWin > P2OccupiedGroup.
    [SerializeField] private GameObject _p2SideRedWin;
    [SerializeField] private GameObject _p2OccupiedGroupRedWin;
    [SerializeField] private TextMeshProUGUI _p2WalletTextRedWin;
    [SerializeField] private TextMeshProUGUI _p2BetTextRedWin;
    [SerializeField] private GameObject _p2ExtraBadgeRedWin;
    [SerializeField] private TextMeshProUGUI _p2ExtraCountTextRedWin;
    [SerializeField] private AvatarRect _p1AvatarRedWinRect;
    [SerializeField] private Transform _p2CardStackPlaceholderRedWin;

    [SerializeField] private GameObject _openSeatGroup;
    [SerializeField] private TextMeshProUGUI _joinPriceRangeText;
    [SerializeField] private Button _joinButton;

    [SerializeField] private GameObject _myActionsGroup;
    [SerializeField] private Button _cancelButton;
    [SerializeField] private Button _inviteButton;

    // Dedicated Button for the tile's own "anywhere else" tap (see OnTableClicked) — its own
    // RectTransform in the prefab, separate from _joinButton/_cancelButton/_inviteButton, so its
    // clickable range can be sized/positioned independently of the tile's full bounds instead of
    // catching every raycast-target hit under this GameObject.
    [SerializeField] private Button _tableButton;

    [SerializeField] private float _scaleReduce = 0.33f;

    private LobbyTableData _data;

    /// <summary>Fires when Join is clicked, with this row's table data — TableViewUI forwards it up to LobbyMainUI, then LobbySceneUI, which shows JoinTableViewUI.</summary>
    public event Action<LobbyTableData> OnJoinClicked;

    /// <summary>Fires when _tableButton is clicked, with this row's table data — bubbles up the same way as OnJoinClicked (TableViewUI/LobbyMainUI subscribe both tab-list tiles and carousel tiles, then LobbySceneUI). Fires for every tile regardless of state/ownership; LobbySceneUI decides what (if anything) that means.</summary>
    public event Action<LobbyTableData> OnTableClicked;

    /// <summary>Fires when any of this row's card slots (P1/P2, either win-variant) is tapped, with that slot's own CardTileData — bubbles up the same path as OnTableClicked (TableViewUI/LobbyMainUI, then LobbySceneUI opens CardDetailUI), same "tap a tile to inspect it" pattern as BattleMainUI.OnCardClicked/PocketViewUI.OnCardTileClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    // Each *CardStackPlaceholder now has exactly MaxCardSlots fixed CardTileBase children
    // (no more pool) — fetched lazily via GetComponentsInChildren (see EnsureCardSlots), not
    // serialized directly, so no extra Inspector wiring is needed beyond the placeholder
    // Transform already assigned. RefreshCardStack shows the first min(cards.Count,
    // MaxCardSlots) of them and disables the rest; any count beyond MaxCardSlots instead
    // surfaces via the separate *ExtraBadge/*ExtraCountText pair (see SetP1Side/SetP2Side).
    private const int MaxCardSlots = 3;
    private CardTileBase[] _p1CardSlots;
    private CardTileBase[] _p1CardSlotsBlueWin;
    private CardTileBase[] _p2CardSlots;
    private CardTileBase[] _p2CardSlotsRedWin;

    private void Awake()
    {
        // Wired once here, not per-SetData: this tile is pooled and reused by
        // LobbyMainUI (see class doc comment), so Awake only runs once per pooled
        // instance — a per-SetData AddListener would stack a duplicate handler on
        // every reuse.
        if (_joinButton != null) _joinButton.onClick.AddListener(HandleJoinClicked);
        if (_cancelButton != null) _cancelButton.onClick.AddListener(HandleCancelClicked);
        if (_inviteButton != null) _inviteButton.onClick.AddListener(HandleInviteClicked);
        if (_tableButton != null) _tableButton.onClick.AddListener(HandleTableClicked);

        // Deliberately not fetching the *CardSlots arrays here (see EnsureCardSlots) — a tile
        // instantiated by TableViewUI's ObjectPool while its tab isn't yet selected has its
        // whole hierarchy inactive, so Unity defers Awake() until the tab is later shown. But
        // TableViewUI.SetData calls tile.SetData right after Get() regardless, so an Awake-time
        // fetch would still be null for that first SetData — EnsureCardSlots fetches lazily on
        // first actual use instead, which works no matter when Awake happens to run.
    }

    /// <summary>Populates cache from placeholder on first call (GetComponentsInChildren is a structural query — it works on an inactive hierarchy just fine, unlike Awake) and returns it; a no-op on every later call. See Awake's comment for why this can't just live there. Also wires each newly-fetched slot's OnClicked into HandleCardTileClicked here, once per slot for the same reason Awake wires _joinButton etc. only once per pooled instance.</summary>
    private CardTileBase[] EnsureCardSlots(ref CardTileBase[] cache, Transform placeholder)
    {
        if (cache != null) return cache;

        cache = placeholder != null
            ? placeholder.GetComponentsInChildren<CardTileBase>(true)
            : Array.Empty<CardTileBase>();

        foreach (var slot in cache)
        {
            if (slot != null) slot.OnClicked += HandleCardTileClicked;
        }

        return cache;
    }

    private void HandleCardTileClicked(CardTileData data) => OnCardClicked?.Invoke(data);

    private void OnDestroy()
    {
        if (_joinButton != null) _joinButton.onClick.RemoveListener(HandleJoinClicked);
        if (_cancelButton != null) _cancelButton.onClick.RemoveListener(HandleCancelClicked);
        if (_inviteButton != null) _inviteButton.onClick.RemoveListener(HandleInviteClicked);
        if (_tableButton != null) _tableButton.onClick.RemoveListener(HandleTableClicked);

        UnsubscribeCardSlots(_p1CardSlots);
        UnsubscribeCardSlots(_p1CardSlotsBlueWin);
        UnsubscribeCardSlots(_p2CardSlots);
        UnsubscribeCardSlots(_p2CardSlotsRedWin);
    }

    private void UnsubscribeCardSlots(CardTileBase[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.OnClicked -= HandleCardTileClicked;
        }
    }

    public void SetData(LobbyTableData data)
    {
        _data = data;
        if (data == null) return;

        // HostWin only means anything once the table has actually finished — mid-game
        // (Live) it's still the unset default, so gate both win panels on Ended rather
        // than reusing the old Live-or-Ended check.
        bool isEnded = data.State == LobbyTableUiState.Ended;
        bool p1Wins = isEnded && data.HostWin;
        bool p2Wins = isEnded && !data.HostWin;

        SetBoardBg(data.State, p1Wins, p2Wins);

        if (_stateChipText != null) _stateChipText.text = StateLabel(data.State);

        SetP1Side(data, p1Wins);
        SetP2Side(data, p2Wins);
    }

    private void SetBoardBg(LobbyTableUiState state, bool p1Wins, bool p2Wins)
    {
        _boardBG[0]?.SetActive(state == LobbyTableUiState.Waiting || state == LobbyTableUiState.Preparing);
        _boardBG[1]?.SetActive(state == LobbyTableUiState.Live);
        _boardBG[2]?.SetActive(p2Wins); // RedWin
        _boardBG[3]?.SetActive(p1Wins); // BlueWin

        if (_vsIcon != null) _vsIcon.SetActive(state != LobbyTableUiState.Ended);
    }

    /// <summary>Populates P1Side (always) plus P1SideBlueWin's own duplicate fields, swapping to show the latter once P1 (host/blue) has won — see LobbyTable.prefab's CardPanel > P1Side / P1SideBlueWin.</summary>
    private void SetP1Side(LobbyTableData data, bool p1Wins)
    {
        if (_p1Side != null) _p1Side.SetActive(!p1Wins);
        if (_p1SideBlueWin != null) _p1SideBlueWin.SetActive(p1Wins);

        if (_p1WalletText != null) _p1WalletText.text = StringFormat.ShortenWallet(data.P1WalletDisplay);
        SetOptionalText(_p1BetText, $"${NumberFormat.Shorten(data.P1BetAmountText)}");
        SetExtraBadge(_p1ExtraBadge, _p1ExtraCountText, data.P1Cards.Count - MaxCardSlots);
        RefreshCardStack(EnsureCardSlots(ref _p1CardSlots, _p1CardStackPlaceholder), data.P1Cards);
        if (_p1AvatarRect != null) _p1AvatarRect.SetAvatar(data.P1AvatarUrl);

        // Hidden variant: release what an earlier SetData put there. Rows are reused in place
        // across refreshes (see TableViewUI.SetData), so a row that last showed a P1 win would
        // otherwise keep those hidden slots' ImageCache textures acquired indefinitely.
        if (!p1Wins)
        {
            ReleaseCardSlots(_p1CardSlotsBlueWin);
            return;
        }

        if (_p1WalletTextBlueWin != null) _p1WalletTextBlueWin.text = StringFormat.ShortenWallet(data.P1WalletDisplay);
        SetOptionalText(_p1BetTextBlueWin, $"${NumberFormat.Shorten(data.P1BetAmountText)}");
        SetExtraBadge(_p1ExtraBadgeBlueWin, _p1ExtraCountTextBlueWin, data.P1Cards.Count - MaxCardSlots);
        RefreshCardStack(EnsureCardSlots(ref _p1CardSlotsBlueWin, _p1CardStackPlaceholderBlueWin), data.P1Cards);
        if (_p1AvatarBlueWinRect != null) _p1AvatarBlueWinRect.SetAvatar(data.P1AvatarUrl);
    }

    /// <summary>
    /// P2 side is exactly one of three mutually-exclusive regions: the occupied
    /// opponent's info, an open-seat + Join prompt (someone else's waiting table),
    /// or Cancel/Invite (my own waiting table) — the arena_my_table.png reference
    /// shows Cancel/Invite alone with no "Open seat" label/icon alongside it, so
    /// these can't both be active at once. Once P2 (red) has won, P2SideRedWin (its own
    /// duplicate occupied-group/wallet/bet/extra-badge fields, see LobbyTable.prefab's
    /// CardPanel > P2SideRedWin > P2OccupiedGroup) replaces P2Side entirely.
    /// </summary>
    private void SetP2Side(LobbyTableData data, bool p2Wins)
    {
        if (_p2Side != null) _p2Side.SetActive(!p2Wins);
        if (_p2SideRedWin != null) _p2SideRedWin.SetActive(p2Wins);

        // A reserved seat (pvp:sitdown, no cards committed yet) means P2 is on the way in even
        // though data.P2Present is still false (that only flips once they actually join with
        // cards) — treat the seat holder as occupying P2 rather than showing it as still open.
        bool hasSeat = !string.IsNullOrEmpty(data.SeatWalletAddress);
        bool seatOpen = !data.P2Present && !hasSeat;
        bool showOpenSeat = seatOpen && !data.IsMine;
        bool showMyActions = seatOpen && data.IsMine;

        if (_p2OccupiedGroup != null) _p2OccupiedGroup.SetActive(!seatOpen);
        if (_openSeatGroup != null) _openSeatGroup.SetActive(showOpenSeat);
        // on a still-waiting own table — revisit once Live/Preparing/Ended examples
        // for My Tables exist to confirm whether these apply there too.
        if (_myActionsGroup != null) _myActionsGroup.SetActive(showMyActions);

        if (!seatOpen)
        {
            string p2Wallet = data.P2Present ? data.P2WalletDisplay : data.SeatWalletAddress;
            string p2Avatar = data.P2Present ? data.P2AvatarUrl : data.SeatAvatarUrl;
            if (_p2WalletText != null) _p2WalletText.text = StringFormat.ShortenWallet(p2Wallet);
            SetOptionalText(_p2BetText, $"${NumberFormat.Shorten(data.P2BetAmountText)}");
            SetExtraBadge(_p2ExtraBadge, _p2ExtraCountText, data.P2Cards.Count - MaxCardSlots);
            RefreshCardStack(EnsureCardSlots(ref _p2CardSlots, _p2CardStackPlaceholder), data.P2Cards);
            if (_p2AvatarRect != null) _p2AvatarRect.SetAvatar(p2Avatar);
        }
        else if (showOpenSeat)
        {
            SetOptionalText(_joinPriceRangeText, BuildJoinPriceRangeText(data));
        }

        // Same reuse reasoning as SetP1Side: an open seat hides P2's card stack without
        // repopulating it, and a non-win hides the RedWin stack — release whatever a previous
        // table left in either.
        if (seatOpen) ReleaseCardSlots(_p2CardSlots);
        if (!p2Wins)
        {
            ReleaseCardSlots(_p2CardSlotsRedWin);
            return;
        }

        if (_p2OccupiedGroupRedWin != null) _p2OccupiedGroupRedWin.SetActive(true);
        if (_p2WalletTextRedWin != null) _p2WalletTextRedWin.text = StringFormat.ShortenWallet(data.P2WalletDisplay);
        SetOptionalText(_p2BetTextRedWin, $"${NumberFormat.Shorten(data.P2BetAmountText)}");
        SetExtraBadge(_p2ExtraBadgeRedWin, _p2ExtraCountTextRedWin, data.P2Cards.Count - MaxCardSlots);
        RefreshCardStack(EnsureCardSlots(ref _p2CardSlotsRedWin, _p2CardStackPlaceholderRedWin), data.P2Cards);
        if (_p1AvatarRedWinRect != null) _p1AvatarRedWinRect.SetAvatar(data.P2AvatarUrl);
    }

    /// <summary>Shows the first min(cards.Count, slots.Length) fixed slots with real data and disables the rest (releasing their image first) — no pool, no Get/Release. Any count beyond slots.Length isn't shown here at all; SetP1Side/SetP2Side surface it separately via *ExtraBadge/*ExtraCountText.</summary>
    private void RefreshCardStack(CardTileBase[] slots, List<CardTileData> cards)
    {
        if (slots == null) return;

        int visibleCount = Math.Min(cards.Count, slots.Length);
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (slot == null) continue;

            bool visible = i < visibleCount;
            slot.gameObject.SetActive(visible);
            if (visible)
            {
                slot.SetData(cards[i], _scaleReduce);
                slot.ShowBorderExtra(true);
            }
            else slot.ReleaseImage();
        }
    }

    /// <summary>Releases every card image this tile currently holds across all four *CardSlots arrays — called by TableViewUI/LobbyMainUI right before handing this tile back to their pool, since deactivating the GameObject alone doesn't release an acquired ImageCache texture (same reasoning as CreateTableViewUI/JoinTableViewUI's ClearSelectedCardData). Only touches arrays EnsureCardSlots has actually lazily populated — an unpopulated one was never shown, so it never acquired anything to release.</summary>
    public void ReleaseImages()
    {
        ReleaseCardSlots(_p1CardSlots);
        ReleaseCardSlots(_p1CardSlotsBlueWin);
        ReleaseCardSlots(_p2CardSlots);
        ReleaseCardSlots(_p2CardSlotsRedWin);
    }

    private static void ReleaseCardSlots(CardTileBase[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.ReleaseImage();
        }
    }

    private static void SetOptionalText(TextMeshProUGUI label, string text)
    {
        if (label == null) return;

        bool has = !string.IsNullOrEmpty(text);
        label.gameObject.SetActive(has);
        if (has) label.text = text;
    }

    /// <summary>"Need $min - $max to join" — data.MinValuePct/MaxValuePct are a % band of the host's own staked amount (P1BetAmountText), same calc as JoinTableViewUI.ComputeReqMinAmount/ComputeReqMaxAmount, rounded the same way (min ceiled, max floored, so the displayed band never overstates what's actually joinable — see those methods' own doc comments). Null (hides _joinPriceRangeText) if either pct is missing from the table push.</summary>
    private static string BuildJoinPriceRangeText(LobbyTableData data)
    {
        if (data.MinValuePct == null || data.MaxValuePct == null) return null;

        double hostStake = FilterHelper.ParseNumeric(data.P1BetAmountText);
        int min = (int)Math.Ceiling(hostStake * data.MinValuePct.Value / 100.0);
        int max = (int)Math.Floor(hostStake * data.MaxValuePct.Value / 100.0);
        string minText = NumberFormat.Shorten(min);
        string maxText = NumberFormat.Shorten(max);
        return LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "NEED_AMOUNT_TO_JOIN", $"Need ${minText} - ${maxText} to join", minText, maxText);
    }

    private static void SetExtraBadge(GameObject badge, TextMeshProUGUI countText, int count)
    {
        if (badge == null) return;

        badge.SetActive(count > 0);
        if (count > 0 && countText != null) countText.text = $"+{count}";
    }

    private static string StateLabel(LobbyTableUiState state)
    {
        switch (state)
        {
            case LobbyTableUiState.Waiting: return LanguageManager.Localized(LanguageManager.StringTableId.Common, "WAITING", "Waiting");
            case LobbyTableUiState.Preparing: return LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "TABLE_STATE_PREPARING", "Preparing");
            case LobbyTableUiState.Live: return LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "TABLE_STATE_LIVE", "Live");
            case LobbyTableUiState.Ended: return LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "TABLE_STATE_END", "End");
            default: return "";
        }
    }

    private void HandleTableClicked()
    {
        if (_data == null) return;
        OnTableClicked?.Invoke(_data);
    }

    private void HandleJoinClicked() => OnJoinClicked?.Invoke(_data);

    /// <summary>Sends pvp:cancel-table for this row's table (behind the loading overlay until it's answered — see the body) — fire-and-forget here; the response's unsigned stop_table+release_stake instruction pair is signed/broadcast in LobbySceneUI.HandleCancelTableResponse (via LobbyManager.OnCancelTableResponse), not this row.</summary>
    private void HandleCancelClicked()
    {
        if (_data == null || string.IsNullOrEmpty(_data.TableId)) return;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LobbyTable] No NetworkManager — cannot send pvp:cancel-table.");
            return;
        }

        // Covers the gap between the tap and the "prepared" response — nothing did before, so a
        // double tap sent two cancels, got two prepared responses, and LobbySceneUI signed both
        // (two wallet prompts; the second tx fails and reports "Cancel failed" after a cancel that
        // actually worked). Hidden again by CancelTableHelper once it signs (it re-shows its own
        // message for that span) or by LobbySceneUI.HandlePvpError on a rejection. Offline the
        // emit is dropped and nothing would ever hide it, so skip the overlay there — the dropped
        // emit still raises the usual network-lost feedback.
        if (NetworkManager.Instance.IsConnected)
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene,
                "LOADING_CANCEL_TABLE", "Canceling table..."));

        GameLog.Log($"[LobbyTable] {SocketEvents.PvpCancelTable} -> tableId={_data.TableId}");
        RoomTableSocketClient.EmitPvpCancelTable(_data.TableId);
    }

    private void HandleInviteClicked()
    {
        if (_data == null || string.IsNullOrEmpty(_data.TableId)) return;

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LobbyTable] No NetworkManager — cannot build invite link.");
            return;
        }

        // On WebGL, build the base from the page's real host (e.g. b05-dev-game.thecollector.fun) —
        // use that instead of InviteDeeplinkBaseUrl (ServerConfig's "Deeplink" entry), since that domain is
        // registered for Android App Links interception only and doesn't actually host anything at /join/,
        // so a link built from it 404s in a browser. This must be a platform check, not an
        // Application.absoluteURL-is-empty check: on Android/iOS that property gets populated with
        // whatever deeplink cold-started the app (see DeepLinkManager.Awake), which is unrelated to the
        // table being invited from right now, so reusing it here would build a broken/stale link.
        // Must use the URI's scheme+host, not Application.absoluteURL verbatim — this is a WebGL SPA, so
        // the browser URL bar (and thus absoluteURL) keeps whatever path the page was first loaded at; a
        // player who arrived via someone else's "/join/table=X" invite would otherwise get that whole path
        // echoed into the new link (".../join/table=X/join/table=Y") instead of a clean one.
#if UNITY_WEBGL && !UNITY_EDITOR
        Uri pageUri = new Uri(Application.absoluteURL);
        string baseUrl = $"{pageUri.GetLeftPart(UriPartial.Authority)}/join/";
#else
        string baseUrl = GameManager.Instance.InviteDeeplinkBaseUrl;
#endif
        string link = $"{baseUrl}table={_data.TableId}";
        ClipboardHelper.CopyToClipboard(link);
        GameLog.Log($"[LobbyTable] Invite link copied for table {_data.TableId}: {link}");

        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "INVITE_LINK_COPIED", "Invite link copied to clipboard!"), ToastMessage.ToastType.Success);
    }
}
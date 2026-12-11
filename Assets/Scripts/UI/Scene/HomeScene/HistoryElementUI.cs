using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One row of HistoryPopup's list (HistoryElement prefab) — one PvpHistoryItem, shown as a
/// versus row (P1 side vs P2 side, same CardPanel/*Side shape as LobbyTableUI's live table
/// row). Each side has a normal and a "Lose" visual variant (P1Side/P1SideLose,
/// P2Side/P2SideLose); whichever side actually lost the match shows its Lose variant, the
/// other shows its normal variant — mirrors LobbyTableUI's BlueWin/RedWin duplicate-fields
/// shape, just keyed by loser instead of winner. WinAsP1/WinAsP2/LoseAsP1/LoseAsP2/RefundedAsP1/
/// RefundedAsP2 are the result ribbon, keyed by MySide+Result instead (which of the two sides *I*
/// was on) — Refunded is a PvE-only Result=="VOID" outcome (a VOIDED game, e.g. an EOS commit
/// failure), so both sides keep their normal (non-Lose) panel since neither actually lost. Red/Blue
/// are the row's overall win-side accent background — Red for a P1 win (P2 loses) or a VOID item
/// where I was P1, Blue for a P2 win (P1 loses) or a VOID item where I was P2; neither shows for
/// any other non-decisive (PENDING/CANCELLED/unknown-side) item.
///
/// Wallet label and avatar per side come from PvpHistoryItem.P1/P2 (id/name/avatar) — the
/// server already resolves these for both players, so no fallback to GameManager.UserProfile
/// is needed even for "my" own side.
/// </summary>
public class HistoryElementUI : MonoBehaviour
{
    private const int MaxCardSlots = 3;

    [SerializeField] private Button _rowButton;
    [SerializeField] private Button _fairButton;

    [SerializeField] private GameObject _winAsP1;
    [SerializeField] private GameObject _winAsP2;
    [SerializeField] private GameObject _loseAsP1;
    [SerializeField] private GameObject _loseAsP2;
    [SerializeField] private GameObject _red;
    [SerializeField] private GameObject _blue;
    [SerializeField] private GameObject _refundedAsP1;
    [SerializeField] private GameObject _refundedAsP2;

    [SerializeField] private TextMeshProUGUI _stateChipText;
    [SerializeField] private TextMeshProUGUI _timeText;

    [SerializeField] private GameObject _p1Side;
    [SerializeField] private TextMeshProUGUI _p1WalletText;
    [SerializeField] private TextMeshProUGUI _p1BetText;
    [SerializeField] private GameObject _p1ExtraBadge;
    [SerializeField] private TextMeshProUGUI _p1ExtraCountText;
    [SerializeField] private AvatarRect _p1AvatarRect;
    [SerializeField] private Transform _p1CardStackPlaceholder;

    [SerializeField] private GameObject _p1SideLose;
    [SerializeField] private TextMeshProUGUI _p1WalletTextLose;
    [SerializeField] private TextMeshProUGUI _p1BetTextLose;
    [SerializeField] private GameObject _p1ExtraBadgeLose;
    [SerializeField] private TextMeshProUGUI _p1ExtraCountTextLose;
    [SerializeField] private AvatarRect _p1AvatarRectLose;
    [SerializeField] private Transform _p1CardStackPlaceholderLose;

    [SerializeField] private GameObject _p2Side;
    [SerializeField] private TextMeshProUGUI _p2WalletText;
    [SerializeField] private TextMeshProUGUI _p2BetText;
    [SerializeField] private GameObject _p2ExtraBadge;
    [SerializeField] private TextMeshProUGUI _p2ExtraCountText;
    [SerializeField] private AvatarRect _p2AvatarRect;
    [SerializeField] private Transform _p2CardStackPlaceholder;

    [SerializeField] private GameObject _p2SideLose;
    [SerializeField] private TextMeshProUGUI _p2WalletTextLose;
    [SerializeField] private TextMeshProUGUI _p2BetTextLose;
    [SerializeField] private GameObject _p2ExtraBadgeLose;
    [SerializeField] private TextMeshProUGUI _p2ExtraCountTextLose;
    [SerializeField] private AvatarRect _p2AvatarRectLose;
    [SerializeField] private Transform _p2CardStackPlaceholderLose;

    [SerializeField] private float _scaleReduce = 0.33f;

    private PvpHistoryItem _data;

    // Each *CardStackPlaceholder has exactly MaxCardSlots fixed CardTileBase children (nested
    // CardTileBase.prefab instances, no pool) — fetched lazily via GetComponentsInChildren, same
    // EnsureCardSlots shape as LobbyTableUI.
    private CardTileBase[] _p1CardSlots;
    private CardTileBase[] _p1CardSlotsLose;
    private CardTileBase[] _p2CardSlots;
    private CardTileBase[] _p2CardSlotsLose;

    /// <summary>The PvpHistoryItem this row is currently showing — lets HistoryPopup match pooled rows back to a specific item by MatchId across refreshes, same reasoning as ClaimElementUI.Data.</summary>
    public PvpHistoryItem Data => _data;

    /// <summary>Fires when the row itself (outside any card/button) is tapped, with this row's item — HistoryPopup can use this to open a match detail/fairness screen once one exists.</summary>
    public event Action<PvpHistoryItem> OnClicked;

    /// <summary>Fires when _fairButton is tapped, with this row's item — same "expose the event, let the owner decide" shape as OnClicked; PvpHistoryDetail already carries the seed/nonce fields a fairness screen would need.</summary>
    public event Action<PvpHistoryItem> OnFairnessClicked;

    /// <summary>Fires when any of this row's card slots (either side, either win/lose variant) is tapped, with that slot's own CardTileData — same bubbling shape as LobbyTableUI.OnCardClicked.</summary>
    public event Action<CardTileData> OnCardClicked;

    private void Awake()
    {
        if (_rowButton != null) _rowButton.onClick.AddListener(HandleRowClicked);
        if (_fairButton != null) _fairButton.onClick.AddListener(HandleFairClicked);
    }

    private void OnDestroy()
    {
        if (_rowButton != null) _rowButton.onClick.RemoveListener(HandleRowClicked);
        if (_fairButton != null) _fairButton.onClick.RemoveListener(HandleFairClicked);

        UnsubscribeCardSlots(_p1CardSlots);
        UnsubscribeCardSlots(_p1CardSlotsLose);
        UnsubscribeCardSlots(_p2CardSlots);
        UnsubscribeCardSlots(_p2CardSlotsLose);
    }

    /// <summary>Populates the row from one PvpHistoryItem.</summary>
    public void SetData(PvpHistoryItem item)
    {
        _data = item;
        if (item == null) return;

        bool hasSide = !string.IsNullOrEmpty(item.MySide);
        bool isWin = item.Result == "WIN";
        bool isLose = item.Result == "LOSE";
        bool isVoided = item.Result == "VOID";
        // Only decisive (WIN/LOSE, not PENDING/CANCELLED/VOID) tells us which side actually lost.
        bool decisive = hasSide && (isWin || isLose);
        bool p1Lost = decisive && (item.MySide == "P1") == isLose;
        bool p2Lost = decisive && !p1Lost;

        if (_winAsP1 != null) _winAsP1.SetActive(item.MySide == "P1" && isWin);
        if (_winAsP2 != null) _winAsP2.SetActive(item.MySide == "P2" && isWin);
        if (_loseAsP1 != null) _loseAsP1.SetActive(item.MySide == "P1" && isLose);
        if (_loseAsP2 != null) _loseAsP2.SetActive(item.MySide == "P2" && isLose);
        if (_refundedAsP1 != null) _refundedAsP1.SetActive(item.MySide == "P1" && isVoided);
        if (_refundedAsP2 != null) _refundedAsP2.SetActive(item.MySide == "P2" && isVoided);

        // Red = P1 won (P2 lost); Blue = P2 won (P1 lost). A non-decisive item (VOID/PENDING/
        // CANCELLED/...) has no winner/loser, so it falls back to MySide instead — Red if I was
        // P1, Blue if I was P2 — still mutually exclusive. Red/Blue are the row's only background
        // art (border + footer bar baked in, see HistoryElement.prefab) - leaving both off for any
        // non-decisive Result value left the row with no background at all, not just no accent.
        bool p1Accent = decisive ? !p1Lost : (hasSide && item.MySide == "P1");
        bool p2Accent = decisive ? p1Lost : (hasSide && item.MySide == "P2");
        if (_red != null) _red.SetActive(p1Accent);
        if (_blue != null) _blue.SetActive(p2Accent);

        // A VOIDED match has no provably-fair outcome to verify — disable the fairness button
        if (_fairButton != null) _fairButton.gameObject.SetActive(!isVoided);

        if (_p1Side != null) _p1Side.SetActive(!p1Lost);
        if (_p1SideLose != null) _p1SideLose.SetActive(p1Lost);
        if (_p2Side != null) _p2Side.SetActive(!p2Lost);
        if (_p2SideLose != null) _p2SideLose.SetActive(p2Lost);

        var p1Cards = CardsForSide(item, "P1");
        var p2Cards = CardsForSide(item, "P2");

        string p1WalletDisplay = item.P1?.Name ?? "";
        string p2WalletDisplay = item.P2?.Name ?? "";

        // Both variants (normal + Lose) of each side are kept in sync with the same data — only
        // which GameObject is active differs — same "always populate, just toggle visibility"
        // approach as LobbyTableUI's win-variant fields.
        PopulateSide(_p1WalletText, _p1BetText, _p1ExtraBadge, _p1ExtraCountText,
            EnsureCardSlots(ref _p1CardSlots, _p1CardStackPlaceholder), p1Cards, p1WalletDisplay);
        PopulateSide(_p1WalletTextLose, _p1BetTextLose, _p1ExtraBadgeLose, _p1ExtraCountTextLose,
            EnsureCardSlots(ref _p1CardSlotsLose, _p1CardStackPlaceholderLose), p1Cards, p1WalletDisplay);
        PopulateSide(_p2WalletText, _p2BetText, _p2ExtraBadge, _p2ExtraCountText,
            EnsureCardSlots(ref _p2CardSlots, _p2CardStackPlaceholder), p2Cards, p2WalletDisplay);
        PopulateSide(_p2WalletTextLose, _p2BetTextLose, _p2ExtraBadgeLose, _p2ExtraCountTextLose,
            EnsureCardSlots(ref _p2CardSlotsLose, _p2CardStackPlaceholderLose), p2Cards, p2WalletDisplay);

        // A ToPvpShape-produced PvE row always puts the House in P1 (see HistoryPopup.ToPvpShape)
        // with no real Avatar — show the dedicated House avatar instead of loading a blank one.
        bool isPveRow = item.MatchMode == "PVE_QUICK_PLAY";
        if (isPveRow)
        {
            _p1AvatarRect?.SetAvatarHouse();
            _p1AvatarRectLose?.SetAvatarHouse();
        }
        else
        {
            _p1AvatarRect?.SetAvatar(item.P1?.Avatar);
            _p1AvatarRectLose?.SetAvatar(item.P1?.Avatar);
        }

        _p2AvatarRect?.SetAvatar(item.P2?.Avatar);
        _p2AvatarRectLose?.SetAvatar(item.P2?.Avatar);

        double total = item.Cards?.Sum(c => FilterHelper.ParseNumeric(c?.EntryValue)) ?? 0;
        if (_stateChipText != null)
        {
            var totalValue = NumberFormat.Shorten((decimal)total);
            _stateChipText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "HISTORY_TOTAL_VALUE", $"Total value: ${totalValue}", totalValue);
        }
        if (_timeText != null) _timeText.text = FormatTimestamp(item.FinishedAt ?? item.CreatedAt);
    }

    /// <summary>Releases every card image this row currently holds across all four card-stack variants — called by HistoryPopup right before handing this row back to its pool, same reasoning/shape as LobbyTableUI.ReleaseImages.</summary>
    public void ReleaseImages()
    {
        ReleaseCardSlots(_p1CardSlots);
        ReleaseCardSlots(_p1CardSlotsLose);
        ReleaseCardSlots(_p2CardSlots);
        ReleaseCardSlots(_p2CardSlotsLose);
    }

    private void PopulateSide(TextMeshProUGUI walletText, TextMeshProUGUI betText, GameObject extraBadge,
        TextMeshProUGUI extraCountText, CardTileBase[] slots, List<PvpHistoryCard> cards, string walletDisplay)
    {
        if (walletText != null) walletText.text = walletDisplay;

        double bet = cards.Sum(c => FilterHelper.ParseNumeric(c?.EntryValue));
        if (betText != null) betText.text = $"${NumberFormat.Shorten((decimal)bet)}";

        SetExtraBadge(extraBadge, extraCountText, cards.Count - MaxCardSlots);
        RefreshCardStack(slots, cards);
    }

    /// <summary>Populates cache from placeholder on first call (GetComponentsInChildren works on an inactive hierarchy) and returns it; a no-op on every later call — same shape as LobbyTableUI.EnsureCardSlots.</summary>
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

    private void UnsubscribeCardSlots(CardTileBase[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.OnClicked -= HandleCardTileClicked;
        }
    }

    private void ReleaseCardSlots(CardTileBase[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.ReleaseImage();
        }
    }

    /// <summary>Shows the first min(cards.Count, slots.Length) fixed slots with real data and disables the rest (releasing their image first) — no pool, no Get/Release, same shape as LobbyTableUI.RefreshCardStack.</summary>
    private void RefreshCardStack(CardTileBase[] slots, List<PvpHistoryCard> cards)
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
                slot.SetData(ToCardTileData(cards[i]), _scaleReduce);
                slot.ShowBorderExtra(true);
            }
            else slot.ReleaseImage();
        }
    }

    private CardTileData ToCardTileData(PvpHistoryCard card) => new CardTileData
    {
        Name = card?.Name,
        ImageUrl = card?.ImageUrl,
        BackImageUrl = card?.Files?.Count > 1 ? card.Files[1] : null,
        TokenId = card?.Mint,
        CollectionAddress = card?.CollectionAddress,
        MetadataUrl = card?.MetadataUrl,
        CardDetailData = new CardDetailData { InsuredValue = card?.EntryValue, Category = card?.Category },
    };

    private void SetExtraBadge(GameObject badge, TextMeshProUGUI countText, int count)
    {
        if (badge == null) return;

        badge.SetActive(count > 0);
        if (count > 0 && countText != null) countText.text = $"+{count}";
    }

    private List<PvpHistoryCard> CardsForSide(PvpHistoryItem item, string side)
    {
        if (item?.Cards == null) return new List<PvpHistoryCard>();

        return item.Cards
            .Where(c => c?.Side == side)
            .OrderBy(c => c.Position ?? int.MaxValue)
            .ToList();
    }

    private void HandleCardTileClicked(CardTileData data) => OnCardClicked?.Invoke(data);

    private void HandleRowClicked() => OnClicked?.Invoke(_data);

    private void HandleFairClicked() => OnFairnessClicked?.Invoke(_data);

    /// <summary>"21 Aug 2026, 13:14 UTC" (per-language pattern: Common/DATETIME_FORMAT_UTC) — absolute timestamp, always in UTC regardless of device timezone. Falls back to "" for an unparseable/missing timestamp rather than throwing — a malformed row shouldn't take the whole list down.</summary>
    private string FormatTimestamp(string isoUtc)
    {
        if (string.IsNullOrEmpty(isoUtc) || !DateTime.TryParse(isoUtc,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal |
                System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc))
            return "";

        return StringFormat.FormatDate(utc, "DATETIME_FORMAT_UTC", "d MMM yyyy, HH:mm 'UTC'");
    }
}

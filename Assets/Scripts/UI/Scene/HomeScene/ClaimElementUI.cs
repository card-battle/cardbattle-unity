using System;
using System.Collections.Generic;
using System.Linq;
using AGame.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One row of ClaimPopup's list (ClaimElement.prefab) — one PvpClaimState, i.e. one match the
/// player has won but not yet claimed. The cards row mirrors ResultPopup's pooled-CardTile shape
/// (_cardsContent/_cardTilePrefab/ObjectPool&lt;CardTile&gt;/SetCards) almost exactly, just for
/// PotCards instead of a match's WinningCards. ButtonClaim/ButtonProcess are mutually exclusive
/// and driven entirely by SetData/ApplyStatus off PvpClaimState.Status — this class only raises
/// OnClaimClicked, same "buttons only raise events" split as ResultPopup's class doc comment:
/// actually calling PrepareClaim and reacting to the result is ClaimPopup's job, not this row's.
/// </summary>
public class ClaimElementUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _gameTagText;
    [SerializeField] private Transform _cardsContent;
    [SerializeField] private CardTileBase _cardTilePrefab;
    [SerializeField] private TextMeshProUGUI _totalFmvText;
    [SerializeField] private TextMeshProUGUI _feeText;
    [SerializeField] private Button _claimButton;
    [SerializeField] private GameObject _processPanel;

    [SerializeField] private float _scaleReduce = 0.35f;

    private const int ScrollableCardCount = 8;

    private ObjectPool<CardTileBase> _tilePool;
    private readonly List<CardTileBase> _activeTiles = new();
    private ScrollRect _cardsScrollRect;

    private PvpClaimState _data;

    // The pooled tile's target size, computed once from the prefab's own — a reused tile keeps
    // whatever sizeDelta it last had, so scaling the tile's current size on every Get() compounded
    // (0.35 -> 0.12 -> ...) each time the pool handed the same instance back.
    private Vector2 _tileSize;

    /// <summary>The PvpClaimState this row is currently showing — lets ClaimPopup match OnClaimClicked's payload back to the row instance that fired it (same reasoning as CardTile.Data).</summary>
    public PvpClaimState Data => _data;

    /// <summary>Fires when ButtonClaim is tapped, with this row's own PvpClaimState — ClaimPopup listens to this to open its ViewDetail review screen for this match (Confirm there is what actually fires PrepareClaim, not this tap directly).</summary>
    public event Action<PvpClaimState> OnClaimClicked;

    /// <summary>Fires when any of this row's pot/stake card tiles is tapped, with that tile's own CardTileData — same bubbling shape as HistoryElementUI.OnCardClicked; ClaimPopup can use this to open CardDetailUI.</summary>
    public event Action<CardTileData> OnCardClicked;

    private void Awake()
    {
        if (_cardTilePrefab != null && _cardsContent != null)
        {
            _tilePool = new ObjectPool<CardTileBase>(_cardTilePrefab, 0, _cardsContent);
            _tileSize = ((RectTransform)_cardTilePrefab.transform).sizeDelta * _scaleReduce;
        }
        if (_cardsContent != null) _cardsScrollRect = _cardsContent.GetComponentInParent<ScrollRect>();
        if (_claimButton != null) _claimButton.onClick.AddListener(HandleClaimClicked);
    }

    private void OnDestroy()
    {
        if (_claimButton != null) _claimButton.onClick.RemoveListener(HandleClaimClicked);
    }

    /// <summary>Populates GameTag/cards row/TotalFMVText/FeeText from one PvpClaimState and reflects data.Status onto ButtonClaim/ButtonProcess via ApplyStatus, so a match that's already mid-claim/blocked/completed (this player's own prior submit, another session's, or whatever GET /pvp/claimable itself reports) renders correctly even before ClaimPopup's own tracker ever touches this row.</summary>
    public void SetData(PvpClaimState data)
    {
        _data = data;

        if (_gameTagText != null) _gameTagText.text = $"#{data?.MatchNumberId}";

        var potCards = ToCardTileData(data?.PotCards);
        var stakeCards = ToCardTileData(data?.OwnStakeCards);
        SetCards(potCards.Concat(stakeCards).ToList());

        double totalFmv = potCards.Concat(stakeCards).Sum(card => FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));
        if (_totalFmvText != null)
        {
            var fmvValue = NumberFormat.Shorten((decimal)totalFmv);
            _totalFmvText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "TOTAL_FMV", $"Total FMV: ${fmvValue}", fmvValue);
        }

        if (_feeText != null)
        {
            var feeValue = NumberFormat.Shorten((decimal)FilterHelper.ParseNumeric(data?.FeeUsdc));
            _feeText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "FEE_LABEL", $"Fee: ${feeValue}", feeValue);
        }

        ApplyStatus(data?.Status);
    }

    /// <summary>Reflects one claim status onto ButtonClaim/ButtonProcess (mutually exclusive) — PENDING shows Processing, BLOCKED/COMPLETED hides both (nothing actionable left), anything else (CLAIMABLE/unknown) shows Claim. The only way this row's Claim/Processing display ever changes is a fresh SetData — ClaimPopup.TrackClaimUntilCompleteAsync re-fetches PvpClaimState and calls SetData with it rather than toggling this row directly.</summary>
    private void ApplyStatus(string status)
    {
        bool pending = status == "PENDING";
        bool blockedOrCompleted = status == "BLOCKED" || status == "COMPLETED";

        if (_claimButton != null) _claimButton.gameObject.SetActive(!pending && !blockedOrCompleted);
        if (_processPanel != null) _processPanel.SetActive(pending);
    }

    private void HandleClaimClicked() => OnClaimClicked?.Invoke(_data);

    /// <summary>Trims PvpClaimStateCard down to the CardTile display fields (Name/ImageUrl/BackImageUrl/TokenId/CollectionAddress/MetadataUrl/InsuredValue/Category/ClaimStatus/Claimable) — mirrors HistoryElementUI.ToCardTileData(PvpHistoryCard)'s same BagCard-style Files[1]/MetadataUrl/Category/CollectionAddress mapping, but doesn't register into CardDataCache.AllCards since these pot cards aren't wallet/bag inventory. InsuredValue is JToken (string|number per the API sheet), read via ToString rather than assumed to already be a string. Cards with no Mint are skipped. ClaimStatus/Claimable carry card.Status/card.Claimable straight through — this row's own CardTileBase prefab has no ShowClaimState or claim-gating of its own, so they're no-ops here; only ClaimDetailViewUI's full CardTile pool (which reuses this same mapping) actually acts on them. Internal (not private) so ClaimPopup's ViewDetail can reuse the same mapping for its own pot-card list.</summary>
    internal static List<CardTileData> ToCardTileData(List<PvpClaimStateCard> cards)
    {
        if (cards == null) return new List<CardTileData>();

        return cards.Where(card => !string.IsNullOrEmpty(card?.Mint)).Select(card => new CardTileData
        {
            Name = card.Name,
            ImageUrl = card.ImageUrl,
            BackImageUrl = card.Files?.Count > 1 ? card.Files[1] : null,
            TokenId = card.Mint,
            CollectionAddress = card.CollectionAddress,
            MetadataUrl = card.MetadataUrl,
            CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue?.ToString(), Category = card.Category },
            ClaimStatus = card.Status,
            Claimable = card.Claimable ?? false,
        }).ToList();
    }

    /// <summary>Reuses already-active tiles in place and only touches the pool for the count delta — same shape as ResultPopup.SetCards.</summary>
    private void SetCards(List<CardTileData> cards)
    {
        if (_tilePool == null) return;

        int count = cards?.Count ?? 0;
        if (_cardsScrollRect != null) _cardsScrollRect.enabled = count > ScrollableCardCount;

        int i = 0;
        for (; i < count; i++)
        {
            CardTileBase tile;
            if (i < _activeTiles.Count)
            {
                tile = _activeTiles[i];
            }
            else
            {
                tile = _tilePool.Get();
                tile.transform.SetAsLastSibling();
                ((RectTransform)tile.transform).sizeDelta = _tileSize;
                // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
                // listener from a previous Get() (Release doesn't unsubscribe it) — same
                // reasoning as TableCardViewUI.SetData's tile.OnClicked wiring.
                tile.OnClicked -= HandleCardTileClicked;
                tile.OnClicked += HandleCardTileClicked;
                _activeTiles.Add(tile);
            }

            tile.SetData(cards[i], _scaleReduce);
            tile.ShowBorderExtra(true);
        }

        for (int j = _activeTiles.Count - 1; j >= count; j--)
        {
            _activeTiles[j].OnClicked -= HandleCardTileClicked;
            _activeTiles[j].ReleaseImage();
            _tilePool.Release(_activeTiles[j]);
            _activeTiles.RemoveAt(j);
        }
    }

    private void HandleCardTileClicked(CardTileData data) => OnCardClicked?.Invoke(data);
}
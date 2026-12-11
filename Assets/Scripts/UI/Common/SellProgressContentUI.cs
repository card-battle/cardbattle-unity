using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// SellProgressContent.prefab's controller — a client-side-only "confirm sell" overlay: shows
/// the cards the player selected plus their combined insured value, and resolves
/// WaitForConfirmAsync once they tap Confirm or Cancel/scrim. Unlike TransferProgressContentUI
/// (deposit/withdraw), there's only one flow here (no TransferKind split) and no server-driven
/// submit loop to track — no ContractManager/CardDataCache wiring, no per-item queue-state
/// badges. Whatever actually calls the backend sell endpoint is entirely the caller's
/// responsibility, once WaitForConfirmAsync resolves true.
/// </summary>
public class SellProgressContentUI : MonoBehaviour
{
    [SerializeField] private Button _scrimButton;

    [SerializeField] private TextMeshProUGUI _titleText;
    [SerializeField] private TextMeshProUGUI _amountText;
    [SerializeField] private TextMeshProUGUI _rateText;

    [SerializeField] private RectTransform _cardGridContent;
    [SerializeField] private ScrollRect _cardGridScrollRect;
    [SerializeField] private GameObject _cardTilePrefab;

    [SerializeField] private Button _backButton;
    [SerializeField] private Button _confirmButton;
    [SerializeField] private TextMeshProUGUI _confirmButtonLabel;

    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new();
    private UniTaskCompletionSource<bool> _confirmTcs;

    private void Awake()
    {
        var cardTilePrefab = _cardTilePrefab != null ? _cardTilePrefab.GetComponent<CardTile>() : null;
        if (cardTilePrefab != null && _cardGridContent != null)
            _tilePool = new ObjectPool<CardTile>(cardTilePrefab, 0, _cardGridContent);

        if (_confirmButton != null) _confirmButton.onClick.AddListener(HandleConfirmClicked);
        if (_backButton != null) _backButton.onClick.AddListener(HandleCancelClicked);
        if (_scrimButton != null) _scrimButton.onClick.AddListener(HandleCancelClicked);
    }

    /// <summary>Fallback for whatever active tiles Hide() never got a chance to release — fires
    /// whenever this GameObject is deactivated for any reason, not just Hide()'s own call
    /// (matching TransferProgressContentUI's own OnDisable doc comment). Also resolves a
    /// still-pending WaitForConfirmAsync as false (cancelled), so a caller awaiting it doesn't
    /// hang forever when a parent closes this overlay out from under it.</summary>
    private void OnDisable()
    {
        _confirmTcs?.TrySetResult(false);
        ReleaseAllTiles();
    }

    private void OnDestroy()
    {
        if (_confirmButton != null) _confirmButton.onClick.RemoveListener(HandleConfirmClicked);
        if (_backButton != null) _backButton.onClick.RemoveListener(HandleCancelClicked);
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(HandleCancelClicked);
    }

    /// <summary>Shows the overlay populated with `cards` — one pooled tile per card, plus their
    /// combined insured value in _amountText/_rateText/_confirmButtonLabel. Call
    /// WaitForConfirmAsync right after to await the player's choice.</summary>
    public void Show(List<CardTileData> cards)
    {
        gameObject.SetActive(true);
        _confirmTcs?.TrySetResult(false); // previous Show's wait, never answered
        _confirmTcs = new UniTaskCompletionSource<bool>();

        ReleaseAllTiles();
        ResetScrollPosition();

        int count = cards?.Count ?? 0;
        string total = FilterHelper.SumInsuredValue(cards);

        if (_amountText != null) _amountText.text = count.ToString();
        if (_rateText != null)
            _rateText.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "SELL_CARD_FOR",
                $"Sell {count} cards for ${total}", count, total);
        if (_confirmButtonLabel != null) _confirmButtonLabel.text = $"${total}";

        if (_tilePool != null && cards != null)
        {
            foreach (var card in cards)
            {
                var tile = _tilePool.Get();
                tile.transform.SetAsLastSibling();
                tile.SetData(card);
                _activeTiles.Add(tile);
            }
        }
    }

    /// <summary>Resolves once the player taps Confirm (true) or Cancel/scrim (false), hiding the
    /// overlay either way. Mirrors TransferProgressContentUI.WaitForConfirmAsync's shape, minus
    /// the per-item submit-loop result list this single-flow overlay has no need for — the
    /// caller decides what "true" means (e.g. now call the actual sell endpoint).</summary>
    public UniTask<bool> WaitForConfirmAsync() => _confirmTcs.Task;

    private void HandleConfirmClicked() => Complete(true);

    private void HandleCancelClicked() => Complete(false);

    /// <summary>Resolves before Hide(), not after: Hide deactivates this GameObject, and
    /// OnDisable resolves any still-pending wait as false — hiding first would turn every
    /// Confirm tap into a cancel. Skips the Hide if the caller's (synchronous) continuation
    /// already re-Show()ed and armed a new wait.</summary>
    private void Complete(bool confirmed)
    {
        var tcs = _confirmTcs;
        tcs?.TrySetResult(confirmed);
        if (_confirmTcs == tcs) Hide();
    }

    public void Hide()
    {
        gameObject.SetActive(false);
        ReleaseAllTiles();
    }

    /// <summary>Snaps the card grid back to its start so a fresh Show() doesn't keep whatever
    /// scroll offset the player left the previous sell confirmation at.</summary>
    private void ResetScrollPosition()
    {
        if (_cardGridScrollRect == null) return;
        _cardGridScrollRect.horizontalNormalizedPosition = 0f;
        _cardGridScrollRect.verticalNormalizedPosition = 1f;
    }

    private void ReleaseAllTiles()
    {
        if (_tilePool == null) return;

        foreach (var tile in _activeTiles)
        {
            tile.ReleaseImage();
            _tilePool.Release(tile);
        }

        _activeTiles.Clear();
    }
}

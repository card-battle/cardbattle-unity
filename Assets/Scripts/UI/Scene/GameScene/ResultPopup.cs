using System;
using System.Collections.Generic;
using AGame.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shared shape behind WinPopup.prefab/LosePopup.prefab's end-of-match recap screens — both wire
/// the same TText2/CText2/KeepText/ScrollCard-Content/FairBtn/ButtonBack/GameId pieces (see each
/// prefab's InfoGroup/W2/GBTN), differing only in WinPopup's extra ClaimBtn/ButtonClose (see
/// those subclasses' own Show overload for GameId). Cards/totalValue/cardsCount are
/// caller-resolved rather than read off GameResultWinner.WinningCards directly, since that field
/// is still raw JToken on the wire (see PvpMatchSocketModels.cs) until Phase 4's result contract
/// solidifies — same "resolve elsewhere, render here" split BattleMainUI.ResolveCards uses for
/// PvpTableCard.
///
/// Buttons only raise events instead of acting themselves, mirroring how CardTile only fires
/// OnClicked/OnHeld instead of owning behavior — the actual fairness/navigation logic belongs to
/// whoever wires a popup up.
/// </summary>
public abstract class ResultPopup : MonoBehaviour
{
    [SerializeField] protected TextMeshProUGUI _gameIdText;
    [SerializeField] private TextMeshProUGUI _totalValueText;
    [SerializeField] private TextMeshProUGUI _cardsCountText;
    [SerializeField] private TextMeshProUGUI _keepTableText;
    [SerializeField] private Transform _cardsContent;
    [SerializeField] private CardTile _cardTilePrefab;
    [SerializeField] private Button _fairButton;
    [SerializeField] private Button _backToLobbyButton;
    [SerializeField] private TextMeshProUGUI _backToLobbyButtonText;

    public event Action OnFairClicked;
    public event Action OnBackToLobbyClicked;

    /// <summary>Fires when any tile in the cards row is tapped, with that tile's own CardTileData — GameSceneUI listens to open CardDetailUI, same "tap a tile to inspect it" behavior as BattleMainUI.OnCardClicked for the battle board.</summary>
    public event Action<CardTileData> OnCardClicked;

    private ObjectPool<CardTile> _tilePool;
    private readonly List<CardTile> _activeTiles = new();

    protected virtual void Awake()
    {
        if (_cardTilePrefab != null && _cardsContent != null)
            _tilePool = new ObjectPool<CardTile>(_cardTilePrefab, 0, _cardsContent);
    }

    protected virtual void OnEnable()
    {
        if (_fairButton != null) _fairButton.onClick.AddListener(HandleFairClicked);
        else GameLog.LogError($"[{GetType().Name}] No FairButton assigned.");
        if (_backToLobbyButton != null) _backToLobbyButton.onClick.AddListener(HandleBackToLobbyClicked);
        else GameLog.LogError($"[{GetType().Name}] No BackToLobbyButton assigned.");
    }

    protected virtual void OnDisable()
    {
        if (_fairButton != null) _fairButton.onClick.RemoveListener(HandleFairClicked);
        if (_backToLobbyButton != null) _backToLobbyButton.onClick.RemoveListener(HandleBackToLobbyClicked);
    }

    private void HandleFairClicked() => OnFairClicked?.Invoke();
    private void HandleBackToLobbyClicked() => OnBackToLobbyClicked?.Invoke();
    private void HandleTileClicked(CardTileData data) => OnCardClicked?.Invoke(data);

    /// <summary>Activates the popup and fills in the cards row plus the two InfoGroup value texts (TText2/CText2's "$??"/"?" prefab placeholders — FMV-won/cards-won for WinPopup, loss-value/cards-lost for LosePopup, same two slots either way). isPve switches the shared BackToLobbyButton's label — PvE has no lobby to return to (see PveBattleUI's own "leave for Home either way" doc comment), so it reads "Back to Home" there instead of "Back to Lobby"; defaults false since PvP is every other caller.</summary>
    public virtual void Show(List<CardTileData> cards, string totalValue, int cardsCount, bool isPve = false)
    {
        gameObject.SetActive(true);
        // Reset per-show: KeepText only re-activates via an explicit SetKeepTable call below,
        // so a reused instance (WinPopup/LosePopup live on shared GameSceneUI across both PvP
        // and PvE) doesn't carry a stale "Keep table..." label over from a previous PvP match
        // into a PvE one, which has no keep-table concept at all.
        if (_keepTableText != null) _keepTableText.gameObject.SetActive(false);
        SetCards(cards);
        if (_totalValueText != null) _totalValueText.text = $"${NumberFormat.Shorten((decimal)FilterHelper.ParseNumeric(totalValue))}";
        if (_cardsCountText != null) _cardsCountText.text = cardsCount.ToString();
        if (_backToLobbyButtonText != null)
        {
            _backToLobbyButtonText.text = isPve
                ? LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "BACK_TO_HOME", "Back to Home")
                : LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "BACK_TO_LOBBY", "Back to Lobby");
        }
    }

    public void Hide()
    {
        gameObject.SetActive(false);
    }

    /// <summary>KeepText is a static label in both prefabs (no toggle attached) — lets a caller reflect whatever "keep table after win" setting it owns onto it.</summary>
    public void SetKeepTable(bool enabled)
    {
        string status = enabled
            ? LanguageManager.Localized(LanguageManager.StringTableId.Common, "ON", "ON")
            : LanguageManager.Localized(LanguageManager.StringTableId.Common, "OFF", "OFF");
        if (_keepTableText != null)
        {
            _keepTableText.gameObject.SetActive(true);
            _keepTableText.text = LanguageManager.Localized(LanguageManager.StringTableId.GameScene,
                "KEEP_TABLE_STATUS", $"Keep table after win is {status}", status);
        }
    }

    /// <summary>Reuses already-active tiles in place and only touches the pool for the count delta — same reuse-over-churn shape as PocketViewUI.RebuildCardGrid, minus its sort/filter diffing (this popup's card row is set exactly once per Show, not refreshed live).</summary>
    private void SetCards(List<CardTileData> cards)
    {
        if (_tilePool == null) return;

        int count = cards?.Count ?? 0;
        int i = 0;
        for (; i < count; i++)
        {
            CardTile tile;
            if (i < _activeTiles.Count)
            {
                tile = _activeTiles[i];
            }
            else
            {
                tile = _tilePool.Get();
                tile.transform.SetAsLastSibling();
                // Defensive unsubscribe-then-subscribe: a pooled tile may already carry this
                // listener from a previous Get() (Release doesn't unsubscribe it), so this
                // guards against a double-fired OnCardClicked without needing pool hooks —
                // same pattern as PocketViewUI.RebuildCardGrid's own tile.OnClicked wiring.
                tile.OnClicked -= HandleTileClicked;
                tile.OnClicked += HandleTileClicked;
                _activeTiles.Add(tile);
            }

            tile.SetData(cards[i]);
        }

        for (int j = _activeTiles.Count - 1; j >= count; j--)
        {
            _activeTiles[j].ReleaseImage();
            _tilePool.Release(_activeTiles[j]);
            _activeTiles.RemoveAt(j);
        }
    }
}

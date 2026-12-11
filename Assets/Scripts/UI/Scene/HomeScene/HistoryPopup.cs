using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AGame.Core;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// HomeScene's "History" popup (HistoryPopup.prefab) — same shell shape as ClaimPopup (Scrim/
/// Bg/Header+Title/ScrollView+Viewport+Content/Bottom+BackButton), opened from MenuPopup's
/// OnHistoryClicked. Show() re-fetches GET /pvp/history + GET /pve/history every time (no
/// caching), same "always refetch on open" approach as ClaimPopup/PocketPopup — match history
/// changes any time another game finishes. Pools HistoryElementUI rows into Content the same
/// reuse-in-place-over-churn shape as ClaimPopup.RenderRows. Single page only per endpoint (no
/// cursor/"load more" yet) — add pagination via *HistoryResponse.NextCursor if the list needs to
/// grow past one page each.
///
/// HistoryElementUI only knows how to draw a PvpHistoryItem's P1-vs-P2 versus row, and PvE's
/// history item is shaped as house-vs-user instead (no MySide/P1 player) — so /pve/history's
/// items are reshaped into that same PvpHistoryItem layout, house as P1 and the user as P2 (see
/// ToPvpShape), rather than giving HistoryElementUI a second code path, and the two responses are
/// merged into one createdAt-desc list (see MergeHistory).
/// </summary>
public class HistoryPopup : MonoBehaviour
{
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _backButton;
    [SerializeField] private Transform _content;
    [SerializeField] private HistoryElementUI _rowPrefab;

    // Opens on a row's card tap (see RenderRows/HandleCardClicked) — same per-popup overlay
    // convention as PocketPopup._cardDetailUI/LobbySceneUI._cardDetailUI. Null-safe if left
    // unassigned.
    [SerializeField] private CardDetailUI _cardDetailUI;

    // Opens on a row's fairness-button tap (see RenderRows/HandleFairnessClicked) — same
    // optional per-popup overlay convention as _cardDetailUI above. Null-safe if left unassigned.
    [SerializeField] private PopupFairness _popupFairness;

    // Optional — no-ops if left unassigned, same convention as ClaimPopup._emptyState.
    [SerializeField] private GameObject _emptyState;

    private const int FetchLimit = 50;

    private ObjectPool<HistoryElementUI> _rowPool;
    private readonly List<HistoryElementUI> _activeRows = new();

    private void Awake()
    {
        if (_rowPrefab != null && _content != null)
            _rowPool = new ObjectPool<HistoryElementUI>(_rowPrefab, 0, _content);

        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_backButton != null) _backButton.onClick.AddListener(Hide);
    }

    private void OnDestroy()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_backButton != null) _backButton.onClick.RemoveListener(Hide);
    }

    public void Show()
    {
        FetchHistoryAsync().Forget();
    }

    public void Hide()
    {
        gameObject.SetActive(false);
    }

    /// <summary>Shows a "Try again" popup and waits for the user's actual choice — same shape as ClaimPopup.ShowRetryPopupAsync.</summary>
    private static async UniTask<bool> ShowRetryPopupAsync(string message, string title)
    {
        var result = new UniTaskCompletionSource<bool>();
        UIManager.Instance.ShowPopupConfirm(message, title: title,
            confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
            onConfirm: () => result.TrySetResult(true),
            onClosed: () => result.TrySetResult(false));
        return await result.Task;
    }

    /// <summary>GET /pvp/history + GET /pve/history in parallel — mirrors ClaimPopup.FetchClaimableAsync's try/catch/retry-loop shape, just over two calls (either failing retries both, same as if it were one). Renders an empty list (not a no-op) on any failure/missing-token path so the popup never gets stuck showing a stale list.</summary>
    private async UniTask FetchHistoryAsync()
    {
        if (!GameManager.HasInstance || string.IsNullOrEmpty(GameManager.Instance.GetAccessToken()))
        {
            GameLog.LogError("[HistoryPopup] FetchHistoryAsync: no access token — log in first.");
            RenderRows(null);
            return;
        }

        while (true)
        {
            UIManager.Instance.ShowLoadingLogo();

            GameLog.Log("[HistoryPopup] GET /pvp/history + GET /pve/history — fetching match history...");

            PvpHistoryResponse pvpResponse;
            PveHistoryResponse pveResponse;
            try
            {
                string baseUrl = NetworkManager.Instance.BaseUrl;
                string accessToken = GameManager.Instance.GetAccessToken();
                (pvpResponse, pveResponse) = await UniTask.WhenAll(
                    RestService.GetPvpHistory(baseUrl, accessToken, limit: FetchLimit),
                    RestService.GetPveHistory(baseUrl, accessToken, limit: FetchLimit));
            }
            catch (Exception e)
            {
                UIManager.Instance.HideLoading();
                GameLog.LogError($"[HistoryPopup] GetPvpHistory/GetPveHistory failed: {e.Message}");

                bool retry = await ShowRetryPopupAsync(
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "HISTORY_LOAD_FAILED", "Failed to load match history."),
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "HISTORY_LOAD_FAILED_TITLE", "History Error"));
                if (!retry)
                {
                    RenderRows(null);
                    Hide();
                    return;
                }

                continue;
            }

            GameLog.Log($"[HistoryPopup] GET /pvp/history <- {JsonConvert.SerializeObject(pvpResponse)}");
            GameLog.Log($"[HistoryPopup] GET /pve/history <- {JsonConvert.SerializeObject(pveResponse)}");
            UIManager.Instance.HideLoading();
            RenderRows(MergeHistory(pvpResponse?.Items, pveResponse?.Items));
            return;
        }
    }

    /// <summary>Combines the two responses into one createdAt-desc list — PvE items go through ToPvpShape first so both kinds render via the same HistoryElementUI row.</summary>
    private static List<PvpHistoryItem> MergeHistory(List<PvpHistoryItem> pvpItems, List<PveHistoryItem> pveItems)
    {
        var merged = new List<PvpHistoryItem>(pvpItems ?? Enumerable.Empty<PvpHistoryItem>());
        merged.AddRange((pveItems ?? Enumerable.Empty<PveHistoryItem>()).Select(ToPvpShape));
        merged.Sort((a, b) => ParseCreatedAt(b?.CreatedAt).CompareTo(ParseCreatedAt(a?.CreatedAt)));
        return merged;
    }

    /// <summary>Reshapes one /pve/history item into a synthetic PvpHistoryItem — the house as P1, the user as P2 — so it fits the same versus row HistoryElementUI already draws for real PvP matches. GameAddress stands in for MatchId (still unique, still what pooled rows key off).</summary>
    private static PvpHistoryItem ToPvpShape(PveHistoryItem item)
    {
        if (item == null) return null;

        var self = GameManager.HasInstance ? GameManager.Instance.UserProfile : null;

        return new PvpHistoryItem
        {
            MatchId = item.GameAddress,
            MatchIndex = int.TryParse(item.GameNumber, out var gameNumber) ? gameNumber : (int?)null,
            MatchMode = item.Mode,
            Status = item.Status,
            Result = item.Result,
            MySide = "P2",
            StartedAt = item.CreatedAt,
            FinishedAt = item.SettledAt,
            CreatedAt = item.CreatedAt,
            Cards = ToPvpCards(item.HouseCards, "P1").Concat(ToPvpCards(item.UserCards, "P2")).ToList(),
            P1 = new PvpHistoryPlayer { Name = "The Collector" },
            P2 = new PvpHistoryPlayer { Name = self?.DisplayName ?? self?.ShortWalletAddress, Avatar = self?.Avatar },
        };
    }

    /// <summary>Name/ImageUrl now come straight off PveHistoryCard (confirmed by a real captured response — the server does return them for PvE, unlike this method's own stale prior assumption).</summary>
    private static List<PvpHistoryCard> ToPvpCards(List<PveHistoryCard> cards, string side)
    {
        var result = new List<PvpHistoryCard>();
        if (cards == null) return result;

        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            result.Add(new PvpHistoryCard
            {
                Mint = card?.Mint,
                Name = card?.Name,
                ImageUrl = card?.ImageUrl,
                Files = card?.Files,
                MetadataUrl = card?.MetadataUrl,
                Category = card?.Category,
                CollectionAddress = card?.CollectionAddress,
                Side = side,
                Position = i,
                EntryValue = card?.Fmv,
            });
        }

        return result;
    }

    /// <summary>DateTime.MinValue for an unparseable/missing timestamp so a malformed item sorts last rather than throwing — same defensive fallback shape as HistoryElementUI.FormatTimestamp.</summary>
    private static DateTime ParseCreatedAt(string isoUtc)
    {
        return DateTime.TryParse(isoUtc, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)
            ? utc
            : DateTime.MinValue;
    }

    /// <summary>Reuses already-active rows in place and only touches the pool for the count delta, matching rows to items by MatchId rather than position — same shape/reasoning as ClaimPopup.RenderRows.</summary>
    private void RenderRows(List<PvpHistoryItem> items)
    {
        // Every FetchHistoryAsync outcome (success, no token, or give-up-on-retry) funnels
        // through here — this is deliberately where the popup first becomes visible, so it never
        // pops open on stale/empty rows while UIManager's loading overlay is the only thing
        // covering the fetch (see Show's own doc comment).
        gameObject.SetActive(true);

        if (_rowPool == null) return;

        var newActiveRows = new List<HistoryElementUI>(items?.Count ?? 0);
        var spareRows = new List<HistoryElementUI>(_activeRows);

        foreach (var item in items ?? Enumerable.Empty<PvpHistoryItem>())
        {
            HistoryElementUI row = !string.IsNullOrEmpty(item?.MatchId)
                ? spareRows.Find(r => r.Data?.MatchId == item.MatchId)
                : null;

            if (row != null)
            {
                spareRows.Remove(row);
            }
            else if (spareRows.Count > 0)
            {
                row = spareRows[0];
                spareRows.RemoveAt(0);
            }
            else
            {
                row = _rowPool.Get();
            }

            row.transform.SetAsLastSibling();
            // Defensive unsubscribe-then-subscribe: a pooled/reused row may already carry this
            // listener from before — same reasoning as ClaimPopup.RenderRows' own OnClaimClicked
            // wiring.
            row.OnCardClicked -= HandleCardClicked;
            row.OnCardClicked += HandleCardClicked;
            row.OnFairnessClicked -= HandleFairnessClicked;
            row.OnFairnessClicked += HandleFairnessClicked;
            row.SetData(item);
            newActiveRows.Add(row);
        }

        foreach (var spare in spareRows)
        {
            spare.ReleaseImages();
            _rowPool.Release(spare);
        }

        _activeRows.Clear();
        _activeRows.AddRange(newActiveRows);

        if (_emptyState != null) _emptyState.SetActive(_activeRows.Count == 0);
    }

    /// <summary>HistoryElementUI.OnCardClicked — opens _cardDetailUI for whichever card (either side, either win/lose variant) was tapped. Leaves showTransferButton at its default false, same as LobbySceneUI/GameSceneUI's own CardDetailUI.Show calls — a match-history card isn't something this player can deposit/withdraw.</summary>
    private void HandleCardClicked(CardTileData data)
    {
        if (_cardDetailUI != null) _cardDetailUI.Show(data);
    }

    /// <summary>HistoryElementUI.OnFairnessClicked — opens _popupFairness's provably-fair verification screen for this row's match. A ToPvpShape-produced PvE row has no /pvp/history record (its "MatchId" is really a PveHistoryItem.GameAddress) — routes to PopupFairness.ShowForPveMatchAsync (GET /pve/history/{gameAddress}/verify) instead of ShowForMatchAsync (GET /pvp/history/{matchId}) for those.</summary>
    private void HandleFairnessClicked(PvpHistoryItem item)
    {
        if (_popupFairness == null) return;

        if (item?.MatchMode == "PVE_QUICK_PLAY")
        {
            _popupFairness.ShowForPveMatchAsync(item).Forget();
            return;
        }

        _popupFairness.ShowForMatchAsync(item).Forget();
    }
}

using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// "LEADERBOARD" billboard — weekly ranking (top 100 by score) plus the viewer's own rank,
/// per Docs/PostmanDoc/socket-events.xlsx ("Supporting Events" sheet). Mirrors
/// LiveWinsBillboardUI: subscribes to SocketEvents.LeaderboardWeekly on enable and renders the
/// state snapshot as pooled LeaderboardElementUI rows in a scrolling list (same ObjectPool
/// pattern as MyCardPopup's CardTile / LiveWinsBillboardUI's LiveWinsElementUI); unsubscribes
/// on disable. Uses NetworkManager.RegisterSubscription so it automatically resubscribes
/// after a dropped connection reconnects. Auth is optional server-side — anonymous viewers
/// get Me == null.
/// </summary>
public class LeaderboardBillboardUI : MonoBehaviour
{
    [SerializeField] private LeaderboardElementUI _elementPrefab;
    [SerializeField] private Transform _entriesContent;
    [SerializeField] private TextMeshProUGUI _windowText;
    [SerializeField] private TextMeshProUGUI _meText;
    [SerializeField] private PopupProfile _popupProfile;
    [SerializeField] private ScrollRect _scrollRect;
    [SerializeField] private SpineAnimationPlayer _spineCrystal;

    // At or below this many rows the list fits without scrolling, so the ScrollRect is
    // disabled rather than left draggable over static content.
    private const int MaxEntriesWithoutScroll = 3;

    // Parented under _entriesContent; released rows stay as inactive children (ignored by
    // _entriesContent's layout group) ready to be re-Got. _activeElements tracks what's
    // currently shown so RenderState can hand them all back before laying out the next
    // snapshot.
    private ObjectPool<LeaderboardElementUI> _elementPool;
    private readonly List<LeaderboardElementUI> _activeElements = new List<LeaderboardElementUI>();

    private void Awake()
    {
        if (_elementPrefab != null && _entriesContent != null)
        {
            _elementPool = new ObjectPool<LeaderboardElementUI>(_elementPrefab, 0, _entriesContent,
                onGet: element => element.OnProfileRequested += HandleProfileRequested,
                onRelease: element => element.OnProfileRequested -= HandleProfileRequested);
        }
    }

    private void HandleProfileRequested(string userId)
    {
        if (_popupProfile == null)
        {
            GameLog.LogError("[LeaderboardBillboardUI] No PopupProfile assigned.");
            return;
        }

        _popupProfile.ShowOther(userId).Forget();
    }

    private void OnEnable()
    {
        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LeaderboardBillboardUI] No NetworkManager — leaderboard unavailable.");
            return;
        }

        LeaderboardSocketClient.OnWeekly(HandleLeaderboard);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.LeaderboardWeekly,
            LeaderboardSocketClient.EmitWeeklySubscribe);
    }

    private void OnDisable()
    {
        if (!NetworkManager.HasInstance) return;

        NetworkManager.Instance.UnregisterSubscription(SocketEvents.LeaderboardWeekly);
        LeaderboardSocketClient.EmitWeeklyUnsubscribe();
        NetworkManager.Instance.Off(SocketEvents.LeaderboardWeekly);
    }

    private void HandleLeaderboard(LeaderboardState state)
    {
        if (state == null) return;

        switch (state.Type)
        {
            case "state":
                GameLog.Log($"[LeaderboardBillboardUI] leaderboard:weekly state: {JsonConvert.SerializeObject(state)}");
                RenderState(state);
                if (_spineCrystal != null) _spineCrystal.Play();
                break;
            case "error":
                GameLog.LogError($"[LeaderboardBillboardUI] leaderboard:weekly error: {state.Message}");
                break;
        }
    }

    private void RenderState(LeaderboardState state)
    {
        if (_windowText != null && state.Window != null)
            _windowText.text = $"{FormatWeek(state.Window.WeekStart)} – {FormatWeek(state.Window.WeekEnd)}";

        if (_meText != null)
        {
            _meText.text = state.Me != null
                ? LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "YOUR_RANK",
                    $"You: #{state.Me.Rank} — {NumberFormat.Shorten(state.Me.Score)}", state.Me.Rank, NumberFormat.Shorten(state.Me.Score))
                : "";
        }

        RenderEntries(state.Top);
    }

    private void RenderEntries(List<LeaderboardEntry> entries)
    {
        if (_elementPool == null) return;

        foreach (var element in _activeElements) _elementPool.Release(element);
        _activeElements.Clear();

        if (entries != null)
        {
            foreach (var entry in entries)
            {
                var element = _elementPool.Get();
                element.transform.SetAsLastSibling(); // keep rank order matching `entries`
                element.SetData(entry);
                _activeElements.Add(element);
            }
        }

        if (_scrollRect != null) _scrollRect.enabled = _activeElements.Count > MaxEntriesWithoutScroll;
    }

    /// <summary>
    /// Formats a leaderboard window ISO datetime (e.g. "2025-07-28T00:00:00.000Z") as
    /// "Jul 28, 2025". Kept in UTC so the week label is stable across timezones — a
    /// midnight-UTC boundary shown in local time can otherwise read as the previous day.
    /// Falls back to the raw string if it can't be parsed.
    /// </summary>
    private static string FormatWeek(string iso)
    {
        if (string.IsNullOrEmpty(iso)) return iso;

        return System.DateTimeOffset.TryParse(
            iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var dt)
            ? StringFormat.FormatDate(dt.UtcDateTime, "DATE_FORMAT_SHORT", "MMM d, yyyy")
            : iso;
    }
}

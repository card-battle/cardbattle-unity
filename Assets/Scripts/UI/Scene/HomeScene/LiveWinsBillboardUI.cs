using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// HomeScene's "LIVE WINS" billboard — subscribes to SocketEvents.LiveWin on enable and
/// renders the pushed snapshot as pooled LiveWinsElementUI rows in a scrolling list (mirrors
/// MyCardPopup's CardTile pool: rows are reused across pushes instead of destroyed/
/// re-instantiated). Unsubscribes on disable (fires on both HomeScene closing and this
/// GameObject being destroyed with it). Server sends up to 5 most recent wins (mock data as
/// of Docs/PostmanDoc/socket-events.xlsx, "Supporting Events" sheet) with DisplayName already
/// wallet-shortened, so no truncation is done here. Uses NetworkManager.RegisterSubscription
/// rather than emitting the subscribe once in OnEnable, so it automatically resubscribes
/// after a dropped connection reconnects.
/// </summary>
public class LiveWinsBillboardUI : MonoBehaviour
{
    [SerializeField] private LiveWinsElementUI _elementPrefab;
    [SerializeField] private Transform _entriesContent;
    [SerializeField] private PopupProfile _popupProfile;
    [SerializeField] private ScrollRect _scrollRect;
    [SerializeField] private SpineAnimationPlayer _spineCrystal;

    // At or below this many rows the list fits without scrolling, so the ScrollRect is
    // disabled rather than left draggable over static content.
    private const int MaxEntriesWithoutScroll = 3;

    // Parented under _entriesContent; released rows stay as inactive children (ignored by
    // _entriesContent's VerticalLayoutGroup) ready to be re-Got. _activeElements tracks
    // what's currently shown so RenderEntries can hand them all back before laying out the
    // next snapshot.
    private ObjectPool<LiveWinsElementUI> _elementPool;
    private readonly List<LiveWinsElementUI> _activeElements = new List<LiveWinsElementUI>();

    private void Awake()
    {
        if (_elementPrefab != null && _entriesContent != null)
        {
            _elementPool = new ObjectPool<LiveWinsElementUI>(_elementPrefab, 0, _entriesContent,
                onGet: element => element.OnProfileRequested += HandleProfileRequested,
                onRelease: element => element.OnProfileRequested -= HandleProfileRequested);
        }
    }

    private void HandleProfileRequested(string userId)
    {
        if (_popupProfile == null)
        {
            GameLog.LogError("[LiveWinsBillboardUI] No PopupProfile assigned.");
            return;
        }

        _popupProfile.ShowOther(userId).Forget();
    }

    private void OnEnable()
    {
        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LiveWinsBillboardUI] No NetworkManager — live wins unavailable.");
            return;
        }

        CommunitySocketClient.OnLiveWin(HandleLiveWin);
        NetworkManager.Instance.RegisterSubscription(SocketEvents.LiveWin, CommunitySocketClient.EmitLiveWinSubscribe);
    }

    private void OnDisable()
    {
        if (!NetworkManager.HasInstance) return;

        NetworkManager.Instance.UnregisterSubscription(SocketEvents.LiveWin);
        CommunitySocketClient.EmitLiveWinUnsubscribe();
        NetworkManager.Instance.Off(SocketEvents.LiveWin);
    }

    private void HandleLiveWin(LiveWinState state)
    {
        if (state == null) return;

        switch (state.Type)
        {
            case "state":
                GameLog.Log($"[LiveWinsBillboardUI] live:win state: {JsonConvert.SerializeObject(state)}");
                RenderEntries(state.Data);
                if (_spineCrystal != null) _spineCrystal.Play();
                break;
            case "error":
                GameLog.LogError($"[LiveWinsBillboardUI] live:win error: {state.Message}");
                break;
        }
    }

    private void RenderEntries(List<LiveWinEntry> entries)
    {
        if (_elementPool == null) return;

        foreach (var element in _activeElements) _elementPool.Release(element);
        _activeElements.Clear();

        if (entries != null)
        {
            foreach (var entry in entries)
            {
                var element = _elementPool.Get();
                element.transform.SetAsLastSibling(); // keep newest-first order matching `entries`
                element.SetData(entry);
                _activeElements.Add(element);
            }
        }

        if (_scrollRect != null) _scrollRect.enabled = _activeElements.Count > MaxEntriesWithoutScroll;
    }
}

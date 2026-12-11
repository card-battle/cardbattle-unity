using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Generic prev/next pager for a view that renders one fixed-size page of a list at a time
/// instead of scrolling through all of it — e.g. ProcessPocketViewUI's card grid. Owns only
/// the page index/count, the Prev/Next buttons, and the "current/total" label; the caller
/// still owns the actual list (filtering/sorting it, slicing out the page Paginate hands
/// back, and re-rendering) — mirrors CarouselPager's split, where that component owns page
/// dots/snapping but not the pages' content either.
/// </summary>
public class PageNavigator : MonoBehaviour
{
    [SerializeField] private int _pageSize = 9;
    [SerializeField] private Button _prevButton;
    [SerializeField] private Button _nextButton;
    [SerializeField] private TextMeshProUGUI _pageText;

    public int CurrentPage { get; private set; }
    public int TotalPages { get; private set; } = 1;

    /// <summary>Fires after Prev/Next moves CurrentPage — caller re-renders its page of content off this (it doesn't fire from Paginate's own clamping, only from an actual button click).</summary>
    public event Action OnPageChanged;

    private void Awake()
    {
        if (_prevButton != null) _prevButton.onClick.AddListener(HandlePrevClicked);
        if (_nextButton != null) _nextButton.onClick.AddListener(HandleNextClicked);
    }

    private void OnDestroy()
    {
        if (_prevButton != null) _prevButton.onClick.RemoveListener(HandlePrevClicked);
        if (_nextButton != null) _nextButton.onClick.RemoveListener(HandleNextClicked);
    }

    /// <summary>Back to page 1 — call whenever the underlying list changes in a way that should discard whatever page was selected (a fresh Show(), a sort/category change), rather than leaving CurrentPage pointing at a now-unrelated page.</summary>
    public void ResetPage() => CurrentPage = 0;

    /// <summary>
    /// Recomputes TotalPages from itemCount, clamps CurrentPage into range (e.g. the list
    /// shrank out from under the page the caller was on), refreshes the Prev/Next
    /// interactable state and the "current/total" label, and returns the current page's
    /// [Start, Count) slice for the caller to actually render. Call this every time the
    /// caller (re)renders its list, not just after a page change.
    /// </summary>
    public (int Start, int Count) Paginate(int itemCount)
    {
        TotalPages = Mathf.Max(1, Mathf.CeilToInt(itemCount / (float)_pageSize));
        CurrentPage = Mathf.Clamp(CurrentPage, 0, TotalPages - 1);
        UpdateUI();

        int start = CurrentPage * _pageSize;
        int count = Mathf.Clamp(itemCount - start, 0, _pageSize);
        return (start, count);
    }

    private void UpdateUI()
    {
        if (_pageText != null) _pageText.text = $"{CurrentPage + 1}/{TotalPages}";
        if (_prevButton != null) _prevButton.interactable = CurrentPage > 0;
        if (_nextButton != null) _nextButton.interactable = CurrentPage < TotalPages - 1;
    }

    private void HandlePrevClicked()
    {
        if (CurrentPage <= 0) return;
        CurrentPage--;
        OnPageChanged?.Invoke();
    }

    private void HandleNextClicked()
    {
        if (CurrentPage >= TotalPages - 1) return;
        CurrentPage++;
        OnPageChanged?.Invoke();
    }
}

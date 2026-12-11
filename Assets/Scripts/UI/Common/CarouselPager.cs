using System.Collections;
using System.Collections.Generic;
using AGame.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Snaps LobbyMain's top carousel to the nearest page on drag release instead of
/// leaving it at a free-scroll offset — Content is a HorizontalLayoutGroup of
/// equal-width pages, page count read from Content's child count at runtime.
/// Populated via AddItem — this doesn't own or instantiate the pages themselves
/// (caller owns pooling/lifecycle), it just reparents whatever's handed to it and
/// keeps the page dots in sync.
///
/// Page dots are pooled from _dotRef rather than pre-placed in the prefab, since the
/// carousel's page count is only known once Content is populated at runtime (mirrors
/// CardTile/MyCardPopup's pooling pattern). Each dot is a GameObject with two child
/// states — "DotOn"/"DotOff" — toggled via SetActive rather than an Image color swap.
/// </summary>
[RequireComponent(typeof(ScrollRect))]
public class CarouselPager : MonoBehaviour, IBeginDragHandler, IEndDragHandler
{
    private const string OnChildName = "DotOn";
    private const string OffChildName = "DotOff";

    [SerializeField] private RectTransform _viewport;
    [SerializeField] private RectTransform _content;
    [SerializeField] private Transform _dotsRoot;
    [SerializeField] private GameObject _dotRef;
    [SerializeField] private float _snapDuration = 0.25f;

    // Fraction of a page width the drag needs to cover (relative to where the drag
    // started, not the full page) before it counts as a swipe to the next/previous
    // page — lower than the 0.5 an unthresholded round-to-nearest would require, so a
    // partial flick is enough instead of dragging past the page's halfway point.
    [SerializeField] [Range(0.05f, 0.5f)] private float _swipeThreshold = 0.2f;

    private ObjectPool<Transform> _dotPool;
    private readonly List<Transform> _activeDots = new();
    private int _lastPageCount = -1;
    private int _dragStartPage;

    private Coroutine _snapRoutine;

    // Refresh runs on every data push, which can land mid-gesture — these let it leave the
    // player's drag alone and keep an in-flight snap's destination instead of re-deriving it.
    private bool _isDragging;
    private int _snapTargetPage;

    private void Awake()
    {
        if (_dotRef != null && _dotsRoot != null)
            _dotPool = new ObjectPool<Transform>(_dotRef.transform, 0, _dotsRoot);
    }

    private void OnEnable() => Refresh();

    /// <summary>Adds item as a new page under Content and refreshes the dot row to match the new page count. Item's lifecycle (pooling/destruction) stays the caller's responsibility — this only reparents it.</summary>
    public void AddItem(RectTransform item)
    {
        if (_content == null || item == null) return;

        item.SetParent(_content, false);
        RefreshDots(0);
    }

    /// <summary>
    /// Re-syncs to Content's current pages — call once after (re)populating it (e.g. releasing
    /// every page and AddItem-ing a fresh set). AddItem alone marks page 0's dot active every time
    /// and never moves Content, so a caller that rebuilds on every data push would otherwise snap
    /// the dots back to page 1 while the view stays on page 3, leave the view parked past the end
    /// once the list shrinks, and keep the old dots up after it empties. This keeps whichever page
    /// Content is on (clamped to the new count), snaps Content to it, and redraws the dots for it.
    /// Leaves Content's position alone while the viewport has no width yet (pre-layout), same as
    /// CurrentPage treats that case, and while the player is mid-drag (only the dots update; the
    /// drag's own OnEndDrag snap settles position against the new count). A snap still animating
    /// keeps its destination page rather than rounding its half-way position, which could land
    /// back on the page the player just swiped away from.
    /// </summary>
    public void Refresh()
    {
        if (_content == null) return;

        int pageCount = _content.childCount;
        int last = Mathf.Max(0, pageCount - 1);

        if (_isDragging)
        {
            RefreshDots(Mathf.Clamp(CurrentPage(), 0, last));
            return;
        }

        int page = Mathf.Clamp(_snapRoutine != null ? _snapTargetPage : CurrentPage(), 0, last);

        if (_snapRoutine != null)
        {
            StopCoroutine(_snapRoutine);
            _snapRoutine = null;
        }

        float pageWidth = _viewport != null ? _viewport.rect.width : 0f;
        if (pageWidth > 0f)
            _content.anchoredPosition = new Vector2(-page * pageWidth, _content.anchoredPosition.y);

        RefreshDots(page);
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        _isDragging = true;
        _dragStartPage = CurrentPage();
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        _isDragging = false;
        SnapToNearestPage();
    }

    // A disable mid-drag never delivers OnEndDrag — don't let a stale flag freeze Refresh.
    private void OnDisable() => _isDragging = false;

    /// <summary>
    /// Snaps to _dragStartPage +/-1 once the drag has covered _swipeThreshold of a page
    /// width away from that starting page (in either direction), otherwise snaps back
    /// to _dragStartPage — a fixed threshold relative to the start rather than plain
    /// round-to-nearest, which would require crossing the full halfway point.
    /// </summary>
    private void SnapToNearestPage()
    {
        int pageCount = _content != null ? _content.childCount : 0;
        if (pageCount <= 1 || _viewport == null || _content == null)
        {
            RefreshDots(0);
            return;
        }

        float pageWidth = _viewport.rect.width;
        float normalizedX = pageWidth > 0 ? -_content.anchoredPosition.x / pageWidth : 0;
        float delta = normalizedX - _dragStartPage;

        int targetPage = _dragStartPage;
        if (delta > _swipeThreshold) targetPage = _dragStartPage + 1;
        else if (delta < -_swipeThreshold) targetPage = _dragStartPage - 1;
        targetPage = Mathf.Clamp(targetPage, 0, pageCount - 1);

        if (_snapRoutine != null) StopCoroutine(_snapRoutine);
        _snapTargetPage = targetPage;
        _snapRoutine = StartCoroutine(SnapTo(targetPage, pageWidth));
    }

    private int CurrentPage()
    {
        if (_viewport == null || _content == null) return 0;

        float pageWidth = _viewport.rect.width;
        float normalizedX = pageWidth > 0 ? -_content.anchoredPosition.x / pageWidth : 0;
        return Mathf.RoundToInt(normalizedX);
    }

    private IEnumerator SnapTo(int page, float pageWidth)
    {
        float startX = _content.anchoredPosition.x;
        float targetX = -page * pageWidth;
        float elapsed = 0f;

        while (elapsed < _snapDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / _snapDuration);
            _content.anchoredPosition = new Vector2(Mathf.Lerp(startX, targetX, t), _content.anchoredPosition.y);
            yield return null;
        }

        _content.anchoredPosition = new Vector2(targetX, _content.anchoredPosition.y);
        _snapRoutine = null; // done — Refresh must stop treating this as a snap in flight
        RefreshDots(page);
    }

    /// <summary>
    /// Rebuilds the dot row from the pool whenever Content's page count has changed
    /// since the last call, then toggles each dot's DotOn/DotOff child to match which
    /// page is active. Cheap no-op rebuild check (int compare) since this runs on
    /// every snap, not just page-count changes.
    /// </summary>
    private void RefreshDots(int activePage)
    {
        if (_dotPool == null || _content == null) return;

        int pageCount = _content.childCount;
        if (pageCount != _lastPageCount)
        {
            foreach (var dot in _activeDots) _dotPool.Release(dot);
            _activeDots.Clear();

            for (int i = 0; i < pageCount; i++)
            {
                var dot = _dotPool.Get();
                dot.SetParent(_dotsRoot, false);
                _activeDots.Add(dot);
            }

            _lastPageCount = pageCount;
        }

        for (int i = 0; i < _activeDots.Count; i++)
            SetDotState(_activeDots[i], i == activePage);
    }

    private static void SetDotState(Transform dot, bool isOn)
    {
        var onChild = dot.Find(OnChildName);
        var offChild = dot.Find(OffChildName);
        if (onChild != null) onChild.gameObject.SetActive(isOn);
        if (offChild != null) offChild.gameObject.SetActive(!isOn);
    }
}

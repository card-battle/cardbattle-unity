using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Image + reload-button half of a pooled card tile — CardTile owns the name/price text
/// and delegates SetData/ReleaseImage here, then re-raises OnClicked as its own event.
/// Image loading/caching is delegated to ImageCache, so repeat tiles/reopens reuse an
/// already-downloaded texture instead of re-fetching it.
///
/// Tiles are pooled and reused across cards by their owner (see CardTile), so SetData
/// can't rely on this object being destroyed to cancel a stale image load — it uses a
/// per-call request id (_imageRequestId) instead: the newest SetData wins, and any
/// earlier still-in-flight download is discarded when it resolves rather than
/// overwriting the current card.
/// </summary>
public class CardTileBase: MonoBehaviour, IPointerClickHandler, IPointerDownHandler, IPointerUpHandler
{
    [SerializeField] private Button _reloadBtn;
    [SerializeField] private RawImage _image;
    [SerializeField] private AspectRatioFitter _imageAspectFitter;
    [SerializeField] private Transform _scaleObject;
    [SerializeField] private float _holdDuration = 0.5f;
    [SerializeField] private GameObject _borderExtra;

    // Bumped on every SetData; an async image apply only writes if its id is still current.
    private int _imageRequestId;

    // The URL the reload button (if shown) should retry — set on every SetData, read by
    // HandleReloadClicked. Not cleared afterward: harmless since _reloadBtn is only ever
    // interactable while it's showing a failure for this same URL.
    private string _currentUrl;

    // The URL this tile actually holds an ImageCache.Acquire on — set only once ApplyImage
    // successfully applies a texture, unlike _currentUrl (set as soon as a load starts).
    // ImageCache refcounts per URL, not per owner, so ReleaseImage must only release what this
    // tile acquired: releasing _currentUrl for a load that was still in flight (or failed)
    // would drop a refcount some other tile showing the same URL is relying on.
    private string _acquiredUrl;

    // Set on every SetData, read by OnPointerClick — this tile is pooled/reused, so the data
    // handed to the last SetData call is always the card currently on screen.
    private CardTileData _data;

    private Coroutine _holdRoutine;

    // Set once the hold threshold fires for the current press, read (and reset on the next
    // OnPointerDown) by OnPointerClick to swallow the trailing click a press-and-release past
    // _holdDuration would otherwise also raise — held and clicked are meant to be exclusive.
    private bool _holdTriggered;

    /// <summary>
    /// Fires on any tap on this tile that isn't consumed by the reload button first (Unity's
    /// click routing resolves to the nearest ancestor IPointerClickHandler above the raycast
    /// hit, and _reloadBtn's own Button component intercepts clicks on itself before they'd
    /// reach here — see IPointerClickHandler docs for the hierarchy walk). Suppressed if this
    /// same press already fired OnHeld.
    /// </summary>
    public event Action<CardTileData> OnClicked;

    /// <summary>Fires once when the pointer stays down on this tile for _holdDuration, before it's released.</summary>
    public event Action<CardTileData> OnHeld;

    private void Awake()
    {
        // Wired once here, not per-SetData: this tile is pooled and reused (see class doc
        // comment), so Awake only runs once per pooled instance — a per-SetData
        // AddListener would stack a duplicate handler on every reuse.
        if (_reloadBtn != null) _reloadBtn.onClick.AddListener(HandleReloadClicked);
    }

    private void OnDestroy()
    {
        if (_reloadBtn != null) _reloadBtn.onClick.RemoveListener(HandleReloadClicked);
        ReleaseImage();
    }

    public void SetData(CardTileData data, float scale = 1f)
    {
        _data = data;

        SetScale(scale);

        ApplyUrl(data.ImageUrl);
    }

    /// <summary>Switches this tile from showing _data.ImageUrl to _data.BackImageUrl in place — call after SetData (e.g. CardDetailUI's swap button flipping a card) rather than re-calling SetData with a swapped-in ImageUrl, since _data itself still needs to read as the real card data everywhere else (OnClicked/OnHeld, HandleReloadClicked's retry). No-ops if SetData was never called or the current card has no BackImageUrl.</summary>
    public void SetAsBack()
    {
        if (_data == null) return;
        ApplyUrl(_data.BackImageUrl);
    }

    /// <summary>
    /// Shared by SetData/SetAsBack: swaps the displayed image to url, applying the same
    /// url-skip/release/load sequence either way.
    ///
    /// Same non-empty image URL as what's already loaded/loading — nothing to reload.
    /// Skips ReleaseImage's release-then-reacquire churn on the same ImageCache entry
    /// (which could momentarily drop its refcount to zero and let a concurrent eviction
    /// pass evict a texture that never needed to change) and the visible blank-frame
    /// flicker ReleaseImage's synchronous texture-clear would otherwise cause — common
    /// when a caller's SetData fires because some other field (name/price) changed but
    /// the image itself didn't. Still cancels any in-progress hold gesture, since that's
    /// tied to the old bind regardless of whether the image changed.
    /// </summary>
    private void ApplyUrl(string url)
    {
        if (!string.IsNullOrEmpty(url) && url == _currentUrl)
        {
            CancelHold();
            return;
        }

        // Invalidates any in-flight load from a previous SetData, clears the old sprite/
        // reload button (this tile may have just been reused for a different card, so
        // stale display state must not carry over), and releases whatever this tile was
        // previously (successfully) displaying — safe/no-op if nothing was acquired yet.
        ReleaseImage();

        if (_image == null)
        {
            GameLog.LogWarning("[CardTileBase] No Image component assigned — skipping image load.");
            return;
        }

        _currentUrl = url;

        if (string.IsNullOrEmpty(url))
        {
            GameLog.LogWarning($"[CardTileBase] '{_data?.Name}' has no image URL — skipping image load.");
            return;
        }

        ApplyImage(url, _imageRequestId);
    }

    private void SetScale(float scale)
    {
        _scaleObject.localScale = new Vector3(scale, scale, scale);
    }

    public void ShowBorderExtra(bool show)
    {
        if (_borderExtra == null) return;
        _borderExtra.gameObject.SetActive(show);
    }

    /// <summary>
    /// Releases whatever this tile is currently holding/loading — called by SetData (new
    /// card incoming), OnDestroy (genuine teardown), and CardTile.ReleaseImage when its
    /// owner hands the tile back to its pool. That last caller matters most: without it, a pool-released tile
    /// that's never reused again would keep its last image Acquire()'d forever, permanently
    /// blocking it from ImageCache's LRU eviction even though nothing displays it anymore.
    /// Bumps _imageRequestId so a load still in flight at release time can't resolve
    /// afterward and re-Acquire the url this just released.
    /// </summary>
    public void ReleaseImage()
    {
        ++_imageRequestId;

        ImageCache.Release(_acquiredUrl);
        _acquiredUrl = null;
        _currentUrl = null;

        if (_image != null)
        {
            _image.texture = null;
            _image.gameObject.SetActive(false);
        }

        if (_reloadBtn != null) _reloadBtn.gameObject.SetActive(false);

        CancelHold();
    }

    /// <summary>
    /// Toggles whether taps on the card image reach this tile's own click/hold handlers, by
    /// toggling _image's raycastTarget (not the reload button's — that stays tappable either
    /// way). CardTile calls this with false, since CardTile is itself an ancestor of this
    /// object and implements the same interfaces to cover the rest of the tile (border/name/
    /// price) that this class's own raycast area doesn't reach — with _image still a raycast
    /// target, a tap on the image would resolve here instead of bubbling through to CardTile,
    /// splitting "which object saw the press" across a press/drag/release. Disabled entirely,
    /// CardTile is unambiguously the sole handler for the whole tile. Standalone CardTileBase
    /// usage (no CardTile wrapper) never calls this, so _image stays a raycast target and
    /// click/hold work as before.
    /// </summary>
    public void SetTapEnabled(bool enabled)
    {
        if (_image != null) _image.raycastTarget = enabled;
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_holdTriggered) return;
        OnClicked?.Invoke(_data);
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        _holdTriggered = false;
        if (_holdRoutine != null) StopCoroutine(_holdRoutine);
        _holdRoutine = StartCoroutine(HoldTimer(eventData));
    }

    public void OnPointerUp(PointerEventData eventData) => CancelHold();

    /// <summary>Stops any in-flight hold timer without firing OnHeld — used on pointer up (press ended before the threshold) and whenever this tile is handed back to its pool or destroyed mid-press.</summary>
    private void CancelHold()
    {
        if (_holdRoutine == null) return;

        StopCoroutine(_holdRoutine);
        _holdRoutine = null;
    }

    /// <summary>pressEvent is the same PointerEventData the input module keeps updating for this
    /// press, so its dragging flag reflects whether the press has since turned into a drag — e.g.
    /// the player scrolling the grid this tile sits in (the parent ScrollRect gets the drag, since
    /// this class has no drag handler of its own). EventSystem already drops the trailing click
    /// for a press that became a drag; this does the same for hold, so a slow scroll that happens
    /// to last past _holdDuration doesn't fire OnHeld mid-scroll.</summary>
    private IEnumerator HoldTimer(PointerEventData pressEvent)
    {
        yield return new WaitForSeconds(_holdDuration);

        _holdRoutine = null;
        if (pressEvent != null && pressEvent.dragging) yield break;

        _holdTriggered = true;
        OnHeld?.Invoke(_data);
    }

    /// <summary>Retries the current card's image load — same requestId, since this isn't a new SetData (pool reuse), just another attempt at the same card.</summary>
    private void HandleReloadClicked()
    {
        if (string.IsNullOrEmpty(_currentUrl)) return;

        if (_reloadBtn != null) _reloadBtn.gameObject.SetActive(false);
        ApplyImage(_currentUrl, _imageRequestId);
    }

    /// <summary>Resolves the texture for url, then applies it only if this is still the tile's newest request (not superseded by a later SetData) and the tile is still alive. Shows the reload button on failure (ImageCache logs the specific error) so the user can retry without losing the card's name/price.</summary>
    private async void ApplyImage(string url, int requestId)
    {
        // async void, fire-and-forget — wrap the whole body so a throw becomes a logged
        // error instead of an unobserved crash.
        try
        {
            var texture = await ImageCache.GetOrDownload(url);

            if (this == null) return;                  // tile destroyed while awaiting
            if (requestId != _imageRequestId) return;  // superseded by a newer SetData (pool reuse)
            if (_image == null) return;

            if (texture == null)
            {
                if (_reloadBtn != null) _reloadBtn.gameObject.SetActive(true);
                return;
            }

            _image.texture = texture;
            _image.gameObject.SetActive(true);
            // RawImage has no built-in preserveAspect (unlike Image) — AspectRatioFitter set to
            // FitInParent shrinks whichever axis is needed so the texture stays fully visible,
            // uncropped, inside CardImg's stretch-anchored rect instead of stretching to fill it.
            if (_imageAspectFitter != null)
                _imageAspectFitter.aspectRatio = (float)texture.width / texture.height;
            // Protects this texture from ImageCache's LRU eviction while it's actively shown —
            // otherwise browsing enough other distinct images (cards/avatars share one cache)
            // without this tile being re-fetched could get it evicted/destroyed out from under
            // the still-visible RawImage, with no failure signal to show the reload button.
            if (_acquiredUrl != url)
            {
                ImageCache.Release(_acquiredUrl);
                ImageCache.Acquire(url);
                _acquiredUrl = url;
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            if (this != null && requestId == _imageRequestId && _reloadBtn != null)
                _reloadBtn.gameObject.SetActive(true);
        }
    }
}
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Magnifying-glass zoom over TWO sources at once — a dynamic card-art RawImage
/// (<see cref="_artSource" />, e.g. CardTileBase._image) plus a static border/frame Image
/// (<see cref="_borderSource" />, e.g. CardTile's CardBorder — the same sprite for every card,
/// nothing per-card to fetch, but it still needs to show correctly once the lens drags out to
/// where it overlaps the card's edge). Built for CardTile specifically, where a single
/// RawImage/Image source (AGame.Core.PressToZoom only handles one Image) isn't enough because
/// the two layers are separate Graphics, not one composited texture.
///
/// Deliberately NOT a screenshot (ScreenCapture.CaptureScreenshotAsTexture() is a synchronous
/// full-framebuffer GPU readback — too costly per press). Since there are only ever these two
/// known layers, each is sampled and panned independently instead: RawImage.uvRect math for the
/// art, Sprite.textureRect atlas math for the border (mirrors AGame.Core.PressToZoom's Image
/// handling) — each computed from ITS OWN RectTransform, so this works correctly even if the art
/// and border don't share the exact same rect (e.g. the art is inset within a larger border
/// frame).
/// </summary>
public class CardTilePressToZoom : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler
{
    [Tooltip("Dynamic card-art source, e.g. CardTileBase._image.")]
    [SerializeField]
    private RawImage _artSource;

    [Tooltip("Lens layer showing the zoomed art — mirrors _artSource.")]
    [SerializeField]
    private RawImage _zoomArt;

    [Tooltip("Static border/frame source, e.g. CardTile's CardBorder (same sprite for every " +
             "card). Leave empty (along with _zoomBorder) to zoom only the art.")]
    [SerializeField]
    private Image _borderSource;

    [Tooltip("Lens layer showing the zoomed border — mirrors _borderSource.")]
    [SerializeField]
    private RawImage _zoomBorder;

    [Tooltip("Defines the area the lens icon itself is allowed to follow the finger within, and " +
             "the clamp bounds (see _clampBounds) — e.g. CardTile's own root, covering both " +
             "layers. Leave empty to fall back to _artSource's own rect.")]
    [SerializeField]
    private RectTransform _followRegion;

    [Tooltip("Magnification. 2.5 = the lens shows a region 1/2.5 the size, zoomed in 2.5x.")]
    [SerializeField]
    private float _zoomFactor = 2.5f;

    [Tooltip("Move the lens to follow the finger (offset so it isn't hidden under the touch).")]
    [SerializeField]
    private bool _followFinger = true;

    [Tooltip("Lens offset from the finger, in the lens parent's local units (e.g. up and away).")]
    [SerializeField]
    private Vector2 _followOffset = new(0f, 0f);

    [Tooltip("Keep the lens's own anchor/pivot point fully inside its clamp bounds instead of " +
             "letting it drag past an edge/corner as the finger approaches one. Bounds come from " +
             "_clampBounds if assigned, otherwise _followRegion's own rect.")]
    [SerializeField]
    private bool _clampToBounds = true;

    [Tooltip("Explicit rect to clamp the lens within. Leave empty to clamp to _followRegion's " +
             "own rect instead.")]
    [SerializeField]
    private RectTransform _clampBounds;

    [Tooltip("The lens object that is moved and shown/hidden. Assign the circular Mask/container " +
             "when the RawImage layers are its children; leave empty to use _zoomArt itself.")]
    [SerializeField]
    private RectTransform _lensRoot;

    [SerializeField] private bool _hideOnPointerUp = true;

    private void Awake()
    {
        if (_lensRoot == null && _zoomArt != null) _lensRoot = _zoomArt.rectTransform;
        if (_lensRoot != null) _lensRoot.gameObject.SetActive(false);
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (_lensRoot == null) return;

        if (_zoomArt != null && _artSource != null && _artSource.texture != null)
            _zoomArt.texture = _artSource.texture;

        if (_zoomBorder != null && _borderSource != null && _borderSource.sprite != null)
            _zoomBorder.texture = _borderSource.sprite.texture;

        _lensRoot.gameObject.SetActive(true);
        _lensRoot.SetAsLastSibling();
        UpdateLens(eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (_lensRoot != null && _lensRoot.gameObject.activeSelf) UpdateLens(eventData);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (_hideOnPointerUp && _lensRoot != null) _lensRoot.gameObject.SetActive(false);
    }

    private void UpdateLens(PointerEventData eventData)
    {
        if (_zoomArt != null && _artSource != null && _artSource.texture != null)
            ApplyRawImageLayer(_artSource, _zoomArt, eventData);

        if (_zoomBorder != null && _borderSource != null && _borderSource.sprite != null)
            ApplySpriteLayer(_borderSource, _zoomBorder, eventData);

        var followRegion = _followRegion != null ? _followRegion : _artSource != null ? _artSource.rectTransform : null;
        if (_followFinger && followRegion != null && _lensRoot.parent is RectTransform parent &&
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                parent, eventData.position, eventData.pressEventCamera, out var lensLocal))
        {
            var target = lensLocal + _followOffset;
            if (_clampToBounds)
            {
                var bounds = ClampBoundsInParentSpace(parent, followRegion);
                target = ClampToParentSpace(target, parent, bounds);
            }

            _lensRoot.anchoredPosition = target;
        }
    }

    // RawImage source (e.g. dynamic card art) — mirrors RawImagePressToZoom's math, computed
    // from source's own RectTransform/rect so it's correct regardless of how it relates to
    // _followRegion or the border layer's own rect.
    private void ApplyRawImageLayer(RawImage source, RawImage zoomView, PointerEventData eventData)
    {
        var sourceRect = source.rectTransform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                sourceRect, eventData.position, eventData.pressEventCamera, out var local))
            return;

        var rect = sourceRect.rect;
        var normalized = new Vector2(
            Mathf.Clamp01((local.x - rect.xMin) / rect.width),
            Mathf.Clamp01((local.y - rect.yMin) / rect.height));

        var uvMin = source.uvRect.min;
        var uvSize = source.uvRect.size;

        var contentSizeOnScreen = Vector2.Scale(rect.size, sourceRect.lossyScale);
        var lensTransform = zoomView.rectTransform;
        var lensSizeOnScreen = Vector2.Scale(lensTransform.rect.size, lensTransform.lossyScale);
        var window = new Vector2(
            Mathf.Min(uvSize.x, uvSize.x * lensSizeOnScreen.x / (_zoomFactor * contentSizeOnScreen.x)),
            Mathf.Min(uvSize.y, uvSize.y * lensSizeOnScreen.y / (_zoomFactor * contentSizeOnScreen.y)));
        var half = window * 0.5f;

        var center = uvMin + Vector2.Scale(normalized, uvSize);
        center.x = Mathf.Clamp(center.x, uvMin.x + half.x, uvMin.x + uvSize.x - half.x);
        center.y = Mathf.Clamp(center.y, uvMin.y + half.y, uvMin.y + uvSize.y - half.y);

        zoomView.uvRect = new Rect(center - half, window);
    }

    // Sprite/Image source (e.g. static atlased border) — mirrors AGame.Core.PressToZoom's
    // atlas-rect + Preserve Aspect handling, computed from source's own RectTransform/rect.
    private void ApplySpriteLayer(Image source, RawImage zoomView, PointerEventData eventData)
    {
        var sourceRect = source.rectTransform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                sourceRect, eventData.position, eventData.pressEventCamera, out var local))
            return;

        var sprite = source.sprite;
        var rect = sourceRect.rect;

        // The region of the source rect the sprite actually covers — same letterbox handling
        // as PressToZoom, for a border Image that has Preserve Aspect on.
        var contentMin = new Vector2(rect.xMin, rect.yMin);
        var contentSize = rect.size;
        if (source.preserveAspect)
        {
            var spriteAspect = sprite.rect.width / sprite.rect.height;
            var rectAspect = rect.width / rect.height;
            contentSize = spriteAspect > rectAspect
                ? new Vector2(rect.width, rect.width / spriteAspect)
                : new Vector2(rect.height * spriteAspect, rect.height);
            contentMin = rect.center - contentSize * 0.5f;
        }

        var normalized = new Vector2(
            Mathf.Clamp01((local.x - contentMin.x) / contentSize.x),
            Mathf.Clamp01((local.y - contentMin.y) / contentSize.y));

        var tex = sprite.texture;
        var tr = sprite.textureRect; // pixels
        var uvMin = new Vector2(tr.xMin / tex.width, tr.yMin / tex.height);
        var uvSize = new Vector2(tr.width / tex.width, tr.height / tex.height);

        var contentSizeOnScreen = Vector2.Scale(contentSize, sourceRect.lossyScale);
        var lensTransform = zoomView.rectTransform;
        var lensSizeOnScreen = Vector2.Scale(lensTransform.rect.size, lensTransform.lossyScale);
        var window = new Vector2(
            Mathf.Min(uvSize.x, uvSize.x * lensSizeOnScreen.x / (_zoomFactor * contentSizeOnScreen.x)),
            Mathf.Min(uvSize.y, uvSize.y * lensSizeOnScreen.y / (_zoomFactor * contentSizeOnScreen.y)));
        var half = window * 0.5f;

        var center = uvMin + Vector2.Scale(normalized, uvSize);
        center.x = Mathf.Clamp(center.x, uvMin.x + half.x, uvMin.x + uvSize.x - half.x);
        center.y = Mathf.Clamp(center.y, uvMin.y + half.y, uvMin.y + uvSize.y - half.y);

        zoomView.texture = tex;
        zoomView.uvRect = new Rect(center - half, window);
    }

    // The clamp region's rect, expressed in parent's local space — going through world space
    // rather than assuming a shared parent, since the lens commonly sits under a different
    // ancestor than followRegion/_clampBounds. Uses _clampBounds if assigned, otherwise falls
    // back to followRegion's own rect.
    private Rect ClampBoundsInParentSpace(RectTransform parent, RectTransform followRegion)
    {
        var boundsTransform = _clampBounds != null ? _clampBounds : followRegion;
        var r = boundsTransform.rect;
        var corner0 = parent.InverseTransformPoint(boundsTransform.TransformPoint(new Vector3(r.xMin, r.yMin, 0f)));
        var corner1 = parent.InverseTransformPoint(boundsTransform.TransformPoint(new Vector3(r.xMax, r.yMax, 0f)));

        return new Rect(
            Mathf.Min(corner0.x, corner1.x), Mathf.Min(corner0.y, corner1.y),
            Mathf.Abs(corner1.x - corner0.x), Mathf.Abs(corner1.y - corner0.y));
    }

    // Keeps _lensRoot's own anchor/pivot point (boundsRect is the INNER bound the pivot itself
    // must stay within, not an outer bound to inset the lens's size from) inside boundsRect
    // (parent-local space) instead of letting it drag past an edge/corner as the finger
    // approaches one.
    private Vector2 ClampToParentSpace(Vector2 anchoredPos, RectTransform parent, Rect boundsRect)
    {
        var parentRect = parent.rect;

        var anchorRef = new Vector2(
            Mathf.Lerp(parentRect.xMin, parentRect.xMax, (_lensRoot.anchorMin.x + _lensRoot.anchorMax.x) * 0.5f),
            Mathf.Lerp(parentRect.yMin, parentRect.yMax, (_lensRoot.anchorMin.y + _lensRoot.anchorMax.y) * 0.5f));

        float loX = boundsRect.xMin - anchorRef.x;
        float hiX = boundsRect.xMax - anchorRef.x;
        float loY = boundsRect.yMin - anchorRef.y;
        float hiY = boundsRect.yMax - anchorRef.y;

        if (loX > hiX) hiX = loX;
        if (loY > hiY) hiY = loY;

        return new Vector2(Mathf.Clamp(anchoredPos.x, loX, hiX), Mathf.Clamp(anchoredPos.y, loY, hiY));
    }
}

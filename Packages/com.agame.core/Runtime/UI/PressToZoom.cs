using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AGame.Core
{
    /// <summary>
    ///     Magnifying-glass preview for a UI Image. While pressed, a fixed-size lens
    ///     (<see cref="_zoomView" />, typically a circular <see cref="RawImage" />) shows a zoomed-in
    ///     region of the source image centred on the finger, and follows the finger as it drags.
    ///
    ///     Works by pointing the lens at the source sprite's texture and setting its
    ///     <see cref="RawImage.uvRect" /> to a small window around the touch — smaller window =
    ///     more magnification. Handles atlased sprites (samples only within the sprite's region).
    /// </summary>
    [RequireComponent(typeof(Image))]
    public class PressToZoom : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler
    {
        [Tooltip("Fixed-size lens (usually a circular RawImage). Its own size sets the lens size; " +
                 "this script only drives what it samples. Should start disabled.")]
        [SerializeField]
        private RawImage _zoomView;

        [Tooltip("Magnification. 2.5 = the lens shows a region 1/2.5 the size, zoomed in 2.5x.")]
        [SerializeField]
        private float _zoomFactor = 2.5f;

        [Tooltip("Move the lens to follow the finger (offset so it isn't hidden under the touch).")]
        [SerializeField]
        private bool _followFinger = true;

        [Tooltip("Lens offset from the finger, in the lens parent's local units (e.g. up and away).")]
        [SerializeField]
        private Vector2 _followOffset = new(0f, 0f);

        [Tooltip("The lens object that is moved and shown/hidden. Assign the circular Mask/container " +
                 "when the RawImage is its child; leave empty to use the RawImage itself.")]
        [SerializeField]
        private RectTransform _lensRoot;

        [SerializeField] private bool _hideOnPointerUp = true;

        private Image _image;
        private RectTransform _sourceRect;

        private void Awake()
        {
            _image = GetComponent<Image>();
            _sourceRect = _image.rectTransform;
            if (_zoomView != null)
            {
                // Move/toggle the mask container if given, otherwise the RawImage itself. The
                // RawImage stays put inside the lens; only its uvRect changes to pan the zoom.
                _lensRoot = _lensRoot != null ? _lensRoot : _zoomView.rectTransform;
                _lensRoot.gameObject.SetActive(false);
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (_zoomView == null || _image.sprite == null || _image.sprite.texture == null) return;

            _zoomView.texture = _image.sprite.texture;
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

        // Points the lens at the region of the source texture under the finger.
        private void UpdateLens(PointerEventData eventData)
        {
            // Where is the finger inside the source image, as 0..1?
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _sourceRect, eventData.position, eventData.pressEventCamera, out var local))
                return;

            var sprite = _image.sprite;
            var rect = _sourceRect.rect;

            // The region of the thumbnail rect the sprite actually covers. With Preserve Aspect on,
            // the sprite is fit-and-centred (letterboxed), so map the finger and size the zoom against
            // that region — using the full rect would offset the point and skew the scale on the
            // letterboxed axis. Without Preserve Aspect the sprite fills the rect, so contentRect = rect.
            var contentMin = new Vector2(rect.xMin, rect.yMin);
            var contentSize = rect.size;
            if (_image.preserveAspect)
            {
                var spriteAspect = sprite.rect.width / sprite.rect.height;
                var rectAspect = rect.width / rect.height;
                contentSize = spriteAspect > rectAspect
                    ? new Vector2(rect.width, rect.width / spriteAspect)   // fit width, bars top/bottom
                    : new Vector2(rect.height * spriteAspect, rect.height); // fit height, bars left/right
                contentMin = rect.center - contentSize * 0.5f;
            }

            var normalized = new Vector2(
                Mathf.Clamp01((local.x - contentMin.x) / contentSize.x),
                Mathf.Clamp01((local.y - contentMin.y) / contentSize.y));

            // Map into the sprite's sub-region of its texture, so atlased sprites sample correctly.
            var tex = sprite.texture;
            var tr = sprite.textureRect; // in pixels
            var uvMin = new Vector2(tr.xMin / tex.width, tr.yMin / tex.height);
            var uvSize = new Vector2(tr.width / tex.width, tr.height / tex.height);

            // Size the sampled window so BOTH axes magnify by exactly _zoomFactor relative to how
            // the sprite appears on screen. Using the lens and displayed-content rects (not the raw
            // texture) keeps scaling uniform regardless of texture/lens aspect — no stretching.
            var lensSize = _zoomView.rectTransform.rect.size;
            var window = new Vector2(
                Mathf.Min(uvSize.x, uvSize.x * lensSize.x / (_zoomFactor * contentSize.x)),
                Mathf.Min(uvSize.y, uvSize.y * lensSize.y / (_zoomFactor * contentSize.y)));
            var half = window * 0.5f;

            // Centre of the sampled window, clamped so it never bleeds outside the sprite's region.
            var center = uvMin + Vector2.Scale(normalized, uvSize);
            center.x = Mathf.Clamp(center.x, uvMin.x + half.x, uvMin.x + uvSize.x - half.x);
            center.y = Mathf.Clamp(center.y, uvMin.y + half.y, uvMin.y + uvSize.y - half.y);

            _zoomView.uvRect = new Rect(center - half, window);

            if (_followFinger && _lensRoot.parent is RectTransform parent &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    parent, eventData.position, eventData.pressEventCamera, out var lensLocal))
            {
                _lensRoot.anchoredPosition = lensLocal + _followOffset;
            }
        }
    }
}

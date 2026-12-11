using System;
using System.Collections;
using TMPro;
using UnityEngine;

/// <summary>
/// Auto-scrolls a single-line TMP text right-to-left within a masked viewport when the text is
/// too wide to fit; short text just sits flush at the viewport's left edge (middle-left) and is
/// treated as already finished. Play() drives _text's own anchor/pivot/size directly rather than
/// trusting however it's left set up in the Inspector — left anchor/pivot, resized to its real
/// preferredWidth, in both cases — so the scroll (when needed) tracks the text's actual
/// left/right edges. Expect a several-second lead-in before a long message's first character
/// clears the mask, since it starts fully off-screen to the right by design. Scrolling loops
/// until at least minLoopSeconds has elapsed — always finishing the in-progress pass rather than
/// cutting it off — then stops and fires OnFinished. OnPassCompleted fires after every single
/// pass (whether or not another pass follows) so callers that need to swap text mid-loop can wait
/// for a clean pass boundary instead of cutting one off. _viewport's width defines what "fits";
/// its GameObject should carry a RectMask2D (or Mask) to actually clip the overflow. _text must
/// have word wrap off and overflow mode "Overflow" so a long message renders as one unclipped
/// line whose true width comes from TMP's preferredWidth, and autosizing off so a long message
/// scrolls instead of shrinking to fit.
/// </summary>
public class MarqueeText : MonoBehaviour
{
    [SerializeField] private RectTransform _viewport;
    [SerializeField] private TextMeshProUGUI _text;
    [SerializeField] private float _speed = 150f; // pixels/sec

    public event Action OnFinished;
    public event Action OnPassCompleted;

    public bool IsScrolling { get; private set; }

    private Coroutine _routine;

    /// <summary>
    /// Sets the text and starts scrolling if it overflows the viewport. Returns true if
    /// scrolling was needed (OnFinished fires later, once looping is done); false if the text
    /// fit and was shown static (OnFinished does NOT fire for this case — there was no scroll to
    /// finish, so a caller driving auto-hide off OnFinished should fall back to its own timer).
    /// </summary>
    public bool Play(string message, float minLoopSeconds)
    {
        Stop();

        var textRect = _text.rectTransform;

        _text.text = message ?? string.Empty;
        _text.ForceMeshUpdate();

        float textWidth = _text.preferredWidth;
        float viewportWidth = _viewport.rect.width;

        // Left-pivot and resize to the text's real width either way, regardless of how _text's
        // RectTransform was left set up in the Inspector — a fitting message just sits flush at
        // the viewport's left edge (anchoredPosition 0) instead of centering.
        textRect.anchorMin = textRect.anchorMax = textRect.pivot = new Vector2(0f, 0.5f);
        textRect.sizeDelta = new Vector2(textWidth, textRect.sizeDelta.y);

        if (textWidth <= viewportWidth)
        {
            textRect.anchoredPosition = new Vector2(0, textRect.anchoredPosition.y);
            return false;
        }

        IsScrolling = true;
        _routine = StartCoroutine(LoopRoutine(textWidth, viewportWidth, minLoopSeconds));
        return true;
    }

    public void Stop()
    {
        IsScrolling = false;
        if (_routine == null) return;
        StopCoroutine(_routine);
        _routine = null;
    }

    private IEnumerator LoopRoutine(float textWidth, float viewportWidth, float minLoopSeconds)
    {
        var rt = _text.rectTransform;
        float startX = viewportWidth;   // text's left edge starts at the viewport's right edge
        float endX = -textWidth;        // text's left edge ends past the viewport's left edge
        float passDuration = (startX - endX) / _speed;

        float elapsed = 0f;
        do
        {
            float t = 0f;
            while (t < passDuration)
            {
                t += Time.deltaTime;
                rt.anchoredPosition = new Vector2(Mathf.Lerp(startX, endX, t / passDuration), rt.anchoredPosition.y);
                yield return null;
            }
            elapsed += passDuration;
            OnPassCompleted?.Invoke();
        } while (elapsed < minLoopSeconds);

        IsScrolling = false;
        _routine = null;
        OnFinished?.Invoke();
    }

    private void OnDisable() => Stop();
}

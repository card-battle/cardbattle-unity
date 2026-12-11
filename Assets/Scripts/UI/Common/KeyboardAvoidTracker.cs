using UnityEngine;

/// <summary>
/// Shared "how tall is the on-screen mobile keyboard right now, in this canvas's units" tracker —
/// pulled out of ChatPopup (the first place this was solved) so other keyboard-avoidance UI (e.g.
/// PopupProfile's name-edit field) doesn't reimplement it from scratch and miss the platform
/// quirks ChatPopup already had to work around. Owns only the per-instance state a caller's
/// Update() needs across frames (last known height, hidden-since timestamp, SmoothDamp velocity)
/// — callers still own their own MonoBehaviour lifecycle (Awake/Update/Hide) and Canvas/rest-
/// position caching, since those vary per screen.
/// </summary>
public class KeyboardAvoidTracker
{
    private readonly float _fallbackKeyboardHeightFraction;
    private readonly float _keyboardHiddenGracePeriod;

    private float _lastKeyboardHeight;
    private float _keyboardHiddenSince = -1f;
    private Vector2 _velocity;

    public KeyboardAvoidTracker(float fallbackKeyboardHeightFraction = 0.4f, float keyboardHiddenGracePeriod = 0.3f)
    {
        _fallbackKeyboardHeightFraction = fallbackKeyboardHeightFraction;
        _keyboardHiddenGracePeriod = keyboardHiddenGracePeriod;
    }

    /// <summary>
    /// TouchScreenKeyboard.area reports a zero Rect on Android API &lt; 30 even while the keyboard
    /// is visible (see ProjectSettings AndroidMinSdkVersion) — falls back to
    /// fallbackKeyboardHeightFraction * Screen.height on those devices instead of not moving at
    /// all. Holds the last known height for keyboardHiddenGracePeriod seconds after the keyboard
    /// reports hidden, since a Send/Save button tap deselects the input (and closes the keyboard)
    /// on pointer-down, before that same tap's pointer-up/click fires — retracting immediately
    /// would slide the button out from under the finger mid-tap. Only area.height is used (never
    /// its position), so the platform difference in the rect's axis origin (top-left on Android,
    /// bottom-left on iOS) never matters here — on-screen keyboards are always docked to the
    /// bottom of the screen, so "keyboard height" and "how much of the screen's bottom edge it
    /// covers" are the same number regardless of that axis-origin quirk.
    /// </summary>
    public float GetKeyboardHeightInCanvasUnits(float canvasScaleFactor)
    {
        if (TouchScreenKeyboard.visible)
        {
            _keyboardHiddenSince = -1f;

            float heightPx = TouchScreenKeyboard.area.height;
            if (heightPx <= 0f) heightPx = Screen.height * _fallbackKeyboardHeightFraction;

            _lastKeyboardHeight = heightPx / canvasScaleFactor;
            return _lastKeyboardHeight;
        }

        if (_keyboardHiddenSince < 0f) _keyboardHiddenSince = Time.unscaledTime;
        bool withinGracePeriod = Time.unscaledTime - _keyboardHiddenSince < _keyboardHiddenGracePeriod;
        return withinGracePeriod ? _lastKeyboardHeight : 0f;
    }

    /// <summary>SmoothDamps toward target using this tracker's own velocity state — callers just
    /// assign the returned value to their RectTransform's anchoredPosition each frame.</summary>
    public Vector2 SmoothTo(Vector2 current, Vector2 target, float smoothTime) =>
        Vector2.SmoothDamp(current, target, ref _velocity, smoothTime);

    /// <summary>Clears tracked state — call when the avoiding panel closes/hides so a future
    /// re-show starts fresh instead of resuming a stale hidden-since timestamp or SmoothDamp
    /// velocity left over from the previous session.</summary>
    public void Reset()
    {
        _lastKeyboardHeight = 0f;
        _keyboardHiddenSince = -1f;
        _velocity = Vector2.zero;
    }
}

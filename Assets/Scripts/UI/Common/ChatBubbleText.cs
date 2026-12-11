using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>Only affects SetTextTyped's gradual reveal (SetText's instant reveal always uses _autoHideDelay as-is) — picks which of _secondsPerCharacter/_autoHideDelay stays fixed while the other is solved for so a message's total on-screen time (reveal + hold) never exceeds _totalUptimeBudget.</summary>
public enum TypewriterPacing
{
    /// <summary>_secondsPerCharacter stays fixed (typing speed feels the same for every message); _autoHideDelay shrinks as the message gets longer instead, floored at _minAutoHideDelay.</summary>
    FixedCharacterSpeed,

    /// <summary>_autoHideDelay stays fixed (every message holds the same read time after typing); _secondsPerCharacter shrinks as the message gets longer instead, floored at _minSecondsPerCharacter.</summary>
    FixedHoldTime
}

/// <summary>
/// Chat bubble text that shrinks to fit short messages and wraps to a new line once it
/// hits _maxWidth, unlike MascotChat's TextChat (pinned to a fixed 725 width via its
/// LayoutElement's higher layoutPriority). GetPreferredValues(text, _maxWidth, 0f).x
/// already returns the wrapped-at-_maxWidth width, so no extra clamping math is needed —
/// see CardDetailUI.ResizeRowToFitText for the same technique used for row height.
///
/// Requires: word wrap enabled on _text, and a ContentSizeFitter (Horizontal = Preferred
/// Size) alongside _layoutElement on the same GameObject, with _layoutElement's
/// Layout Priority set above 0 — otherwise LayoutUtility takes the max of _text's own
/// (unwrapped, uncapped) preferred width and ours, defeating the cap for long messages.
/// </summary>
public class ChatBubbleText : MonoBehaviour
{
    [SerializeField] private GameObject _bubble;
    [SerializeField] private TextMeshProUGUI _text;
    [SerializeField] private LayoutElement _layoutElement;
    [SerializeField] private float _maxWidth = 725f;
    [SerializeField] private bool _enableAutoHide = true;
    [SerializeField] private float _autoHideDelay = 1f;
    [SerializeField] private float _secondsPerCharacter = 0.02f;

    [Header("SetTextTyped Total Uptime Cap")]
    [SerializeField] private TypewriterPacing _typewriterPacing = TypewriterPacing.FixedCharacterSpeed;
    [Tooltip("Reveal + hold combined never exceeds this, for SetTextTyped messages only.")]
    [SerializeField] private float _totalUptimeBudget = 3f;
    [SerializeField] private float _minAutoHideDelay = 0.5f;
    [SerializeField] private float _minSecondsPerCharacter = 0.008f;

    private CancellationTokenSource _autoHideCts;
    private CancellationTokenSource _typewriterCts;

    /// <summary>Fired once the bubble actually hides — after a SetText/SetTextTyped reveal finishes and its auto-hide delay elapses — not raised if a newer SetText/SetTextTyped call cancels this run first, or if _enableAutoHide is off (the bubble never auto-hides, so this never fires). See MascotChatUI, the only listener, which uses it to know when to stop the mascot's "talk" loop — kept going for as long as the bubble is actually up, not just while it's typing.</summary>
    public event Action OnHidden;

    public void Awake()
    {
        if (_bubble != null) _bubble.SetActive(false);
    }

    public void SetText(string text)
    {
        _typewriterCts?.Cancel();
        _autoHideCts?.Cancel();

        if (string.IsNullOrEmpty(text))
        {
            HideNow();
            return;
        }

        if (_bubble != null) _bubble.SetActive(true);
        _text.text = text;
        _text.maxVisibleCharacters = int.MaxValue;
        _layoutElement.preferredWidth = _text.GetPreferredValues(text, _maxWidth, 0f).x;
        StartAutoHide(_autoHideDelay);
    }

    /// <summary>
    /// Same as SetText, but reveals text one character at a time (like the mascot "talking")
    /// instead of all at once, at _secondsPerCharacter per character — see MascotChatUI, the only
    /// caller that wants this; other ChatBubbleText users (ChatElementUI's chat history,
    /// GameSceneUI's player chat) keep using SetText for an instant reveal. Deliberately assigns
    /// _text.text to just the visible prefix each step (not the full string masked via
    /// maxVisibleCharacters) — the earlier maxVisibleCharacters version left the full (long)
    /// string assigned while shrinking _layoutElement.preferredWidth to the visible prefix's
    /// width, forcing TMP to word-wrap the entire remaining text into a rect only wide enough for
    /// a couple of characters, which spiked the preferred height early in the reveal and collapsed
    /// it back down as the width caught up. Setting _text.text to only what's actually shown keeps
    /// width and height both computed off the same content, so neither jumps around. autoHideDelay
    /// only starts counting once the reveal finishes, not from this call, so longer lines aren't
    /// cut off mid-type.
    /// </summary>
    public void SetTextTyped(string text)
    {
        _typewriterCts?.Cancel();
        _autoHideCts?.Cancel();

        if (string.IsNullOrEmpty(text))
        {
            HideNow();
            return;
        }

        if (_bubble != null) _bubble.SetActive(true);

        ResolvePacing(text.Length, out float charDelay, out float holdDelay);

        _typewriterCts = new CancellationTokenSource();
        RunTypewriter(text, charDelay, holdDelay, _typewriterCts.Token).Forget();
    }

    /// <summary>
    /// Solves whichever of charDelay/holdDelay _typewriterPacing leaves floating, so
    /// (text.Length + 1) * charDelay + holdDelay never exceeds _totalUptimeBudget — see
    /// TypewriterPacing's own doc comment for which field stays fixed per mode.
    /// </summary>
    private void ResolvePacing(int textLength, out float charDelay, out float holdDelay)
    {
        int revealSteps = textLength + 1;

        switch (_typewriterPacing)
        {
            case TypewriterPacing.FixedHoldTime:
                charDelay = Mathf.Max(_minSecondsPerCharacter, (_totalUptimeBudget - _autoHideDelay) / revealSteps);
                holdDelay = _autoHideDelay;
                break;
            case TypewriterPacing.FixedCharacterSpeed:
            default:
                charDelay = _secondsPerCharacter;
                holdDelay = Mathf.Max(_minAutoHideDelay, _totalUptimeBudget - revealSteps * _secondsPerCharacter);
                break;
        }
    }

    private async UniTaskVoid RunTypewriter(string text, float charDelay, float holdDelay, CancellationToken token)
    {
        for (int visible = 0; visible <= text.Length; visible++)
        {
            string shown = text.Substring(0, visible);
            _text.text = shown;
            _layoutElement.preferredWidth = _text.GetPreferredValues(shown, _maxWidth, 0f).x;
            await UniTask.Delay(System.TimeSpan.FromSeconds(charDelay), cancellationToken: token);
        }

        StartAutoHide(holdDelay);
    }

    private void StartAutoHide(float delay)
    {
        if (!_enableAutoHide) return;

        _autoHideCts = new CancellationTokenSource();
        AutoHideAfterDelay(delay, _autoHideCts.Token).Forget();
    }

    private async UniTaskVoid AutoHideAfterDelay(float delay, CancellationToken token)
    {
        await UniTask.Delay(System.TimeSpan.FromSeconds(delay), cancellationToken: token);
        if (_bubble != null) _bubble.SetActive(false);
        OnHidden?.Invoke();
    }

    /// <summary>Hides the bubble immediately — for an empty SetText/SetTextTyped, which has
    /// already cancelled whatever auto-hide was pending, so without this a bubble that was up
    /// would stay up forever. Fires OnHidden only if the bubble was actually showing.</summary>
    private void HideNow()
    {
        if (_bubble == null || !_bubble.activeSelf) return;
        _bubble.SetActive(false);
        OnHidden?.Invoke();
    }

    /// <summary>Also hides the bubble (without firing OnHidden — listeners are tearing down
    /// alongside this) since the auto-hide that would have hidden it is being cancelled here;
    /// otherwise re-enabling this object would bring back a stale bubble that never hides.</summary>
    private void OnDisable()
    {
        _typewriterCts?.Cancel();
        _autoHideCts?.Cancel();
        if (_bubble != null) _bubble.SetActive(false);
    }
}
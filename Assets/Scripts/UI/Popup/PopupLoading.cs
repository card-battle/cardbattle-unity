using DG.Tweening;
using TMPro;
using UnityEngine;

public class PopupLoading : MonoBehaviour
{
    // Safety-net budget applied to every overlay: whatever raised it, it auto-hides after this
    // long so a caller that never reaches its own Hide() (e.g. a fire-and-forget socket emit
    // whose response never lands) can't block the screen forever. Sized for the ordinary case —
    // a REST call or one socket request/response round trip — not for a wait on an external
    // event; those pass ExtendedMaxShowSeconds instead.
    public const float DefaultMaxShowSeconds = 30f;

    // For overlays that sit across something this client doesn't control the pace of: an
    // on-chain claim's wallet round trip, an EOS commit confirmation, a seat/game confirmation
    // push, or a match-start push that waits on another player. These routinely outrun
    // DefaultMaxShowSeconds without anything actually being wrong, so auto-hiding them at 30s
    // would dismiss a live operation rather than clear a stuck one.
    public const float ExtendedMaxShowSeconds = 60f;

    // The two mutually-exclusive presentations: _groupText is the message + spinner Show() uses,
    // _groupLogo the logo animation ShowLogo() uses. Null-guarded at every use so a prefab that
    // forgets to wire one degrades to an overlay missing that part, rather than throwing on the
    // first line and leaving every ShowLoading call in the app silently doing nothing — which is
    // exactly what an unwired _groupText did before these references were hooked up.
    [SerializeField] private GameObject _groupText;
    [SerializeField] private GameObject _groupLogo;
    [SerializeField] private Transform _logo;
    [SerializeField] private TMP_Text messageText;

    // Time.realtimeSinceStartup the auto-hide should fire at; negative = no timer running.
    // Tracked manually (instead of Invoke) so OnApplicationPause can freeze/resume it — Invoke
    // gives no way to read back how much delay is left.
    private float _autoHideAt = -1f;
    private float _remainingOnPause = -1f;

    private void Awake()
    {
        // gameObject.SetActive(false);
    }

    private void Update()
    {
        // _remainingOnPause >= 0 means OnApplicationPause(true) banked the budget and the matching
        // resume hasn't re-armed _autoHideAt yet, so the deadline below is stale — it sits in the
        // past by however long the app was backgrounded, since realtimeSinceStartup keeps climbing
        // while Update() doesn't run. Acting on it would dismiss the overlay the instant the user
        // returns from the wallet, and Hide() clears _remainingOnPause too, so the resume's re-arm
        // would then early-return and never recover. Bailing here makes this independent of
        // whether Update() or OnApplicationPause(false) runs first on the resume frame.
        if (_remainingOnPause >= 0f) return;
        if (_autoHideAt < 0f || Time.realtimeSinceStartup < _autoHideAt) return;
        Hide();
    }

    /// <summary>message null (the default) shows Common's localized "LOADING" text — a C# default
    /// parameter can't be a localized lookup, so null stands in for it.</summary>
    public void Show(string message = null, float maxShowSeconds = DefaultMaxShowSeconds)
    {
        if (_groupText != null) _groupText.SetActive(true);
        if (_groupLogo != null) _groupLogo.SetActive(false);
        if (messageText != null)
            messageText.text = message ?? LanguageManager.Localized(LanguageManager.StringTableId.Common, "LOADING", "Loading...");
        gameObject.SetActive(true);
        _remainingOnPause = -1f;
        _autoHideAt = Time.realtimeSinceStartup + maxShowSeconds;
    }

    public void ShowLogo(float maxShowSeconds = DefaultMaxShowSeconds)
    {
        if (_groupText != null) _groupText.SetActive(false);
        if (_groupLogo != null) _groupLogo.SetActive(true);
        if (_logo != null)
        {
            ResetLogo();
            // Gentle pulse stands in for the old Spine idle loop; SetLink stops it if the popup is destroyed.
            _logo.DOScale(1.05f, 0.667f).SetEase(Ease.InOutSine).SetLoops(-1, LoopType.Yoyo).SetLink(gameObject);
        }
        gameObject.SetActive(true);
        _remainingOnPause = -1f;
        _autoHideAt = Time.realtimeSinceStartup + maxShowSeconds;
    }

    public void Hide()
    {
        _autoHideAt = -1f;
        _remainingOnPause = -1f;
        if (_logo != null) ResetLogo();
        gameObject.SetActive(false);
    }

    private void ResetLogo()
    {
        _logo.DOKill();
        _logo.localScale = Vector3.one;
    }

    // Freezes the remaining budget while backgrounded (e.g. off signing in a wallet app) so that
    // time doesn't count against the timeout at all, and resumes it on foreground. This is why
    // ExtendedMaxShowSeconds doesn't need to cover a wallet's full round trip (PhantomDeepLink
    // allows 120s, MWA 30s + 90s): the wallet's own stall — Phantom's Android app can sit 40-90s
    // on its priority-fee lookup, see CollectorClient.ComputeUnitPriceMicroLamports — runs while
    // this app is paused, so only the foreground slices either side of the handoff draw down.
    private void OnApplicationPause(bool pauseStatus)
    {
        if (_autoHideAt < 0f) return;

        if (pauseStatus)
        {
            _remainingOnPause = _autoHideAt - Time.realtimeSinceStartup;
        }
        else if (_remainingOnPause >= 0f)
        {
            _autoHideAt = Time.realtimeSinceStartup + _remainingOnPause;
            _remainingOnPause = -1f;
        }
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    // WebGL's counterpart to the above: the WebGL player reports leaving/returning through
    // OnApplicationFocus, not OnApplicationPause, and with Run In Background off it stops calling
    // Update the moment the page loses focus (the Phantom extension popup, another tab, a mobile
    // browser handing off to the wallet app) — while realtimeSinceStartup keeps counting. Without
    // this, nothing banks the budget, so a long enough wallet stall leaves the deadline in the
    // past and the overlay vanishes on the first frame back, mid-operation. Forwarding keeps one
    // implementation; if a WebGL runtime also fires OnApplicationPause alongside, the second call
    // is harmless (a re-bank a moment later, or a resume that finds nothing banked and no-ops).
    // Gated to WebGL player builds so Android/iOS/Editor keep exactly their existing behavior.
    private void OnApplicationFocus(bool hasFocus) => OnApplicationPause(!hasFocus);
#endif

    public bool IsShowing => gameObject.activeSelf;
}
using System;
using System.Threading;
using AGame.Core;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using UnityEngine;

/// <summary>
/// Countdown popup shown before wave 1 (game:state's "countdown" push) — GameSceneUI calls
/// Show(secondsRemaining) and this ticks itself down to 0 locally, showing the Start graphic for
/// a beat, then deactivating itself. The whole sequence (every number's hold plus Start's own
/// pop+hold) is squeezed to fit inside exactly secondsRemaining — see RunCountdown's own doc
/// comment — rather than Start adding time on top of it. Ticks locally because the server only
/// ever sends the one push carrying the starting value, not a per-second stream (see
/// Docs/unity-socket-connection.md). Same cancel-then-restart CancellationTokenSource idiom as
/// ChatBubbleText's auto-hide timer — a fresh Show() cancels whatever tick loop is in flight.
/// </summary>
public class CountdownPopup : MonoBehaviour
{
    /// <summary>Sanity clamp against a malformed secondsRemaining — this countdown is only ever a few seconds long, and _numberImages only has faces for 1-3.</summary>
    private const int MinSeconds = 1;

    private const int MaxSeconds = 3;

    private const float PopScale = 1.5f;
    private const float PopUpDuration = 0.12f;
    private const float PopDownDuration = 0.18f;

    /// <summary>How long the Start graphic stays up once the 3-2-1 tick reaches 0, before this popup hides itself.</summary>
    private const float StartDisplaySeconds = 1f;

    /// <summary>Index n-1 = the GameObject shown for number n (wired to T1/T2/T3 in the prefab).</summary>
    [SerializeField] private GameObject[] _numberImages;

    [SerializeField] private GameObject _startImage;

    private CancellationTokenSource _cts;
    private Tween _popTween;

    /// <summary>Fires once RunCountdown finishes (Start graphic shown then hidden) — lets GameSceneUI fire the "game_start" mascot line right as the match actually begins, instead of guessing a delay of its own. Doesn't fire if the countdown is cancelled (e.g. this popup disabled mid-countdown), since RunCountdown never reaches the end in that case.</summary>
    public event Action OnCountdownComplete;

    // Never reset back to false — deliberately a once-per-match latch, not a re-entrancy guard.
    // GameSceneUI.HandleGameStateEvent calls Show() from two independent switch cases that
    // aren't otherwise mutually exclusive: the "state" case (resuming mid-countdown off
    // _pendingTable.StartsAt) and the "countdown" case (game:state's own one-time push
    // before wave 1, per Docs/unity-socket-connection.md). Whichever fires first for a given
    // match should win; this is what makes the other one a no-op instead of restarting the
    // countdown a second time for the same match. Safe to never reset because this popup is
    // torn down and recreated fresh with every new match (GameScene reloads per match).
    private bool isShown = false;

    public void Show(int secondsRemaining)
    {
        if (isShown) return;
        isShown = true;
        int seconds = Math.Clamp(secondsRemaining, MinSeconds, MaxSeconds);
        GameLog.Log($"[CountdownPopup] server secondsRemaining={secondsRemaining}, resolved={seconds}");

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        RunCountdown(seconds, _cts.Token).Forget();
    }

    /// <summary>
    /// Ticks secondsRemaining down to 0, then shows Start — always totalling exactly
    /// secondsRemaining. Each number's hold time is shrunk to (secondsRemaining - startFootprint)
    /// / secondsRemaining, where startFootprint is Start's own pop+hold duration, so the numbers
    /// plus Start together fit inside the budget instead of Start adding 1.3s on top of it. When
    /// secondsRemaining is too short to fit even Start's own footprint (secondsRemaining &lt;=
    /// startFootprint), the numbers are skipped entirely — only Start shows, with its own hold
    /// shrunk to (secondsRemaining - pop time) instead of the usual fixed StartDisplaySeconds, so
    /// the total still lands on exactly secondsRemaining rather than overshooting it.
    /// </summary>
    private async UniTaskVoid RunCountdown(int secondsRemaining, CancellationToken token)
    {
        gameObject.SetActive(true);
        SetActiveNumber(0);
        if (_startImage != null) _startImage.SetActive(false);
        PlayTickSound();

        float startPopSeconds = PopUpDuration + PopDownDuration;
        float startFootprint = startPopSeconds + StartDisplaySeconds;
        bool skipNumbers = secondsRemaining <= startFootprint;

        if (!skipNumbers)
        {
            float tickHoldSeconds = (secondsRemaining - startFootprint) / secondsRemaining;

            for (int remaining = secondsRemaining; remaining > 0; remaining--)
            {
                SetActiveNumber(remaining);
                // Pop plays inside the same tick hold as the delay below, so the number only
                // switches once both the up-then-down animation and the hold have fully elapsed.
                await UniTask.WhenAll(PlayPop(_numberImages[remaining - 1].transform, token),
                    UniTask.Delay(TimeSpan.FromSeconds(tickHoldSeconds), cancellationToken: token));
            }

            SetActiveNumber(0);
        }

        if (_startImage != null)
        {
            _startImage.SetActive(true);
            await PlayPop(_startImage.transform, token);

            float startHoldSeconds = skipNumbers ? Mathf.Max(secondsRemaining - startPopSeconds, 0f) : StartDisplaySeconds;
            await UniTask.Delay(TimeSpan.FromSeconds(startHoldSeconds), cancellationToken: token);
            _startImage.SetActive(false);
        }

        gameObject.SetActive(false);
        OnCountdownComplete?.Invoke();
    }

    /// <summary>Plays the countdown tick SFX once, when the popup first appears — not per-number, since the clip is long enough that layering it via PlayOneShot on every tick made it overlap itself.</summary>
    private void PlayTickSound()
    {
        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.countdown_tick);
    }

    /// <summary>Activates _numberImages[number - 1] and deactivates the other two; number == 0 (or out of range) just hides all three, e.g. once the tick reaches 0 and the Start graphic takes over.</summary>
    private void SetActiveNumber(int number)
    {
        if (_numberImages == null) return;

        for (int i = 0; i < _numberImages.Length; i++)
        {
            if (_numberImages[i] != null) _numberImages[i].SetActive(i == number - 1);
        }
    }

    /// <summary>Scales target up then back down to 1 (in that order) via DOTween, resolving once the down leg finishes so RunCountdown's loop only swaps in the next number (or hides the Start graphic) after the pop is done, not mid-animation.</summary>
    private async UniTask PlayPop(Transform target, CancellationToken token)
    {
        target.localScale = Vector3.one;

        _popTween?.Kill();
        _popTween = DOTween.Sequence()
            .Append(target.DOScale(PopScale, PopUpDuration).SetEase(Ease.OutQuad))
            .Append(target.DOScale(Vector3.one, PopDownDuration).SetEase(Ease.InQuad));

        await UniTask.WaitUntil(() => _popTween == null || !_popTween.IsActive(), cancellationToken: token);
    }

    private void OnDisable()
    {
        _cts?.Cancel();
        _popTween?.Kill();
    }
}
using System;
using System.Collections.Generic;
using AGame.Core;
using DG.Tweening;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.Events;

public enum SpinePlayMode
{
    Loop,
    Once,
    Transition
}

/// <summary>
/// Thin wrapper around a Spine.Unity.SkeletonAnimation's AnimationState covering the three
/// playback shapes used across the game's Spine assets (badges/icons/mascot): an indefinite
/// PlayLoop, a single PlayOnce with a completion callback, and a PlayTransition that plays a
/// once-off clip then queues a follow-up clip, crossfading with whatever mix duration the
/// SkeletonDataAsset (or the mixDuration override) specifies. Requires the split 4.3 SkeletonAnimation
/// component — pair it with a SkeletonRenderer (world-space) or SkeletonGraphic (UI) on the same object.
///
/// The fields below let a designer configure and trigger playback entirely from the Inspector
/// (Play On Enable + Play, or the "Play" context menu item while in Play Mode) with no script
/// calling into this component; PlayLoop/PlayOnce/PlayTransition remain available for scripts that
/// need to drive playback dynamically instead.
/// </summary>
[RequireComponent(typeof(SkeletonAnimation))]
public class SpineAnimationPlayer : MonoBehaviour
{
    [SerializeField] private SkeletonAnimation _skeletonAnimation;
    [SerializeField] private int _trackIndex = 0;

    [Header("Inspector Playback")]
    [SerializeField] private bool _playOnEnable = false;
    [SerializeField] private SpinePlayMode _playMode = SpinePlayMode.Loop;
    [SerializeField] [SpineAnimation] private string _animationName;
    [Tooltip("Transition mode only: the clip queued to follow _animationName.")]
    [SerializeField] [SpineAnimation] private string _nextAnimationName;
    [Tooltip("Transition mode only: whether _nextAnimationName loops once it takes over.")]
    [SerializeField] private bool _loopNext = true;
    [Tooltip("Overrides the mix duration configured on the SkeletonDataAsset. Leave at -1 to use it as-is.")]
    [SerializeField] private float _mixDuration = -1f;

    [Tooltip("Once mode: fires when _animationName finishes. Transition mode: fires when _animationName finishes and _nextAnimationName takes over. Not used in Loop mode.")]
    [SerializeField] private UnityEvent _onComplete;
    [Tooltip("Once/Transition mode only: clears this track back to no animation right after _onComplete fires. Not used in Loop mode.")]
    [SerializeField] private bool _clearTrackOnComplete = false;

    [Tooltip("Per-clip Transform localPosition offsets, looked up every frame against whatever clip is actually current on _trackIndex — that clip's offset is added on top of the position this had before any offset was ever applied; a clip with no matching entry (or offset {0,0}) reverts back to that same unoffset position. For a clip whose own authored position doesn't line up with whatever plays around it (e.g. \"attack\"'s rest position sitting somewhere other than \"idle\"'s), without touching the Spine asset. While this list is non-empty, localPosition is overwritten every frame from the position captured on first enable — anything else moving this Transform (tweens, layout groups, a later re-layout) gets undone; disable this component first if something else needs to move it.")]
    [SerializeField] private List<ClipPositionOffset> _clipPositionOffsets = new List<ClipPositionOffset>();

    [Serializable]
    private class ClipPositionOffset
    {
        [SpineAnimation] public string animationName;
        public Vector2 offset;
    }

    private Vector3 _basePosition;
    private bool _basePositionCaptured;

    private void Awake()
    {
        if (_skeletonAnimation == null) _skeletonAnimation = GetComponent<SkeletonAnimation>();
        if (_skeletonAnimation == null) GameLog.LogWarning("[SpineAnimationPlayer] No SkeletonAnimation assigned/found — playback calls will be ignored.");
    }

    private void OnEnable()
    {
        if (!_basePositionCaptured)
        {
            _basePosition = transform.localPosition;
            _basePositionCaptured = true;
        }

        if (_clipPositionOffsets.Count > 0 && _skeletonAnimation != null)
        {
            _skeletonAnimation.UpdateComplete += HandleUpdateComplete;
        }

        if (_playOnEnable) Play();
    }

    private void OnDisable()
    {
        if (_skeletonAnimation != null) _skeletonAnimation.UpdateComplete -= HandleUpdateComplete;
    }

    /// <summary>
    /// ISkeletonAnimation.UpdateComplete — fires from inside ApplyAnimation, right after that
    /// frame's track advancement (UpdateAnimationStatus, which is what actually turns "attack" into
    /// "idle" once its duration elapses) and mesh generation are done. Deliberately not polled from
    /// a plain Update()/LateUpdate() here: this component's own Update() and SkeletonAnimationBase's
    /// Update() are two independent MonoBehaviour callbacks on the same GameObject with no
    /// guaranteed order, so polling GetTrack from Update() could run before SkeletonAnimationBase's
    /// own Update() had advanced the track that frame — reading one frame stale and visibly flicking
    /// to the wrong offset for a frame every time the clip switches. Subscribing to UpdateComplete
    /// sidesteps that race entirely, since it only fires once SkeletonAnimationBase has already
    /// finished advancing/applying for the frame, however its own _updateTiming is configured.
    ///
    /// GetTrack(_trackIndex) flips to the incoming clip the instant a crossfade *starts* (i.e. the
    /// moment the outgoing clip's duration elapses), not once it visually finishes — Spine still
    /// blends bone poses between TrackEntry.MixingFrom (the outgoing clip) and the current entry
    /// over MixTime/MixDuration seconds. Snapping straight to the incoming clip's offset at that
    /// instant desyncs position from the still-mostly-outgoing-clip pose for the whole mix window
    /// (e.g. "attack"'s art still on screen while position already sits at "idle"'s spot). So while
    /// MixingFrom is set, this lerps between the outgoing and incoming clips' offsets by
    /// MixTime/MixDuration — the same blend weight Spine itself is using for the pose — instead of
    /// jumping straight to the incoming clip's offset.
    /// </summary>
    private void HandleUpdateComplete(ISkeletonRenderer skeletonRenderer)
    {
        TrackEntry current = _skeletonAnimation.AnimationState.GetTrack(_trackIndex);
        Vector2 offset = Vector2.zero;

        if (current != null)
        {
            offset = FindOffset(current.Animation?.Name);
            TrackEntry mixingFrom = current.MixingFrom;
            if (mixingFrom != null && current.MixDuration > 0f)
            {
                Vector2 fromOffset = FindOffset(mixingFrom.Animation?.Name);
                float t = Mathf.Clamp01(current.MixTime / current.MixDuration);
                offset = Vector2.Lerp(fromOffset, offset, t);
            }
        }

        transform.localPosition = _basePosition + (Vector3)offset;
    }

    /// <summary>Plays the Inspector-configured _playMode/_animationName(s) — the Inspector-driven equivalent of calling PlayLoop/PlayOnce/PlayTransition directly.</summary>
    [ContextMenu("Play")]
    public void Play()
    {
        switch (_playMode)
        {
            case SpinePlayMode.Loop:
                PlayLoop(_animationName, _mixDuration);
                break;
            case SpinePlayMode.Once:
                PlayOnce(_animationName, mixDuration: _mixDuration);
                break;
            case SpinePlayMode.Transition:
                PlayTransition(_animationName, _nextAnimationName, _loopNext, nextMixDuration: _mixDuration);
                break;
        }
    }

    /// <summary>
    /// Transition mode only: skips _animationName entirely and starts _nextAnimationName right
    /// away, then fires _onComplete/_clearTrackOnComplete immediately (same callbacks Play() would
    /// have fired when the transition clip ended, just without the wait) — for a one-time entrance
    /// animation a returning player has already seen, where the follow-up loop is the real resting
    /// state and whatever _onComplete kicks off shouldn't be held up for it. Falls back to Play()
    /// in Loop/Once mode, where there's no transition clip to skip in the first place.
    /// </summary>
    [ContextMenu("Play Skipping Transition")]
    public void PlaySkipTransition()
    {
        if (_playMode != SpinePlayMode.Transition)
        {
            Play();
            return;
        }

        if (_skeletonAnimation == null) return;
        TrackEntry entry = _skeletonAnimation.AnimationState.SetAnimation(_trackIndex, _nextAnimationName, _loopNext);
        if (_mixDuration >= 0f) entry.SetMixDuration(_mixDuration, 0f);
        ApplyImmediately();
        HandleComplete(null);
    }

    /// <summary>
    /// Fires _onComplete and, if checked, ClearTrack — always, for every PlayOnce/PlayTransition
    /// completion regardless of whether it was triggered via Play() or called directly from script.
    /// </summary>
    private void HandleComplete(Action extraCallback)
    {
        extraCallback?.Invoke();
        _onComplete?.Invoke();
        if (_clearTrackOnComplete) ClearTrack();
    }

    /// <summary>Plays animationName on repeat until something else is set on this track.</summary>
    public void PlayLoop(string animationName, float mixDuration = -1f)
    {
        if (_skeletonAnimation == null) return;
        TrackEntry entry = _skeletonAnimation.AnimationState.SetAnimation(_trackIndex, animationName, true);
        if (mixDuration >= 0f) entry.SetMixDuration(mixDuration, 0f);
        ApplyImmediately();
    }

    /// <summary>Plays animationName once; _onComplete/_clearTrackOnComplete fire when it finishes, plus onComplete (if given) as an extra callback.</summary>
    public void PlayOnce(string animationName, Action onComplete = null, float mixDuration = -1f)
    {
        if (_skeletonAnimation == null) return;
        TrackEntry entry = _skeletonAnimation.AnimationState.SetAnimation(_trackIndex, animationName, false);
        if (mixDuration >= 0f) entry.SetMixDuration(mixDuration, 0f);
        SubscribeOnce(entry, () => HandleComplete(onComplete));
        ApplyImmediately();
    }

    /// <summary>
    /// Plays transitionAnimationName once, then queues nextAnimationName (looping by default) to
    /// follow immediately, crossfading over the mix duration configured between the two animations
    /// (or nextMixDuration, if given). _onComplete/_clearTrackOnComplete fire when the transition
    /// clip itself finishes (i.e. right as the follow-up clip takes over), plus onTransitionComplete
    /// (if given) as an extra callback.
    /// </summary>
    public void PlayTransition(string transitionAnimationName, string nextAnimationName, bool loopNext = true, Action onTransitionComplete = null, float nextMixDuration = -1f)
    {
        if (_skeletonAnimation == null) return;
        Spine.AnimationState state = _skeletonAnimation.AnimationState;
        TrackEntry transitionEntry = state.SetAnimation(_trackIndex, transitionAnimationName, false);
        TrackEntry nextEntry = state.AddAnimation(_trackIndex, nextAnimationName, loopNext, 0f);
        if (nextMixDuration >= 0f) nextEntry.SetMixDuration(nextMixDuration, 0f);
        SubscribeOnce(transitionEntry, () => HandleComplete(onTransitionComplete));
        ApplyImmediately();
    }

    private Vector2 FindOffset(string animationName)
    {
        if (string.IsNullOrEmpty(animationName)) return Vector2.zero;
        for (int i = 0; i < _clipPositionOffsets.Count; i++)
        {
            if (_clipPositionOffsets[i].animationName == animationName) return _clipPositionOffsets[i].offset;
        }

        return Vector2.zero;
    }

    /// <summary>
    /// Clears this track back to the setup pose — pass 0 (default) to snap instantly, or a positive
    /// mixDuration to mix out smoothly first. Typically called from a PlayOnce/PlayTransition
    /// completion callback, e.g. PlayOnce("click", onComplete: () => ClearTrack()).
    ///
    /// Deliberately never calls Spine's raw AnimationState.ClearTrack: per its own doc comment that
    /// leaves the skeleton frozen on whatever pose it was last showing (e.g. stuck on "click"'s last
    /// frame) instead of reverting anything. SetEmptyAnimation mixes properties back to the setup
    /// pose (or to a lower track) instead — ApplyImmediately() right after still matters even at
    /// mixDuration 0, since Spine still needs one more Apply to actually revert the properties.
    /// </summary>
    public void ClearTrack(float mixDuration = 0f)
    {
        if (_skeletonAnimation == null) return;
        _skeletonAnimation.AnimationState.SetEmptyAnimation(_trackIndex, mixDuration);
        ApplyImmediately();
    }

    /// <summary>
    /// Forces the AnimationState to apply to the Skeleton (and its mesh to regenerate) right now,
    /// for zero elapsed time, instead of waiting for this component's next natural Update tick.
    /// Without this, a skeleton sitting on its setup pose (e.g. a 10-letter logo with every letter
    /// attached) would flash that fully-assembled pose for a frame or more before a reveal-style
    /// animation's hidden starting state actually takes effect.
    /// </summary>
    private void ApplyImmediately()
    {
        _skeletonAnimation.Update(0f);
    }

    private static void SubscribeOnce(TrackEntry entry, Action callback)
    {
        Spine.AnimationState.TrackEntryDelegate handler = null;
        handler = _ =>
        {
            entry.Complete -= handler;
            callback();
        };
        entry.Complete += handler;
    }
}

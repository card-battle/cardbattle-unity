using System;
using DG.Tweening;
using UnityEngine;

/// <summary>
/// Wraps CardTileBattle.prefab's nested CardTile instance (name/price/check/state — see
/// CardTile.cs, which itself delegates image/reload handling to CardTileBase) plus this
/// prefab's own Survived/Dead outcome overlays, which CardTile knows nothing about.
/// BattleMainUI's two 8-slot boards (_topCardSlots/_bottomCardSlots) hold these instead of a
/// bare CardTile so they can also drive the win/loss overlay once game:state's
/// eliminatedCards/remainingCards give a confirmed way to tell cards apart per side (see
/// BattleMainUI's class doc comment) — until then ShowSurvived/ShowDead/ClearOutcome are
/// unused by any caller, but wiring the type now means no rewiring is needed once that data
/// exists.
/// </summary>
public class CardTileBattle : MonoBehaviour
{
    [SerializeField] private CardTile _cardTile;
    [SerializeField] private GameObject _survived;
    [SerializeField] private GameObject _dead;
    [SerializeField] private SpineAnimationPlayer _deadSpine;

    /// <summary>Whichever tween SetDeadSpineMoveTo started (see its own doc comment for why this owns the tween directly rather than going through SpineAnimationPlayer) — killed before starting a new one, same idiom as _mascotHighlightTween/_projectileTween in BattleMainUI.</summary>
    private Tween _deadSpineMoveTween;

    /// <summary>_deadSpine's authored parent/sibling slot/local transform, captured by CaptureDeadSpineHome — SetDeadSpineMoveTo reparents and moves it (and disables/hides it once it lands), so ResetDeadSpine puts it back here for the slot's next Dead. _deadSpineHomeCaptured guards a slot that never ran Awake (SetCardSlots can ReleaseImage a slot that was never active) from being "restored" to a null parent.</summary>
    private bool _deadSpineHomeCaptured;
    private Transform _deadSpineParent;
    private int _deadSpineSiblingIndex;
    private Vector3 _deadSpineLocalPosition;
    private Quaternion _deadSpineLocalRotation;
    private Vector3 _deadSpineLocalScale;

    /// <summary>Passthrough for CardTile.OnClicked — BattleMainUI subscribes once per slot in OnEnable to aggregate all 16 slots into its own single OnCardClicked event, same shape as PocketViewUI.OnCardTileClicked.</summary>
    public event Action<CardTileData> OnClicked;

    /// <summary>The mint this slot currently shows (CardTile.Data.TokenId), or null if empty — lets a caller matching game:state's eliminatedCard.mint against a fixed slot find the right one without reaching into CardTile itself.</summary>
    public string TokenId => _cardTile?.Data?.TokenId;

    /// <summary>Whether ShowDead was the last outcome applied to this slot — lets a later Survived pass (e.g. BattleMainUI.MarkSurvivors) skip a slot already eliminated mid-match instead of overwriting it.</summary>
    public bool IsDead => _dead != null && _dead.activeSelf;

    private void Awake()
    {
        if (_cardTile != null) _cardTile.OnClicked += HandleCardTileClicked;
        CaptureDeadSpineHome();
    }

    private void CaptureDeadSpineHome()
    {
        if (_deadSpineHomeCaptured || _deadSpine == null) return;
        Transform t = _deadSpine.transform;
        _deadSpineParent = t.parent;
        _deadSpineSiblingIndex = t.GetSiblingIndex();
        _deadSpineLocalPosition = t.localPosition;
        _deadSpineLocalRotation = t.localRotation;
        _deadSpineLocalScale = t.localScale;
        _deadSpineHomeCaptured = true;
    }

    private void OnDestroy()
    {
        if (_cardTile != null) _cardTile.OnClicked -= HandleCardTileClicked;
        _deadSpineMoveTween?.Kill();

        // _deadSpine may have been reparented out from under this slot by SetDeadSpineMoveTo —
        // it no longer dies with the slot's hierarchy, so take it down explicitly.
        if (_deadSpineHomeCaptured && _deadSpine != null && _deadSpine.transform.parent != _deadSpineParent) Destroy(_deadSpine.gameObject);
    }

    private void HandleCardTileClicked(CardTileData data) => OnClicked?.Invoke(data);

    /// <summary>Forwards to CardTile.SetData and clears any Survived/Dead overlay left over from whatever card this fixed slot showed before — but only when data is actually a different card than the slot already holds. A repeat "state" push re-applying the same mint (see BattleMainUI.RefreshFromSnapshot's own doc comment on later "state" pushes, e.g. the "finished" one right after "result") would otherwise force _dead false-then-true again on an already-eliminated slot, replaying its Dead-overlay Spine "attack"-&gt;"idle" transition from scratch for no reason. The same mint showing up in a *new* match is not covered by this check — BattleMainUI.RefreshFromSnapshot calls ClearOutcome itself whenever GameId changes.</summary>
    public void SetData(CardTileData data, float scale = 1f)
    {
        bool isSameCard = TokenId != null && TokenId == data?.TokenId;
        if (_cardTile != null) _cardTile.SetData(data, scale);
        if (!isSameCard) ClearOutcome();
    }

    /// <summary>Forwards to CardTile.ReleaseImage (see its own doc comment on why this matters for ImageCache) and resets the outcome overlay back to "no result yet".</summary>
    public void ReleaseImage()
    {
        if (_cardTile != null) _cardTile.ReleaseImage();
        ClearOutcome();
    }

    /// <summary>Shows the Survived overlay, hiding Dead.</summary>
    public void ShowSurvived()
    {
        if (_survived != null) _survived.SetActive(true);
        if (_dead != null) _dead.SetActive(false);
    }

    /// <summary>Shows the Dead overlay, hiding Survived.</summary>
    public void ShowDead()
    {
        if (_survived != null) _survived.SetActive(false);
        if (_dead != null) _dead.SetActive(true);
    }

    /// <summary>Hides both outcome overlays — the default "still live, no result yet" state — and puts _deadSpine back the way ResetDeadSpine describes, so the slot's next ShowDead plays it from its authored spot.</summary>
    public void ClearOutcome()
    {
        if (_survived != null) _survived.SetActive(false);
        if (_dead != null) _dead.SetActive(false);
        ResetDeadSpine();
    }

    /// <summary>Undoes everything SetDeadSpineMoveTo/HideDeadSpine did to _deadSpine: kills the move tween, reparents it back under its authored parent/sibling slot, restores its local position/rotation/scale, re-enables the SpineAnimationPlayer and re-activates its GameObject (it stays hidden anyway while _dead, its parent, is inactive).</summary>
    private void ResetDeadSpine()
    {
        if (_deadSpine == null || !_deadSpineHomeCaptured) return;
        _deadSpineMoveTween?.Kill();
        _deadSpineMoveTween = null;

        Transform t = _deadSpine.transform;
        if (t.parent != _deadSpineParent)
        {
            t.SetParent(_deadSpineParent, false);
            t.SetSiblingIndex(_deadSpineSiblingIndex);
        }

        t.localPosition = _deadSpineLocalPosition;
        t.localRotation = _deadSpineLocalRotation;
        t.localScale = _deadSpineLocalScale;
        _deadSpine.enabled = true;
        _deadSpine.gameObject.SetActive(true);
    }

    /// <summary>
    /// No-op unless this slot is currently showing Dead (see IsDead) — a live/never-eliminated slot has
    /// nothing to collect toward worldPosition. Disables _deadSpine itself first — its own
    /// HandleUpdateComplete forces transform.localPosition back to base+clipOffset every frame
    /// whenever _clipPositionOffsets is non-empty, which would otherwise fight this tween frame by
    /// frame; disabling the component unsubscribes that via its own OnDisable without hiding anything
    /// (SkeletonGraphic keeps rendering its last pose). If flyParent is given, _deadSpine is reparented
    /// under it first (world position kept) at siblingIndex (-1 = last) — so it escapes this slot's own
    /// masks/draw order and renders in the same layer as whatever it's flying toward. Tweens
    /// _deadSpine.transform directly (DOMove, killing any still-running previous call to this first)
    /// rather than going through a SpineAnimationPlayer method. ClearOutcome undoes all of this.
    /// onComplete (if given) fires once the move finishes — never invoked at all if this no-ops.
    /// </summary>
    public void SetDeadSpineMoveTo(Vector3 worldPosition, float duration, Ease ease = Ease.OutQuad, Action onComplete = null, Transform flyParent = null, int siblingIndex = -1)
    {
        if (!IsDead || _deadSpine == null) return;
        CaptureDeadSpineHome();
        _deadSpine.enabled = false;
        _deadSpineMoveTween?.Kill();

        if (flyParent != null)
        {
            Transform t = _deadSpine.transform;
            t.SetParent(flyParent, true);
            if (siblingIndex >= 0) t.SetSiblingIndex(siblingIndex);
            else t.SetAsLastSibling();
        }

        _deadSpineMoveTween = _deadSpine.transform.DOMove(worldPosition, duration).SetEase(ease).OnComplete(() => onComplete?.Invoke());
    }

    /// <summary>Deactivates _deadSpine's own GameObject — e.g. once BattleMainUI's end-game collect tween lands it on the mascot, so it doesn't keep sitting there visibly on top of it. Leaves _dead/_survived (and IsDead) untouched — this only hides the Spine visual, not the slot's own outcome overlay state. ClearOutcome re-shows it.</summary>
    public void HideDeadSpine()
    {
        if (_deadSpine != null) _deadSpine.gameObject.SetActive(false);
    }
}

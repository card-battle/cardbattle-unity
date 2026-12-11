using AGame.Core;
using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Adds an iOS-style sliding handle on top of UnityEngine.UI.Toggle, which by itself only flips
/// isOn with no visual transition — this listens to onValueChanged and tweens the handle between
/// its on/off anchored positions (and optionally crossfades the background color) via DOTween.
/// Snaps instead of tweening on enable so the switch never animates in from a stale position.
/// </summary>
[RequireComponent(typeof(Toggle))]
public class ToggleSwitch : MonoBehaviour
{
    [SerializeField] private Toggle _toggle;
    [SerializeField] private RectTransform _handle;
    [SerializeField] private Image _background;

    [SerializeField] private Vector2 _onPosition;
    [SerializeField] private Vector2 _offPosition;
    [SerializeField] private Color _onColor = Color.white;
    [SerializeField] private Color _offColor = Color.gray;
    [SerializeField] private float _duration = 0.15f;

    private Tween _moveTween;
    private Tween _colorTween;

    private void Awake()
    {
        if (_toggle == null) _toggle = GetComponent<Toggle>();

        if (_toggle != null) _toggle.onValueChanged.AddListener(HandleValueChanged);
        else GameLog.LogWarning("[ToggleSwitch] No Toggle assigned/found — switch will not animate.");
    }

    private void OnEnable()
    {
        //if (_toggle != null) SetImmediate(_toggle.isOn);
    }

    private void OnDestroy()
    {
        if (_toggle != null) _toggle.onValueChanged.RemoveListener(HandleValueChanged);
        _moveTween?.Kill();
        _colorTween?.Kill();
    }

    private void HandleValueChanged(bool isOn)
    {
        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.click);

        _moveTween?.Kill();
        _colorTween?.Kill();

        if (_handle != null)
            _moveTween = _handle.DOAnchorPos(isOn ? _onPosition : _offPosition, _duration);

        if (_background != null)
            _colorTween = _background.DOColor(isOn ? _onColor : _offColor, _duration);
    }

    /// <summary>Snaps the handle/background straight to <paramref name="isOn"/>'s position with no
    /// tween — call after Toggle.SetIsOnWithoutNotify so this doesn't go stale (that suppresses
    /// onValueChanged, which is the only thing HandleValueChanged normally reacts to).</summary>
    public void SetImmediate(bool isOn)
    {
        _moveTween?.Kill();
        _colorTween?.Kill();

        if (_handle != null)
            _handle.anchoredPosition = isOn ? _onPosition : _offPosition;

        if (_background != null) _background.color = isOn ? _onColor : _offColor;
    }
}

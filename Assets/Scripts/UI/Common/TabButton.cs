using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// Single tab in a tab bar — swaps between an "on"/"off" visual pair (Image + text) based on
/// SetOn, and reports clicks via the callback passed to Setup rather than exposing a raw
/// UnityEvent, so a parent tab group can decide selection (e.g. call SetOn(false) on every
/// other tab) without this button needing to know about its siblings.
/// </summary>
public class TabButton : MonoBehaviour
{
    [SerializeField] private Button _button;
    [SerializeField] private Image _imageOn;
    [SerializeField] private Image _imageOff;
    [SerializeField] private TextMeshProUGUI _textOn;
    [SerializeField] private TextMeshProUGUI _textOff;

    public bool IsOn { get; private set; }

    private Action<TabButton> _onClick;

    private void Awake()
    {
        if (_button != null) _button.onClick.AddListener(HandleClicked);
    }

    private void OnDestroy()
    {
        if (_button != null) _button.onClick.RemoveListener(HandleClicked);
    }

    public void Setup(Action<TabButton> onClick)
    {
        _onClick = onClick;
    }

    public void SetLabel(string text)
    {
        if (_textOn != null) _textOn.text = text;
        if (_textOff != null) _textOff.text = text;
    }

    public void SetOn(bool isOn)
    {
        IsOn = isOn;

        if (_imageOn != null) _imageOn.gameObject.SetActive(isOn);
        if (_imageOff != null) _imageOff.gameObject.SetActive(!isOn);
        if (_textOn != null) _textOn.gameObject.SetActive(isOn);
        if (_textOff != null) _textOff.gameObject.SetActive(!isOn);
    }

    private void HandleClicked()
    {
        if (_onClick == null)
        {
            GameLog.LogWarning("[TabButton] Clicked before Setup was called — no callback to invoke.");
            return;
        }

        _onClick.Invoke(this);
    }
}

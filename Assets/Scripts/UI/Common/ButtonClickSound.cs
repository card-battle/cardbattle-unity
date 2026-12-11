using AGame.Core;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Attach to any Button to play a SoundManager SFX on click, without touching that button's own
/// click handler. Pick which of the two standard UI sounds (SoundKey.click / SoundKey.close)
/// applies via SoundType instead of typing a raw key per instance.
/// </summary>
[RequireComponent(typeof(Button))]
public class ButtonClickSound : MonoBehaviour
{
    public enum SoundType { Click, Close }

    [SerializeField] private Button _button;
    [SerializeField] private SoundType _soundType = SoundType.Click;

    private void Awake()
    {
        if (_button == null) _button = GetComponent<Button>();

        if (_button != null) _button.onClick.AddListener(PlaySound);
        else GameLog.LogWarning("[ButtonClickSound] No Button assigned/found — will not play on click.");
    }

    private void OnDestroy()
    {
        if (_button != null) _button.onClick.RemoveListener(PlaySound);
    }

    private void PlaySound()
    {
        if (!SoundManager.HasInstance) return;

        SoundManager.Instance.PlaySFX(_soundType == SoundType.Close ? SoundKey.close : SoundKey.click);
    }
}

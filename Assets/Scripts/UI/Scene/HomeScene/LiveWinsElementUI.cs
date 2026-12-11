using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Single row in LiveWinsBillboardUI's scrolling list — amount (left) + display name
/// (right) for one LiveWinEntry. Pooled and reused across live:win pushes by
/// LiveWinsBillboardUI rather than destroyed/re-instantiated. Tapping the row opens the
/// tapped player's profile (see OnProfileRequested, wired by LiveWinsBillboardUI to
/// PopupProfile.ShowOther).
/// </summary>
public class LiveWinsElementUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _amountText;
    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private Button _button;

    public event Action<string> OnProfileRequested;

    private LiveWinEntry _entry;

    private void OnEnable()
    {
        if (_button != null) _button.onClick.AddListener(HandleClicked);
    }

    private void OnDisable()
    {
        if (_button != null) _button.onClick.RemoveListener(HandleClicked);
    }

    public void SetData(LiveWinEntry entry)
    {
        _entry = entry;

        if (_amountText != null) _amountText.text = $"${NumberFormat.Shorten(entry.Amount)}";
        if (_nameText != null) _nameText.text = entry.DisplayName;
    }

    private void HandleClicked()
    {
        if (!string.IsNullOrEmpty(_entry?.UserId)) OnProfileRequested?.Invoke(_entry.UserId);
    }
}

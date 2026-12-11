using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Single row in LeaderboardBillboardUI's scrolling list — matches LeaderboardElement.prefab:
/// a rank badge (IconRank1/IconRank2/IconRank3 for exact ranks 1/2/3, IconRank4 as the generic
/// badge for every rank below that) plus display name and score. Pooled and reused across
/// leaderboard:weekly pushes by LeaderboardBillboardUI
/// rather than destroyed/re-instantiated. Tapping the row opens the tapped player's profile
/// (see OnProfileRequested, wired by LeaderboardBillboardUI to PopupProfile.ShowOther).
/// </summary>
public class LeaderboardElementUI : MonoBehaviour
{
    [SerializeField] private GameObject _iconRank1;
    [SerializeField] private TextMeshProUGUI _iconRank1Text;
    [SerializeField] private GameObject _iconRank2;
    [SerializeField] private TextMeshProUGUI _iconRank2Text;
    [SerializeField] private GameObject _iconRank3;
    [SerializeField] private TextMeshProUGUI _iconRank3Text;
    [SerializeField] private GameObject _iconRank4;
    [SerializeField] private TextMeshProUGUI _iconRank4Text;
    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private TextMeshProUGUI _scoreText;
    [SerializeField] private Button _button;

    public event Action<string> OnProfileRequested;

    private LeaderboardEntry _entry;

    private void OnEnable()
    {
        if (_button != null) _button.onClick.AddListener(HandleClicked);
    }

    private void OnDisable()
    {
        if (_button != null) _button.onClick.RemoveListener(HandleClicked);
    }

    public void SetData(LeaderboardEntry entry)
    {
        _entry = entry;

        SetRankIcon(_iconRank1, _iconRank1Text, entry.Rank, entry.Rank == 1);
        SetRankIcon(_iconRank2, _iconRank2Text, entry.Rank, entry.Rank == 2);
        SetRankIcon(_iconRank3, _iconRank3Text, entry.Rank, entry.Rank == 3);
        SetRankIcon(_iconRank4, _iconRank4Text, entry.Rank, entry.Rank > 3);

        if (_nameText != null) _nameText.text = entry.DisplayName;
        if (_scoreText != null) _scoreText.text = NumberFormat.Shorten(entry.Score);
    }

    private void HandleClicked()
    {
        if (!string.IsNullOrEmpty(_entry?.UserId)) OnProfileRequested?.Invoke(_entry.UserId);
    }

    private static void SetRankIcon(GameObject icon, TextMeshProUGUI text, int rank, bool show)
    {
        if (icon != null) icon.SetActive(show);
        if (show && text != null) text.text = rank.ToString();
    }
}

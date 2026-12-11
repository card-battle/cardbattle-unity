using TMPro;
using UnityEngine;

/// <summary>
/// One row of PopupFairness's Game log list (FairInfoElement, pooled) — one wave's summary
/// (Wave/Value/Ticket/Result), sourced either from a finished match's History API
/// PvpHistoryWave (SetData(PvpHistoryWave)) or a live match's game:state-derived
/// GameWaveHistoryEntry (SetData(GameWaveHistoryEntry, PvpTableCard) — that wave carries no
/// card name/value of its own, so the caller resolves it first, e.g. via
/// BattleMatchData.FindTableCard(wave.EliminatedCardMint), and passes the result in). "Ticket"
/// mirrors the prefab's own "P1-1-$&lt;value&gt;" placeholder text — Side-(1-based
/// Position)-$EntryValue off wave.EliminatedCard (confirmed by a real captured GET
/// /pvp/history/{matchId} response to be a full card object, not a bare mint). The 5th column
/// ("C2") has no confirmed purpose (still the template's placeholder "Column" label in the
/// prefab) — cleared rather than left showing that. InfoDetail (the per-wave weight breakdown)
/// is intentionally left unwired.
/// </summary>
public class FairLogRowUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI _waveText;
    [SerializeField] private TextMeshProUGUI _valueText;
    [SerializeField] private TextMeshProUGUI _totalTicketText;
    [SerializeField] private TextMeshProUGUI _destroyTicketText;
    [SerializeField] private TextMeshProUGUI _extraText;

    public void SetData(PvpHistoryWave wave)
    {
        var eliminatedCard = wave?.EliminatedCard;
        ApplyRow(wave?.WaveNumber, eliminatedCard?.EntryValue, wave?.TotalWeight, wave?.RollValue,
            eliminatedCard?.Name, eliminatedCard?.Mint);
    }

    /// <summary>Live-match variant — see class doc comment for why eliminatedCard is resolved by the caller rather than read off wave itself.</summary>
    public void SetData(GameWaveHistoryEntry wave, PvpTableCard eliminatedCard)
    {
        ApplyRow(wave?.WaveNumber, eliminatedCard?.InsuredValue, wave?.TotalWeight, wave?.RollValue,
            eliminatedCard?.Name, wave?.EliminatedCardMint);
    }

    private void ApplyRow(int? waveNumber, string value, string totalWeight, string rollValue, string name, string mint)
    {
        if (_waveText != null) _waveText.text = waveNumber != null ? $"{waveNumber}" : "-";
        if (_valueText != null) _valueText.text = string.IsNullOrEmpty(value) ? "-" : $"${value}";
        if (_totalTicketText != null) _totalTicketText.text = string.IsNullOrEmpty(totalWeight) ? "-" : totalWeight;
        if (_destroyTicketText != null) _destroyTicketText.text = string.IsNullOrEmpty(rollValue) ? "#-" : $"#{rollValue}";
        if (_extraText != null) _extraText.text = !string.IsNullOrEmpty(name) ? name : ShortenMint(mint);
    }

    private static string ShortenMint(string mint) =>
        string.IsNullOrEmpty(mint) || mint.Length <= 8 ? mint ?? "-" : $"{mint[..4]}…{mint[^4..]}";
}
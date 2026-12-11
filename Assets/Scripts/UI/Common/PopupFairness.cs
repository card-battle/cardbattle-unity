using System;
using System.Collections.Generic;
using AGame.Core;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "Provably Fair" verification popup (PopupFairness.prefab), shown three ways: HistoryPopup's
/// per-row Fair button on a PvP row (ShowForMatchAsync, fetches GetPvpHistoryDetail for a finished
/// match), the same button on a PvE row (ShowForPveMatchAsync, fetches GetPveHistoryVerify), and
/// GameSceneUI's in-match Fair button (Show(BattleMatchData), no fetch — no history record exists
/// yet mid-match). All three funnel through ApplyFields onto the same DataPanel rows (each with its
/// own copy-to-clipboard button, same GUIUtility.systemCopyBuffer shape as
/// PopupProfile.HandleCopyAddressClicked); GameLogPanel's list is one FairLogRowUI per wave,
/// pooled via the shared ApplyRows helper regardless of which Show overload's wave source
/// (PvpHistoryDetail.Waves vs BattleMatchData.Waves vs PveHistoryVerifyResponse.Waves, falling back
/// to .EliminationLog when Waves is empty) is driving it. Not every row has a source in every path —
/// see each Show overload for which fields render "--".
/// </summary>
public class PopupFairness : MonoBehaviour
{
    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _panelCloseButton;

    [SerializeField] private TextMeshProUGUI _textTitle;
    [SerializeField] private TextMeshProUGUI _tableAddressText;
    [SerializeField] private Button _tableAddressCopyButton;
    [SerializeField] private TextMeshProUGUI _gameIdText;
    [SerializeField] private Button _tableIdCopyButton;
    [SerializeField] private TextMeshProUGUI _gameAddressText;
    [SerializeField] private Button _gameAddressCopyButton;
    [SerializeField] private TextMeshProUGUI _hashedServerSeedText;
    [SerializeField] private Button _hashedServerSeedCopyButton;
    [SerializeField] private TextMeshProUGUI _eosBlockNumberText;
    [SerializeField] private Button _eosBlockNumberCopyButton;
    [SerializeField] private TextMeshProUGUI _eosBlockHashText;
    [SerializeField] private Button _eosBlockHashCopyButton;
    [SerializeField] private TextMeshProUGUI _serverSeedText;
    [SerializeField] private Button _serverSeedCopyButton;

    // What SetText shows for a field with no value — HandleCopyClicked checks against the same
    // constant so a copy tap on an empty row doesn't copy the placeholder itself.
    private const string EmptyValue = "--";

    [SerializeField] private Transform _logContent;
    [SerializeField] private FairLogRowUI _logRowPrefab;

    /// <summary>Whether the popup is currently on screen — lets GameSceneUI re-Show(BattleMatchData) on later pushes (e.g. "elimination") only while the player actually has this open, instead of unconditionally re-rendering it in the background.</summary>
    public bool IsShown => _root != null && _root.activeSelf;

    private ObjectPool<FairLogRowUI> _rowPool;
    private readonly List<FairLogRowUI> _activeRows = new();

    private void Awake()
    {
        if (_logRowPrefab != null && _logContent != null)
        {
            _rowPool = new ObjectPool<FairLogRowUI>(_logRowPrefab, 0, _logContent);
        }
    }

    private void OnEnable()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_panelCloseButton != null) _panelCloseButton.onClick.AddListener(Hide);

        if (_tableAddressCopyButton != null) _tableAddressCopyButton.onClick.AddListener(HandleCopyTableAddressClicked);
        if (_tableIdCopyButton != null) _tableIdCopyButton.onClick.AddListener(HandleCopyTableIdClicked);
        if (_gameAddressCopyButton != null) _gameAddressCopyButton.onClick.AddListener(HandleCopyGameAddressClicked);
        if (_hashedServerSeedCopyButton != null) _hashedServerSeedCopyButton.onClick.AddListener(HandleCopyHashedServerSeedClicked);
        if (_eosBlockNumberCopyButton != null) _eosBlockNumberCopyButton.onClick.AddListener(HandleCopyEosBlockNumberClicked);
        if (_eosBlockHashCopyButton != null) _eosBlockHashCopyButton.onClick.AddListener(HandleCopyEosBlockHashClicked);
        if (_serverSeedCopyButton != null) _serverSeedCopyButton.onClick.AddListener(HandleCopyServerSeedClicked);
    }

    private void OnDisable()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_panelCloseButton != null) _panelCloseButton.onClick.RemoveListener(Hide);

        if (_tableAddressCopyButton != null) _tableAddressCopyButton.onClick.RemoveListener(HandleCopyTableAddressClicked);
        if (_tableIdCopyButton != null) _tableIdCopyButton.onClick.RemoveListener(HandleCopyTableIdClicked);
        if (_gameAddressCopyButton != null) _gameAddressCopyButton.onClick.RemoveListener(HandleCopyGameAddressClicked);
        if (_hashedServerSeedCopyButton != null) _hashedServerSeedCopyButton.onClick.RemoveListener(HandleCopyHashedServerSeedClicked);
        if (_eosBlockNumberCopyButton != null) _eosBlockNumberCopyButton.onClick.RemoveListener(HandleCopyEosBlockNumberClicked);
        if (_eosBlockHashCopyButton != null) _eosBlockHashCopyButton.onClick.RemoveListener(HandleCopyEosBlockHashClicked);
        if (_serverSeedCopyButton != null) _serverSeedCopyButton.onClick.RemoveListener(HandleCopyServerSeedClicked);
    }

    public void Show(PvpHistoryDetail detail, int? matchIndex = null)
    {
        ApplyFields(
            title: matchIndex.HasValue ? $"#{matchIndex}" : null,
            tableAddress: detail?.TableId,
            gameId: detail?.MatchId,
            gameAddress: detail?.OnchainGameAddress,
            hashedServerSeed: detail?.ServerSeedHash,
            eosBlockNumber: detail?.EosTargetBlockNumber,
            eosBlockHash: detail?.EosBlockHash,
            serverSeed: detail?.ServerSeed);

        SetRows(detail?.Waves);
    }

    /// <summary>Live-match variant for GameSceneUI's in-match Fair button, driven by BattleMatchData (built off game:state pushes) instead of a fetched PvpHistoryDetail — no GET /pvp/history/{matchId} record exists yet mid-match. gameId is Mode-gated: PvP uses MatchId (matching Show(PvpHistoryDetail)'s own gameId, though it stays "-" until GameStateEvent's "result"/"claim_progress" actually carries it — MatchId isn't present on "state"); PvE uses GameId instead, since PveGameEvent has no MatchId field at all (GameId is its only identifier, present from the very first "state" push). GameAddress/EosBlockNumber/EosBlockHash now come off BattleMatchData's own OnchainGameAddress/EosBlockNumber/EosBlockHash, populated as soon as a "state" push carries them (mirrors PveGameEvent's own "state"-scoped fields — see GameStateEvent's doc comment) rather than waiting for the terminal "result" push. ServerSeed is still genuinely "result"-only by provably-fair design (never revealed until the match ends) — that one renders "-" until then, same as before. HashedServerSeed and the Game log come straight off BattleMatchData's own Waves (GameWaveHistoryEntry, kept current wave-by-wave off "elimination" pushes in between "state" resyncs); each row resolves its eliminated card's name/value via data.FindTableCard since a wave entry only carries the mint.</summary>
    public void Show(BattleMatchData data)
    {
        ApplyFields(
            title: !string.IsNullOrEmpty(data?.MatchNumberId) ? $"#{data.MatchNumberId}" : null,
            tableAddress: data?.TableId,
            gameId: data?.Mode == "PVE" ? data?.GameId : data?.MatchId,
            gameAddress: data?.OnchainGameAddress,
            hashedServerSeed: data?.HashedServerSeed,
            eosBlockNumber: data?.EosBlockNumber,
            eosBlockHash: data?.EosBlockHash,
            serverSeed: data?.ServerSeed);

        SetRows(data?.Waves, data);
    }

    /// <summary>PvE variant of Show(PvpHistoryDetail, matchIndex) — fed from GET /pve/history/{gameAddress}/verify instead. PvE has no separate off-chain/on-chain id split like PvP's MatchId/OnchainGameAddress (GameAddress covers both), and no table concept, so tableAddress/gameId always render "-" here; gameAddress carries verify's own GameAddress (falling back to item.MatchId, which HistoryPopup.ToPvpShape already set to the same value off the un-reshaped PveHistoryItem.GameAddress). item (not verify.UserCards/HouseCards) supplies each eliminated mint's Name/EntryValue for SetRows — see that overload's own doc comment.</summary>
    public void Show(PveHistoryVerifyResponse verify, PvpHistoryItem item)
    {
        ApplyFields(
            title: item?.MatchIndex.HasValue == true ? $"#{item.MatchIndex}" : null,
            tableAddress: null,
            gameId: item?.MatchId,
            gameAddress: verify?.GameAddress ?? item?.MatchId,
            hashedServerSeed: verify?.ServerSeedHash,
            eosBlockNumber: verify?.EosBlockNumber,
            eosBlockHash: verify?.EosBlockHash,
            serverSeed: verify?.ServerSeed);

        if (verify?.Waves != null && verify.Waves.Count > 0)
            SetRows(verify.Waves, item);
        else
            SetRows(verify?.EliminationLog, item);
    }

    /// <summary>Fetches GET /pve/history/{gameAddress}/verify and renders it via Show — PvE counterpart to ShowForMatchAsync, called with the tapped row's PvpHistoryItem (already ToPvpShape-reshaped by HistoryPopup) off HistoryElementUI.OnFairnessClicked. item.MatchId is really PveHistoryItem.GameAddress in this shape.</summary>
    public async UniTaskVoid ShowForPveMatchAsync(PvpHistoryItem item)
    {
        if (string.IsNullOrEmpty(item?.MatchId)) return;

        UIManager.Instance.ShowLoadingLogo();

        PveHistoryVerifyResponse verify;
        try
        {
            verify = await RestService.GetPveHistoryVerify(
                NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), item.MatchId);
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupFairness] GetPveHistoryVerify({item.MatchId}) failed: {e.Message}");
            UIManager.Instance.ShowPopupConfirm(
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "FAIRNESS_LOAD_FAILED", "Failed to load fairness data."),
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "FAIRNESS_LOAD_FAILED_TITLE", "Fairness Error"));
            return;
        }

        UIManager.Instance.HideLoading();
        Show(verify, item);
    }

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
    }

    private void ApplyFields(string title, string tableAddress, string gameId, string gameAddress,
        string hashedServerSeed, string eosBlockNumber, string eosBlockHash, string serverSeed)
    {
        if (_root != null) _root.SetActive(true);
        
        if (_textTitle != null) _textTitle.text = string.IsNullOrEmpty(title) ? "" : title;
        SetText(_tableAddressText, tableAddress);
        SetText(_gameIdText, gameId);
        SetText(_gameAddressText, gameAddress);
        SetText(_hashedServerSeedText, hashedServerSeed);
        SetText(_eosBlockNumberText, eosBlockNumber);
        SetText(_eosBlockHashText, eosBlockHash);
        SetText(_serverSeedText, serverSeed);
    }

    /// <summary>Fetches GET /pvp/history/{matchId} and renders it via Show — the "open the fairness screen for this match" entry point HistoryPopup.HandleFairnessClicked calls with the tapped row's PvpHistoryItem off HistoryElementUI.OnFairnessClicked. item.MatchIndex (not detail.MatchIndex — both carry it) feeds _textTitle since item is what's on hand before the fetch resolves.</summary>
    public async UniTaskVoid ShowForMatchAsync(PvpHistoryItem item)
    {
        if (string.IsNullOrEmpty(item?.MatchId)) return;

        UIManager.Instance.ShowLoadingLogo();

        PvpHistoryDetail detail;
        try
        {
            detail = await RestService.GetPvpHistoryDetail(
                NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), item.MatchId);
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupFairness] GetPvpHistoryDetail({item.MatchId}) failed: {e.Message}");
            UIManager.Instance.ShowPopupConfirm(
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "FAIRNESS_LOAD_FAILED", "Failed to load fairness data."),
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "FAIRNESS_LOAD_FAILED_TITLE", "Fairness Error"));
            return;
        }

        UIManager.Instance.HideLoading();
        Show(detail, item.MatchIndex);
    }

    private void SetRows(List<PvpHistoryWave> waves) =>
        ApplyRows(waves?.Count ?? 0, (row, i) => row.SetData(waves[i]));

    /// <summary>Live-match variant — resolves each wave's eliminated card (name/value) against data's own BottomCards/TopCards via FindTableCard, since GameWaveHistoryEntry only carries the mint. See FairLogRowUI's class doc comment.</summary>
    private void SetRows(List<GameWaveHistoryEntry> waves, BattleMatchData data) =>
        ApplyRows(waves?.Count ?? 0, (row, i) =>
        {
            var wave = waves[i];
            row.SetData(wave, data?.FindTableCard(wave?.EliminatedCardMint));
        });

    /// <summary>PveHistoryVerifyResponse.Waves variant — preferred over the EliminationLog fallback below since it carries the same draw/totalWeight fairness data PvpHistoryWave does (unlike EliminationLog's bare {wave, cardMint}). The eliminated card's Name/EntryValue come from item.Cards (already resolved by HistoryPopup.ToPvpCards) matched by mint, rather than a second CardDataCache lookup.</summary>
    private void SetRows(List<PveHistoryWave> waves, PvpHistoryItem item) =>
        ApplyRows(waves?.Count ?? 0, (row, i) =>
        {
            var wave = waves[i];
            var card = item?.Cards?.Find(c => c?.Mint == wave?.EliminatedCardMint);
            row.SetData(
                new GameWaveHistoryEntry
                {
                    WaveNumber = wave?.WaveNumber,
                    EliminatedCardMint = wave?.EliminatedCardMint,
                    RollValue = wave?.Draw,
                    TotalWeight = wave?.TotalWeight,
                },
                new PvpTableCard { CardMint = wave?.EliminatedCardMint, Name = card?.Name, InsuredValue = card?.EntryValue });
        });

    /// <summary>Fallback for older/UNAVAILABLE-status verify responses whose Waves is null/empty — each EliminationLog entry only carries {wave, cardMint} (no rollValue/totalWeight), so those two columns render FairLogRowUI's own "-"/"#-" fallback here.</summary>
    private void SetRows(List<PveEliminationLogEntry> log, PvpHistoryItem item) =>
        ApplyRows(log?.Count ?? 0, (row, i) =>
        {
            var entry = log[i];
            var card = item?.Cards?.Find(c => c?.Mint == entry?.CardMint);
            row.SetData(
                new GameWaveHistoryEntry { WaveNumber = entry?.Wave, EliminatedCardMint = entry?.CardMint },
                new PvpTableCard { CardMint = entry?.CardMint, Name = card?.Name, InsuredValue = card?.EntryValue });
        });

    /// <summary>Reuses already-active rows in place and only touches the pool for the count delta — same shape as ClaimElementUI.SetCards. apply populates row i from whichever wave source called this.</summary>
    private void ApplyRows(int count, Action<FairLogRowUI, int> apply)
    {
        if (_rowPool == null) return;

        int i = 0;
        for (; i < count; i++)
        {
            FairLogRowUI row;
            if (i < _activeRows.Count)
            {
                row = _activeRows[i];
            }
            else
            {
                row = _rowPool.Get();
                row.transform.SetAsLastSibling();
                _activeRows.Add(row);
            }

            apply(row, i);
        }

        for (int j = _activeRows.Count - 1; j >= count; j--)
        {
            _rowPool.Release(_activeRows[j]);
            _activeRows.RemoveAt(j);
        }
    }

    private void HandleCopyTableAddressClicked() => HandleCopyClicked(_tableAddressText);
    private void HandleCopyTableIdClicked() => HandleCopyClicked(_gameIdText);
    private void HandleCopyGameAddressClicked() => HandleCopyClicked(_gameAddressText);
    private void HandleCopyHashedServerSeedClicked() => HandleCopyClicked(_hashedServerSeedText);
    private void HandleCopyEosBlockNumberClicked() => HandleCopyClicked(_eosBlockNumberText);
    private void HandleCopyEosBlockHashClicked() => HandleCopyClicked(_eosBlockHashText);
    private void HandleCopyServerSeedClicked() => HandleCopyClicked(_serverSeedText);

    private static void HandleCopyClicked(TextMeshProUGUI source)
    {
        if (source == null || string.IsNullOrEmpty(source.text) || source.text == EmptyValue) return;

        ClipboardHelper.CopyToClipboard(source.text);
        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Common, "COPIED_TO_CLIPBOARD", "Copied to clipboard."), ToastMessage.ToastType.Notice);
    }

    private static void SetText(TextMeshProUGUI text, string value)
    {
        if (text != null) text.text = string.IsNullOrEmpty(value) ? EmptyValue : value;
    }
}

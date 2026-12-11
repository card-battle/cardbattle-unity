using System;
using AGame.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;

public class GameScene : BaseScene
{
    // GameSceneUI is genuinely shared chrome both coordinators below use (via each one's own
    // _sharedUI reference) — it's never started/stopped itself, only PvpBattleUI/PveBattleUI are.
    [SerializeField] private GameSceneUI _gameSceneUI;
    [SerializeField] private PvpBattleUI _pvpBattleUI;
    [SerializeField] private PveBattleUI _pveBattleUI;

    // Which coordinator Start() actually started this visit — read back by OnDestroy() to stop
    // the matching one instead of guessing from GameManager's own (already-cleared) handoff.
    private bool _isPveMatch;

    /// <summary>
    /// Branches on which handoff GameManager is carrying: GameManager.PendingPveGameId (set
    /// by QuickPlayUI.HandlePveMatchJoined) means this visit is PvE — starts PveBattleUI.
    /// Otherwise this is the existing PvP path: picks up the LobbyTableData LobbySceneUI stashed
    /// on GameManager right before switching here (see GameManager.SetPendingMatch/
    /// LobbySceneUI.HandleMatchJoined — a plain scene load can't pass parameters, so that
    /// persistent singleton is the handoff point) and starts PvpBattleUI with it. Neither
    /// coordinator auto-wires anything on its own (both follow the explicit StartMatch/StopMatch
    /// shape, not Unity's OnEnable/OnDisable), so only ever exactly one of them is actually live
    /// per visit — no need to disable the other, unlike the shared GameSceneUI chrome, which
    /// always stays active regardless of mode.
    /// </summary>
    private void Start()
    {
        GameManager.Instance.SetState(GameManager.GameState.Game);

        if (SoundManager.HasInstance) SoundManager.Instance.PlayBGM(SoundKey.battle5);

        string pveGameId = GameManager.HasInstance ? GameManager.Instance.PendingPveGameId : null;
        _isPveMatch = !string.IsNullOrEmpty(pveGameId);
        GameLog.Log($"[GameScene] Start — mode={(_isPveMatch ? "PvE" : "PvP")}, pendingPveGameId={pveGameId ?? "none"}");

        if (_isPveMatch)
        {
            DateTime? pveStartsAt = GameManager.HasInstance ? GameManager.Instance.PendingPveMatchStartsAt : null;
            if (_pveBattleUI != null)
                _pveBattleUI.StartMatch(pveGameId, pveStartsAt);
            else
                GameLog.LogWarning("[GameScene] No PveBattleUI assigned — cannot start the PvE match.");

            GameManager.Instance.ClearPendingPveMatch();
            return;
        }

        LobbyTableData pendingMatch = GameManager.HasInstance ? GameManager.Instance.PendingMatch : null;
        if (_pvpBattleUI != null)
            _pvpBattleUI.StartMatch(pendingMatch);
        else
            GameLog.LogWarning("[GameScene] No PvpBattleUI assigned — cannot start the PvP match.");

        GameManager.Instance.ClearPendingMatch();
    }

    /// <summary>Stops whichever coordinator Start() actually started this visit, and the battle BGM Start() kicked off.</summary>
    private void OnDestroy()
    {
        if (_isPveMatch)
        {
            if (_pveBattleUI != null) _pveBattleUI.StopMatch();
        }
        else
        {
            if (_pvpBattleUI != null) _pvpBattleUI.StopMatch();
        }

        if (SoundManager.HasInstance) SoundManager.Instance.StopBGM();
    }

    /// <summary>Preloads Constant.PreloadLabel's Addressables (same ones LobbyScene itself needs) and switches to LobbyScene — mirrors HomeScene.LoadLobby. Called by PvpBattleUI's back handler.</summary>
    public async UniTask LoadLobby()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.LobbyScene);
            if (!await LoadSceneAsync(Constant.LobbyScene, new[] { "Lobby" }))
                GameLog.LogError("[GameScene] Failed to load LobbyScene — see console.");
        }
        catch (Exception e)
        {
            // async method with no caller to catch it — cover the whole body, or an
            // exception here would propagate as a crash instead of a logged error.
            Debug.LogException(e);
        }
    }

    /// <summary>Preloads HomeScene's own Addressable label and switches there — mirrors LoadLobby above, just the other destination. Called by PvpBattleUI's WinPopup Claim handler (see GameManager.SetPendingClaimMatchId for how the just-won match's id survives the switch) and by PveBattleUI's own back handler (PvE has no LobbyScene to return to).</summary>
    public async UniTask LoadHome()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.HomeScene);
            if (!await LoadSceneAsync(Constant.HomeScene, new[] { "Home" }))
                GameLog.LogError("[GameScene] Failed to load HomeScene — see console.");
        }
        catch (Exception e)
        {
            // async method with no caller to catch it — cover the whole body, or an
            // exception here would propagate as a crash instead of a logged error.
            Debug.LogException(e);
        }
    }
}

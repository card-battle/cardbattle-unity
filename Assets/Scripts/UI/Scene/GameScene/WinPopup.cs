using System;
using System.Collections.Generic;
using AGame.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Win-specific half of the end-of-match recap — adds ClaimBtn and ButtonClose (WinPopup.prefab
/// only; there's nothing to claim or close on a loss, see LosePopup) on top of ResultPopup's
/// shared TText2/CText2/KeepText/cards-row/FairBtn/ButtonBack wiring. ButtonClose starts
/// inactive in the prefab; Show's keepUntilHostLoses param toggles it on only when the table
/// would otherwise stay open after this win (pvp:close-table itself still always errors
/// ONCHAIN_ACTION_REQUIRED server-side — see Docs/unity-socket-connection.md — so
/// GameSceneUI.HandleCloseTableClicked wires this button to pvp:cancel-table instead).
/// </summary>
public class WinPopup : ResultPopup
{
    [SerializeField] private Button _claimButton;
    [SerializeField] private Button _closeTableButton;
    
    [SerializeField] private GameObject _groupMine;
    [SerializeField] private GameObject _groupOther;
    [SerializeField] private AvatarRect _avatarRect;
    [SerializeField] private TextMeshProUGUI _winnerNameText;

    public event Action OnClaimClicked;
    public event Action OnCloseTableClicked;

    /// <summary>Overload adding matchNumberId (GameId node's "#????" prefab placeholder, same node LosePopup fills in — MatchManager's short display number for the match, not GameStateEvent.GameId), keepUntilHostLoses, and isHost on top of ResultPopup.Show's shared cards/totalValue/cardsCount/isPve. keepUntilHostLoses is BattleMatchData's own mirror of the table's "keep table after win" setting — the Close Table button only makes sense as a manual action when that's true (the table stays Open after a win); when it's false the table doesn't stay open in the first place, so there's nothing to close. isHost gates it further: pvp:cancel-table (what this button actually wires to, per this class's own doc comment) is host-only server-side, and BattleMatchData's own p1/p2 mapping treats p1 as host throughout this codebase (KeepUntilHostLoses/WinnerIsHost naming, and RoomTableSocketModels' hostFmvs/joinerFmvs split) — so a winning p2 (guest) must never see this button even when keepUntilHostLoses is true. Shows _groupMine (see ShowSpectator for the other side of this toggle). isPve defaults false since keepUntilHostLoses/isHost are both PvP-only concepts (PveBattleUI's own call site passes true instead).</summary>
    public void Show(List<CardTileData> cards, string totalValue, int cardsCount, string matchNumberId, bool keepUntilHostLoses, bool isHost, bool isPve = false)
    {
        base.Show(cards, totalValue, cardsCount, isPve);
        if (_gameIdText != null) _gameIdText.text = $"#{matchNumberId}";
        if (_closeTableButton != null) _closeTableButton.gameObject.SetActive(keepUntilHostLoses && isHost);

        if (_groupMine != null) _groupMine.SetActive(true);
        if (_groupOther != null) _groupOther.SetActive(false);
        if (_claimButton != null) _claimButton.gameObject.SetActive(true);
    }

    /// <summary>Spectator variant — myWallet matched neither Winner nor Loser (GameSceneUI.UpdateBattleResult's third case), so there's no "mine" side to show: no host/claim/close-table state either, since claiming and closing the table are both winner-only actions. Swaps _groupMine for _groupOther and fills that group's AvatarRect/name off the winner's own side instead of the local player's.</summary>
    public void ShowSpectator(List<CardTileData> cards, string totalValue, int cardsCount, string matchNumberId, string winnerAvatarUrl, string winnerName)
    {
        base.Show(cards, totalValue, cardsCount);
        if (_gameIdText != null) _gameIdText.text = $"#{matchNumberId}";
        if (_closeTableButton != null) _closeTableButton.gameObject.SetActive(false);

        if (_groupMine != null) _groupMine.SetActive(false);
        if (_groupOther != null) _groupOther.SetActive(true);
        if (_claimButton != null) _claimButton.gameObject.SetActive(false);
        if (_avatarRect != null && !string.IsNullOrEmpty(winnerAvatarUrl)) _avatarRect.SetAvatar(winnerAvatarUrl);
        if (_winnerNameText != null) _winnerNameText.text = winnerName;
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        if (_claimButton != null) _claimButton.onClick.AddListener(HandleClaimClicked);
        else GameLog.LogError("[WinPopup] No ClaimButton assigned.");
        if (_closeTableButton != null) _closeTableButton.onClick.AddListener(HandleCloseTableClicked);
        else GameLog.LogError("[WinPopup] No CloseTableButton assigned.");
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        if (_claimButton != null) _claimButton.onClick.RemoveListener(HandleClaimClicked);
        if (_closeTableButton != null) _closeTableButton.onClick.RemoveListener(HandleCloseTableClicked);
    }

    private void HandleClaimClicked() => OnClaimClicked?.Invoke();
    private void HandleCloseTableClicked() => OnCloseTableClicked?.Invoke();
}

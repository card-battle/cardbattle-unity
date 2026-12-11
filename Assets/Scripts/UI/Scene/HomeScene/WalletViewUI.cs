using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "Wallet" tab content — Deposit opens PocketPopup's ProcessPocketViewUI overlay in Deposit
/// mode (see ProcessPocketViewUI.ProcessMode) instead of switching this tab into its own
/// Selecting state; PocketPopup owns wiring OnDepositClicked to that popup (see its
/// HandleDepositClicked), since this tab has no reference to a sibling popup itself. Tapping a
/// card here always opens CardDetailUI (PocketViewUI's default OnTileClicked) — this tab has
/// no checkbox-selecting mode of its own anymore. Balance data is available via
/// WalletAssetService.Active.GetSolBalance/GetUsdcBalance whenever this gets built out.
/// </summary>
public class WalletViewUI : PocketViewUI
{
    [SerializeField] private Button _depositButton;

    /// <summary>Fires when Deposit is clicked — PocketPopup opens ProcessPocketViewUI in Deposit mode.</summary>
    public event Action OnDepositClicked;

    protected override void Awake()
    {
        base.Awake();
        if (_depositButton != null) _depositButton.onClick.AddListener(HandleDepositClicked);
        CardDataCache.Instance.OnWalletCardDataChanged += HandleCardDataChanged;
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        if (_depositButton != null) _depositButton.onClick.RemoveListener(HandleDepositClicked);
        if (CardDataCache.HasInstance) CardDataCache.Instance.OnWalletCardDataChanged -= HandleCardDataChanged;
    }

    private void HandleDepositClicked() => OnDepositClicked?.Invoke();

    /// <summary>Re-runs the same SetData path a manual refresh would (count text + RefreshCardGrid) instead of just updating the count label — otherwise a data push while this tab is open would show an updated count next to a stale grid.</summary>
    private void HandleCardDataChanged(List<CardTileData> cardData) => SetData();
}

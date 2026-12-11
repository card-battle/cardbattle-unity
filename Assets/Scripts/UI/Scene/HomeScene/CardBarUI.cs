using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine.UI;
using UnityEngine;
using AGame.Core;
using UnityEngine.Localization;

/// <summary>
/// HomeScene's top-bar USDC/Cards chips. Cards opens MyCardPopup via _cardsChip's wired click
/// handler; the "USDC" chip is a display-only label with no click handler. Both chips are
/// derived from CardDataCache's WalletCardData + BagCardData combined (a card is either in the
/// wallet or the bag, never both — see CardDataCache.SetBagCardData — so summing both is a
/// plain total, not a risk of double-counting): the Cards chip is their combined count, and the
/// "USDC" chip (label kept for now, but no longer GameManager.UsdcBalance/an actual USDC
/// balance) is the combined InsuredValue of every card in either list. Kept in sync via
/// CardDataCache.OnWalletCardDataChanged/OnBagCardDataChanged.
/// </summary>
public class CardBarUI : MonoBehaviour
{
    [SerializeField] private Button _cardsChip;
    [SerializeField] private TextMeshProUGUI _chipCardsLabel;
    [SerializeField] private TextMeshProUGUI _usdcLabel;
    [SerializeField] private bool _enableShowPopup;
    [SerializeField] private PocketPopup _pocketPopup;

    private void OnEnable()
    {
        if (_cardsChip != null && _enableShowPopup) _cardsChip.onClick.AddListener(HandleCardsClicked);

        CardDataCache.Instance.OnWalletCardDataChanged += HandleCardDataChanged;
        CardDataCache.Instance.OnBagCardDataChanged += HandleCardDataChanged;
        if (LanguageManager.HasInstance) LanguageManager.Instance.OnLocaleChanged += HandleLocaleChanged;
        RefreshChips();
    }

    private void OnDisable()
    {
        if (_cardsChip != null) _cardsChip.onClick.RemoveListener(HandleCardsClicked);

        if (CardDataCache.HasInstance)
        {
            CardDataCache.Instance.OnWalletCardDataChanged -= HandleCardDataChanged;
            CardDataCache.Instance.OnBagCardDataChanged -= HandleCardDataChanged;
        }

        if (LanguageManager.HasInstance) LanguageManager.Instance.OnLocaleChanged -= HandleLocaleChanged;
    }

    private void HandleCardDataChanged(List<CardTileData> _) => RefreshChips();

    /// <summary>_chipCardsLabel is set from code (not a LocalizeStringEvent), so it has to be re-resolved by hand on a locale switch. Preloads Common for the new locale first — the synchronous Localized lookup returns the English fallback while the table is still loading.</summary>
    private void HandleLocaleChanged(Locale _) => RefreshAfterLocaleChangeAsync().Forget();

    private async UniTaskVoid RefreshAfterLocaleChangeAsync()
    {
        await LanguageManager.Instance.PreloadTablesAsync(LanguageManager.StringTableId.Common);
        if (this != null && isActiveAndEnabled) RefreshChips();
    }

    /// <summary>Recomputes both chips off CardDataCache.WalletCardData + BagCardData combined — called on every wallet/bag change and once in OnEnable with whatever's already cached.</summary>
    private void RefreshChips()
    {
        var wallet = CardDataCache.Instance.WalletCardData;
        var bag = CardDataCache.Instance.BagCardData;

        int totalCards = (wallet?.Count ?? 0) + (bag?.Count ?? 0);
        if (_chipCardsLabel != null) _chipCardsLabel.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "CARD_COUNT", $"{totalCards} Card", totalCards);

        double totalValue = TotalInsuredValue(wallet) + TotalInsuredValue(bag);
        if (_usdcLabel != null) _usdcLabel.text = NumberFormat.Shorten((decimal)totalValue);
    }

    private static double TotalInsuredValue(List<CardTileData> cards)
    {
        if (cards == null) return 0;

        double total = 0;
        foreach (var card in cards)
            total += FilterHelper.ParseNumeric(card?.CardDetailData?.InsuredValue);

        return total;
    }

    private void HandleCardsClicked()
    {
        if (_pocketPopup != null)
            _pocketPopup.Show(0);
    }
}
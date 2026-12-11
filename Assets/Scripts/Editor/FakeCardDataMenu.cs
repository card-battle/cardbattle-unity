using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor-only dev utility — generates 10 placeholder CardTileData entries and pushes them
/// into CardDataCache.WalletCardData (Load 10 Fake Cards) or CardDataCache.BagCardData (Load 10
/// Bag Cards), same shape HeliusService.GetAssetsByOwner or a real BagManager bag:state fetch
/// would produce. Lets PocketPopup's Wallet/Bag tabs (WalletViewUI/
/// BagViewUI, via their shared ObjectPool&lt;CardTile&gt; grid in PocketViewUI) be visually
/// checked without a live wallet connection or Helius call. Play Mode only — both caches only
/// mean anything once a scene is actually running.
///
/// Cards have no ImageUrl, so CardTile.SetData logs a warning and skips the image load for
/// each one (same as any real card with a missing image) — this is only meant to verify grid
/// layout/pooling/name/price, not image loading.
/// </summary>
public static class FakeCardDataMenu
{
    private const int FakeCardCount = 20;

    [MenuItem("AGameTools/Debug/Load 20 Fake Cards")]
    private static void LoadFakeCards()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning(
                "[FakeCardDataMenu] Enter Play Mode first — CardDataCache.WalletCardData only means something at runtime.");
            return;
        }

        var cards = new List<CardTileData>();
        for (int i = 1; i <= FakeCardCount; i++)
        {
            cards.Add(new CardTileData
            {
                Name = $"Fake Card {i}",
                ImageUrl = null,
                CardDetailData = new CardDetailData
                {
                    InsuredValue = (10 * i).ToString(),
                },
            });
        }

        CardDataCache.Instance.SetWalletCardData(cards);
        Debug.Log($"[FakeCardDataMenu] Loaded {FakeCardCount} fake cards into CardDataCache.WalletCardData.");
    }

    [MenuItem("AGameTools/Debug/Load 20 Bag Cards")]
    private static void LoadFakeBagCards()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning(
                "[FakeCardDataMenu] Enter Play Mode first — CardDataCache.BagCardData only means something at runtime.");
            return;
        }

        var cards = new List<CardTileData>();
        for (int i = 1; i <= FakeCardCount; i++)
        {
            cards.Add(new CardTileData
            {
                Name = $"Fake Bag Card {i}",
                ImageUrl = null,
                CardDetailData = new CardDetailData
                {
                    InsuredValue = (10 * i).ToString(),
                },
            });
        }

        CardDataCache.Instance.SetBagCardData(cards);
        Debug.Log($"[FakeCardDataMenu] Loaded {FakeCardCount} fake cards into CardDataCache.BagCardData.");
    }
}
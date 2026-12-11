using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;

/// <summary>Filter/sort logic shared by every sort/collection-dropdown-driven list in the app: CardTileData filtering/sorting for PocketViewUI's RefreshCardGrid and TableCardViewUI's SetData, and LobbyTableData sorting for LobbyMainUI's RefreshLists. Never mutates the input list — every operation works on copies.</summary>
public static class FilterHelper
{
    /// <summary>
    /// Replaces whatever options are baked into the prefab with "All" (index 0 — no
    /// collection filter, every collection included) followed by one numbered entry per
    /// GameManager.ServerConfig.AllowedCollections (labeled "1", "2", etc. by position — the
    /// addresses themselves are raw mint/group hashes, not meaningful as dropdown labels). Call
    /// once in Awake, not per-refresh: AllowedCollections is fetched once at login (GET /config,
    /// via LoginScene's Config step) and not something that changes mid-session, so rebuilding
    /// the option list on every refresh would reset/flicker the selection. Requires
    /// GameManager.Instance.FetchAndCacheConfig to have already run; no-ops (just "All") if it
    /// hasn't, or if there's no config/no addresses configured. No-ops entirely if dropdown is
    /// null.
    /// </summary>
    public static void PopulateCollectionDropdown(TMP_Dropdown dropdown)
    {
        if (dropdown == null) return;

        dropdown.ClearOptions();

        var options = new List<TMP_Dropdown.OptionData>
        {
            new TMP_Dropdown.OptionData(LanguageManager.Localized(LanguageManager.StringTableId.Common, "ALL", "All"))
        };
        var addresses = GameManager.HasInstance ? GameManager.Instance.ServerConfig?.AllowedCollections : null;
        if (addresses != null)
        {
            for (int i = 0; i < addresses.Count; i++)
                options.Add(new TMP_Dropdown.OptionData((i + 1).ToString()));
        }

        dropdown.AddOptions(options);
    }

    /// <summary>
    /// Replaces whatever options are baked into the prefab with "All" (index 0 — no category
    /// filter, every category included) followed by one entry per distinct category actually
    /// present in cards (see DistinctCategories), labeled with the category name itself (unlike
    /// PopulateCollectionDropdown's numbered labels — categories are already human-readable
    /// strings, not raw addresses). Deliberately scoped to cards (the specific list this
    /// dropdown filters, e.g. one PocketViewUI tab's own GetCardData()) rather than
    /// CardDataCache.Instance.Categories — that accumulator is session-wide across every source
    /// that's ever flowed through CardDataCache.Merge (wallet AND bag, past AND present), so it
    /// can list categories this particular list has none of (see FilterByCategory, which must
    /// derive its own index-to-category mapping from the same cards for the two to stay in
    /// sync). Call once in Awake, same as PopulateCollectionDropdown, with whatever GetCardData()
    /// returns at that point. No-ops (just "All") if cards is null/empty, or if dropdown is null.
    /// </summary>
    public static void PopulateCategoryDropdown(TMP_Dropdown dropdown, List<CardTileData> cards)
    {
        if (dropdown == null) return;

        dropdown.ClearOptions();

        var options = new List<TMP_Dropdown.OptionData>
        {
            new TMP_Dropdown.OptionData(AllLabel())
        };
        foreach (var category in DistinctCategories(cards))
            options.Add(new TMP_Dropdown.OptionData(category));

        dropdown.AddOptions(options);
    }

    /// <summary>Replaces whatever static Options list is baked into the prefab with localized
    /// labels for the shared 0=Newest/1=Low to High/2=High to Low sort convention (see SortCards)
    /// — call once in Awake, same as PopulateCategoryDropdown/PopulateCollectionDropdown, since
    /// the option set itself never changes at runtime, only its copy per locale (re-apply that
    /// with RelocalizeDropdownLabels on a view that outlives a language switch).</summary>
    public static void PopulateSortDropdown(TMP_Dropdown dropdown)
    {
        if (dropdown == null) return;

        dropdown.ClearOptions();
        dropdown.AddOptions(SortLabels());
    }

    private static List<string> SortLabels() => new()
    {
        LanguageManager.Localized(LanguageManager.StringTableId.Common, "NEWEST", "Newest"),
        LanguageManager.Localized(LanguageManager.StringTableId.Common, "LOW_TO_HIGH", "Low to High"),
        LanguageManager.Localized(LanguageManager.StringTableId.Common, "HIGH_TO_LOW", "High to Low"),
    };

    private static string AllLabel() => LanguageManager.Localized(LanguageManager.StringTableId.Common, "ALL", "All");

    /// <summary>
    /// Re-applies the current language to the labels PopulateSortDropdown/PopulateCategoryDropdown
    /// set — both only translate once, when called (typically Awake), so a view that outlives a
    /// language switch keeps the old language's labels otherwise. Renames options in place: the
    /// option lists, their order and the current selections are untouched, so nothing re-sorts or
    /// re-filters. Sort: all three labels (skipped if the dropdown doesn't hold exactly those
    /// three, i.e. PopulateSortDropdown never ran on it). Category: only index 0's "All" — the
    /// other options are category names from card data, not UI copy, and FilterByCategory matches
    /// cards against that text.
    /// </summary>
    public static void RelocalizeDropdownLabels(TMP_Dropdown sortDropdown, TMP_Dropdown categoryDropdown)
    {
        if (sortDropdown != null)
        {
            var labels = SortLabels();
            if (sortDropdown.options.Count == labels.Count)
            {
                for (int i = 0; i < labels.Count; i++) sortDropdown.options[i].text = labels[i];
                sortDropdown.RefreshShownValue();
            }
        }

        if (categoryDropdown != null && categoryDropdown.options.Count > 0)
        {
            categoryDropdown.options[0].text = AllLabel();
            categoryDropdown.RefreshShownValue();
        }
    }

    /// <summary>Every distinct CardDetailData.Category among cards, in first-seen order, null/empty skipped — used by PopulateCategoryDropdown to build its option list. FilterByCategory deliberately does NOT use this: it reads the category name straight off the dropdown's own current option text instead, since cards passed to it later may no longer be the same list this built the dropdown's options from.</summary>
    private static List<string> DistinctCategories(List<CardTileData> cards) =>
        cards?.Select(card => card?.CardDetailData?.Category)
            .Where(category => !string.IsNullOrEmpty(category))
            .Distinct()
            .ToList() ?? new List<string>();

    /// <summary>0 = newest first (Year), 1 = Insured Value low to high, 2 = Insured Value high to low — the shared sort-dropdown convention (PocketViewUI, TableCardViewUI).</summary>
    public static List<CardTileData> SortCards(List<CardTileData> cards, int sortIndex)
    {
        var sorted = new List<CardTileData>(cards);
        switch (sortIndex)
        {
            case 0:
                sorted.Sort((a, b) =>
                    ParseNumeric(b?.CardDetailData?.Year).CompareTo(ParseNumeric(a?.CardDetailData?.Year)));
                break;
            case 1:
                sorted.Sort((a, b) =>
                    ParseNumeric(a?.CardDetailData?.InsuredValue)
                        .CompareTo(ParseNumeric(b?.CardDetailData?.InsuredValue)));
                break;
            case 2:
                sorted.Sort((a, b) =>
                    ParseNumeric(b?.CardDetailData?.InsuredValue)
                        .CompareTo(ParseNumeric(a?.CardDetailData?.InsuredValue)));
                break;
        }

        return sorted;
    }

    /// <summary>Index 0 ("All") returns cards unfiltered; index n returns only cards whose CollectionAddress matches GameManager.ServerConfig.AllowedCollections[n-1] — same convention PopulateCollectionDropdown builds its options with. Falls back to unfiltered if the config/address list isn't available or the index is out of range, rather than returning an empty list over a wiring gap.</summary>
    public static List<CardTileData> FilterByCollection(List<CardTileData> cards, int collectionIndex)
    {
        if (collectionIndex <= 0) return cards;

        var addresses = GameManager.HasInstance ? GameManager.Instance.ServerConfig?.AllowedCollections : null;
        if (addresses == null || collectionIndex - 1 >= addresses.Count) return cards;

        var targetAddress = addresses[collectionIndex - 1];
        return cards.Where(card => card?.CollectionAddress == targetAddress).ToList();
    }

    /// <summary>0 = newest first (descending by LobbyTableData.Index — LobbyManager's recency order, bumped on every table update not just first arrival, see its GetTableIndex doc comment; TableId is a random UUID with no chronological meaning so it's unusable for this), 1 = total card value low to high, 2 = total card value high to low — LobbyMainUI's _sortDropdown convention. Total card value is each side's own bet amount summed (LobbyTableData.P1BetAmountText + P2BetAmountText).</summary>
    public static List<LobbyTableData> SortTables(List<LobbyTableData> tables, int sortIndex)
    {
        var sorted = new List<LobbyTableData>(tables);
        switch (sortIndex)
        {
            case 0:
                sorted.Sort((a, b) => (b?.Index ?? -1).CompareTo(a?.Index ?? -1));
                break;
            case 1:
                sorted.Sort((a, b) => TotalCardsValue(a).CompareTo(TotalCardsValue(b)));
                break;
            case 2:
                sorted.Sort((a, b) => TotalCardsValue(b).CompareTo(TotalCardsValue(a)));
                break;
        }

        return sorted;
    }

    private static double TotalCardsValue(LobbyTableData table) =>
        ParseNumeric(table?.P1BetAmountText) + ParseNumeric(table?.P2BetAmountText);

    /// <summary>Permissive numeric parse used for sorting/quick-pick ordering — unparseable/missing values default to 0 rather than throwing or excluding the card.</summary>
    public static double ParseNumeric(string value)
    {
        return double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var result) ? result : 0;
    }

    /// <summary>Sums cards' InsuredValue the same permissive way as ParseNumeric (unparseable/missing values count as 0, rather than throwing or excluding the card from the total) — used by BattleMatchData.FromGameStateSnapshot for BottomFMV/TopFMV. Null (not "0") when cards itself is null, so those fields stay null on a non-"state" push exactly like BottomCards/TopCards do.</summary>
    public static string SumInsuredValue(List<PvpTableCard> cards)
    {
        if (cards == null) return null;

        double total = cards.Sum(card => ParseNumeric(card?.InsuredValue));
        return total.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Same permissive sum as the PvpTableCard overload, but for CardTileData (see CardDetailData.InsuredValue) — used by LobbyTableData.FromPvpTableState for P1BetAmountText/P2BetAmountText. Unlike that overload, a null/empty cards list sums to "0" rather than null: LobbyTableData.ResolveCards always hands this a (possibly empty, never null) list and wants a populated bet-amount string either way, not a "not present" null.</summary>
    public static string SumInsuredValue(List<CardTileData> cards)
    {
        double total = cards?.Sum(card => ParseNumeric(card?.CardDetailData?.InsuredValue)) ?? 0;
        return total.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Index 0 ("All") returns cards unfiltered; index n filters to whatever category name dropdown's own option n is currently showing (dropdown.options[n].text — PopulateCategoryDropdown puts the category name itself there, unlike PopulateCollectionDropdown's numbered labels). Reads the label directly off dropdown rather than re-deriving DistinctCategories from cards: cards here may not be the same list PopulateCategoryDropdown built dropdown's options from (e.g. a deposit/withdraw changed CardDataCache since dropdown was last populated in Awake), so recomputing categories from cards could silently disagree with what dropdown's index n actually labels. Falls back to unfiltered if dropdown is null or the index is out of range, rather than returning an empty list over a wiring gap.</summary>
    public static List<CardTileData> FilterByCategory(List<CardTileData> cards, TMP_Dropdown dropdown)
    {
        if (dropdown == null) return cards;

        int categoryIndex = dropdown.value;
        if (categoryIndex <= 0 || categoryIndex >= dropdown.options.Count) return cards;

        var targetCategory = dropdown.options[categoryIndex].text;
        return cards.Where(card => card?.CardDetailData?.Category == targetCategory).ToList();
    }

    /// <summary>Drops any card whose bag Status is "in_table" — it's already staked on some table (this one or another), so it has no business being offered as a pickable candidate in a bag/wallet picker. Shared by ProcessPocketViewUI.GetCardData (Withdraw mode) and TableCardViewUI.GetCardData so the rule can't drift between the two. A null card in the list passes through untouched (same permissive handling as ParseNumeric); null cards itself returns null rather than an empty list, so callers that distinguish "no source list" from "empty list" still can.</summary>
    public static List<CardTileData> ExcludeInTable(List<CardTileData> cards)
    {
        return cards?.Where(card => card == null || card.Status != "in_table").ToList();
    }
}

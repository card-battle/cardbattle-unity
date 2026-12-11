using System;
using System.Collections.Generic;

/// <summary>
/// Plain data backing CardDetailUI — one field per row Value in CardDetails.prefab's
/// InfoContent (Grading/Metadata/Population/Contract info/Vault details sections). Row
/// Labels ("Grading company:", etc.) are static text baked into the prefab, not part of
/// this data. Card carries the CardTile preview (name/image, price via this class's own
/// InsuredValue below) shown above the info panel, reusing CardTileData rather than
/// duplicating Name/ImageUrl here.
/// </summary>
[Serializable]
public class CardDetailData
{
    // Grading
    public string GradingCompany;
    public string GradingId;
    public string Grade;
    public string GenericGrade;
    public string Authenticated;
    public string InsuredValue;

    // Metadata
    public string Type;
    public string Category;
    public string Year;
    public string Set;
    public string Serial;
    public string CardName;
    public string Description;
    public string GemrateGrade;
    public string GemrateId;
    public string GemrateUniversalId;
    public string SetUrl;

    // Population
    public string GradePopulation;
    public string PopulationHigher;
    public string TotalGraded;
    public string GemTotal;
    public string GemRate;
    public string GradeQualifiers;
    public string LastGem;
    public string PopReport;

    // Contract info — TokenId lives on CardTileData, not here (see that class), since it's
    // the stable identity HeliusService/SolanaNft key their previous-fetch lookup on.
    public string Blockchain;

    // Vault details
    public string Vault;
    public string VaultId;
    public string Location;

    /// <summary>
    /// Builds a CardDetailData from a trait_type -> value lookup (case-insensitive) — shared by
    /// HeliusService.FromHeliusAsset and SolanaNft.FetchNftsViaSdk, which each normalize their
    /// own backend's raw attribute list into this same shape before calling this, so a trait
    /// name fix only has to happen in one place instead of drifting between the two backends.
    /// blockchain is passed in rather than hardcoded here since this class doesn't know which
    /// backend built the lookup.
    ///
    /// "Grade"/"Generic Grade"/"Serial" don't exist as trait_type names on real Collector Crypt
    /// assets — verified against two live cards (devnet + mainnet). Real traits are "The Grade"
    /// (e.g. "GEM MT 10"), "GradeNum" (the normalized numeric score, e.g. "10"), and "Serial
    /// Number".
    /// </summary>
    public static CardDetailData FromAttributeLookup(Dictionary<string, string> attributes, string blockchain)
    {
        attributes ??= new Dictionary<string, string>();

        return new CardDetailData
        {
            GradingCompany = attributes.GetValueOrDefault("Grading Company"),
            GradingId = attributes.GetValueOrDefault("Grading ID"),
            Grade = attributes.GetValueOrDefault("The Grade"),
            GenericGrade = attributes.GetValueOrDefault("GradeNum"),
            Authenticated = attributes.GetValueOrDefault("Authenticated"),
            InsuredValue = attributes.GetValueOrDefault("Insured Value"),
            Type = attributes.GetValueOrDefault("Type"),
            Category = attributes.GetValueOrDefault("Category"),
            Year = attributes.GetValueOrDefault("Year"),
            Set = attributes.GetValueOrDefault("Set"),
            Serial = attributes.GetValueOrDefault("Serial Number"),
            CardName = attributes.GetValueOrDefault("Card Name"),
            Description = attributes.GetValueOrDefault("Description"),
            GemrateGrade = attributes.GetValueOrDefault("Gemrate Grade"),
            GemrateId = attributes.GetValueOrDefault("Gemrate ID"),
            GemrateUniversalId = attributes.GetValueOrDefault("Gemrate Universal ID"),
            SetUrl = attributes.GetValueOrDefault("Set URL"),
            GradePopulation = attributes.GetValueOrDefault("Grade Population"),
            PopulationHigher = attributes.GetValueOrDefault("Population Higher"),
            TotalGraded = attributes.GetValueOrDefault("Total Graded"),
            GemTotal = attributes.GetValueOrDefault("Gem Total"),
            GemRate = attributes.GetValueOrDefault("Gem Rate"),
            GradeQualifiers = attributes.GetValueOrDefault("Grade Qualifiers"),
            LastGem = attributes.GetValueOrDefault("Last Gem"),
            PopReport = attributes.GetValueOrDefault("Pop Report"),
            Blockchain = blockchain,
            Vault = attributes.GetValueOrDefault("Vault"),
            VaultId = attributes.GetValueOrDefault("Vault ID"),
            Location = attributes.GetValueOrDefault("Location"),
        };
    }

    /// <summary>Full field-by-field value comparison — used by HeliusService/SolanaNft to decide whether a freshly-parsed CardDetailData actually differs from the previous fetch's, so they can reuse the old instance instead of always allocating a new one (see CardTileData.DeepEqual).</summary>
    public static bool DeepEqual(CardDetailData a, CardDetailData b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;

        return a.GradingCompany == b.GradingCompany
               && a.GradingId == b.GradingId
               && a.Grade == b.Grade
               && a.GenericGrade == b.GenericGrade
               && a.Authenticated == b.Authenticated
               && a.InsuredValue == b.InsuredValue
               && a.Type == b.Type
               && a.Category == b.Category
               && a.Year == b.Year
               && a.Set == b.Set
               && a.Serial == b.Serial
               && a.CardName == b.CardName
               && a.Description == b.Description
               && a.GemrateGrade == b.GemrateGrade
               && a.GemrateId == b.GemrateId
               && a.GemrateUniversalId == b.GemrateUniversalId
               && a.SetUrl == b.SetUrl
               && a.GradePopulation == b.GradePopulation
               && a.PopulationHigher == b.PopulationHigher
               && a.TotalGraded == b.TotalGraded
               && a.GemTotal == b.GemTotal
               && a.GemRate == b.GemRate
               && a.GradeQualifiers == b.GradeQualifiers
               && a.LastGem == b.LastGem
               && a.PopReport == b.PopReport
               && a.Blockchain == b.Blockchain
               && a.Vault == b.Vault
               && a.VaultId == b.VaultId
               && a.Location == b.Location;
    }
}

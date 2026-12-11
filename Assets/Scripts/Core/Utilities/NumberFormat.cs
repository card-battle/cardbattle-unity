using System;
using System.Globalization;

/// <summary>Shared numeric formatting helpers for display.</summary>
public static class NumberFormat
{
    // Index i is the suffix for 1000^i (short scale): "" (1), K (1e3), M (1e6), B (1e9),
    // T (1e12), Qa (1e15), Qi (1e18), Sx (1e21), Sp (1e24), Oc (1e27). Ends at octillion —
    // 1e30 and beyond overflow decimal (max ≈ 7.9e28), so no larger suffix is reachable.
    private static readonly string[] MagnitudeSuffixes =
        { "", "K", "M", "B", "T", "Qa", "Qi", "Sx", "Sp", "Oc" };

    // Numbers below this stay full/untruncated (up to 6 digits, e.g. "999999") — only a 7th+
    // digit (1_000_000 and up) triggers the magnitude-suffix shortening below.
    private const decimal ShortenThreshold = 1_000_000m;

    /// <summary>
    /// Shortens a large number with a magnitude suffix (e.g. 2_500_000 → "2.5M", 1_000_000_000 →
    /// "1B", 5e15 → "5Qa") — but only once it's 7+ digits (see ShortenThreshold); anything below
    /// that (e.g. 1567) is shown as-is, not truncated to "1.57K". Keeps up to two decimal places
    /// and drops trailing zeros ("1K" not "1.00K"). Suffixes run K/M/B/T then Qa/Qi/Sx/Sp/Oc up to
    /// octillion (1e27); anything larger overflows decimal. Negatives keep their sign.
    /// </summary>
    public static string Shorten(decimal value)
    {
        bool negative = value < 0m;
        decimal abs = Math.Abs(value);
        string sign = negative ? "-" : "";

        if (abs < ShortenThreshold)
            return sign + abs.ToString("0.##", CultureInfo.InvariantCulture);

        int tier = 0;
        while (abs >= 1000m && tier < MagnitudeSuffixes.Length - 1)
        {
            abs /= 1000m;
            tier++;
        }

        string number = abs.ToString("0.##", CultureInfo.InvariantCulture);
        return sign + number + MagnitudeSuffixes[tier];
    }

    /// <summary>
    /// String overload of <see cref="Shorten(decimal)"/> for values that arrive as decimal
    /// strings (e.g. a leaderboard score "2500000.000000" → "2.5M"). Returns the input unchanged
    /// if it can't be parsed as a decimal.
    /// </summary>
    public static string Shorten(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        return decimal.TryParse(
            value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? Shorten(parsed)
            : value;
    }

    /// <summary>
    /// Rounds a decimal string (e.g. "1500.999999") to its nearest whole number as a string
    /// ("1501"). Parses as decimal with InvariantCulture so the '.' separator is read
    /// correctly regardless of device locale, and returns the input unchanged if it can't be
    /// parsed. Rounds half away from zero ("1500.5" → "1501").
    /// </summary>
    public static string RoundToWhole(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        return decimal.TryParse(
            value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? Math.Round(parsed, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)
            : value;
    }
}

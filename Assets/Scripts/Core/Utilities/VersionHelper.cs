using System;

/// <summary>Compares dot-separated version strings ("1.2.3") numerically, segment by segment, so "1.9" &lt; "1.10" (unlike a plain string compare) and missing trailing segments count as 0 ("1.2" == "1.2.0").</summary>
public static class VersionHelper
{
    /// <summary>Returns &lt;0 if a &lt; b, 0 if equal, &gt;0 if a &gt; b. Non-numeric segments (e.g. a "-beta" suffix) are ignored during parsing.</summary>
    public static int Compare(string a, string b)
    {
        var segmentsA = ParseSegments(a);
        var segmentsB = ParseSegments(b);

        int length = Math.Max(segmentsA.Length, segmentsB.Length);
        for (int i = 0; i < length; i++)
        {
            int valueA = i < segmentsA.Length ? segmentsA[i] : 0;
            int valueB = i < segmentsB.Length ? segmentsB[i] : 0;

            int result = valueA.CompareTo(valueB);
            if (result != 0) return result;
        }

        return 0;
    }

    /// <summary>True if currentVersion is lower than minRequiredVersion.</summary>
    public static bool IsBelowMinimum(string currentVersion, string minRequiredVersion) =>
        Compare(currentVersion, minRequiredVersion) < 0;

    private static int[] ParseSegments(string version)
    {
        if (string.IsNullOrEmpty(version)) return Array.Empty<int>();

        string[] parts = version.Split('.');
        var segments = new int[parts.Length];

        for (int i = 0; i < parts.Length; i++)
        {
            string digitsOnly = "";
            foreach (char c in parts[i])
            {
                if (!char.IsDigit(c)) break;
                digitsOnly += c;
            }

            segments[i] = digitsOnly.Length > 0 ? int.Parse(digitsOnly) : 0;
        }

        return segments;
    }
}

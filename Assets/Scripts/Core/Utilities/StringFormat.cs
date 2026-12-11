using System;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>Shared string formatting helpers for display.</summary>
public static class StringFormat
{
    // Case-insensitive: TMP matches tag names regardless of case, so "</NOPARSE>" would close
    // the block just as well as "</noparse>".
    private static readonly Regex NoparseCloseTag = new("</noparse", RegexOptions.IgnoreCase);

    /// <summary>
    /// Makes player-supplied text (chat messages, display names) render literally in a TMP field
    /// that has Rich Text on — otherwise anyone could send "&lt;size=400&gt;" or an unclosed
    /// "&lt;b&gt;" and it would style the text for every player who sees it. Wraps the text in
    /// TMP's &lt;noparse&gt; block rather than turning richText off on the component, so whatever
    /// formatting the surrounding (localized) string carries keeps working. A "&lt;/noparse" inside
    /// the text itself — the one sequence that could break out of the block — gets a space
    /// inserted ("&lt;/ noparse") so it's shown instead of obeyed. Null/empty returns "".
    /// Escape AFTER any truncation: cutting an escaped string could drop the closing tag.
    /// </summary>
    public static string EscapeRichText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return $"<noparse>{NoparseCloseTag.Replace(text, "</ noparse")}</noparse>";
    }

    /// <summary>
    /// Like EscapeRichText, but for text revealed a character at a time (ChatBubbleText.SetTextTyped
    /// cuts the string with Substring each step, so a &lt;noparse&gt; wrapper would flash as a
    /// half-typed "&lt;nopa…"). Instead every '&lt;' gets a zero-width space after it: TMP then can't
    /// read it as the start of a tag, so the text renders as typed, and the extra character is
    /// invisible (U+200B is inside the font subset's kept 0x2000–0x2070 range). Null returns "".
    /// </summary>
    public static string BreakRichTextTags(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Replace("<", "<\u200B");
    }

    /// <summary>
    /// Formats date with a per-language pattern from Common's formatKey (a .NET custom format
    /// string, e.g. en "MMM d, yyyy", ja "yyyy年M月d日"), in the selected locale's culture so month
    /// names follow the language too. englishFormat is both the missing-key fallback and the
    /// pattern used, with InvariantCulture, if a translated pattern turns out to be malformed — a
    /// bad table entry must not take a row down with a FormatException. The date's own
    /// Kind/offset is used as-is: callers convert to UTC/local first.
    /// </summary>
    public static string FormatDate(DateTime date, string formatKey, string englishFormat)
    {
        string format = LanguageManager.Localized(LanguageManager.StringTableId.Common, formatKey, englishFormat);
        CultureInfo culture = null;
        try
        {
            if (LanguageManager.HasInstance) culture = LanguageManager.Instance.SelectedLocale?.Identifier.CultureInfo;
        }
        catch (Exception)
        {
            // Unknown culture code on this runtime — fall through to Invariant.
        }

        try
        {
            return date.ToString(format, culture ?? CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return date.ToString(englishFormat, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Shortens a wallet address to its first/last 4 characters (e.g. "7xKf...9AsU").
    /// Returns the input unchanged if it's 10 characters or shorter, and "" if null/empty.
    /// </summary>
    public static string ShortenWallet(string wallet)
    {
        if (string.IsNullOrEmpty(wallet)) return "";
        if (wallet.Length <= 10) return wallet;
        return $"{wallet[..4]}...{wallet[^4..]}";
    }
}

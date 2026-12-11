using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public static class StringExtension
{
    public static bool IsMatchRegex(this string firstValue, string regexValue)
    {
        return Regex.IsMatch(firstValue, regexValue);
    }

    public static string ToMD5(this string input)
    {
        // Use input string to calculate MD5 hash
        using (var md5 = MD5.Create())
        {
            var inputBytes = Encoding.ASCII.GetBytes(input);
            var hashBytes = md5.ComputeHash(inputBytes);

            // Convert the byte array to hexadecimal string
            var sb = new StringBuilder();
            for (var i = 0; i < hashBytes.Length; i++) sb.Append(hashBytes[i].ToString("X2"));

            return sb.ToString();
        }
    }

    public static string ToMKB(this double num)
    {
        // Ensure number has max 3 significant digits (no rounding up can happen)
        var i = Math.Pow(10, Math.Max(0, Math.Log10(num) - 2));
        num = num / i * i;

        if (num >= 1000000000)
            return (num / 1000000000D).ToString("0.###") + "B";
        if (num >= 1000000)
            return (num / 1000000D).ToString("0.###") + "M";
        if (num >= 1000)
            return (num / 1000D).ToString("0.###") + "K";

        return num.ToString("#,0");
    }

    public static string FormatStringWithDelimiter(this string stringToFormat,
        string delimiter = ",")
    {
        var convertResult = "";
        int tempInt;
        if (Int32.TryParse(stringToFormat, out tempInt))
            convertResult = tempInt.ToString("N0", new NumberFormatInfo
            {
                NumberGroupSizes = new[] { 3 },
                NumberGroupSeparator = delimiter
            });
        return convertResult;
    }

    public static string FormatStringWithDot(this int intToFormat)
    {
        var convertResult = "";

        convertResult = intToFormat.ToString("N0", new NumberFormatInfo
        {
            NumberGroupSizes = new[] { 3 },
            NumberGroupSeparator = "."
        });
        return convertResult;
    }

    public static string FormatStringWithDot(this long longToFormat)
    {
        var convertResult = "";

        convertResult = longToFormat.ToString("N0", new NumberFormatInfo
        {
            NumberGroupSizes = new[] { 3 },
            NumberGroupSeparator = "."
        });
        return convertResult;
    }


    public static string FormatStringWithComma(this long longToFormat)
    {
        var convertResult = "";

        convertResult = longToFormat.ToString("N0", new NumberFormatInfo
        {
            NumberGroupSizes = new[] { 3 },
            NumberGroupSeparator = ","
        });
        return convertResult;
    }
}
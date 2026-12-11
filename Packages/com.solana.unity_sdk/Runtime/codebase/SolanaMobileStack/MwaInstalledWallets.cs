using System;
using System.Collections.Generic;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>One wallet app that can answer the Mobile Wallet Adapter association intent.</summary>
    public readonly struct InstalledWallet
    {
        public readonly string Package;
        public readonly string Label;

        public InstalledWallet(string package, string label)
        {
            Package = package;
            Label = label;
        }

        public override string ToString() => $"{Package}({Label})";
    }

    /// <summary>LOCAL PATCH (see PATCHES.md, "P12"). WHICH wallets are installed, answered by
    /// PackageManager without opening any of them — the step Android's own wallet chooser cannot
    /// give us, because it only answers by launching the wallet at the same moment.</summary>
    public static class MwaInstalledWallets
    {
        private const string HelperClass = "com.solana.unity.mwa.MwaChooserHelper";
        private const string UnityPlayerClass = "com.unity3d.player.UnityPlayer";

        private const char FieldSeparator = '|';

        private static readonly IReadOnlyList<InstalledWallet> Empty = Array.Empty<InstalledWallet>();

        /// <summary>The installed wallets, or an empty list on any failure and on every platform
        /// that has no PackageManager. NEVER throws: the caller is a login flow, and a throw here
        /// would strand it before it could fall back.</summary>
        public static IReadOnlyList<InstalledWallet> Query()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayer = new AndroidJavaClass(UnityPlayerClass);
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using var helper = new AndroidJavaClass(HelperClass);
                var raw = helper.CallStatic<string>("queryWalletPackages", activity);
                return ParseWalletList(raw);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WalletPick] scan failed: {e.Message} — treating the device as " +
                                 "having no listable wallet.");
                return Empty;
            }
#else
            return Empty;
#endif
        }

        /// <summary>Parses <c>queryWalletPackages</c>'s "package|label" lines. Pure, so the wire
        /// format is testable off device. A row with no usable package is dropped rather than
        /// guessed at; a missing label falls back to the package name.</summary>
        public static IReadOnlyList<InstalledWallet> ParseWalletList(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return Empty;

            var wallets = new List<InstalledWallet>();
            var seen = new HashSet<string>();

            foreach (var line in raw.Split('\n'))
            {
                var row = line.Trim();
                if (row.Length == 0)
                    continue;

                var separator = row.IndexOf(FieldSeparator);
                var package = (separator < 0 ? row : row.Substring(0, separator)).Trim();
                if (package.Length == 0 || !seen.Add(package))
                    continue;

                var label = separator < 0 ? string.Empty : row.Substring(separator + 1).Trim();
                wallets.Add(new InstalledWallet(package, label.Length == 0 ? package : label));
            }

            return wallets.Count == 0 ? Empty : wallets;
        }

        /// <summary>Whether <paramref name="package"/> is one of <paramref name="wallets"/> — the
        /// question that tells a remembered wallet apart from an uninstalled one.</summary>
        public static bool Contains(IReadOnlyList<InstalledWallet> wallets, string package)
        {
            if (wallets == null || string.IsNullOrEmpty(package))
                return false;

            for (var i = 0; i < wallets.Count; i++)
            {
                if (wallets[i].Package == package)
                    return true;
            }

            return false;
        }

        /// <summary>One log-friendly line for a whole scan result.</summary>
        public static string Describe(IReadOnlyList<InstalledWallet> wallets)
        {
            if (wallets == null || wallets.Count == 0)
                return "<none>";

            var parts = new string[wallets.Count];
            for (var i = 0; i < wallets.Count; i++)
                parts[i] = wallets[i].ToString();

            return string.Join(", ", parts);
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (see PATCHES.md #26). Which wallet we are connected to, answered
    /// WITHOUT the Android OS wallet chooser — which used to be the only source and reported
    /// "unknown" forever whenever Android drew no sheet (targeted intent, single wallet).</summary>
    public static class MwaWalletIdentity
    {
        public const string PhantomPackage = "app.phantom";
        public const string SolflarePackage = "com.solflare.mobile";
        public const string BackpackPackage = "app.backpack.mobile";

        // LOCAL PATCH (see PATCHES.md "P16"). Backpack ships under TWO package names; the build on
        // the test device (2.84.0) is the standalone one, so treating only the release id as
        // "Backpack" mis-routed it into MWA — which Backpack declares but never answers.
        public const string BackpackStandalonePackage = "app.backpack.mobile.standalone";

        // Source labels, for the [PhantomRoute] diagnostic log.
        public const string SourceWalletUriBase = "wallet_uri_base";
        public const string SourcePackageCache = "wallet_package_cache";
        public const string SourceUserPick = "user_pick";
        public const string SourceNone = "<unknown>";

        // Hosts taken from each wallet's published deeplink docs. An unlisted host resolves to
        // null so Resolve falls through instead of guessing a package out of a URL.
        private static readonly Dictionary<string, string> HostToPackage = new()
        {
            { "phantom.app", PhantomPackage },
            { "solflare.com", SolflarePackage },
            { "backpack.app", BackpackPackage },
        };

        /// <summary>Source ① : <c>wallet_uri_base</c> of the last successful authorize in THIS
        /// process. In-memory on purpose — surviving a restart is the package cache's job.</summary>
        public static Uri LastWalletUriBase { get; private set; }

        /// <summary>Records source ① . Ignores null/relative URIs; never throws.</summary>
        public static void RecordWalletUriBase(Uri walletUriBase)
        {
            if (walletUriBase == null || !walletUriBase.IsAbsoluteUri)
            {
                Debug.Log("[PhantomRoute] authorize returned no wallet_uri_base — identity falls " +
                          "back to the package cache, then this session's pick.");
                return;
            }

            LastWalletUriBase = walletUriBase;
            Debug.Log($"[PhantomRoute] authorize wallet_uri_base={walletUriBase} -> " +
                      $"package={PackageFromWalletUriBase(walletUriBase) ?? "<unmapped host>"}");
        }

        /// <summary>Drops source ① (a wallet disconnect, and test isolation).</summary>
        public static void Reset() => LastWalletUriBase = null;

        /// <summary>The package a <c>wallet_uri_base</c> identifies, or null when the URI is
        /// missing, relative, or its host is not one we have verified.</summary>
        public static string PackageFromWalletUriBase(Uri walletUriBase)
        {
            if (walletUriBase == null || !walletUriBase.IsAbsoluteUri)
                return null;

            var host = walletUriBase.Host?.ToLowerInvariant();
            if (string.IsNullOrEmpty(host))
                return null;
            if (host.StartsWith("www."))
                host = host.Substring(4);

            return HostToPackage.TryGetValue(host, out var package) ? package : null;
        }

        /// <summary>Source ② : the package cache, read without constructing a cache object.</summary>
        public static string CachedWalletPackage()
        {
            var cached = PlayerPrefs.GetString(PlayerPrefsMwaWalletSelectionCache.DefaultKey, null);
            return string.IsNullOrEmpty(cached) ? null : cached;
        }

        /// <summary>Writes source ② from the in-app wallet pick. Same key the MWA layer targets
        /// its association intent from, so remembering the pick and aiming at it are one act —
        /// which is what keeps the OS chooser from ever being reached.</summary>
        public static void RememberWalletPackage(string walletPackage)
        {
            if (string.IsNullOrEmpty(walletPackage))
                return;

            PlayerPrefs.SetString(PlayerPrefsMwaWalletSelectionCache.DefaultKey, walletPackage);
            PlayerPrefs.Save();
        }

        /// <summary>Forgets source ② . Needed on "Switch wallet" even when the active wallet is
        /// the deeplink one, whose teardown never touches the MWA caches.</summary>
        public static void ClearCachedWalletPackage()
        {
            PlayerPrefs.DeleteKey(PlayerPrefsMwaWalletSelectionCache.DefaultKey);
            PlayerPrefs.Save();
        }

        /// <summary>Merges the three sources, most trustworthy first: ① the wallet naming itself
        /// on this authorize, ② a past connect's cached package (survives restarts, can be stale),
        /// ③ this session's in-app pick. Null when none knows; <paramref name="source"/> names the winner.</summary>
        public static string Resolve(Uri walletUriBase, string cachedPackage, string pickedPackage,
            out string source)
        {
            var fromUriBase = PackageFromWalletUriBase(walletUriBase);
            if (!string.IsNullOrEmpty(fromUriBase))
            {
                source = SourceWalletUriBase;
                return fromUriBase;
            }

            if (!string.IsNullOrEmpty(cachedPackage))
            {
                source = SourcePackageCache;
                return cachedPackage;
            }

            if (!string.IsNullOrEmpty(pickedPackage))
            {
                source = SourceUserPick;
                return pickedPackage;
            }

            source = SourceNone;
            return null;
        }

        /// <summary><see cref="Resolve"/> over the live sources. The picked package is passed in
        /// because only the app layer runs the in-app wallet picker.</summary>
        public static string ResolveConnected(string pickedPackage, out string source)
            => Resolve(LastWalletUriBase, CachedWalletPackage(), pickedPackage, out source);

        /// <summary>True when the connected wallet is Phantom, i.e. the deeplink upgrade applies.</summary>
        public static bool IsPhantom(string walletPackage) => walletPackage == PhantomPackage;

        /// <summary>True for either Backpack install variant — both speak Backpack's deeplink
        /// protocol and neither implements MWA local association.</summary>
        public static bool IsBackpack(string walletPackage)
            => walletPackage == BackpackPackage || walletPackage == BackpackStandalonePackage;

        // LOCAL PATCH (see PATCHES.md "P17"). Backpack 2.84.0 answers NONE of the three connect
        // protocols on Android — MWA, its own deeplink and WalletConnect were each measured silent
        // on a real device — so opening it can only end in a timeout. Delete when it answers.
        public static bool IsConnectUnsupported(string walletPackage) => IsBackpack(walletPackage);

        /// <summary>Package ids to aim a targeted intent at, most-canonical first. Only Backpack
        /// has more than one; aiming at the variant that is not installed just resolves to
        /// nothing, so the caller tries the next instead of falling back to a browser.</summary>
        public static IReadOnlyList<string> LaunchPackageVariants(string walletPackage)
            => IsBackpack(walletPackage)
                ? new[] { BackpackPackage, BackpackStandalonePackage }
                : new[] { walletPackage };

        /// <summary>Whether an error code means the REMEMBERED wallet must be forgotten so the
        /// next attempt asks again. Only the wallet-never-answered sentinel qualifies: a user
        /// decline or cancel is a wallet they picked on purpose and want to keep.</summary>
        public static bool ShouldForgetWalletOnError(long errorCode)
            => errorCode == MwaErrorCodes.WalletNeverAnswered;
    }
}

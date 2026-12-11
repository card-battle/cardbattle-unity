using System;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for <see cref="MwaWalletIdentity"/> — "which wallet are we
    /// connected to?" answered without the Android OS wallet chooser. These pin the priority
    /// order, which is the fix; the bug it closes is PATCHES.md #26.</summary>
    [Category("Lifecycle")]
    public class MwaWalletIdentityTests
    {
        // Re-declared as literals rather than read off the runtime constants: a rename that
        // changed both production code and a shared constant would drag these tests along and
        // they would stop protecting anything.
        private const string WalletPackageKey = "solana_sdk.mwa.wallet_package";
        private const string PhantomPackage = "app.phantom";
        private const string SolflarePackage = "com.solflare.mobile";
        private const string BackpackPackage = "app.backpack.mobile";

        private bool _hadWalletPackage;
        private string _originalWalletPackage;

        [SetUp]
        public void SetUp()
        {
            _hadWalletPackage = PlayerPrefs.HasKey(WalletPackageKey);
            _originalWalletPackage = _hadWalletPackage ? PlayerPrefs.GetString(WalletPackageKey) : null;
            PlayerPrefs.DeleteKey(WalletPackageKey);
            PlayerPrefs.Save();
            MwaWalletIdentity.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            MwaWalletIdentity.Reset();
            PlayerPrefs.DeleteKey(WalletPackageKey);
            if (_hadWalletPackage)
                PlayerPrefs.SetString(WalletPackageKey, _originalWalletPackage);
            PlayerPrefs.Save();
        }

        private static Uri Phantom() => new("https://phantom.app/ul/v1");
        private static Uri Solflare() => new("https://solflare.com/ul/v1");

        // ---------------- source ① : wallet_uri_base → package ----------------

        [Test]
        public void PackageFromWalletUriBase_MapsPhantomHost()
        {
            Assert.AreEqual(PhantomPackage, MwaWalletIdentity.PackageFromWalletUriBase(Phantom()),
                "This is the source that works when no chooser is drawn — the wallet naming " +
                "itself, returned by every successful MWA authorize.");
        }

        [Test]
        public void PackageFromWalletUriBase_MapsOtherKnownHosts()
        {
            Assert.AreEqual(SolflarePackage, MwaWalletIdentity.PackageFromWalletUriBase(Solflare()));
            Assert.AreEqual(BackpackPackage,
                MwaWalletIdentity.PackageFromWalletUriBase(new Uri("https://backpack.app")),
                "Non-Phantom wallets must be identified too — that is how they keep resolving to " +
                "the Mobile Wallet Adapter route instead of falling into 'unknown'.");
        }

        [Test]
        public void PackageFromWalletUriBase_IsCaseInsensitiveAndIgnoresWww()
        {
            Assert.AreEqual(PhantomPackage,
                MwaWalletIdentity.PackageFromWalletUriBase(new Uri("https://WWW.Phantom.App/ul")),
                "Host casing and a www. prefix are not identity — a wallet that spells its own " +
                "base URL differently must not read as a different wallet.");
        }

        [Test]
        public void PackageFromWalletUriBase_IsNull_ForUnmappedHost()
        {
            Assert.IsNull(MwaWalletIdentity.PackageFromWalletUriBase(new Uri("https://example.com/ul")),
                "An unverified host must fall through to the next source rather than have a " +
                "package guessed out of a URL.");
        }

        [Test]
        public void PackageFromWalletUriBase_IsNull_ForNullOrRelativeUri()
        {
            Assert.IsNull(MwaWalletIdentity.PackageFromWalletUriBase(null),
                "wallet_uri_base is optional in the MWA protocol, so absent is a normal case.");
            Assert.IsNull(MwaWalletIdentity.PackageFromWalletUriBase(new Uri("/ul/v1", UriKind.Relative)),
                "Uri.Host throws on a relative URI — identity resolution must never be the thing " +
                "that breaks a login that already succeeded.");
        }

        // ---------------- Resolve: priority order ----------------

        [Test]
        public void Resolve_UsesWalletUriBase_WhenItIsTheOnlySource()
        {
            var package = MwaWalletIdentity.Resolve(Phantom(), null, null, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourceWalletUriBase, source,
                "The wiped-install case from the device report: no cache yet, and no chooser " +
                "because only one wallet is installed. This source is the whole fix.");
        }

        [Test]
        public void Resolve_UsesCache_WhenThereIsNoWalletUriBase()
        {
            var package = MwaWalletIdentity.Resolve(null, PhantomPackage, null, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourcePackageCache, source,
                "Second and later logins take the adapter's fast path — cached account, no " +
                "authorize at all — so there is no wallet_uri_base and the cache is what is left.");
        }

        [Test]
        public void Resolve_UsesChooser_WhenItIsTheOnlySource()
        {
            var package = MwaWalletIdentity.Resolve(null, null, PhantomPackage, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourceUserPick, source,
                "Kept as a source, just demoted: when Android does draw the sheet it is a real " +
                "signal, and it is the earliest one available (it fires before authorize).");
        }

        [Test]
        public void Resolve_IsNull_WhenNoSourceKnows()
        {
            var package = MwaWalletIdentity.Resolve(null, null, null, out var source);

            Assert.IsNull(package);
            Assert.AreEqual(MwaWalletIdentity.SourceNone, source,
                "Unknown must stay unknown and be LABELLED unknown — the upgrade guard reads " +
                "this, and the log is what turns the next device failure into a 5-second answer.");
        }

        [Test]
        public void Resolve_PrefersWalletUriBase_OverAConflictingCache()
        {
            var package = MwaWalletIdentity.Resolve(Solflare(), PhantomPackage, null, out var source);

            Assert.AreEqual(SolflarePackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourceWalletUriBase, source,
                "The cache records a PAST connect and can be stale; wallet_uri_base describes the " +
                "wallet we are talking to right now. Getting this backwards would route a " +
                "Solflare user into Phantom's deeplink.");
        }

        [Test]
        public void Resolve_PrefersCache_OverAConflictingChooserPick()
        {
            var package = MwaWalletIdentity.Resolve(null, SolflarePackage, PhantomPackage, out var source);

            Assert.AreEqual(SolflarePackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourcePackageCache, source,
                "The chooser pick is only what the user tapped; the cache is what a connect " +
                "actually settled on.");
        }

        [Test]
        public void Resolve_SkipsAnUnmappedWalletUriBase_AndFallsToCache()
        {
            var package = MwaWalletIdentity.Resolve(new Uri("https://example.com/ul"), PhantomPackage,
                null, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourcePackageCache, source,
                "An unrecognized host is no answer at all, not a veto over the sources below it.");
        }

        [Test]
        public void Resolve_TreatsEmptyStringsAsNoAnswer()
        {
            var package = MwaWalletIdentity.Resolve(null, string.Empty, PhantomPackage, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourceUserPick, source,
                "PlayerPrefs has no null — a cleared key reads back as an empty string, so empty " +
                "must not shadow a source that does know.");
        }

        // ---------------- IsPhantom (what the upgrade guard actually asks) ----------------

        [Test]
        public void IsPhantom_IsTrueOnlyForThePhantomPackage()
        {
            Assert.IsTrue(MwaWalletIdentity.IsPhantom(PhantomPackage));
            Assert.IsFalse(MwaWalletIdentity.IsPhantom(SolflarePackage));
            Assert.IsFalse(MwaWalletIdentity.IsPhantom(null),
                "Unknown is not Phantom: an unidentified wallet must keep today's Mobile Wallet " +
                "Adapter behavior rather than be dragged into Phantom's deeplink.");
        }

        // ---------------- live sources ----------------

        [Test]
        public void RecordWalletUriBase_ThenResolveConnected_ReportsPhantomFromSourceOne()
        {
            MwaWalletIdentity.RecordWalletUriBase(Phantom());

            var package = MwaWalletIdentity.ResolveConnected(null, out var source);

            Assert.AreEqual(PhantomPackage, package);
            Assert.AreEqual(MwaWalletIdentity.SourceWalletUriBase, source);
        }

        [Test]
        public void RecordWalletUriBase_IgnoresNullAndRelative()
        {
            MwaWalletIdentity.RecordWalletUriBase(null);
            MwaWalletIdentity.RecordWalletUriBase(new Uri("/ul", UriKind.Relative));

            Assert.IsNull(MwaWalletIdentity.LastWalletUriBase,
                "A wallet that sends no usable wallet_uri_base must leave the field empty, not " +
                "half-set — and must not throw inside a successful login.");
        }

        [Test]
        public void Reset_ForgetsTheRecordedWalletUriBase()
        {
            MwaWalletIdentity.RecordWalletUriBase(Phantom());
            Assert.IsNotNull(MwaWalletIdentity.LastWalletUriBase, "precondition");

            MwaWalletIdentity.Reset();

            Assert.IsNull(MwaWalletIdentity.LastWalletUriBase,
                "This is the 'Switch wallet' contract for source ① : a surviving wallet_uri_base " +
                "outranks the cleared cache and would send the user straight back to the wallet " +
                "they just left.");
        }

        [Test]
        public void CachedWalletPackage_ReadsThePlayerPrefsKeyTheAdapterWrites()
        {
            PlayerPrefs.SetString(WalletPackageKey, PhantomPackage);
            PlayerPrefs.Save();

            Assert.AreEqual(PhantomPackage, MwaWalletIdentity.CachedWalletPackage(),
                "Same key PlayerPrefsMwaWalletSelectionCache writes — if these two ever drift, " +
                "the identity silently degrades to 'unknown' again.");
        }

        [Test]
        public void CachedWalletPackage_IsNull_WhenUnsetOrEmpty()
        {
            Assert.IsNull(MwaWalletIdentity.CachedWalletPackage(), "fresh install");

            PlayerPrefs.SetString(WalletPackageKey, string.Empty);
            PlayerPrefs.Save();

            Assert.IsNull(MwaWalletIdentity.CachedWalletPackage(),
                "An empty key must read as 'no wallet remembered', not as a wallet named \"\".");
        }

        [Test]
        public void ClearCachedWalletPackage_RemovesTheKey()
        {
            PlayerPrefs.SetString(WalletPackageKey, PhantomPackage);
            PlayerPrefs.Save();

            MwaWalletIdentity.ClearCachedWalletPackage();

            Assert.IsFalse(PlayerPrefs.HasKey(WalletPackageKey));
            Assert.IsNull(MwaWalletIdentity.CachedWalletPackage(),
                "Needed on 'Switch wallet' even when the active wallet is the deeplink one, whose " +
                "teardown never touches the Mobile Wallet Adapter caches — otherwise the route " +
                "would keep resolving to Phantom.");
        }
    }
}

using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the Phantom-deeplink session store and the route decision
    /// built on it (PATCHES.md #13b, #16, #28). [SetUp]/[TearDown] snapshot and restore the real
    /// keys, because EditMode PlayerPrefs persist between runs in the editor project.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkSessionRouteTests
    {
        // Re-declared as literals rather than read off the runtime constants: a rename that
        // changed both the production code and a shared constant would drag these tests along and
        // stop protecting anything. PhantomDeepLinkSessionKeyMirrorTests proves them.
        private const string SessionIdKey = "phantom-session-id";
        private const string PublicKeyKey = "phantom-pk-session";
        private const string ConnectionKeypairKey = "phantom-kp-session";
        private const string EncryptionPublicKeyKey = "phantom-pk-encryption";

        // Identity source ② . Re-declared as a literal for the same reason as the keys above, and
        // snapshotted here because the route now reads it — a value left over in the editor's own
        // PlayerPrefs would otherwise decide these tests' outcome.
        private const string WalletPackageKey = "solana_sdk.mwa.wallet_package";
        private const string PhantomPackage = "app.phantom";
        private const string SolflarePackage = "com.solflare.mobile";

        private static readonly string[] SessionKeys =
        {
            SessionIdKey,
            PublicKeyKey,
            ConnectionKeypairKey,
            EncryptionPublicKeyKey
        };

        private static readonly string[] RelevantKeys =
        {
            SessionIdKey,
            PublicKeyKey,
            ConnectionKeypairKey,
            EncryptionPublicKeyKey,
            WalletPackageKey
        };

        private Dictionary<string, string> _originalPrefs;

        [SetUp]
        public void SetUp()
        {
            _originalPrefs = new Dictionary<string, string>();
            foreach (var key in RelevantKeys)
                if (PlayerPrefs.HasKey(key))
                    _originalPrefs[key] = PlayerPrefs.GetString(key);
            DeleteRelevantKeys();
        }

        [TearDown]
        public void TearDown()
        {
            DeleteRelevantKeys();
            foreach (var entry in _originalPrefs)
                PlayerPrefs.SetString(entry.Key, entry.Value);
            PlayerPrefs.Save();
        }

        private static void DeleteRelevantKeys()
        {
            foreach (var key in RelevantKeys)
                PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        // ---------------- reflection helpers ----------------

        private static System.Type SessionType()
        {
            var type = typeof(SolanaWalletAdapter)
                .GetNestedType("PhantomDeepLinkSession",
                    BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(type,
                "SolanaWalletAdapter must expose a PhantomDeepLinkSession helper so the app can " +
                "ask whether a Phantom deeplink session exists (and throw it away) WITHOUT owning " +
                "a PhantomDeepLink instance — PhantomDeepLink.DestroySessionInfo is private, and " +
                "the only public door to it (Logout) also deeplinks out to phantom.app.");
            return type;
        }

        // Always the "phantom" namespace: these tests are about Phantom's own historical keys,
        // which is what the literals above spell out.
        private const string PhantomPrefix = "phantom";

        private static bool InvokeHasSession()
        {
            var method = SessionType().GetMethod("HasSession",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(string) }, null);
            Assert.IsNotNull(method,
                "PhantomDeepLinkSession must expose a static HasSession(string sessionKeyPrefix).");
            return (bool)method.Invoke(null, new object[] { PhantomPrefix });
        }

        private static void InvokeClearSession()
        {
            var method = SessionType().GetMethod("ClearSession",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(string) }, null);
            Assert.IsNotNull(method,
                "PhantomDeepLinkSession must expose a static ClearSession(string sessionKeyPrefix).");
            method.Invoke(null, new object[] { PhantomPrefix });
        }

        private static MobileWalletRoute InvokeResolveRoute(
            MobileWalletRouteContext context = MobileWalletRouteContext.ConnectCeremony)
        {
            // The live, PlayerPrefs-reading overload — not the pure one added for Backpack.
            var method = typeof(SolanaWalletAdapter)
                .GetMethod("ResolveMobileWalletRoute",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(MobileWalletRouteContext) }, null);
            Assert.IsNotNull(method,
                "SolanaWalletAdapter must expose a static ResolveMobileWalletRoute(context) so the " +
                "route is decided from one place — the existence of a usable deeplink session.");
            Assert.AreEqual(1, method.GetParameters().Length,
                "ResolveMobileWalletRoute must take the route CONTEXT: an unattended resume may " +
                "not pick the deeplink on the strength of the wallet-package cache alone.");
            return (MobileWalletRoute)method.Invoke(null, new object[] { context });
        }

        private static void WriteFullSession()
        {
            PlayerPrefs.SetString(SessionIdKey, "session-id-value");
            PlayerPrefs.SetString(PublicKeyKey, "public-key-value");
            PlayerPrefs.SetString(ConnectionKeypairKey, "{\"crypto\":\"keystore-json\"}");
            PlayerPrefs.SetString(EncryptionPublicKeyKey, "encryption-public-key-value");
            PlayerPrefs.Save();
        }

        // ---------------- HasSession ----------------

        [Test]
        public void HasSession_IsFalse_WhenNoKeysArePresent()
        {
            Assert.IsFalse(InvokeHasSession(),
                "A fresh install holds no Phantom session, so the deeplink route must not be " +
                "selected — the first login has to go through the in-app picker to learn the wallet.");
        }

        [Test]
        public void HasSession_IsTrue_WhenAllFourKeysArePresent()
        {
            WriteFullSession();

            Assert.IsTrue(InvokeHasSession(),
                "A complete session is what means 'Phantom granted us a session' — " +
                "PhantomDeepLink._Login resolves an account from it AND can still decrypt the " +
                "connection keypair, which is the whole 0-tap win.");
        }

        [Test]
        public void HasSession_IsFalse_WhenKeysAreEmptyStrings()
        {
            PlayerPrefs.SetString(SessionIdKey, string.Empty);
            PlayerPrefs.SetString(PublicKeyKey, string.Empty);
            PlayerPrefs.Save();

            Assert.IsFalse(InvokeHasSession(),
                "PlayerPrefs has no null — a cleared-but-present key reads back as empty, so " +
                "presence alone must not count as a session.");
        }

        // ---------------- ResolveMobileWalletRoute ----------------

        [Test]
        public void ResolveMobileWalletRoute_IsAuto_WhenNoSessionExists()
        {
            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute(),
                "No session means the pre-patch behavior: Mobile Wallet Adapter and its OS " +
                "chooser. Auto is what every wallet other than Phantom must keep getting.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsPhantomDeepLink_WhenSessionExists()
        {
            WriteFullSession();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink, InvokeResolveRoute(),
                "Once a Phantom session exists the deeplink route resumes it silently — this is " +
                "the 0-tap Connect and the 1-tap transaction the whole change exists for.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsAuto_WhenOnlySessionIdIsPresent()
        {
            PlayerPrefs.SetString(SessionIdKey, "session-id-value");
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute(),
                "A partial session must NOT pin the app to the deeplink route. This is the " +
                "self-correcting property: anything short of a usable session falls back to " +
                "Mobile Wallet Adapter, where the upgrade can be attempted again.");
        }

        [Test]
        public void ResolveMobileWalletRoute_AgreesWithHasSession()
        {
            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute());
            Assert.IsFalse(InvokeHasSession());

            WriteFullSession();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink, InvokeResolveRoute());
            Assert.IsTrue(InvokeHasSession(),
                "The route must be a pure function of HasSession() — one source of truth, so the " +
                "two can never disagree about which protocol is usable.");
        }

        // ---------------- ResolveMobileWalletRoute: identity source ② ----------------

        [Test]
        public void ResolveMobileWalletRoute_IsPhantomDeepLink_WhenCachedWalletIsPhantom_AndNoSession()
        {
            PlayerPrefs.SetString(WalletPackageKey, PhantomPackage);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink, InvokeResolveRoute(),
                "We already know the wallet is Phantom, and Phantom has no silent reauthorize — " +
                "going through Mobile Wallet Adapter first would only buy an extra Connect prompt " +
                "before the deeplink session we have to build anyway.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsAuto_WhenCachedWalletIsNotPhantom()
        {
            PlayerPrefs.SetString(WalletPackageKey, SolflarePackage);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute(),
                "THE no-regression test. Solflare reauthorizes silently over Mobile Wallet " +
                "Adapter; diverting it to Phantom's deeplink would break a working wallet.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsAuto_WhenCachedWalletIsEmptyString()
        {
            PlayerPrefs.SetString(WalletPackageKey, string.Empty);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute(),
                "PlayerPrefs has no null — a cleared-but-present key reads back empty, so presence " +
                "alone must not count as knowing the wallet.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsPhantomDeepLink_WhenSessionExists_EvenWithAnotherWalletCached()
        {
            WriteFullSession();
            PlayerPrefs.SetString(WalletPackageKey, SolflarePackage);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink, InvokeResolveRoute(),
                "A usable session outranks a stale cache: the session is proof we can resume " +
                "silently right now, which is the whole 0-tap win.");
        }

        // ---------------- ResolveMobileWalletRoute: the route CONTEXT ----------------

        [Test]
        public void ResolveMobileWalletRoute_IsAuto_OnResume_WhenCachedWalletIsPhantom_AndNoSession()
        {
            PlayerPrefs.SetString(WalletPackageKey, PhantomPackage);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.Auto,
                InvokeResolveRoute(MobileWalletRouteContext.UnattendedResume),
                "THE unattended-resume test. Knowing the wallet is Phantom but holding no session " +
                "means the deeplink route would have to CONNECT, i.e. open Phantom — and this path " +
                "runs by itself at app launch, with nobody having asked to log in.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsPhantomDeepLink_InACeremony_WithTheSameData()
        {
            PlayerPrefs.SetString(WalletPackageKey, PhantomPackage);
            PlayerPrefs.Save();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink,
                InvokeResolveRoute(MobileWalletRouteContext.ConnectCeremony),
                "Same data, other context: the user just tapped Connect, so going straight to " +
                "Phantom's own deeplink saves them the Mobile Wallet Adapter prompt.");
        }

        [Test]
        public void ResolveMobileWalletRoute_IsPhantomDeepLink_OnResume_WhenAUsableSessionExists()
        {
            WriteFullSession();

            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink,
                InvokeResolveRoute(MobileWalletRouteContext.UnattendedResume),
                "A complete session resumes without opening anything, so the resume path is still " +
                "allowed to take it — that is the 0-tap relaunch.");
        }

        // ---------------- ClearSession (the "Switch wallet" contract) ----------------

        [Test]
        public void ClearSession_RemovesAllFourKeys()
        {
            WriteFullSession();

            InvokeClearSession();

            foreach (var key in SessionKeys)
                Assert.IsFalse(PlayerPrefs.HasKey(key),
                    $"ClearSession must delete '{key}'. All four have to go, not just the two " +
                    "HasSession reads: leaving the connection keypair or Phantom's encryption " +
                    "public key behind would let a later session be decrypted against a keypair " +
                    "the user meant to abandon.");
        }

        [Test]
        public void ClearSession_MakesHasSessionFalse()
        {
            WriteFullSession();
            Assert.IsTrue(InvokeHasSession(), "precondition: a session exists");

            InvokeClearSession();

            Assert.IsFalse(InvokeHasSession(),
                "This is the 'Switch wallet' contract. If a stale Phantom session survived, the " +
                "next login would resolve to the deeplink route and drag the user back to Phantom " +
                "even though they explicitly asked for another wallet.");
        }

        [Test]
        public void ClearSession_SendsTheRouteBackToAuto()
        {
            WriteFullSession();
            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink, InvokeResolveRoute(),
                "precondition: the deeplink route is selected");

            InvokeClearSession();

            Assert.AreEqual(MobileWalletRoute.Auto, InvokeResolveRoute(),
                "After Switch wallet the next Connect must go back through the in-app picker so the " +
                "user can actually reach Solflare / Seed Vault / anything else.");
        }

        [Test]
        public void ClearSession_IsSafe_WhenNoSessionExists()
        {
            Assert.DoesNotThrow(InvokeClearSession,
                "Switch wallet is reachable when no Phantom session was ever created (the user " +
                "was on Solflare all along), so clearing must be a no-op rather than a throw.");
            Assert.IsFalse(InvokeHasSession());
        }
    }
}

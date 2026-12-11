using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for per-wallet session namespaces (PATCHES.md "P16"). The
    /// load-bearing case is the REGRESSION one: prefix "phantom" must still produce the four
    /// byte-identical key names shipped before the prefix existed, or the update logs every
    /// existing Phantom user out.</summary>
    [Category("Lifecycle")]
    public class DeepLinkSessionKeyPrefixTests
    {
        // Literals on purpose: these four strings are on users' devices already.
        private static readonly string[] ShippedPhantomKeys =
        {
            "phantom-kp-session", "phantom-session-id", "phantom-pk-encryption", "phantom-pk-session",
        };

        private static string[] SessionKeysFor(string prefix)
        {
            var method = typeof(PhantomDeepLink).GetMethod("SessionKeysFor",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static SessionKeysFor(string prefix): it is the " +
                "only place a session key name is built, so Phantom and Backpack cannot drift onto " +
                "each other's PlayerPrefs entries.");
            return (string[])method.Invoke(null, new object[] { prefix });
        }

        private static string[] PhantomSessionKeys()
        {
            var method = typeof(PhantomDeepLink).GetMethod("PhantomSessionKeys",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "PhantomDeepLink must expose a static PhantomSessionKeys().");
            return (string[])method.Invoke(null, null);
        }

        private static string Normalize(string prefix)
        {
            var method = typeof(PhantomDeepLink).GetMethod("NormalizeSessionKeyPrefix",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static NormalizeSessionKeyPrefix(string).");
            return (string)method.Invoke(null, new object[] { prefix });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var prefix in new[] { "phantom", "backpack" })
                foreach (var key in SessionKeysFor(prefix))
                    PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        [Test]
        public void PhantomPrefix_ReproducesTheKeyNamesAlreadyOnUsersDevices()
        {
            Assert.AreEqual(ShippedPhantomKeys, SessionKeysFor("phantom"),
                "Any drift here logs out every user who already has a Phantom deeplink session — " +
                "the app would read keys nobody writes and fall back to the extra-tap MWA path.");
            Assert.AreEqual(ShippedPhantomKeys, PhantomSessionKeys(),
                "The named consts the SolanaWalletAdapter mirror is pinned against must be the " +
                "same four strings.");
        }

        [Test]
        public void BackpackPrefix_SharesNoKeyWithPhantom()
        {
            var phantom = SessionKeysFor("phantom");
            var backpack = SessionKeysFor("backpack");

            Assert.AreEqual(4, backpack.Length);
            foreach (var key in backpack)
                Assert.IsFalse(System.Array.IndexOf(phantom, key) >= 0,
                    $"'{key}' is shared. Backpack's session would then decrypt against Phantom's " +
                    "keypair (or overwrite it), and connecting one wallet would log the other out.");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void BlankPrefix_FallsBackToPhantomInsteadOfCollapsingToSuffixes(string prefix)
        {
            Assert.AreEqual("phantom", Normalize(prefix),
                "A blank prefix would make every wallet share '-kp-session'. Falling back to the " +
                "historical namespace is the only behaviour that cannot mix two wallets' sessions.");
        }

        [Test]
        public void HasSession_IsIndependentPerWallet()
        {
            foreach (var key in SessionKeysFor("backpack"))
                PlayerPrefs.SetString(key, "not-a-real-value");
            PlayerPrefs.Save();

            Assert.IsTrue(SolanaWalletAdapter.PhantomDeepLinkSession.HasSession("backpack"));
            Assert.IsFalse(SolanaWalletAdapter.PhantomDeepLinkSession.HasSession("phantom"),
                "Writing Backpack's session must not make the route resolve to Phantom's deeplink, " +
                "whose stored keypair does not exist.");
            Assert.IsTrue(SolanaWalletAdapter.PhantomDeepLinkSession.HasAnySession(),
                "'may the login skip the wallet sheet?' is answered by ANY wallet's session.");
        }

        [Test]
        public void HasSession_NeedsAllFourKeys()
        {
            var keys = SessionKeysFor("backpack");
            for (var missing = 0; missing < keys.Length; missing++)
            {
                foreach (var key in keys) PlayerPrefs.SetString(key, "v");
                PlayerPrefs.DeleteKey(keys[missing]);
                PlayerPrefs.Save();

                Assert.IsFalse(SolanaWalletAdapter.PhantomDeepLinkSession.HasSession("backpack"),
                    $"'{keys[missing]}' is missing, so the session cannot be decrypted — reporting " +
                    "it as usable pins the route to a deeplink that can never sign (PATCHES.md #34).");
            }
        }

        [Test]
        public void ClearSession_ForOneWallet_LeavesTheOtherAlone()
        {
            foreach (var key in SessionKeysFor("phantom")) PlayerPrefs.SetString(key, "v");
            foreach (var key in SessionKeysFor("backpack")) PlayerPrefs.SetString(key, "v");
            PlayerPrefs.Save();

            SolanaWalletAdapter.PhantomDeepLinkSession.ClearSession("backpack");

            Assert.IsFalse(SolanaWalletAdapter.PhantomDeepLinkSession.HasSession("backpack"));
            Assert.IsTrue(SolanaWalletAdapter.PhantomDeepLinkSession.HasSession("phantom"));
        }

        [Test]
        public void ClearAllSessions_LeavesNoWalletBehind()
        {
            foreach (var key in SessionKeysFor("phantom")) PlayerPrefs.SetString(key, "v");
            foreach (var key in SessionKeysFor("backpack")) PlayerPrefs.SetString(key, "v");
            PlayerPrefs.Save();

            SolanaWalletAdapter.PhantomDeepLinkSession.ClearAllSessions();

            Assert.IsFalse(SolanaWalletAdapter.PhantomDeepLinkSession.HasAnySession(),
                "'Switch wallet' has to switch: a surviving namespace would re-pin the next login " +
                "to the wallet the user just left.");
        }

        [Test]
        public void InstallationSecret_IsNotNamespacedPerWallet()
        {
            // It is a key-derivation salt shared by every wallet, not session state: namespacing
            // it would make each wallet derive a different password for the same account.
            var field = typeof(PhantomDeepLink).GetField("InstallEncryptionSecretKey",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field);
            Assert.AreEqual("phantom-install-secret", (string)field.GetRawConstantValue());
        }
    }
}

using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #35: the session-encryption password used to be
    /// derivable from the APK alone (public key + a string shipped in the scene + the platform).
    /// A per-installation random secret is now part of it.</summary>
    [Category("Lifecycle")]
    public class PhantomSessionEncryptionTests
    {
        private const string InstallSecretKey = "phantom-install-secret";
        private const string AccountKey = "9xQeWvG816bUx9EPjHmaT23yvVM2ZWbrrpZb9PusVFin";
        private const string ScenePassword = "use a strong password";

        private string _originalSecret;
        private bool _hadSecret;

        [SetUp]
        public void SetUp()
        {
            _hadSecret = PlayerPrefs.HasKey(InstallSecretKey);
            if (_hadSecret) _originalSecret = PlayerPrefs.GetString(InstallSecretKey);
            PlayerPrefs.DeleteKey(InstallSecretKey);
            PlayerPrefs.Save();
        }

        [TearDown]
        public void TearDown()
        {
            if (_hadSecret) PlayerPrefs.SetString(InstallSecretKey, _originalSecret);
            else PlayerPrefs.DeleteKey(InstallSecretKey);
            PlayerPrefs.Save();
        }

        private static string Derive(string installationSecret)
        {
            var method = typeof(PhantomDeepLink).GetMethod("DeriveSessionEncryptionPassword",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static DeriveSessionEncryptionPassword so the " +
                "derivation is testable without a device.");
            return (string)method.Invoke(null, new object[]
            {
                AccountKey, ScenePassword, installationSecret, RuntimePlatform.Android
            });
        }

        private static string InvokeInstallationSecret()
        {
            var method = typeof(PhantomDeepLink).GetMethod("InstallationSecret",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "PhantomDeepLink must expose a static InstallationSecret().");
            return (string)method.Invoke(null, null);
        }

        [Test]
        public void DerivedPassword_DiffersBetweenInstallations()
        {
            Assert.AreNotEqual(Derive("installation-A"), Derive("installation-B"),
                "THE point of the fix. Same account, same APK string, same platform — two devices " +
                "must still not share a session-encryption password, or reading the string out of " +
                "the APK is enough to decrypt anyone's stored session.");
        }

        [Test]
        public void DerivedPassword_IsStable_ForOneInstallation()
        {
            Assert.AreEqual(Derive("installation-A"), Derive("installation-A"),
                "The derivation has to stay deterministic — it is what re-opens the keystore on " +
                "the next launch.");
        }

        [Test]
        public void InstallationSecret_IsGeneratedOnceAndThenReused()
        {
            var first = InvokeInstallationSecret();
            Assert.IsFalse(string.IsNullOrEmpty(first));
            Assert.AreEqual(first, InvokeInstallationSecret(),
                "Re-rolling it on every read would make every stored session undecryptable.");
            Assert.AreEqual(first, PlayerPrefs.GetString(InstallSecretKey),
                "It has to be persisted, not just held in memory, or a restart loses the session.");
        }

        [Test]
        public void InstallationSecret_IsRandom_PerInstallation()
        {
            var first = InvokeInstallationSecret();
            PlayerPrefs.DeleteKey(InstallSecretKey);
            PlayerPrefs.Save();

            Assert.AreNotEqual(first, InvokeInstallationSecret(),
                "A fresh install must get a fresh secret — a constant here would be no better " +
                "than the string in the scene.");
        }

        /// <summary>Reaches out of the SDK into the app's own manifest on purpose: this is the
        /// other half of the same fix, and the project has no app-side test assembly.</summary>
        [Test]
        public void AndroidManifest_DisablesBackupOfTheSessionStore()
        {
            var manifest = Path.Combine(Application.dataPath, "Plugins/Android/AndroidManifest.xml");
            Assert.IsTrue(File.Exists(manifest), $"Expected the app manifest at {manifest}.");

            var xml = File.ReadAllText(manifest);
            StringAssert.Contains("android:allowBackup=\"false\"", xml,
                "PlayerPrefs is a SharedPreferences file and holds the Phantom session; with " +
                "backup left at its default (true) it leaves the device with `adb backup` and " +
                "with cloud backup.");
            StringAssert.Contains("android:dataExtractionRules=", xml,
                "allowBackup=false does not cover device-to-device transfer on API 31+; that is " +
                "governed by the extraction rules only.");
        }
    }
}

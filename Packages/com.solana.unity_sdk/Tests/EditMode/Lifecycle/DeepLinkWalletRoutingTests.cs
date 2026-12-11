using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for "which protocol does this wallet speak?" (PATCHES.md "P16").
    /// Backpack has to leave the MWA path entirely; every other wallet has to stay on it.</summary>
    [Category("Lifecycle")]
    public class DeepLinkWalletRoutingTests
    {
        private const string PhantomPackage = "app.phantom";
        private const string BackpackPackage = "app.backpack.mobile";
        private const string BackpackStandalonePackage = "app.backpack.mobile.standalone";
        private const string JupiterPackage = "ag.jup.jupiter.android";
        private const string SolflarePackage = "com.solflare.mobile";
        private const string SeedVaultPackage = "com.solanamobile.wallet";

        [TestCase(PhantomPackage, MobileWalletRoute.PhantomDeepLink)]
        [TestCase(BackpackPackage, MobileWalletRoute.BackpackDeepLink)]
        [TestCase(BackpackStandalonePackage, MobileWalletRoute.BackpackDeepLink)]
        [TestCase(JupiterPackage, MobileWalletRoute.Auto)]
        [TestCase(SolflarePackage, MobileWalletRoute.Auto)]
        [TestCase(SeedVaultPackage, MobileWalletRoute.Auto)]
        [TestCase("", MobileWalletRoute.Auto)]
        [TestCase(null, MobileWalletRoute.Auto)]
        public void RouteForPickedWallet_SendsOnlyTheTwoDeeplinkWalletsOffTheMwaPath(
            string package, MobileWalletRoute expected)
        {
            Assert.AreEqual(expected, SolanaWalletAdapter.RouteForPickedWallet(package),
                $"{package ?? "<null>"} routed wrong. Jupiter and Seed Vault answer MWA in seconds " +
                "— diverting them would break wallets that work today; Backpack never answers it.");
        }

        private static MobileWalletRoute Resolve(bool phantomSession, bool backpackSession,
            string cachedPackage, MobileWalletRouteContext context)
        {
            var method = typeof(SolanaWalletAdapter).GetMethod("ResolveMobileWalletRoute",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new[] { typeof(bool), typeof(bool), typeof(string), typeof(MobileWalletRouteContext) },
                null);
            Assert.IsNotNull(method,
                "SolanaWalletAdapter must expose the pure ResolveMobileWalletRoute(bool, bool, " +
                "string, MobileWalletRouteContext): the live one reads PlayerPrefs, so the decision " +
                "itself has to be separable to be pinned.");
            return (MobileWalletRoute)method.Invoke(null,
                new object[] { phantomSession, backpackSession, cachedPackage, context });
        }

        [Test]
        public void AStoredSession_WinsOverTheRememberedPackage()
        {
            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink,
                Resolve(true, false, BackpackStandalonePackage, MobileWalletRouteContext.ConnectCeremony),
                "A session is PROOF the deeplink works; the remembered package is only a guess.");
            Assert.AreEqual(MobileWalletRoute.BackpackDeepLink,
                Resolve(false, true, PhantomPackage, MobileWalletRouteContext.ConnectCeremony));
        }

        [Test]
        public void WithNoSession_TheRememberedPackageDecidesInAConnectCeremony()
        {
            Assert.AreEqual(MobileWalletRoute.BackpackDeepLink,
                Resolve(false, false, BackpackStandalonePackage, MobileWalletRouteContext.ConnectCeremony));
            Assert.AreEqual(MobileWalletRoute.PhantomDeepLink,
                Resolve(false, false, PhantomPackage, MobileWalletRouteContext.ConnectCeremony));
            Assert.AreEqual(MobileWalletRoute.Auto,
                Resolve(false, false, JupiterPackage, MobileWalletRouteContext.ConnectCeremony));
            Assert.AreEqual(MobileWalletRoute.Auto,
                Resolve(false, false, null, MobileWalletRouteContext.ConnectCeremony));
        }

        [Test]
        public void OnAnUnattendedResume_TheRememberedPackageAloneNeverOpensAWallet()
        {
            // Without a session the deeplink route means CONNECTING, which opens the wallet app —
            // and nobody is watching at app launch (PATCHES.md #32).
            Assert.AreEqual(MobileWalletRoute.Auto,
                Resolve(false, false, BackpackStandalonePackage, MobileWalletRouteContext.UnattendedResume));
            Assert.AreEqual(MobileWalletRoute.Auto,
                Resolve(false, false, PhantomPackage, MobileWalletRouteContext.UnattendedResume));

            // A session, on the other hand, resumes silently — that is the whole point of storing it.
            Assert.AreEqual(MobileWalletRoute.BackpackDeepLink,
                Resolve(false, true, null, MobileWalletRouteContext.UnattendedResume));
        }

        [Test]
        public void BackpackDeepLink_IsTornDownLikePhantomsIs()
        {
            // SolanaWalletAdapter.Teardown pattern-matches PhantomDeepLink; Backpack is only
            // released because it DERIVES from it. Verified, not assumed — a sibling class would
            // leak Application.deepLinkActivated handlers and eat the next wallet's callback.
            Assert.IsTrue(typeof(PhantomDeepLink).IsAssignableFrom(typeof(BackpackDeepLink)),
                "BackpackDeepLink must derive from PhantomDeepLink, or Teardown() silently skips it.");
        }

        [Test]
        public void BackpackWalletOptions_DeriveFromPhantomsSoTheSceneCanCarryThem()
            => Assert.IsTrue(typeof(PhantomWalletOptions).IsAssignableFrom(typeof(BackpackWalletOptions)));

        [Test]
        public void AdapterOptions_ExposeABackpackSlot()
            => Assert.IsNotNull(typeof(SolanaWalletAdapterOptions).GetField("backpackWalletOptions"),
                "Bootstrap.unity serialises this field; without it Backpack would fall back to the " +
                "built-in defaults and show the SDK's own metadata on its Connect screen.");
    }
}

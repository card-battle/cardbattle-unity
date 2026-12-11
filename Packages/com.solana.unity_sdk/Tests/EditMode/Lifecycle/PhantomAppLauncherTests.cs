using System;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for <see cref="PhantomAppLauncher"/> (PATCHES.md #43). Only the
    /// routing DECISION is testable here — whether the intent actually bypasses the browser is a
    /// device fact, checked with logcat (`cmp=app.phantom`, no `com.android.chrome`).</summary>
    [Category("Lifecycle")]
    public class PhantomAppLauncherTests
    {
        // Literal, not MwaWalletIdentity.PhantomPackage: a rename must not drag the test along.
        private const string PhantomPackage = "app.phantom";
        private const string ConnectUrl = "https://phantom.app/ul/v1/connect?dapp_encryption_public_key=abc";

        [Test]
        public void PlanRoute_OnAndroid_TargetsPhantom()
        {
            Assert.AreEqual(PhantomLaunchRoute.TargetedIntent,
                PhantomAppLauncher.PlanRoute(ConnectUrl, PhantomPackage, isAndroidRuntime: true));
        }

        [Test]
        public void PlanRoute_OffAndroid_UsesSystemDefault()
        {
            Assert.AreEqual(PhantomLaunchRoute.SystemDefault,
                PhantomAppLauncher.PlanRoute(ConnectUrl, PhantomPackage, isAndroidRuntime: false));
        }

        [TestCase(null)]
        [TestCase("")]
        public void PlanRoute_BlankUrl_UsesSystemDefault(string url)
        {
            Assert.AreEqual(PhantomLaunchRoute.SystemDefault,
                PhantomAppLauncher.PlanRoute(url, PhantomPackage, isAndroidRuntime: true));
        }

        [TestCase(null)]
        [TestCase("")]
        public void PlanRoute_BlankPackage_UsesSystemDefault(string package)
        {
            Assert.AreEqual(PhantomLaunchRoute.SystemDefault,
                PhantomAppLauncher.PlanRoute(ConnectUrl, package, isAndroidRuntime: true));
        }

        // The five PhantomDeepLink call sites are fire-and-forget: a throw here would strand the
        // pending TaskCompletionSource until its timeout, so Open must swallow everything.
        [Test]
        public void Open_OffAndroid_FallsBackToSystemHandlerWithTheSameUrl()
        {
            string opened = null;
            Assert.DoesNotThrow(() => PhantomAppLauncher.Open(ConnectUrl, url => opened = url));
            Assert.AreEqual(ConnectUrl, opened, "the fallback must not rewrite the URL");
        }

        [Test]
        public void Open_WhenTheSystemHandlerThrows_DoesNotPropagate()
        {
            Assert.DoesNotThrow(() =>
                PhantomAppLauncher.Open(ConnectUrl, _ => throw new InvalidOperationException("boom")));
        }

        [Test]
        public void Open_WithBlankUrl_DoesNotThrow()
        {
            Assert.DoesNotThrow(() => PhantomAppLauncher.Open(null, _ => { }));
            Assert.DoesNotThrow(() => PhantomAppLauncher.Open(string.Empty, _ => { }));
        }

    }
}

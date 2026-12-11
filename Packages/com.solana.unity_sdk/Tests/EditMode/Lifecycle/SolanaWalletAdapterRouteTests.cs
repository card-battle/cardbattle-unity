using System;
using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the Android adapter choice (PATCHES.md #7, #15, #46). The
    /// load-bearing case is <c>Auto</c>: it is the default on every pre-existing call site, so if
    /// it ever started diverting to a deeplink path, every MWA wallet would break.</summary>
    [Category("Lifecycle")]
    public class SolanaWalletAdapterRouteTests
    {
        private static DeepLinkWalletKind InvokeDeepLinkWalletForRoute(MobileWalletRoute route)
        {
            var method = typeof(SolanaWalletAdapter)
                .GetMethod("DeepLinkWalletForRoute",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "SolanaWalletAdapter must expose a static DeepLinkWalletForRoute(MobileWalletRoute) " +
                "so the Android adapter choice is made at runtime from the user's wallet pick, " +
                "not by a compile-time #if.");
            return (DeepLinkWalletKind)method.Invoke(null, new object[] { route });
        }

        private static bool InvokeShouldUsePhantomDeepLink(MobileWalletRoute route)
            => InvokeDeepLinkWalletForRoute(route) == DeepLinkWalletKind.Phantom;

        [Test]
        public void ShouldUsePhantomDeepLink_IsTrue_ForPhantomDeepLinkRoute()
        {
            Assert.IsTrue(InvokeShouldUsePhantomDeepLink(MobileWalletRoute.PhantomDeepLink),
                "MobileWalletRoute.PhantomDeepLink must select PhantomDeepLink — this is the whole " +
                "point of the route, since Phantom re-shows its Connect screen on the MWA path.");
        }

        [Test]
        public void ShouldUsePhantomDeepLink_IsFalse_ForMobileWalletAdapterRoute()
        {
            Assert.IsFalse(InvokeShouldUsePhantomDeepLink(MobileWalletRoute.MobileWalletAdapter),
                "MobileWalletRoute.MobileWalletAdapter must keep the Mobile Wallet Adapter path " +
                "(Solflare / Seed Vault / anything the in-app picker lists).");
        }

        [Test]
        public void ShouldUsePhantomDeepLink_IsFalse_ForAuto()
        {
            Assert.IsFalse(InvokeShouldUsePhantomDeepLink(MobileWalletRoute.Auto),
                "Auto is the default for every call site that predates the route parameter, so it " +
                "must reproduce the pre-patch behavior exactly: Mobile Wallet Adapter.");
        }

        [Test]
        public void ShouldUsePhantomDeepLink_IsFalse_ForEveryRouteExceptPhantomDeepLink()
        {
            // Guards against a future route being added and silently defaulting into the deeplink
            // branch (which only Phantom can service).
            foreach (MobileWalletRoute route in Enum.GetValues(typeof(MobileWalletRoute)))
            {
                if (route == MobileWalletRoute.PhantomDeepLink) continue;
                Assert.IsFalse(InvokeShouldUsePhantomDeepLink(route),
                    $"{route} must not select the Phantom deeplink adapter.");
            }
        }

        [Test]
        public void DeepLinkWalletForRoute_MapsBackpackRouteToBackpack()
        {
            Assert.AreEqual(DeepLinkWalletKind.Backpack,
                InvokeDeepLinkWalletForRoute(MobileWalletRoute.BackpackDeepLink),
                "Backpack declares solana-wallet: but never answers an MWA association, so its " +
                "route must build BackpackDeepLink — not the Phantom one, whose options would " +
                "aim the connect URL at phantom.app.");
        }

        [Test]
        public void DeepLinkWalletForRoute_MapsAutoAndMwaToNone()
        {
            Assert.AreEqual(DeepLinkWalletKind.None,
                InvokeDeepLinkWalletForRoute(MobileWalletRoute.Auto));
            Assert.AreEqual(DeepLinkWalletKind.None,
                InvokeDeepLinkWalletForRoute(MobileWalletRoute.MobileWalletAdapter));
        }

        [Test]
        public void SolanaWalletAdapter_Constructor_TakesAnOptionalRouteParameter()
        {
            // Pins the "no existing caller has to change" contract: every pre-existing call site
            // passes fewer arguments, so the route has to sit at the END and be optional. It is
            // now second-to-last — the route CONTEXT (PATCHES.md #32) was appended after it,
            // which leaves every positional call up to the route working exactly as before.
            var parameters = typeof(SolanaWalletAdapter).GetConstructors()[0].GetParameters();
            var route = parameters[parameters.Length - 2];
            var context = parameters[parameters.Length - 1];

            Assert.AreEqual(typeof(MobileWalletRoute), route.ParameterType,
                "The route must stay at the end of the constructor, ahead of the context only.");
            Assert.IsTrue(route.IsOptional, "The route parameter must be optional.");
            Assert.AreEqual(MobileWalletRoute.Auto, (MobileWalletRoute)route.DefaultValue,
                "The route parameter must default to Auto (= the pre-patch Mobile Wallet Adapter path).");

            Assert.AreEqual(typeof(MobileWalletRouteContext), context.ParameterType);
            Assert.IsTrue(context.IsOptional, "The context parameter must be optional too.");
            Assert.AreEqual(MobileWalletRouteContext.ConnectCeremony,
                (MobileWalletRouteContext)context.DefaultValue,
                "A caller that says nothing is a user-driven connect — the permissive case. Only " +
                "the resume path opts into the restricted one, and it does so explicitly.");
        }
    }
}

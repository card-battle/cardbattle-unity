using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #33: a login that fails never becomes
    /// <c>Web3.WalletBase</c>, so nothing ever calls <c>Logout()</c> on its adapter — and the two
    /// Unity-global handlers its ctor registered used to survive it, one set per retry.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkTeardownTests
    {
        private readonly List<PhantomDeepLink> _built = new();

        [TearDown]
        public void TearDown()
        {
            // Never leave a subscription behind for the next test, whatever this one asserted.
            foreach (var wallet in _built) wallet.Teardown();
            _built.Clear();
        }

        private PhantomDeepLink NewWallet()
        {
            var wallet = new PhantomDeepLink(new PhantomWalletOptions(), RpcCluster.DevNet);
            _built.Add(wallet);
            return wallet;
        }

        /// <summary>Counts the subscribers on a Unity static event by reading its backing field —
        /// the only way to observe the leak the review reported.</summary>
        private static int CountSubscribers(string eventName)
        {
            var field = typeof(Application).GetField(eventName,
                            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                        ?? typeof(Application).GetField("m_" + eventName,
                            BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(field,
                $"Could not reach Application.{eventName}'s backing field. Static delegate " +
                $"fields on Application: {string.Join(", ", DelegateFieldNames())}.");
            var handlers = field.GetValue(null) as Delegate;
            return handlers?.GetInvocationList().Length ?? 0;
        }

        private static IEnumerable<string> DelegateFieldNames()
        {
            foreach (var field in typeof(Application).GetFields(
                         BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
                if (typeof(Delegate).IsAssignableFrom(field.FieldType))
                    yield return field.Name;
        }

        [Test]
        public void Constructor_SubscribesBothGlobalHandlers()
        {
            var deepLinkBefore = CountSubscribers("deepLinkActivated");
            var focusBefore = CountSubscribers("focusChanged");

            NewWallet();

            Assert.AreEqual(deepLinkBefore + 1, CountSubscribers("deepLinkActivated"),
                "precondition for the leak test: the ctor really does subscribe.");
            Assert.AreEqual(focusBefore + 1, CountSubscribers("focusChanged"));
        }

        /// <summary>THE regression: three failed logins in a row, each building an adapter that is
        /// then thrown away. The subscriber count must come back to where it started.</summary>
        [Test]
        public void ThreeFailedLogins_LeaveNoHandlersBehind()
        {
            var deepLinkBefore = CountSubscribers("deepLinkActivated");
            var focusBefore = CountSubscribers("focusChanged");

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var wallet = NewWallet();
                wallet.Teardown();

                Assert.AreEqual(deepLinkBefore, CountSubscribers("deepLinkActivated"),
                    $"After failed login #{attempt + 1} a deep-link handler is still registered. " +
                    "Every retry adds another, and each one reacts to Phantom's callbacks with " +
                    "the state of a dead login attempt.");
                Assert.AreEqual(focusBefore, CountSubscribers("focusChanged"),
                    $"After failed login #{attempt + 1} a focus handler is still registered.");
            }
        }

        [Test]
        public void Teardown_IsIdempotent()
        {
            var deepLinkBefore = CountSubscribers("deepLinkActivated");
            var wallet = NewWallet();

            Assert.DoesNotThrow(() => wallet.Teardown());
            Assert.DoesNotThrow(() => wallet.Teardown(),
                "Teardown is called from several places (a failed login, then Logout); calling it " +
                "twice must be a no-op rather than a throw.");

            Assert.AreEqual(deepLinkBefore, CountSubscribers("deepLinkActivated"),
                "A second Teardown must not remove somebody else's handler either.");
        }

        [Test]
        public void Teardown_DisarmsThePendingOperation()
        {
            var wallet = NewWallet();
            var pending = typeof(PhantomDeepLink).GetField("_operationPending",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(pending, "PhantomDeepLink must still declare _operationPending.");
            pending.SetValue(wallet, true);

            wallet.Teardown();

            Assert.IsFalse((bool)pending.GetValue(wallet),
                "A torn-down adapter must not leave a watchdog believing a round-trip is still " +
                "in flight — it would abort nothing and log about an operation nobody awaits.");
        }

        /// <summary>SolanaWalletAdapter is what Web3 actually discards, so the door has to exist
        /// there too. Called by reflection: constructing the adapter needs a live platform.</summary>
        [Test]
        public void SolanaWalletAdapter_ExposesTeardown()
        {
            var method = typeof(SolanaWalletAdapter).GetMethod("Teardown",
                BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(method,
                "SolanaWalletAdapter must expose Teardown() — Web3.LoginWalletAdapter is the only " +
                "place that knows a login failed and the adapter is being dropped.");
            Assert.AreEqual(0, method.GetParameters().Length);
        }
    }
}

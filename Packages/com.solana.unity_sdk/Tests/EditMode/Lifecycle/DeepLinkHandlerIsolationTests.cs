using System;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the rule that no <c>Application.deepLinkActivated</c>
    /// subscriber may throw: the delegate is multicast, so one throwing subscriber silently
    /// starves every subscriber registered after it. Diagnosis: PATCHES.md #18-#20.</summary>
    [Category("Lifecycle")]
    public class DeepLinkHandlerIsolationTests
    {
        #region The mechanism: one throwing handler truncates the rest

        private event Action<string> FakeDeepLinkActivated;

        /// <summary>Documents the C# behaviour the whole bug rests on, so the diagnosis is not a
        /// story taken on trust: handlers run in registration order and the first exception stops
        /// the invocation list dead.</summary>
        [Test]
        public void MulticastDelegate_StopsInvokingHandlersAfterOneThrows()
        {
            var ranA = false;
            var ranC = false;

            FakeDeepLinkActivated = null;
            FakeDeepLinkActivated += _ => ranA = true;                                  // DeepLinkManager
            FakeDeepLinkActivated += _ => throw new InvalidOperationException("boom");  // Web3Auth
            FakeDeepLinkActivated += _ => ranC = true;                                  // PhantomDeepLink

            Assert.Throws<InvalidOperationException>(
                () => FakeDeepLinkActivated("thecollector://onPhantomConnected?data=x"));

            Assert.IsTrue(ranA, "The handler registered before the throwing one must have run.");
            Assert.IsFalse(ranC,
                "A handler registered AFTER a throwing one is never invoked — this is exactly " +
                "why Phantom's callback was lost. If this ever fails, the runtime changed and " +
                "the reasoning in PATCHES.md needs revisiting.");
        }

        #endregion

        #region Web3Auth must not break the chain

        private const string PhantomConnectCallback =
            "thecollector://onPhantomConnected?phantom_encryption_public_key=6Yq&nonce=8Ab&data=9Cd";

        private static bool InvokeShouldHandleDeepLink(string url)
        {
            var method = typeof(Web3Auth).GetMethod("ShouldHandleDeepLink",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "Web3Auth must expose a static ShouldHandleDeepLink(string) so the decision to " +
                "ignore a foreign deep link is testable without a live MonoBehaviour.");
            return (bool)method.Invoke(null, new object[] { url });
        }

        /// <summary>The exact URL that broke the chain on device.</summary>
        [Test]
        public void Web3Auth_ShouldHandleDeepLink_IsFalse_ForPhantomCallbackWithoutFragment()
        {
            Assert.IsFalse(InvokeShouldHandleDeepLink(PhantomConnectCallback));
        }

        [Test]
        public void Web3Auth_ShouldHandleDeepLink_IsFalse_ForNullEmptyOrUnparseableUrls()
        {
            Assert.IsFalse(InvokeShouldHandleDeepLink(null));
            Assert.IsFalse(InvokeShouldHandleDeepLink(string.Empty));
            Assert.IsFalse(InvokeShouldHandleDeepLink("not a url at all"));
            Assert.IsFalse(InvokeShouldHandleDeepLink("thecollector://x#"),
                "A bare '#' yields a one-character fragment that Remove(0, 1) empties — there is " +
                "no payload to parse, so it is not a Web3Auth reply either.");
        }

        /// <summary>The other half of the fix: Web3Auth's own replies must still be processed.
        /// If this ever goes false, social login stops receiving its callback.</summary>
        [Test]
        public void Web3Auth_ShouldHandleDeepLink_IsTrue_ForItsOwnFragmentCarryingReply()
        {
            Assert.IsTrue(InvokeShouldHandleDeepLink("myapp://auth#b64Params=eyJhIjoxfQ"));
            Assert.IsTrue(InvokeShouldHandleDeepLink("http://localhost#b64Params=eyJhIjoxfQ"));
        }

        /// <summary>End to end through the real subscriber, on an instance built without running
        /// Awake (the ctor subscribes player callbacks and restores a session). The Phantom URL
        /// must leave it silent — not throwing is the whole point.</summary>
        [Test]
        public void Web3Auth_OnDeepLinkActivated_DoesNotThrow_OnForeignCallback()
        {
            var web3Auth = (Web3Auth)FormatterServices.GetUninitializedObject(typeof(Web3Auth));
            var handler = typeof(Web3Auth).GetMethod("onDeepLinkActivated",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(handler, "Web3Auth must keep its onDeepLinkActivated(string) subscriber.");

            Assert.DoesNotThrow(() => InvokeUnwrapped(handler, web3Auth, PhantomConnectCallback));
        }

        /// <summary>Only the deepLinkActivated path may swallow: every direct caller of
        /// setResultUrl (editor debug hook, local webserver) keeps the old behaviour, so this pins
        /// that setResultUrl itself was left alone.</summary>
        [Test]
        public void Web3Auth_SetResultUrl_StillThrows_WhenCalledDirectlyWithoutFragment()
        {
            var web3Auth = (Web3Auth)FormatterServices.GetUninitializedObject(typeof(Web3Auth));

            Assert.Throws<ArgumentOutOfRangeException>(
                () => web3Auth.setResultUrl(new Uri(PhantomConnectCallback)));
        }

        #endregion

        #region PhantomDeepLink must not break the chain either

        private static object NewUninitializedPhantomDeepLink()
        {
            return FormatterServices.GetUninitializedObject(typeof(PhantomDeepLink));
        }

        private static MethodInfo PhantomHandler()
        {
            var handler = typeof(PhantomDeepLink).GetMethod("OnDeepLinkActivated",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(handler,
                "PhantomDeepLink must keep its OnDeepLinkActivated(string) subscriber.");
            return handler;
        }

        /// <summary>A null URL used to NullReference inside <c>DispatchDeepLink</c> and be caught
        /// one frame up; since PATCHES.md #41 the dispatcher branches on a null-safe host, so it is
        /// dropped without a sound. Containment itself is pinned by the next test.</summary>
        [Test]
        public void PhantomDeepLink_OnDeepLinkActivated_IsSilent_OnANullUrl()
        {
            Assert.DoesNotThrow(() =>
                InvokeUnwrapped(PhantomHandler(), NewUninitializedPhantomDeepLink(), null));

            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>A callback that reaches a parse branch and fails there (this instance has no
        /// wallet options) must be contained too. The operation is armed by hand or PATCHES.md
        /// #31's guard drops the callback first and nothing is tested.</summary>
        [Test]
        public void PhantomDeepLink_OnDeepLinkActivated_DoesNotRethrow_WhenParsingFails()
        {
            var wallet = NewUninitializedPhantomDeepLink();
            ArmConnectOperation(wallet);

            LogAssert.Expect(LogType.Error, new Regex(@"\[PhantomDeepLink\] Failed to handle deep link"));

            Assert.DoesNotThrow(() => InvokeUnwrapped(
                PhantomHandler(), wallet, TokenizedPhantomConnectCallback));
        }

        // Since PATCHES.md #41 the callback must echo the operation's token, so the armed token
        // and the URL below have to agree or the guard drops the callback and nothing is tested.
        private const string ArmedToken = "TokenOfTheOperationInFlight";

        private const string TokenizedPhantomConnectCallback =
            "thecollector://onPhantomConnected/" + ArmedToken +
            "?phantom_encryption_public_key=6Yq&nonce=8Ab&data=9Cd";

        private static void ArmConnectOperation(object wallet)
        {
            SetPhantomField(wallet, "_operationId", 1);
            SetPhantomField(wallet, "_operationKind", "connect");
            SetPhantomField(wallet, "_operationToken", ArmedToken);
            SetPhantomField(wallet, "_operationPending", true);
        }

        private static void SetPhantomField(object wallet, string name, object value)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare '{name}'.");
            field.SetValue(wallet, value);
        }

        #endregion

        // Reflection wraps whatever the target threw in TargetInvocationException; rethrow the
        // real one so Assert.Throws/DoesNotThrow judge the method, not the reflection layer.
        private static void InvokeUnwrapped(MethodInfo method, object target, string url)
        {
            try
            {
                method.Invoke(target, new object[] { url });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw e.InnerException;
            }
        }
    }
}

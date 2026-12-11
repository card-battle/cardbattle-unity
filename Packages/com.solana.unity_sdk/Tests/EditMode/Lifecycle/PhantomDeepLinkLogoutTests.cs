using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #39: <c>Logout()</c> used to deeplink out to Phantom
    /// BEFORE dropping local state, so "Switch wallet" opened the wallet the user was leaving, and
    /// a session already forgotten by <c>ForgetSessionIfUnusable</c> made it throw before any of the
    /// cleanup ran — leaving <c>Web3.WalletBase</c> on a dead wallet with the UI saying otherwise.
    /// </summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkLogoutTests
    {
        // Mirrors PhantomDeepLink's own private *PrefEntry consts (no InternalsVisibleTo here).
        private const string KeypairKey = "phantom-kp-session";
        private const string SessionIdKey = "phantom-session-id";
        private const string EncryptionPubKeyKey = "phantom-pk-encryption";
        private const string PublicKeyKey = "phantom-pk-session";

        private static readonly string[] SessionKeys =
            { KeypairKey, SessionIdKey, EncryptionPubKeyKey, PublicKeyKey };

        private readonly List<PhantomDeepLink> _built = new();

        [TearDown]
        public void TearDown()
        {
            // Logout() already tears down, but a test that asserted mid-way must not leak either.
            foreach (var wallet in _built) wallet.Teardown();
            _built.Clear();
            foreach (var key in SessionKeys) PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        private PhantomDeepLink NewWallet()
        {
            var wallet = new PhantomDeepLink(new PhantomWalletOptions(), RpcCluster.DevNet);
            _built.Add(wallet);
            return wallet;
        }

        private static void WriteStoredSession()
        {
            foreach (var key in SessionKeys) PlayerPrefs.SetString(key, "stale-" + key);
            PlayerPrefs.Save();
        }

        private static void AssertNoStoredSession(string because)
        {
            foreach (var key in SessionKeys)
                Assert.IsFalse(PlayerPrefs.HasKey(key), $"{key} survived. {because}");
        }

        private static FieldInfo Field(string name)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare {name}.");
            return field;
        }

        /// <summary>Same trick as PhantomDeepLinkTeardownTests: the handler leak is only observable
        /// on the backing field of the Unity static event.</summary>
        private static int CountSubscribers(string eventName)
        {
            var field = typeof(Application).GetField(eventName,
                            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                        ?? typeof(Application).GetField("m_" + eventName,
                            BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Could not reach Application.{eventName}'s backing field.");
            var handlers = field.GetValue(null) as Delegate;
            return handlers?.GetInvocationList().Length ?? 0;
        }

        /// <summary>THE regression. A fresh instance is exactly the invalidated-session state:
        /// <c>ForgetSessionIfUnusable</c> nulls both fields, and the old order then threw inside
        /// <c>KeyExchange(null, ...)</c> before a single line of cleanup ran.</summary>
        [Test]
        public void Logout_WithForgottenSession_CleansUpInsteadOfThrowing()
        {
            var deepLinkBefore = CountSubscribers("deepLinkActivated");
            var focusBefore = CountSubscribers("focusChanged");
            WriteStoredSession();
            var wallet = NewWallet();
            Assert.IsNull(Field("_phantomEncryptionPubKey").GetValue(wallet),
                "precondition: this is the state ForgetSessionIfUnusable leaves behind.");
            Assert.IsNull(Field("_sessionId").GetValue(wallet));

            Assert.DoesNotThrow(() => wallet.Logout(),
                "A logout on an already-invalidated session must not throw: the throw skipped " +
                "DestroySessionInfo/Teardown and was then swallowed by the caller's .Forget(), " +
                "so Web3.WalletBase stayed on a dead wallet while the UI said 'disconnected'.");

            AssertNoStoredSession("Logout must clear the stored session even when there is no " +
                                  "usable key material left to talk to Phantom with.");
            Assert.AreEqual(deepLinkBefore, CountSubscribers("deepLinkActivated"),
                "Logout must reach Teardown() and give back the deep-link handler.");
            Assert.AreEqual(focusBefore, CountSubscribers("focusChanged"),
                "Logout must reach Teardown() and give back the focus handler.");
        }

        /// <summary>The healthy path has to clean up just as completely — the in-memory half
        /// included, since the same instance can still be asked to sign.</summary>
        [Test]
        public void Logout_WithUsableSession_ClearsMemoryAndDisk()
        {
            WriteStoredSession();
            var wallet = NewWallet();
            Field("_sessionId").SetValue(wallet, "a-live-session");
            Field("_phantomEncryptionPubKey").SetValue(wallet, new byte[32]);

            Assert.DoesNotThrow(() => wallet.Logout());

            Assert.IsNull(Field("_sessionId").GetValue(wallet));
            Assert.IsNull(Field("_phantomEncryptionPubKey").GetValue(wallet));
            AssertNoStoredSession("Both halves of the session go, or the next login resumes what " +
                                  "the user just asked to leave.");
        }

        [Test]
        public void Logout_IsIdempotent()
        {
            var deepLinkBefore = CountSubscribers("deepLinkActivated");
            var wallet = NewWallet();

            Assert.DoesNotThrow(() => wallet.Logout());
            Assert.DoesNotThrow(() => wallet.Logout(),
                "SolanaWalletAdapter.DisconnectWallet and a later Teardown can both land here.");

            Assert.AreEqual(deepLinkBefore, CountSubscribers("deepLinkActivated"),
                "A second Logout must not remove somebody else's handler.");
        }

        /// <summary>The UX half of the fix, and the only half with no runtime tell: leaving the
        /// call in place would silently reopen Phantom on every "Switch wallet". Asserted against
        /// the source because <c>Application.OpenURL</c> cannot be observed from a test.</summary>
        [Test]
        public void Logout_StaysLocal_AndDoesNotOpenTheWallet()
        {
            // "Switch wallet" must not throw the user into the wallet they are leaving. The
            // Connect that follows was broken by the second intent racing Phantom's singleTask
            // teardown, not by the missing message — and P12 sends only one intent per attempt.
            var source = File.ReadAllText(FindPhantomDeepLinkSource());
            const string signature = "public override void Logout()";
            var start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.Greater(start, -1, $"Could not find `{signature}` in PhantomDeepLink.cs.");
            var end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
            Assert.Greater(end, start, "Could not find the end of Logout()'s body.");

            StringAssert.DoesNotContain("StartDisconnect", source.Substring(start, end - start),
                "Logout() must stay local: StartDisconnect is Application.OpenURL, which opens " +
                "the wallet the user just asked to leave.");
        }

        private static string FindPhantomDeepLinkSource()
        {
            var packages = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Packages"));
            var matches = Directory.GetFiles(packages, "PhantomDeepLink.cs",
                SearchOption.AllDirectories);
            Assert.AreEqual(1, matches.Length,
                $"Expected exactly one PhantomDeepLink.cs under {packages}, found " +
                $"{matches.Length}.");
            return matches[0];
        }
    }
}

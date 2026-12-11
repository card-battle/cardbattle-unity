using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for <c>PhantomDeepLink</c>'s "is this session still usable?"
    /// decision (PATCHES.md #13). Whitelist, not blacklist — both directions are pinned, because
    /// dropping the session on a plain decline (4001) costs the user two Connect taps.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkSessionInvalidationTests
    {
        private static bool IsSessionInvalid(string errorCode)
        {
            var method = typeof(PhantomDeepLink).GetMethod("IsSessionInvalidErrorCode",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static IsSessionInvalidErrorCode(string): the " +
                "difference between 'Phantom killed our session' and 'the user tapped Reject' is " +
                "the only thing standing between a self-healing route and either a permanent " +
                "error loop or a session thrown away on every hesitation.");
            return (bool)method.Invoke(null, new object[] { errorCode });
        }

        private static bool ForgetStoredSessionIfUnusable(string errorCode)
        {
            var method = typeof(PhantomDeepLink).GetMethod("ForgetStoredSessionIfUnusable",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static ForgetStoredSessionIfUnusable(string, string, string) " +
                "— the third argument is the wallet's session key prefix (PATCHES.md P16), without " +
                "which clearing one wallet's session would clear another's.");
            return (bool)method.Invoke(null, new object[] { "signTransaction", errorCode, "phantom" });
        }

        private static string PrefKey(string constName)
        {
            var field = typeof(PhantomDeepLink).GetField(constName,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare the const '{constName}'.");
            return (string)field.GetRawConstantValue();
        }

        private static readonly string[] SessionConstNames =
        {
            "TempKpPrefEntry",
            "SessionIdPrefEntry",
            "PhantomEncryptionPubKeyPrefEntry",
            "PhantomPublicKeyPrefEntry",
        };

        private static void WriteFakeSession()
        {
            foreach (var name in SessionConstNames)
                PlayerPrefs.SetString(PrefKey(name), "not-a-real-value");
            PlayerPrefs.Save();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var name in SessionConstNames)
                PlayerPrefs.DeleteKey(PrefKey(name));
            PlayerPrefs.Save();
        }

        // ---------------- classification ----------------

        [TestCase("4100", TestName = "4100 Unauthorized — the account/method is no longer authorized")]
        [TestCase("-32000", TestName = "-32000 Invalid Input — the session token we passed was rejected")]
        public void SessionFatalCodes_AreClassifiedAsSessionInvalid(string errorCode)
        {
            Assert.IsTrue(IsSessionInvalid(errorCode),
                $"Code {errorCode} means the stored session is dead. Keeping it makes ResolveRoute " +
                "pick the deeplink route again and the user sees the same error on every attempt.");
        }

        [Test]
        public void UserDecline4001_IsNotSessionInvalid()
        {
            Assert.IsFalse(IsSessionInvalid("4001"),
                "4001 is 'user rejected the request'. The session is perfectly fine — dropping it " +
                "would charge the user two extra Connect taps for changing their mind once.");
        }

        [TestCase("4900", TestName = "4900 Disconnected — a network fault, not a dead session")]
        [TestCase("-32002", TestName = "-32002 an approval dialog is already open")]
        [TestCase("-32003", TestName = "-32003 Transaction Rejected — the transaction is bad, not the session")]
        [TestCase("-32601", TestName = "-32601 Method Not Found — a reconnect cannot fix it")]
        [TestCase("-32603", TestName = "-32603 Internal Error — a reconnect cannot fix it")]
        public void OtherDocumentedCodes_AreNotSessionInvalid(string errorCode)
        {
            Assert.IsFalse(IsSessionInvalid(errorCode));
        }

        [Test]
        public void MissingOrUnknownCodes_AreNotSessionInvalid()
        {
            // Most error callbacks in practice carry no code at all (Back button, dropped intent),
            // and an unknown code is not evidence of anything. Default to keeping the session.
            Assert.IsFalse(IsSessionInvalid(null));
            Assert.IsFalse(IsSessionInvalid(string.Empty));
            Assert.IsFalse(IsSessionInvalid("   "));
            Assert.IsFalse(IsSessionInvalid("4002"));
            Assert.IsFalse(IsSessionInvalid("Unauthorized"));
        }

        // ---------------- on-disk effect ----------------

        [Test]
        public void SessionInvalidCode_DeletesEverySessionKey()
        {
            WriteFakeSession();

            Assert.IsTrue(ForgetStoredSessionIfUnusable("4100"),
                "A session-fatal code must report that it dropped the session.");

            foreach (var name in SessionConstNames)
                Assert.IsFalse(PlayerPrefs.HasKey(PrefKey(name)),
                    $"'{PrefKey(name)}' survived. Any leftover key can keep " +
                    "HasPhantomDeepLinkSession() true and re-route the next attempt into the dead " +
                    "deeplink session.");
        }

        [Test]
        public void UserDecline_LeavesTheSessionUntouched()
        {
            WriteFakeSession();

            Assert.IsFalse(ForgetStoredSessionIfUnusable("4001"));

            foreach (var name in SessionConstNames)
                Assert.IsTrue(PlayerPrefs.HasKey(PrefKey(name)),
                    $"'{PrefKey(name)}' was deleted on a plain user decline — the next transaction " +
                    "now costs a full reconnect instead of one tap.");
        }

        [Test]
        public void MissingCode_LeavesTheSessionUntouched()
        {
            WriteFakeSession();

            Assert.IsFalse(ForgetStoredSessionIfUnusable(null));
            Assert.IsFalse(ForgetStoredSessionIfUnusable(string.Empty));

            foreach (var name in SessionConstNames)
                Assert.IsTrue(PlayerPrefs.HasKey(PrefKey(name)));
        }
    }
}

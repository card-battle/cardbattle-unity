using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>PATCHES.md P16, round 2: the -103 message was reaching the popup and being thrown
    /// away. It arrived as <c>ErrorKind.ConnectFailed</c>, whose MessageData entry exists, so both
    /// title and message were overwritten and the silent wallet's NAME never reached the screen.
    /// These pin the narrow fix: one new kind reads its text from the runtime message, and every
    /// other kind still reads the catalogue.</summary>
    [Category("Lifecycle")]
    public class UnresponsiveWalletPopupTests
    {
        // Assembly-CSharp cannot be referenced from an asmdef, so the game types are reached by
        // name across the loaded assemblies — same approach as WalletSheetPickTests.
        private static Type GameType(string name)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => { try { return a.GetType(name); } catch { return null; } })
                .FirstOrDefault(t => t != null);
            Assert.IsNotNull(type, $"the game assembly must still declare {name}.");
            return type;
        }

        private static Type ErrorKindType() => GameType("LoginScene+ErrorKind");

        private static object Kind(string name)
        {
            var value = Enum.GetNames(ErrorKindType()).Contains(name)
                ? Enum.Parse(ErrorKindType(), name)
                : null;
            Assert.IsNotNull(value,
                $"LoginScene.ErrorKind must declare {name}. Without a kind of its own, the " +
                "unresponsive-wallet popup is indistinguishable from ConnectFailed and its text " +
                "gets replaced from MessageData.");
            return value;
        }

        private static string MessageIdFor(string kindName)
        {
            var method = GameType("LoginSceneUI").GetMethod("MessageIdFor",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "LoginSceneUI must expose a static MessageIdFor(ErrorKind): which kinds take their " +
                "popup text from the catalogue is the whole decision, and it has to be assertable " +
                "without a MessageManager in the scene.");
            return (string)method.Invoke(null, new[] { Kind(kindName) });
        }

        private static bool UsesRuntimeMessage(string kindName)
        {
            var method = GameType("LoginSceneUI").GetMethod("UsesRuntimeMessage",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "LoginSceneUI must expose a static UsesRuntimeMessage(ErrorKind): which kinds keep " +
                "their runtime MESSAGE is now a separate question from which id gives the title.");
            return (bool)method.Invoke(null, new[] { Kind(kindName) });
        }

        private static bool CanSwitchWallet(string kindName)
        {
            var method = GameType("LoginSceneUI").GetMethod("CanSwitchWallet",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "LoginSceneUI must expose a static CanSwitchWallet(ErrorKind).");
            return (bool)method.Invoke(null, new[] { Kind(kindName) });
        }

        // ---------------- the bug ----------------

        [Test]
        public void TheCatalogueEntryThatUsedToEatTheMessage_ReallyExists()
        {
            // The reason a plain ConnectFailed was not good enough. If this entry is ever removed
            // the fix below stops being load-bearing, and this test says so out loud.
            //
            // The catalogue moved: the Unity Localization migration (commit 3a3aa64) deleted
            // Assets/Configs/MessageData.asset and split it in two — ids became m_Key entries in
            // the String Table's Shared Data, the copy became m_Localized in the per-locale table.
            // This test kept reading the dead path and failed with FileNotFoundException, which is
            // a pass/fail for the wrong reason: it never got as far as asserting anything.
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            var keys = File.ReadAllText(Path.Combine(projectRoot, "Assets/Languages/Message_Strings Shared Data.asset"));
            var english = File.ReadAllText(Path.Combine(projectRoot, "Assets/Languages/Message_Strings_en.asset"));

            StringAssert.Contains("m_Key: LOGIN_CONNECT_FAILED", keys,
                "LoginSceneUI maps ConnectFailed to this id; a present entry overwrites BOTH title " +
                "and message, which is how the wallet's name was lost.");
            StringAssert.Contains("We couldn't connect your wallet", english,
                "this is the generic copy that replaced the message naming the wallet.");
        }

        // ---------------- the fix ----------------

        [Test]
        public void TheUnresponsiveKind_KeepsTheRuntimeMessage()
            => Assert.IsTrue(UsesRuntimeMessage("ConnectWalletUnresponsive"),
                "The runtime message is the only place the silent wallet's name appears, so the " +
                "catalogue _message must not replace it. P17 moved this decision off MessageIdFor, " +
                "which was also deciding the TITLE — see UnsupportedWalletNoticeTests.");

        [TestCase("ConnectFailed", "LOGIN_CONNECT_FAILED")]
        [TestCase("ConnectCancelled", "LOGIN_CONNECT_CANCELLED")]
        [TestCase("SignCancelled", "LOGIN_SIGN_CANCELLED")]
        [TestCase("SignFailed", "LOGIN_VERIFY_FAILED")]
        public void EveryOtherMappedKind_StillTakesItsTextFromTheCatalogue(string kindName, string id)
        {
            Assert.AreEqual(id, MessageIdFor(kindName),
                "The fix had to be one kind wide. Letting the runtime message win in general " +
                "would have rewritten the copy of every login error.");
            Assert.IsFalse(UsesRuntimeMessage(kindName));
        }

        [Test]
        public void PostAuthFailed_HasNoCatalogueEntry_AsBefore()
            => Assert.IsNull(MessageIdFor("PostAuthFailed"),
                "unchanged behaviour — it was never mapped.");

        [TestCase("ConnectWalletUnresponsive", true, TestName = "switching wallets is the actual fix")]
        [TestCase("ConnectFailed", true)]
        [TestCase("ConnectCancelled", true)]
        [TestCase("SignFailed", false)]
        [TestCase("SignCancelled", false)]
        [TestCase("PostAuthFailed", false)]
        public void OnlyTheConnectPhaseKinds_OfferSwitchWallet(string kindName, bool expected)
            => Assert.AreEqual(expected, CanSwitchWallet(kindName));

        // ---------------- the wiring that carries it there ----------------

        [Test]
        public void TheUnresponsiveFailure_HasItsOwnExceptionType()
        {
            var type = GameType("WalletConnect+WalletUnresponsiveException");
            Assert.IsTrue(typeof(Exception).IsAssignableFrom(type));
            Assert.IsFalse(typeof(OperationCanceledException).IsAssignableFrom(type),
                "A dead wallet is a failure, not a cancel: as an OperationCanceledException it " +
                "would be classified ConnectCancelled and, at Stage.SelectingWallet, silently " +
                "dropped with no popup at all.");
        }

        [Test]
        public void TheMessageNamesTheWallet()
        {
            var method = GameType("WalletConnect").GetMethod("UnresponsiveWalletMessage",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            var message = (string)method.Invoke(null, new object[] { "Backpack" });

            StringAssert.Contains("Backpack", message,
                "the name is the entire reason this message bypasses the catalogue.");
            StringAssert.Contains("different wallet", message,
                "it must point at the action that actually helps, not just 'try again'.");
        }

        [Test]
        public void LoginScene_ClassifiesTheUnresponsiveFailureAsItsOwnKind()
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            var source = File.ReadAllText(Path.Combine(projectRoot, "Assets/Scripts/Scenes/LoginScene.cs"));

            StringAssert.Contains("WalletConnect.WalletUnresponsiveException", source,
                "HandleWalletConnectError must branch on the type; a Debug.Log has no runtime tell, " +
                "so this is checked at source level the way PhantomDeepLinkLogoutTests does.");
            StringAssert.Contains("ErrorKind.ConnectWalletUnresponsive", source,
                "and it must map to the kind whose popup keeps the runtime message.");
        }
    }
}

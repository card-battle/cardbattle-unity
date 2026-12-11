using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>PATCHES.md P17. Two things at once: a wallet that answers no connect protocol is
    /// refused at the decision point instead of costing the user 11 seconds and a generic error,
    /// and the popup title stops being an ENUM NAME — P16 answered "which title" and "which
    /// message" with a single map, so every kind keeping a runtime message lost its title.</summary>
    [Category("Lifecycle")]
    public class UnsupportedWalletNoticeTests
    {
        private const string JupiterPackage = "ag.jup.jupiter.android";
        private const string SeedVaultPackage = "com.solanamobile.wallet";

        // Assembly-CSharp cannot be referenced from an asmdef, so the game types are reached by
        // name across the loaded assemblies — same approach as UnresponsiveWalletPopupTests.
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
            Assert.Contains(name, Enum.GetNames(ErrorKindType()),
                $"LoginScene.ErrorKind must declare {name}.");
            return Enum.Parse(ErrorKindType(), name);
        }

        private static MethodInfo StaticMethod(string typeName, string methodName)
        {
            var method = GameType(typeName).GetMethod(methodName,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, $"{typeName} must expose a static {methodName}.");
            return method;
        }

        private static string MessageIdFor(string kindName)
            => (string)StaticMethod("LoginSceneUI", "MessageIdFor").Invoke(null, new[] { Kind(kindName) });

        private static bool UiPredicate(string methodName, string kindName)
            => (bool)StaticMethod("LoginSceneUI", methodName).Invoke(null, new[] { Kind(kindName) });

        /// <summary>Where the message catalogue's ids live since the Unity Localization migration
        /// (commit 3a3aa64 deleted Assets/Configs/MessageData.asset). Keys only — the English copy
        /// is in the sibling Message_Strings_en.asset.</summary>
        private const string MessageCatalogueKeys = "Assets/Languages/Message_Strings Shared Data.asset";

        private static string ProjectFile(string relativePath)
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return File.ReadAllText(Path.Combine(projectRoot, relativePath));
        }

        /// <summary>The body of a member, by brace matching from its declaration — position in the
        /// file is not behaviour, so a test that scans "from here to the end" measures the wrong
        /// thing (the lesson of patch #96).</summary>
        private static string BodyAfter(string source, string declaration)
        {
            var at = source.IndexOf(declaration, StringComparison.Ordinal);
            Assert.Greater(at, -1, $"the source must still contain `{declaration}`.");

            var open = source.IndexOf('{', at);
            Assert.Greater(open, -1, $"`{declaration}` must be followed by a block.");

            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0)
                    return source.Substring(open, i - open + 1);
            }

            Assert.Fail($"unbalanced braces after `{declaration}`.");
            return null;
        }

        /// <summary>Code with its line comments removed. A "this branch must not call X" assertion
        /// has to read the CALLS — the comment right above it explains why X is wrong, and a test
        /// that trips over that prose is measuring text, not behaviour.</summary>
        private static string CodeOnly(string source)
            => string.Join("\n", source.Split('\n')
                .Select(line =>
                {
                    var comment = line.IndexOf("//", StringComparison.Ordinal);
                    return comment < 0 ? line : line.Substring(0, comment);
                }));

        // ---------------- step 1: which wallets cannot connect at all ----------------

        [TestCase(MwaWalletIdentity.BackpackPackage, true)]
        [TestCase(MwaWalletIdentity.BackpackStandalonePackage, true)]
        [TestCase(MwaWalletIdentity.PhantomPackage, false)]
        [TestCase(MwaWalletIdentity.SolflarePackage, false)]
        [TestCase(JupiterPackage, false)]
        [TestCase(SeedVaultPackage, false)]
        [TestCase("", false)]
        [TestCase((string)null, false)]
        public void OnlyBackpack_IsRefusedBeforeItIsOpened(string package, bool expected)
            => Assert.AreEqual(expected, MwaWalletIdentity.IsConnectUnsupported(package),
                "Both install variants are real Backpack builds and neither answers a connect. " +
                "Every other wallet must be untouched — this is a one-wallet block, not a policy.");

        [TestCase(MwaWalletIdentity.BackpackStandalonePackage, true)]
        [TestCase(MwaWalletIdentity.PhantomPackage, false)]
        public void TheAppLayerAsksWalletConnect_NotTheSdkDirectly(string package, bool expected)
            => Assert.AreEqual(expected,
                (bool)StaticMethod("WalletConnect", "IsConnectUnsupported")
                    .Invoke(null, new object[] { package }),
                "LoginScene depends on one app-level call, the way it does for the route " +
                "questions; the wrapper must agree with the SDK predicate.");

        // ---------------- step 2: refused at the decision point, nothing opened ----------------

        [Test]
        public void TheRefusalHappensBeforeAnythingIsAnnouncedOrOpened()
        {
            var body = CodeOnly(BodyAfter(ProjectFile("Assets/Scripts/Scenes/LoginScene.cs"),
                "UniTask<MobileWalletRoute?> DecideWalletRouteAsync()"));

            var blockAt = body.IndexOf("IsConnectUnsupported", StringComparison.Ordinal);
            var announceAt = body.IndexOf("AnnounceChosenWallet", StringComparison.Ordinal);
            Assert.Greater(blockAt, -1, "DecideWalletRouteAsync must ask whether the pick can connect.");
            Assert.Greater(announceAt, -1, "the announce must still be there for every other wallet.");
            Assert.Less(blockAt, announceAt,
                "Announcing first would remember the wallet, so the next login re-targets it " +
                "without ever showing the sheet again — and the announce is what moves the UI " +
                "into ConnectingWallet, i.e. the 11 seconds this patch exists to remove.");

            var guard = body.Substring(blockAt, announceAt - blockAt);
            StringAssert.Contains("return null", guard,
                "null is the answer the caller already treats as 'open no wallet at all'.");
            StringAssert.Contains("ErrorKind.ConnectWalletUnsupported", guard,
                "and the user has to be told, immediately, by the popup that kind selects.");
            StringAssert.DoesNotContain("AnnounceChosenWallet", guard);
            StringAssert.DoesNotContain("ConnectWalletForSignIn", guard,
                "nothing may open the wallet on this path — no intent, no deeplink.");
        }

        [Test]
        public void TheRefusalForgetsTheWallet_SoTheSheetAsksAgain()
        {
            var body = BodyAfter(ProjectFile("Assets/Scripts/Scenes/LoginScene.cs"),
                "UniTask<MobileWalletRoute?> DecideWalletRouteAsync()");
            StringAssert.Contains("ForgetBlockedWallet", body,
                "A remembered blocked wallet takes WalletPickPlan's UseRemembered path forever, " +
                "so the sheet would never ask again and the popup would be the whole app.");
        }

        [Test]
        public void TheMessageNamesTheWallet_AndPointsAtChoosingAnother()
        {
            var message = (string)StaticMethod("WalletConnect", "UnsupportedWalletMessage")
                .Invoke(null, new object[] { "Backpack" });

            StringAssert.Contains("Backpack", message,
                "naming the wallet is why this sentence is built at runtime at all.");
            StringAssert.Contains("choose another wallet", message,
                "and it must point at the one action that works — not at trying again.");
        }

        // ---------------- step 3: the title was an enum name ----------------

        [TestCase("ConnectWalletUnresponsive", "LOGIN_WALLET_UNRESPONSIVE")]
        [TestCase("ConnectWalletUnsupported", "LOGIN_WALLET_UNSUPPORTED")]
        public void TheRuntimeMessageKinds_StillTakeTheirTITLEFromTheCatalogue(string kindName, string id)
            => Assert.AreEqual(id, MessageIdFor(kindName),
                "THE BUG: with no catalogue id the title fell back to kind.ToString() and the " +
                "popup was headed with the enum name. Keeping the runtime MESSAGE must not cost " +
                "the title.");

        [Test]
        public void EveryKindBarPostAuthFailed_HasATitleInTheCatalogue()
        {
            var unmapped = Enum.GetNames(ErrorKindType())
                .Where(name => MessageIdFor(name) == null)
                .ToArray();

            Assert.AreEqual(new[] { "PostAuthFailed" }, unmapped,
                "PostAuthFailed is the one kind with no designed entry yet, so it is the only " +
                "kind that may still fall back to its own name. Any other name in this list is " +
                "an enum identifier on a user's screen.");
        }

        [TestCase("ConnectWalletUnresponsive", true)]
        [TestCase("ConnectWalletUnsupported", true)]
        [TestCase("ConnectFailed", false, TestName = "the runtime message must NOT win for ConnectFailed")]
        [TestCase("ConnectCancelled", false)]
        [TestCase("SignFailed", false)]
        [TestCase("SignCancelled", false)]
        [TestCase("PostAuthFailed", false)]
        public void OnlyTheWalletNamingKinds_KeepTheRuntimeMessage(string kindName, bool expected)
            => Assert.AreEqual(expected, UiPredicate("UsesRuntimeMessage", kindName),
                "Letting the runtime message win in general would rewrite the copy of every " +
                "login error — the exact thing the P16 review warned about.");

        [Test]
        public void TheCatalogueMessageIsStillThere_WhenTheRuntimeOneIsEmpty()
        {
            var body = BodyAfter(ProjectFile("Assets/Scripts/UI/Scene/LoginScene/LoginSceneUI.cs"),
                "private void HandleLoginError(");
            StringAssert.Contains("!UsesRuntimeMessage(kind) || string.IsNullOrEmpty(popupMessage)", body,
                "An empty runtime message would otherwise show an empty popup body — the " +
                "catalogue entry is the floor, not a competitor.");
        }

        // ---------------- step 3: one button, and it is not "Try again" ----------------

        [TestCase("ConnectWalletUnsupported", true)]
        [TestCase("ConnectWalletUnresponsive", false)]
        [TestCase("ConnectFailed", false)]
        [TestCase("ConnectCancelled", false)]
        [TestCase("SignFailed", false)]
        public void RetryIsPointless_ForTheUnsupportedWalletOnly(string kindName, bool expected)
            => Assert.AreEqual(expected, UiPredicate("RetryIsPointless", kindName),
                "Retrying a wallet that answers no protocol cannot ever succeed; retrying any " +
                "other failure can.");

        [Test]
        public void TheUnsupportedPopup_IsANoticeWithOneCloseButton()
        {
            Assert.IsFalse(UiPredicate("CanSwitchWallet", "ConnectWalletUnsupported"),
                "CanSwitchWallet means 'Switch wallet BESIDE Try again' — this kind has no Try " +
                "again to sit beside, it has one close-only button instead.");

            var source = ProjectFile("Assets/Scripts/UI/Scene/LoginScene/LoginSceneUI.cs");
            Assert.AreEqual("Close",
                (string)GameType("LoginSceneUI")
                    .GetField("CloseLabel",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                    ?.GetRawConstantValue(),
                "the label the popup shows, pinned so this test cannot drift from it.");

            var branch = CodeOnly(BodyAfter(source, "if (RetryIsPointless(kind))"));
            StringAssert.Contains("confirmText: CloseLabel", branch);
            StringAssert.Contains("onConfirm: null", branch,
                "PopupConfirm.OnAction1Clicked is `_onAction1?.Invoke(); Close();` — a null " +
                "handler is exactly a button that only closes.");
            StringAssert.DoesNotContain("confirmText2", branch, "one button, not two.");
            StringAssert.DoesNotContain("Retry", branch, "and no Try again on any of them.");
            StringAssert.DoesNotContain("SwitchWallet", branch,
                "THE REGRESSION TO CATCH: SwitchWallet toasts 'Wallet disconnected' and clears " +
                "the saved session, but this popup fires BEFORE the announce — no wallet was " +
                "ever connected, so that toast would be a false statement to the user.");
        }

        // ---------------- step 4: the two catalogue entries ----------------

        // The catalogue moved: MessageData.asset was deleted by the Unity Localization migration
        // and its ids now live as m_Key entries in the String Table's Shared Data. This test kept
        // reading the dead path, so it failed with FileNotFoundException — for the wrong reason,
        // which hid the fact that these two ids had never been carried across at all.
        [TestCase("LOGIN_WALLET_UNSUPPORTED")]
        [TestCase("LOGIN_WALLET_UNRESPONSIVE")]
        public void TheCatalogueEntryExists(string id)
        {
            var shared = ProjectFile(MessageCatalogueKeys);
            StringAssert.Contains($"m_Key: {id}", shared,
                "MessageIdFor points every popup at this id; a missing entry sends the title " +
                "straight back to the enum name.");
            StringAssert.Contains($"m_Key: {id}_TITLE", shared,
                "the TITLE half is the one that actually reaches the screen for these kinds — " +
                "their MESSAGE is the runtime one (see RuntimeMessageKinds).");
        }
    }
}

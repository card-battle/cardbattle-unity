using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>P13: the wallet is asked through Android's OWN picker (ACTION_PICK_ACTIVITY), which
    /// answers with a ComponentName instead of launching. Covers the pure half — parsing the
    /// answer and deciding what to do about it — plus source-level guards, because the JNI half
    /// and the picker itself have no tell in the Editor.</summary>
    [Category("Lifecycle")]
    public class SystemWalletPickerTests
    {
        private static string SdkRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..",
            "Packages", "com.solana.unity_sdk"));

        // ---------------- the answer, parsed ----------------

        [Test]
        public void ParseResult_ReadsAPickedPackage()
        {
            var pick = SystemWalletPicker.ParseResult("picked:app.phantom");
            Assert.AreEqual(SystemWalletPickStatus.Picked, pick.Status);
            Assert.AreEqual("app.phantom", pick.Package);
        }

        [Test]
        public void ParseResult_ReadsACancel()
        {
            var pick = SystemWalletPicker.ParseResult("cancelled");
            Assert.AreEqual(SystemWalletPickStatus.Cancelled, pick.Status);
            Assert.IsNull(pick.Package);
        }

        [Test]
        public void ParseResult_ReadsAnUnavailablePicker()
            => Assert.AreEqual(SystemWalletPickStatus.Unavailable,
                SystemWalletPicker.ParseResult("unavailable").Status);

        [Test]
        public void ParseResult_ReadsPendingAsNotAnAnswerYet()
        {
            Assert.AreEqual(SystemWalletPickStatus.Pending,
                SystemWalletPicker.ParseResult("pending").Status);
            Assert.IsTrue(SystemWalletPicker.IsPending("pending"),
                "A resume that happens while the picker is still up must be ignorable.");
            Assert.IsFalse(SystemWalletPicker.IsPending("picked:app.phantom"));
            Assert.IsFalse(SystemWalletPicker.IsPending(null),
                "null is the login abandoning the pick, not the picker still being up.");
        }

        [Test]
        public void ParseResult_TreatsNullAsTheLoginCancellingItsOwnPick()
            => Assert.AreEqual(SystemWalletPickStatus.Cancelled,
                SystemWalletPicker.ParseResult(null).Status,
                "CancelPending/SwitchWallet complete the pick with null; nothing may open.");

        [Test]
        public void ParseResult_TreatsAnUnreadableAnswerAsUnavailable_NeverAsPending()
        {
            // Pending is not a final state: guessing it for a broken answer would hang the login
            // on a resume that has already been and gone.
            foreach (var raw in new[] { "", "  ", "picked", "PICKED:app.phantom", "garbage", "0" })
            {
                Assert.AreEqual(SystemWalletPickStatus.Unavailable,
                    SystemWalletPicker.ParseResult(raw).Status,
                    $"'{raw}' must fall back, not wait.");
            }
        }

        [Test]
        public void ParseResult_TreatsAPickWithNoPackageAsACancel()
            => Assert.AreEqual(SystemWalletPickStatus.Cancelled,
                SystemWalletPicker.ParseResult("picked:").Status,
                "There is nothing to open, so nothing may be opened.");

        // ---------------- what the caller does about it ----------------

        [Test]
        public void OutcomeFor_OpensOnlyAWalletTheUserActuallyChose()
        {
            Assert.AreEqual(SystemWalletPickOutcome.OpenChosen,
                SystemWalletPicker.OutcomeFor(SystemWalletPickStatus.Picked));
            Assert.AreEqual(SystemWalletPickOutcome.NothingOpened,
                SystemWalletPicker.OutcomeFor(SystemWalletPickStatus.Cancelled));
        }

        [Test]
        public void OutcomeFor_FallsBackToAnUntargetedAssociation_WhenThereIsNoUsableAnswer()
        {
            // The B5 back road: no ACTION_PICK_ACTIVITY on this device (or an unreadable answer).
            // Android resolves the association itself — worse (2 taps later), never a dead end.
            foreach (var status in new[]
                     { SystemWalletPickStatus.Unavailable, SystemWalletPickStatus.Pending })
            {
                Assert.AreEqual(SystemWalletPickOutcome.UntargetedFallback,
                    SystemWalletPicker.OutcomeFor(status),
                    $"{status} must still log the user in.");
            }
        }

        [Test]
        public void EveryStatusHasAnOutcome()
        {
            foreach (SystemWalletPickStatus status in Enum.GetValues(typeof(SystemWalletPickStatus)))
                Assert.DoesNotThrow(() => SystemWalletPicker.OutcomeFor(status), status.ToString());
        }

        // ---------------- the picker is the SYSTEM's, and it opens nothing ----------------

        [Test]
        public void TheJavaSideAsksWithPickActivity_AndNeverWithAChooser()
        {
            var java = File.ReadAllText(Path.Combine(SdkRoot, "Runtime", "Plugins",
                "SolanaMobileStack", "Android", "WalletPickActivity.java"));

            StringAssert.Contains("ACTION_PICK_ACTIVITY", java,
                "ACTION_PICK_ACTIVITY is the whole patch: it answers instead of launching.");
            StringAssert.Contains("EXTRA_INTENT", java,
                "Without EXTRA_INTENT the picker lists every launchable app, not the wallets.");
            StringAssert.Contains("MwaChooserHelper.WALLET_PROBE_URI", java,
                "The picker must filter by the SAME probe the scan uses, or it can offer a " +
                "wallet the scan never saw.");
            StringAssert.Contains("startActivityForResult", java,
                "The answer comes back as a result, which is what makes it a pure question.");

            foreach (var banned in new[] { "ACTION_CHOOSER", "createChooser", "UnitySendMessage" })
            {
                StringAssert.DoesNotContain(banned, java,
                    $"{banned} is how P3/P4/P10/P12 had to race the launch: the chooser decides " +
                    "and launches at once, and its answer arrives while Unity is paused.");
            }

            StringAssert.Contains("SystemWalletPicker", File.ReadAllText(Path.Combine(
                    Application.dataPath, "Scripts", "Scenes", "LoginScene.cs")),
                "One vocabulary for both ways of asking, and one outcome table.");
        }

        [Test]
        public void TheManifestDeclaresThePickActivity_Unexported()
        {
            var manifest = Path.Combine(Application.dataPath, "Plugins", "Android",
                "AndroidManifest.xml");
            Assert.IsTrue(File.Exists(manifest), $"Expected an AndroidManifest.xml at {manifest}.");

            var xml = File.ReadAllText(manifest);
            var start = xml.IndexOf("com.solana.unity.mwa.WalletPickActivity",
                StringComparison.Ordinal);
            Assert.Greater(start, -1,
                "Without a manifest entry the pick activity cannot start at all.");

            var end = xml.IndexOf("/>", start, StringComparison.Ordinal);
            Assert.Greater(end, start, "The <activity> element must be closed.");
            var element = xml.Substring(start, end - start);

            StringAssert.Contains("android:exported=\"false\"", element,
                "Only this app may ask which wallet.");
            StringAssert.Contains("Translucent", element,
                "The activity draws nothing; an opaque theme would flash a blank screen.");
        }

        [Test]
        public void TheManifestDeclaresPackageVisibilityForTheScan()
        {
            // The scan and the manifest are ONE guard: PackageManager only answers for what
            // <queries> makes visible, so asserting either half alone can stay green while the
            // picker lists a single wallet.
            var java = File.ReadAllText(Path.Combine(SdkRoot, "Runtime", "Plugins",
                "SolanaMobileStack", "Android", "MwaChooserHelper.java"));

            StringAssert.Contains("queryWalletPackages", java);
            StringAssert.Contains("queryIntentActivities", java,
                "The scan must go through PackageManager; nothing else can answer without a launch.");

            // Without this, API 30+ filters queryIntentActivities down to the packages declared
            // one by one — so the picker would list Phantom alone and quietly hide every other
            // installed wallet. This is package VISIBILITY, not a permission.
            var manifest = Path.GetFullPath(Path.Combine(Application.dataPath, "Plugins",
                "Android", "AndroidManifest.xml"));
            Assert.IsTrue(File.Exists(manifest), $"Expected an AndroidManifest.xml at {manifest}.");

            var xml = File.ReadAllText(manifest);
            var queriesStart = xml.IndexOf("<queries>", System.StringComparison.Ordinal);
            var queriesEnd = xml.IndexOf("</queries>", System.StringComparison.Ordinal);
            Assert.Greater(queriesStart, -1, "The manifest must declare a <queries> element.");
            Assert.Greater(queriesEnd, queriesStart, "The <queries> element must be closed.");

            var queries = xml.Substring(queriesStart, queriesEnd - queriesStart);
            StringAssert.Contains("<intent>", queries,
                "A <package> list alone cannot answer 'which wallets handle solana-wallet://'.");
            StringAssert.Contains("android:scheme=\"solana-wallet\"", queries);
        }

        // ---------------- no fifth round: nothing waits on a clock ----------------

        [Test]
        public void TheWalletPickFlowHasNoTimerAndNoPoll()
        {
            // Four rounds (plans P3/P4/P10/P12) died on timing, and each one's "settle wait" was
            // added to make the run before it work. The answer is read on resume, never awaited.
            var loginScene = File.ReadAllText(Path.Combine(Application.dataPath, "Scripts",
                "Scenes", "LoginScene.cs"));

            var from = loginScene.IndexOf("private async UniTask<MobileWalletRoute?> DecideWalletRouteAsync",
                StringComparison.Ordinal);
            var to = loginScene.IndexOf("private async UniTask StartConnecting",
                StringComparison.Ordinal);
            Assert.Greater(from, -1, "DecideWalletRouteAsync is the pick flow's entry point.");
            Assert.Greater(to, from, "The pick methods must precede StartConnecting.");

            var pickFlow = loginScene.Substring(from, to - from);
            foreach (var banned in new[]
                     { "Delay", "WaitForSeconds", "WaitUntil", "Sleep", "Time.time", "Stopwatch" })
            {
                StringAssert.DoesNotContain(banned, pickFlow,
                    $"The wallet pick must not wait on {banned}. If it has to, the assumption " +
                    "that ACTION_PICK_ACTIVITY answers before the app resumes is wrong, and " +
                    "that is a design problem, not a timing one.");
            }

            var picker = File.ReadAllText(Path.Combine(SdkRoot, "Runtime", "codebase",
                "SolanaMobileStack", "SystemWalletPicker.cs"));
            foreach (var banned in new[] { "Delay", "WaitForSeconds", "Sleep", "Stopwatch" })
                StringAssert.DoesNotContain(banned, picker, $"SystemWalletPicker must not use {banned}.");
        }

    }
}

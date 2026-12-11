using System;
using System.Collections.Generic;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for P12's sequential wallet pick: the scan's wire format
    /// (<see cref="MwaInstalledWallets"/>), the decision (<see cref="WalletPickPlan"/>), and the
    /// protocol that follows from it (<c>SolanaWalletAdapter.RouteForPickedWallet</c>).
    ///
    /// These exist because the three previous attempts (plans P3/P4/P10) all failed on the same
    /// thing: the question "which wallet" and the act of opening one were the same event, so the
    /// answer arrived too late to use. Splitting them is only safe if the decision half is
    /// provably correct without a device — which is what this file pins down.</summary>
    [Category("Lifecycle")]
    public class WalletPickPlanTests
    {
        private static readonly InstalledWallet Phantom =
            new(MwaWalletIdentity.PhantomPackage, "Phantom");

        private static readonly InstalledWallet Solflare =
            new(MwaWalletIdentity.SolflarePackage, "Solflare");

        private static readonly InstalledWallet Backpack =
            new(MwaWalletIdentity.BackpackPackage, "Backpack");

        private static IReadOnlyList<InstalledWallet> Wallets(params InstalledWallet[] wallets)
            => wallets;

        // ---------------- the scan's wire format ----------------

        [Test]
        public void ParseWalletList_ReadsPackageAndLabel()
        {
            var wallets = MwaInstalledWallets.ParseWalletList(
                "app.phantom|Phantom\ncom.solflare.mobile|Solflare\n");

            Assert.AreEqual(2, wallets.Count);
            Assert.AreEqual("app.phantom", wallets[0].Package);
            Assert.AreEqual("Phantom", wallets[0].Label);
            Assert.AreEqual("com.solflare.mobile", wallets[1].Package);
            Assert.AreEqual("Solflare", wallets[1].Label);
        }

        [Test]
        public void ParseWalletList_IsEmpty_WhenTheScanFoundNothing()
        {
            // The Java side returns "" for every failure, so this is the shape of "no answer"
            // as well as "no wallet" — both must come back as an empty list, never a throw.
            Assert.AreEqual(0, MwaInstalledWallets.ParseWalletList(null).Count);
            Assert.AreEqual(0, MwaInstalledWallets.ParseWalletList(string.Empty).Count);
            Assert.AreEqual(0, MwaInstalledWallets.ParseWalletList("\n\n  \n").Count);
        }

        [Test]
        public void ParseWalletList_FallsBackToThePackage_WhenTheLabelIsMissing()
        {
            // A wallet with no readable label must still be listable: the user can pick it, and
            // the package name is at least true. Dropping the row would hide an installed wallet.
            var wallets = MwaInstalledWallets.ParseWalletList("app.phantom|\ncom.unknown.wallet\n");

            Assert.AreEqual(2, wallets.Count);
            Assert.AreEqual("app.phantom", wallets[0].Label);
            Assert.AreEqual("com.unknown.wallet", wallets[1].Label);
        }

        [Test]
        public void ParseWalletList_DropsDuplicatePackages()
        {
            // One package can expose several matching activities. Listing it twice would show the
            // user the same wallet twice.
            var wallets = MwaInstalledWallets.ParseWalletList(
                "app.phantom|Phantom\napp.phantom|Phantom Wallet\n");

            Assert.AreEqual(1, wallets.Count);
            Assert.AreEqual("Phantom", wallets[0].Label);
        }

        [Test]
        public void Query_IsEmptyOffAndroid_WithoutThrowing()
        {
            // The Editor has no PackageManager. A throw here would take the login flow down
            // before it could fall back.
            Assert.AreEqual(0, MwaInstalledWallets.Query().Count);
        }

        // ---------------- the decision ----------------

        [Test]
        public void Decide_UsesTheRememberedWallet_WhenItIsStillInstalled()
        {
            var plan = WalletPickPlan.Decide(MwaWalletIdentity.PhantomPackage,
                Wallets(Phantom, Solflare, Backpack));

            Assert.AreEqual(WalletPickAction.UseRemembered, plan.Action);
            Assert.AreEqual(MwaWalletIdentity.PhantomPackage, plan.Package,
                "A remembered wallet must be reused without asking — that is the zero-tap login.");
        }

        [Test]
        public void Decide_AsksAgain_WhenTheRememberedWalletWasUninstalled()
        {
            // The bug this prevents: targeting a package that is gone opens nothing at all, and
            // the user sees a login that silently does nothing.
            var plan = WalletPickPlan.Decide("com.wallet.uninstalled",
                Wallets(Phantom, Solflare));

            Assert.AreEqual(WalletPickAction.AskUser, plan.Action);
            Assert.IsNull(plan.Package);
        }

        [Test]
        public void Decide_UsesTheOnlyWallet_WhenTheRememberedOneWasUninstalled()
        {
            // Same staleness, but with nothing to ask about: one wallet is not a question.
            var plan = WalletPickPlan.Decide("com.wallet.uninstalled", Wallets(Solflare));

            Assert.AreEqual(WalletPickAction.UseOnlyOne, plan.Action);
            Assert.AreEqual(MwaWalletIdentity.SolflarePackage, plan.Package);
        }

        [Test]
        public void Decide_UsesTheOnlyWallet_WithoutAsking()
        {
            var plan = WalletPickPlan.Decide(null, Wallets(Phantom));

            Assert.AreEqual(WalletPickAction.UseOnlyOne, plan.Action);
            Assert.AreEqual(MwaWalletIdentity.PhantomPackage, plan.Package,
                "Acceptance case P12-6: a one-wallet device must never see the picker.");
        }

        [Test]
        public void Decide_AsksTheUser_WhenSeveralWalletsAndNoneRemembered()
        {
            var plan = WalletPickPlan.Decide(null, Wallets(Phantom, Solflare, Backpack));

            Assert.AreEqual(WalletPickAction.AskUser, plan.Action);
            Assert.IsNull(plan.Package,
                "AskUser has no package yet — the answer comes back from the UI.");
        }

        [Test]
        public void Decide_ReportsNoWallet_WhenNothingIsInstalled()
        {
            foreach (var installed in new IReadOnlyList<InstalledWallet>[]
                     { null, Array.Empty<InstalledWallet>() })
            {
                var plan = WalletPickPlan.Decide(MwaWalletIdentity.PhantomPackage, installed);

                Assert.AreEqual(WalletPickAction.NoWallet, plan.Action);
                Assert.IsNull(plan.Package,
                    "Nothing to target, and a remembered package must not resurrect a wallet the " +
                    "scan could not find.");
            }
        }

        [Test]
        public void Decide_AlwaysExplainsItself()
        {
            // The log has to say WHY a wallet opened — remembered / only-one / user picked. An
            // empty reason would put us back to guessing from logcat, which is what P12 fixes.
            var plans = new[]
            {
                WalletPickPlan.Decide(MwaWalletIdentity.PhantomPackage, Wallets(Phantom, Solflare)),
                WalletPickPlan.Decide(null, Wallets(Phantom)),
                WalletPickPlan.Decide(null, Wallets(Phantom, Solflare)),
                WalletPickPlan.Decide(null, Array.Empty<InstalledWallet>()),
            };

            foreach (var plan in plans)
                Assert.IsNotEmpty(plan.Reason, $"{plan.Action} must carry a reason.");
        }

        // ---------------- the log's redaction ----------------

        [Test]
        public void RedactUrl_KeepsTheShape_AndHidesTheSecrets()
        {
            var redacted = WalletLog.RedactUrl(
                "https://phantom.app/ul/v1/connect?dapp_encryption_public_key=SECRET" +
                "&cluster=devnet&redirect_link=thecollector%3A%2F%2FonPhantomConnected");

            StringAssert.StartsWith("https://phantom.app/ul/v1/connect?", redacted);
            StringAssert.Contains("dapp_encryption_public_key=<redacted>", redacted);
            StringAssert.Contains("redirect_link=<redacted>", redacted);
            StringAssert.Contains("cluster=devnet", redacted);
            StringAssert.DoesNotContain("SECRET", redacted);
        }

        [Test]
        public void RedactUrl_KeepsThePort_SoLogcatCanBeCorrelated()
        {
            var url = LocalAssociationIntentCreator.AssociationUrl("ASSOCIATION-TOKEN", 49152);
            var redacted = WalletLog.RedactUrl(url);

            StringAssert.Contains("port=49152", redacted);
            StringAssert.Contains("association=<redacted>", redacted);
            StringAssert.DoesNotContain("ASSOCIATION-TOKEN", redacted);
        }

        [Test]
        public void RedactUrl_SurvivesTheDegenerateCases()
        {
            Assert.AreEqual("<none>", WalletLog.RedactUrl(null));
            Assert.AreEqual("<none>", WalletLog.RedactUrl(string.Empty));
            Assert.AreEqual("solana-wallet:/v1/associate/local",
                WalletLog.RedactUrl("solana-wallet:/v1/associate/local"),
                "A URL with no query must come through untouched.");
        }
    }
}

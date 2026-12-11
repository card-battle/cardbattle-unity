using System.Linq;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for recognising Backpack (PATCHES.md "P16"). The bug these close:
    /// the device runs <c>app.backpack.mobile.standalone</c>, which the SDK did not recognise, so
    /// Backpack was routed into MWA — a protocol it declares and never answers (84s of silence).</summary>
    [Category("Lifecycle")]
    public class BackpackWalletIdentityTests
    {
        // Literals, not the runtime constants: a rename must not drag the test along.
        private const string PhantomPackage = "app.phantom";
        private const string BackpackPackage = "app.backpack.mobile";
        private const string BackpackStandalonePackage = "app.backpack.mobile.standalone";
        private const string SolflarePackage = "com.solflare.mobile";
        private const string JupiterPackage = "ag.jup.jupiter.android";

        [TestCase(BackpackPackage, TestName = "the Play Store release id")]
        [TestCase(BackpackStandalonePackage, TestName = "the standalone build id (the test device)")]
        public void IsBackpack_AcceptsBothInstallVariants(string package)
        {
            Assert.IsTrue(MwaWalletIdentity.IsBackpack(package),
                "Both ids are Backpack. Missing one sends that install down the MWA path, where it " +
                "opens and then never dials our websocket.");
        }

        [TestCase(PhantomPackage)]
        [TestCase(SolflarePackage)]
        [TestCase(JupiterPackage)]
        [TestCase("")]
        [TestCase(null)]
        public void IsBackpack_RejectsEverythingElse(string package)
            => Assert.IsFalse(MwaWalletIdentity.IsBackpack(package));

        [Test]
        public void IsPhantom_IsUnchangedByTheBackpackWork()
        {
            Assert.IsTrue(MwaWalletIdentity.IsPhantom(PhantomPackage));
            Assert.IsFalse(MwaWalletIdentity.IsPhantom(BackpackPackage));
            Assert.IsFalse(MwaWalletIdentity.IsPhantom(BackpackStandalonePackage));
            Assert.IsFalse(MwaWalletIdentity.IsPhantom(null));
        }

        [Test]
        public void BackpackHost_MapsToTheBackpackPackage()
        {
            Assert.IsTrue(MwaWalletIdentity.IsBackpack(
                    MwaWalletIdentity.PackageFromWalletUriBase(new System.Uri("https://backpack.app/ul/v1"))),
                "backpack.app is what the deeplink base URL carries, and the launcher derives the " +
                "target package from it — an unmapped host would hand the connect URL to a browser.");
        }

        [Test]
        public void LaunchPackageVariants_ForBackpack_CoversBothIds()
        {
            var variants = MwaWalletIdentity.LaunchPackageVariants(BackpackStandalonePackage).ToList();
            Assert.Contains(BackpackPackage, variants);
            Assert.Contains(BackpackStandalonePackage, variants);
        }

        [Test]
        public void LaunchPackageVariants_ForAnyOtherWallet_IsJustThatPackage()
        {
            Assert.AreEqual(new[] { PhantomPackage },
                MwaWalletIdentity.LaunchPackageVariants(PhantomPackage).ToArray(),
                "Only Backpack ships two ids; inventing variants for other wallets would fire " +
                "intents at packages that do not exist.");
        }

        // ---------------- forgetting the remembered wallet ----------------

        [Test]
        public void ShouldForgetWalletOnError_OnlyForWalletNeverAnswered()
        {
            Assert.IsTrue(MwaWalletIdentity.ShouldForgetWalletOnError(MwaErrorCodes.WalletNeverAnswered),
                "A wallet that opened and never answered cannot serve the route at all, so the " +
                "remembered pick has to go or every retry re-targets the same dead wallet without " +
                "ever showing the wallet sheet again.");
        }

        [TestCase(MwaErrorCodes.ChooserAborted, TestName = "-100 the user came back before connect")]
        [TestCase(MwaErrorCodes.SessionClosed, TestName = "-101 the session dropped mid-approval")]
        [TestCase(4001L, TestName = "4001 the user rejected the request")]
        [TestCase(MwaErrorCodes.AuthorizationFailed, TestName = "-1 declined or stale authorization")]
        [TestCase(0L, TestName = "0 no code reported")]
        public void ShouldForgetWalletOnError_KeepsThePickForCancelsAndDeclines(long errorCode)
        {
            Assert.IsFalse(MwaWalletIdentity.ShouldForgetWalletOnError(errorCode),
                $"Code {errorCode} is the user changing their mind about a wallet they chose on " +
                "purpose. Forgetting it would make them pick again for nothing.");
        }

        [Test]
        public void EveryMwaErrorCode_HasAUniqueValue()
        {
            // Walks the whole catalogue rather than comparing two consts by hand: an
            // Assert.AreNotEqual between two literals asserts nothing a compiler could not, and
            // the mistake worth catching is the NEXT sentinel reusing a number. A collision would
            // make callers branch on the wrong cause — a cancel treated as a dead wallet, say.
            var byValue = new System.Collections.Generic.Dictionary<long, string>();
            var consts = typeof(MwaErrorCodes).GetFields(
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);

            var seen = 0;
            foreach (var field in consts)
            {
                if (!field.IsLiteral || field.FieldType != typeof(long)) continue;
                seen++;
                var value = (long)field.GetRawConstantValue();
                Assert.IsFalse(byValue.ContainsKey(value),
                    $"MwaErrorCodes.{field.Name} reuses {value}, already taken by " +
                    $"{(byValue.TryGetValue(value, out var other) ? other : "?")}.");
                byValue[value] = field.Name;
            }

            Assert.Greater(seen, 8, "the catalogue should have been walked, not skipped.");
        }
    }
}

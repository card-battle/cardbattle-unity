using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the websocket DIAL budget (PATCHES.md P16). Device evidence:
    /// Backpack opened, never dialled, and the association spent 84s before failing; Jupiter
    /// connects in ~3s. The budget must cut the silent case short and must NOT reach any phase
    /// where the user is reading an approval screen.</summary>
    [Category("Lifecycle")]
    public class MwaDialBudgetTests
    {
        private static int ReadIntConst(string name)
        {
            var field = typeof(LocalAssociationScenario).GetField(name,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field,
                $"LocalAssociationScenario must declare the const '{name}'. The dial phase needs " +
                "its own budget, and the session-wide timeout has to be readable to compare " +
                "against it — an instance field initialiser is not.");
            return (int)field.GetRawConstantValue();
        }

        private static int Budget() => ReadIntConst("DialBudgetMilliseconds");

        private static int OverallTimeout() => ReadIntConst("OverallTimeoutMilliseconds");

        private static int ApprovalBudget() => ReadIntConst("ApprovalTimeoutMilliseconds");

        private static bool Exhausted(double elapsedMs)
        {
            var method = typeof(LocalAssociationScenario).GetMethod("DialBudgetExhausted",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "LocalAssociationScenario must expose a pure static DialBudgetExhausted(double): " +
                "the class cannot be constructed in the Editor (its fields need a live Android " +
                "activity), so the cut-off is only testable when it is separated out.");
            return (bool)method.Invoke(null, new object[] { elapsedMs });
        }

        [Test]
        public void TheBudgetIsTenSeconds()
            => Assert.AreEqual(10_000, Budget(),
                "10s is the agreed cut-off: comfortably above Jupiter's ~3.4s success and far " +
                "below the 84s Backpack used to burn.");

        [TestCase(0d)]
        [TestCase(3_400d, TestName = "3.4s — Jupiter's measured successful connect")]
        [TestCase(9_999d)]
        public void BeforeTheBudget_TheDialKeepsRetrying(double elapsedMs)
            => Assert.IsFalse(Exhausted(elapsedMs),
                "Cutting a wallet off early would break wallets that answer, just slowly.");

        [TestCase(10_000d, TestName = "exactly at the budget")]
        [TestCase(12_000d)]
        [TestCase(84_000d, TestName = "84s — what Backpack used to cost")]
        public void AtOrAfterTheBudget_TheDialStops(double elapsedMs)
            => Assert.IsTrue(Exhausted(elapsedMs));

        [Test]
        public void TheBudgetIsFarTighterThanTheOverallTimeout()
        {
            // Read, not hand-copied: the earlier version compared against a literal 30000, so
            // dropping _overallTimeout to 5s left this green while the invariant it names broke.
            // _overallTimeout now covers only up to key exchange; ApprovalTimeoutMilliseconds
            // replaces it past that point.
            Assert.AreEqual(OverallTimeout(),
                (int)ReadOverallTimeoutField().TotalMilliseconds,
                "_overallTimeout must be built from OverallTimeoutMilliseconds, or the const the " +
                "tests read stops describing the timeout the code uses.");
            Assert.Less(Budget(), OverallTimeout(),
                "The dial budget only replaces the retry loop's own patience; it must stay well " +
                "inside the session-wide timeout rather than becoming the effective one.");
        }

        // The field is a readonly instance member, so its VALUE needs an instance — which cannot
        // be built here. Its initialiser expression is checked from source instead.
        private static System.TimeSpan ReadOverallTimeoutField()
        {
            var source = ScenarioSource();
            const string marker = "_overallTimeout = TimeSpan.FromMilliseconds(";
            var at = source.IndexOf(marker, System.StringComparison.Ordinal);
            Assert.AreNotEqual(-1, at,
                "_overallTimeout must be initialised from TimeSpan.FromMilliseconds(" +
                "OverallTimeoutMilliseconds) so the const and the field cannot drift.");
            var arg = source.Substring(at + marker.Length,
                source.IndexOf(')', at + marker.Length) - at - marker.Length).Trim();
            Assert.AreEqual("OverallTimeoutMilliseconds", arg,
                $"_overallTimeout is built from '{arg}', not from the const the tests can read.");
            return System.TimeSpan.FromMilliseconds(OverallTimeout());
        }

        // ---------------- the approval phase has its OWN budget ----------------

        [Test]
        public void ApprovalBudgetIsWiderThanTheOverallTimeout()
            => Assert.Greater(ApprovalBudget(), OverallTimeout(),
                "The 30s overall timeout is the MWA spec's TRANSPORT number and was applied to the " +
                "approval too, so a signature given at second 45 was thrown away. Past key exchange " +
                "the approval budget must REPLACE it, which means being the larger of the two.");

        [Test]
        public void ApprovalBudgetIsNinetySeconds()
            => Assert.AreEqual(90_000, ApprovalBudget(),
                "90s is the agreed window for a user to read and sign a wallet prompt.");

        [Test]
        public void ApprovalBudgetStaysUnderTwoMinutes()
            => Assert.LessOrEqual(ApprovalBudget(), 120_000,
                "The caller fetches the blockhash BEFORE opening the wallet and a blockhash only " +
                "lives ~60-90s, so a wider window would only buy a signature the chain rejects.");

        // ---------------- where the DIAL budget may appear ----------------

        [Test]
        public void TheBudgetIsCheckedInTheDialLoop()
            => Assert.IsTrue(MethodBody("ConnectWithBackoffAsync").Contains("DialBudget"),
                "ConnectWithBackoffAsync is the dial loop — if the budget is not checked there, " +
                "nothing cuts a silent wallet short and the 84s case is back.");

        private static string ScenarioSource()
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            var path = Path.Combine(projectRoot,
                "Packages/com.solana.unity_sdk/Runtime/codebase/SolanaMobileStack/LocalAssociationScenario.cs");
            Assert.IsTrue(File.Exists(path), $"expected the scenario source at {path}");
            return File.ReadAllText(path);
        }

        /// <summary>The braces-matched body of one named method. Order-independent, so moving a
        /// method around the file cannot turn these tests red or green on its own.</summary>
        private static string MethodBody(string methodName)
        {
            var source = ScenarioSource();
            var open = DeclarationBodyStart(source, methodName);
            Assert.AreNotEqual(-1, open,
                $"LocalAssociationScenario must still DECLARE {methodName} — this guard is named " +
                "after it, and a rename that slips past here silently stops guarding anything.");

            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0)
                {
                    var body = source.Substring(open, i - open + 1);
                    Assert.Greater(body.Length, 40,
                        $"extracted a suspiciously short body for {methodName}; the brace matching " +
                        "is wrong and this guard is not reading real code.");
                    return body;
                }
            }

            Assert.Fail($"unbalanced braces while reading {methodName}.");
            return null;
        }

        // The DECLARATION, not the first mention: several of these methods are called earlier in
        // the file than they are declared, and matching a call site would read a neighbour's body.
        // A declaration's parameter list is followed by '{'; a call's by ';' or ')'.
        private static int DeclarationBodyStart(string source, string methodName)
        {
            var needle = methodName + "(";
            for (var at = source.IndexOf(needle, System.StringComparison.Ordinal);
                 at >= 0;
                 at = source.IndexOf(needle, at + 1, System.StringComparison.Ordinal))
            {
                var depth = 0;
                var i = at + needle.Length - 1;
                for (; i < source.Length; i++)
                {
                    if (source[i] == '(') depth++;
                    else if (source[i] == ')' && --depth == 0) break;
                }
                if (i >= source.Length) continue;

                for (i++; i < source.Length && char.IsWhiteSpace(source[i]); i++) { }
                if (i < source.Length && source[i] == '{') return i;
            }

            return -1;
        }
    }
}

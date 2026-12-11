using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the P0 fix (PATCHES.md #31): a callback answering a
    /// SUPERSEDED wallet round-trip must never complete the current one. Before it, a late
    /// "transaction A signed" resolved the task waiting for B, and the caller submitted A.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkOperationGuardTests
    {
        private const string Scheme = "thecollector";

        // Mirrors PhantomDeepLink's private *PrefEntry consts (no InternalsVisibleTo here), same
        // as PhantomDeepLinkLogoutTests does.
        private static readonly string[] SessionKeys =
        {
            "phantom-kp-session", "phantom-session-id", "phantom-pk-encryption",
            "phantom-pk-session"
        };

        [TearDown]
        public void TearDown()
        {
            foreach (var key in SessionKeys) PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        private static void WriteStoredSession()
        {
            foreach (var key in SessionKeys) PlayerPrefs.SetString(key, "stale-" + key);
            PlayerPrefs.Save();
        }

        // Re-declared as literals rather than read off the runtime consts (which are internal
        // anyway): a rename that changed both sides at once would drag the tests along and stop
        // protecting anything. OperationKindNames_MatchTheRuntimeConstants pins them.
        private const string OpConnect = "connect";
        private const string OpSignTransaction = "signTransaction";
        private const string OpSignAllTransactions = "signAllTransactions";
        private const string OpSignMessage = "signMessage";

        // ---------------- reflection plumbing ----------------

        private static PhantomDeepLink NewInstance()
        {
            // The ctor wires Unity player callbacks; every other test in this folder builds the
            // object this way for the same reason.
            var instance = (PhantomDeepLink)FormatterServices
                .GetUninitializedObject(typeof(PhantomDeepLink));
            SetField(instance, "_deepLinksWalletOptions", new PhantomWalletOptions());
            return instance;
        }

        private static FieldInfo Field(string name)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare '{name}'.");
            return field;
        }

        private static void SetField(object target, string name, object value)
            => Field(name).SetValue(target, value);

        /// <summary>Installs a fresh TaskCompletionSource in one of the four result fields. Built
        /// through the field's own type: the test assembly cannot reference Solana.Unity.Rpc,
        /// where <c>Transaction</c> lives.</summary>
        private static object NewTaskSource(object target, string fieldName)
        {
            var field = Field(fieldName);
            var source = Activator.CreateInstance(field.FieldType);
            field.SetValue(target, source);
            return source;
        }

        private static bool IsCompleted(object taskSource)
        {
            var property = taskSource.GetType().GetProperty("Task");
            Assert.IsNotNull(property, "TaskCompletionSource must expose Task.");
            return ((Task)property.GetValue(taskSource)).IsCompleted;
        }

        private static void Dispatch(object target, string url)
        {
            var method = typeof(PhantomDeepLink).GetMethod("DispatchDeepLink",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "PhantomDeepLink must keep DispatchDeepLink(string).");
            try
            {
                method.Invoke(target, new object[] { url });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw e.InnerException;
            }
        }

        /// <summary>Arms the instance as if operation <paramref name="id"/> of kind
        /// <paramref name="kind"/>, carrying <paramref name="token"/>, were in flight and still
        /// unanswered. The token is opaque to the guard, so the tests use readable stand-ins.</summary>
        private static void ArmOperation(object target, int id, string kind, string token)
        {
            SetField(target, "_operationId", id);
            SetField(target, "_operationKind", kind);
            SetField(target, "_operationToken", token);
            SetField(target, "_operationPending", true);
        }

        private static string Callback(string host, string token, string query)
            => token == null
                ? $"{Scheme}://{host}?{query}"
                : $"{Scheme}://{host}/{token}?{query}";

        private const string TokenInFlight = "TokenOfTheOperationInFlight";
        private const string TokenSuperseded = "TokenOfTheSupersededOperation";

        private const string DeclinedQuery = "errorCode=4001&errorMessage=User+rejected";
        private static readonly Regex IgnoredWarning =
            new Regex(@"\[PhantomDeepLink\] Ignored a .* callback");

        // ---------------- THE P0 SCENARIO: A timed out, B started, A answers ----------------

        [Test]
        public void LateTransactionCallback_DoesNotCompleteTheNewerRequest()
        {
            var wallet = NewInstance();

            // Operation 1 (transaction A) already failed on the timeout watchdog; operation 2
            // (transaction B) is the one actually in flight now, on its own fresh task.
            NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            var taskB = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 2, OpSignTransaction, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("transactionSigned", TokenSuperseded, DeclinedQuery));

            Assert.IsFalse(IsCompleted(taskB),
                "A callback for operation 1 completed the task waiting on operation 2 — that is " +
                "the caller receiving somebody else's answer, and for a signed transaction it " +
                "means submitting the WRONG transaction to the chain.");
        }

        [Test]
        public void LateBatchCallback_DoesNotCompleteTheNewerRequest()
        {
            var wallet = NewInstance();
            var taskB = NewTaskSource(wallet, "_signedAllTransactionsTaskCompletionSource");
            ArmOperation(wallet, 5, OpSignAllTransactions, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("allTransactionsSigned", TokenSuperseded, DeclinedQuery));

            Assert.IsFalse(IsCompleted(taskB),
                "Same bug, batch flavour: operation 4's answer must not resolve operation 5.");
        }

        [Test]
        public void LateMessageCallback_DoesNotCompleteTheNewerRequest()
        {
            var wallet = NewInstance();
            var taskB = NewTaskSource(wallet, "_signedMessageTaskCompletionSource");
            ArmOperation(wallet, 9, OpSignMessage, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("messageSigned", TokenSuperseded, DeclinedQuery));

            Assert.IsFalse(IsCompleted(taskB),
                "Same bug, sign-message flavour — this one decides a login (SIWS).");
        }

        [Test]
        public void LateConnectCallback_DoesNotCompleteTheNewerRequest()
        {
            var wallet = NewInstance();
            var taskB = NewTaskSource(wallet, "_loginTaskCompletionSource");
            ArmOperation(wallet, 3, OpConnect, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("onPhantomConnected", TokenSuperseded, DeclinedQuery));

            Assert.IsFalse(IsCompleted(taskB),
                "A stale connect answer must not resolve the connect the user is waiting on.");
        }

        // ---------------- the guard must still let the RIGHT callback through ----------------

        [Test]
        public void MatchingTransactionCallback_StillCompletesTheRequest()
        {
            var wallet = NewInstance();
            var task = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 2, OpSignTransaction, TokenInFlight);

            LogAssert.Expect(LogType.Error, new Regex("Deeplink error"));
            Dispatch(wallet, Callback("transactionSigned", TokenInFlight, DeclinedQuery));

            Assert.IsTrue(IsCompleted(task),
                "The control: the guard must reject only MISMATCHES. If the matching callback " +
                "stopped being handled, every signature would hang until the timeout instead.");
        }

        /// <summary>Phantom echoes our redirect path back verbatim (measured on device, PATCHES.md
        /// #41), so a token-less callback is not one of ours: it is any other app on the phone
        /// firing our scheme. Accepting it let a forged error cancel a live signature.</summary>
        [Test]
        public void TokenlessCallback_IsIgnored()
        {
            var wallet = NewInstance();
            var task = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 2, OpSignTransaction, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("transactionSigned", null, DeclinedQuery));

            Assert.IsFalse(IsCompleted(task),
                "A callback with no token must be dropped: `am start -d thecollector://" +
                "transactionSigned?errorCode=4100` is a one-liner any app can run, and it used " +
                "to cancel the pending signature AND delete the wallet session.");
        }

        // ---------------- kind mismatch ----------------

        [Test]
        public void TransactionCallback_IsIgnored_WhileASignMessageIsPending()
        {
            var wallet = NewInstance();
            var messageTask = NewTaskSource(wallet, "_signedMessageTaskCompletionSource");
            var transactionTask = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 7, OpSignMessage, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("transactionSigned", TokenInFlight, DeclinedQuery));

            Assert.IsFalse(IsCompleted(transactionTask));
            Assert.IsFalse(IsCompleted(messageTask),
                "Ids can repeat across kinds only by accident, so the KIND is checked too — a " +
                "signature answer must never be read as the answer to a different question.");
        }

        [Test]
        public void AnyCallback_IsIgnored_WhenNoOperationIsPending()
        {
            var wallet = NewInstance();
            var task = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            SetField(wallet, "_operationPending", false);
            SetField(wallet, "_operationKind", OpSignTransaction);
            SetField(wallet, "_operationToken", TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("transactionSigned", TokenInFlight, DeclinedQuery));

            Assert.IsFalse(IsCompleted(task),
                "Android can redeliver a return intent long after the operation ended (and the " +
                "ctor replays Application.absoluteURL on a cold start). Nothing is waiting then.");
        }

        // ---------------- the token is a fresh, unguessable nonce ----------------

        /// <summary>The token used to be <c>_operationId.ToString()</c> on an INSTANCE counter, so
        /// a real device only ever sent "1" and "2" — anything on the phone could guess it and
        /// forge a callback. Uniqueness is what the whole guard rests on.</summary>
        [Test]
        public void BeginOperation_MintsAFreshUnguessableTokenEveryTime()
        {
            var wallet = NewInstance();
            var seen = new HashSet<string>();
            const int rounds = 1000;

            for (var i = 0; i < rounds; i++)
            {
                InvokeBeginOperation(wallet, OpSignTransaction);
                var token = (string)Field("_operationToken").GetValue(wallet);
                Assert.IsFalse(string.IsNullOrEmpty(token), "Every operation must carry a token.");
                Assert.IsFalse(Regex.IsMatch(token, @"^[0-9]+$"),
                    $"'{token}' is a plain number — that is the guessable counter this fix removed.");
                Assert.Greater(token.Length, 16,
                    $"'{token}' is too short to be 16 bytes of entropy.");
                seen.Add(token);
            }

            // Disarm: BeginOperation armed a 120s watchdog per round, and a pending one would log
            // its abort warning in the middle of some later test.
            SetField(wallet, "_operationPending", false);

            Assert.AreEqual(rounds, seen.Count,
                "Two operations sharing a token means one callback can answer both.");
        }

        // ---------------- unsolicited disconnect ----------------

        /// <summary>Issue 2: the disconnect branch bypassed the guard entirely and called
        /// <c>DestroySessionInfo()</c>. Nothing sends a disconnect deeplink any more (PATCHES.md
        /// #39), so an arriving one is by definition somebody else's.</summary>
        [Test]
        public void DisconnectCallback_DoesNotDeleteTheStoredSession()
        {
            WriteStoredSession();
            var wallet = NewInstance();

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, $"{Scheme}://disconnect");

            foreach (var key in SessionKeys)
                Assert.IsTrue(PlayerPrefs.HasKey(key),
                    $"{key} was deleted by an unsolicited disconnect callback — one `am start -d " +
                    "thecollector://disconnect` from any app logged the user out of their wallet.");
        }

        // ---------------- routing is by HOST, not by Contains() over the URL ----------------

        /// <summary>The branch used to be picked with <c>url.ToLower().Contains(...)</c>, so a
        /// QUERY VALUE could choose it: this URL is a disconnect that reads as a signed
        /// transaction, with a valid token, and it reached the transaction parser.</summary>
        [Test]
        public void CallbackWithAnotherBranchNameInItsQuery_StaysOnItsOwnHost()
        {
            WriteStoredSession();
            var wallet = NewInstance();
            var task = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 2, OpSignTransaction, TokenInFlight);

            LogAssert.Expect(LogType.Warning, IgnoredWarning);
            Dispatch(wallet, Callback("disconnect", TokenInFlight, "x=transactionsigned&" + DeclinedQuery));

            Assert.IsFalse(IsCompleted(task),
                "A disconnect host must never be parsed as a transaction answer.");
            foreach (var key in SessionKeys)
                Assert.IsTrue(PlayerPrefs.HasKey(key), $"{key} was deleted.");
        }

        [Test]
        public void MatchingCallback_IsStillHandled_WhenItsQueryMentionsOtherBranches()
        {
            var wallet = NewInstance();
            var task = NewTaskSource(wallet, "_signedTransactionTaskCompletionSource");
            ArmOperation(wallet, 2, OpSignTransaction, TokenInFlight);

            LogAssert.Expect(LogType.Error, new Regex("Deeplink error"));
            Dispatch(wallet, Callback("transactionSigned", TokenInFlight,
                "errorCode=4001&errorMessage=disconnect+or+messagesigned"));

            Assert.IsTrue(IsCompleted(task),
                "The control for host routing: the real callback must still be handled even when " +
                "Phantom's error text happens to contain another branch's name.");
        }

        [Test]
        public void ExtractHost_ReadsTheHostAndIgnoresPathTokenAndQuery()
        {
            Assert.AreEqual("transactionsigned", InvokeExtractHost($"{Scheme}://transactionSigned/tok?a=b"));
            Assert.AreEqual("transactionsigned", InvokeExtractHost($"{Scheme}://transactionSigned"));
            Assert.AreEqual("disconnect", InvokeExtractHost($"{Scheme}://disconnect?x=transactionsigned"));
            Assert.AreEqual("onphantomconnected", InvokeExtractHost($"{Scheme}://onPhantomConnected/7#frag"));
            Assert.IsNull(InvokeExtractHost("not a url"));
            Assert.IsNull(InvokeExtractHost($"{Scheme}:///tok?a=b"));
            Assert.IsNull(InvokeExtractHost(null));
            Assert.IsNull(InvokeExtractHost(string.Empty));
        }

        // ---------------- the token parser ----------------

        [Test]
        public void ExtractOperationToken_ReadsTheIdOutOfTheRedirectPath()
        {
            Assert.AreEqual("17", InvokeExtractToken($"{Scheme}://transactionSigned/17?nonce=a&data=b"));
            Assert.AreEqual("17", InvokeExtractToken($"{Scheme}://transactionSigned/17"));
        }

        [Test]
        public void ExtractOperationToken_IsNull_WhenTheCallbackCarriesNone()
        {
            Assert.IsNull(InvokeExtractToken($"{Scheme}://transactionSigned?nonce=a&data=b"));
            Assert.IsNull(InvokeExtractToken($"{Scheme}://transactionSigned"));
            Assert.IsNull(InvokeExtractToken($"{Scheme}://transactionSigned/?nonce=a"));
            Assert.IsNull(InvokeExtractToken("not a url"));
            Assert.IsNull(InvokeExtractToken(null));
            Assert.IsNull(InvokeExtractToken(string.Empty));
        }

        /// <summary>The token has to survive the round trip through a URL we actually send, so
        /// this is built from <c>Utils</c>' own output rather than hand-written.</summary>
        [Test]
        public void ExtractOperationToken_ReadsBackWhatCreateLoginDeepLinkWrote()
        {
            var url = Utils.CreateLoginDeepLink(
                baseUrl: "https://phantom.app",
                redirectScheme: Scheme,
                metadataUrl: "https://b05-dev.thecollector.fun/",
                apiVersion: "v1",
                connectionPublicKey: "11111111111111111111111111111111",
                cluster: RpcCluster.DevNet,
                operationToken: "42");

            const string marker = "redirect_link=";
            var start = url.IndexOf(marker, StringComparison.Ordinal);
            Assert.Greater(start, -1, "CreateLoginDeepLink must send a redirect_link.");
            start += marker.Length;
            var end = url.IndexOf('&', start);
            var escaped = end < 0 ? url.Substring(start) : url.Substring(start, end - start);
            var redirect = Uri.UnescapeDataString(escaped);

            Assert.AreEqual("42", InvokeExtractToken(redirect + "?nonce=a&data=b"),
                "The id the SDK puts in the redirect and the id it reads back must be the same " +
                "one, or every callback would look like it belongs to another operation.");
        }

        /// <summary>Pins the literals above against the runtime constants (internal, so read by
        /// reflection). A failure means the two sides drifted, not that the expectation is stale.</summary>
        [Test]
        public void OperationKindNames_MatchTheRuntimeConstants()
        {
            Assert.AreEqual(OpConnect, ReadConst("OpConnect"));
            Assert.AreEqual(OpSignTransaction, ReadConst("OpSignTransaction"));
            Assert.AreEqual(OpSignAllTransactions, ReadConst("OpSignAllTransactions"));
            Assert.AreEqual(OpSignMessage, ReadConst("OpSignMessage"));
        }

        private static string ReadConst(string name)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, $"PhantomDeepLink must declare the const '{name}'.");
            return (string)field.GetRawConstantValue();
        }

        private static bool InvokeIsConnectCallback(string url)
        {
            var method = typeof(PhantomDeepLink).GetMethod("IsConnectCallback",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "PhantomDeepLink must keep IsConnectCallback(string).");
            return (bool)method.Invoke(null, new object[] { url });
        }

        private static string InvokeExtractHost(string url)
        {
            var method = typeof(PhantomDeepLink).GetMethod("ExtractHost",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "PhantomDeepLink must expose a static ExtractHost(string).");
            return (string)method.Invoke(null, new object[] { url });
        }

        private static void InvokeBeginOperation(object target, string kind)
        {
            var method = typeof(PhantomDeepLink).GetMethod("BeginOperation",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "PhantomDeepLink must keep BeginOperation(string).");
            method.Invoke(target, new object[] { kind });
        }

        private static string InvokeExtractToken(string url)
        {
            var method = typeof(PhantomDeepLink).GetMethod("ExtractOperationToken",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static ExtractOperationToken(string).");
            return (string)method.Invoke(null, new object[] { url });
        }
    }
}

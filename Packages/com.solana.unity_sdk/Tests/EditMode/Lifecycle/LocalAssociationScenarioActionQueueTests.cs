using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for the action-queue stop decision (PATCHES.md #3, #6).
    /// <c>LocalAssociationScenario</c> cannot be constructed in the Editor, so the decision lives
    /// in <c>internal static ShouldStopAfter</c> and is reached here through reflection.</summary>
    [Category("Lifecycle")]
    public class LocalAssociationScenarioActionQueueTests
    {
        private static bool InvokeShouldStopAfter(Response<object> lastResponse)
        {
            var method = typeof(LocalAssociationScenario)
                .GetMethod("ShouldStopAfter",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "LocalAssociationScenario must expose a static ShouldStopAfter(Response<object>) " +
                "so the action queue stops after a failed action instead of firing the next one.");
            return (bool)method.Invoke(null, new object[] { lastResponse });
        }

        [Test]
        public void ShouldStopAfter_IsTrue_WhenActionFailed()
        {
            // A failed authorize/reauthorize must halt the queue, so the sign action that
            // would follow is never sent into an unauthorized session and lastResponse stays
            // the FIRST real failure.
            var failed = new Response<object>
            {
                JsonRpc = "2.0",
                Id = 1,
                Error = new Response<object>.ResponseError
                {
                    Code = MwaErrorCodes.AuthorizationFailed,
                    Message = "auth_token not valid for signing of this payload",
                }
            };

            Assert.IsTrue(InvokeShouldStopAfter(failed),
                "The queue must stop after a failed action so the next action is not invoked.");
        }

        [Test]
        public void ShouldStopAfter_IsFalse_WhenActionSucceeded()
        {
            // Unchanged behavior for the happy path: every action still runs and lastResponse
            // ends up being the final action's response.
            var ok = new Response<object>
            {
                JsonRpc = "2.0",
                Id = 1,
                Result = new object(),
                Error = null
            };

            Assert.IsFalse(InvokeShouldStopAfter(ok),
                "A successful action must not stop the queue.");
        }

        [Test]
        public void ShouldStopAfter_IsFalse_WhenNoResponseYet()
        {
            // Defensive: a null lastResponse (no action has answered yet) is not a failure and
            // must not be treated as one.
            Assert.IsFalse(InvokeShouldStopAfter(null),
                "A null response must not stop the queue.");
        }
    }
}

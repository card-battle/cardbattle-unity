using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Pins that the key names <c>ClearSession</c> deletes still cover EVERY session
    /// const <see cref="PhantomDeepLink"/> persists. A failure means a session key was added
    /// without a suffix, so "Switch wallet" would leave part of the old session on disk.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkSessionKeyMirrorTests
    {
        private static string ReadPhantomDeepLinkConst(string fieldName)
        {
            var field = typeof(PhantomDeepLink).GetField(fieldName,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field,
                $"PhantomDeepLink must still declare the const '{fieldName}'. A rename changes the " +
                "PlayerPrefs entry on devices that already hold a session — the app then reads a " +
                "key nobody wrote and falls back to the extra-tap MWA path forever.");
            return (string)field.GetRawConstantValue();
        }

        private static string[] SessionKeysFor(string prefix)
        {
            var method = typeof(PhantomDeepLink).GetMethod("SessionKeysFor",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static SessionKeysFor(string prefix): it is now the " +
                "ONLY place a session key name is built, so it is also the only thing ClearSession " +
                "can delete.");
            return (string[])method.Invoke(null, new object[] { prefix });
        }

        [Test]
        public void ClearSession_CoversEverySessionKeyPhantomDeepLinkPersists()
        {
            // A fifth piece of session state added as a *PrefEntry const WITHOUT a matching suffix
            // in SessionKeysFor would survive "Switch wallet": ClearSession deletes exactly what
            // SessionKeysFor generates, nothing more.
            var deleted = SessionKeysFor("phantom");

            var persisted = new List<string>();
            foreach (var field in typeof(PhantomDeepLink)
                         .GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
                if (field.IsLiteral && field.FieldType == typeof(string) &&
                    field.Name.EndsWith("PrefEntry"))
                    persisted.Add((string)field.GetRawConstantValue());

            Assert.AreEqual(4, persisted.Count,
                "The four shipped Phantom session keys are the ones on users' devices; a fifth " +
                "*PrefEntry const means this test has to be read, not renumbered.");

            foreach (var key in persisted)
                Assert.Contains(key, deleted,
                    $"PhantomDeepLink persists '{key}' but SessionKeysFor(\"phantom\") does not " +
                    "generate it, so ClearSession leaves it behind and 'Switch wallet' keeps part " +
                    "of the abandoned session on disk. Add the suffix to SessionKeysFor.");

            // ReadPhantomDeepLinkConst carries the rename warning; keep one named key going
            // through it so a rename fails HERE with that message.
            Assert.Contains(ReadPhantomDeepLinkConst("SessionIdPrefEntry"), deleted);
        }
    }
}

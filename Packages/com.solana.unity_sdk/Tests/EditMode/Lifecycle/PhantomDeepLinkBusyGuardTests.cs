using System;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #47: a second wallet round-trip used to overwrite the
    /// pending TaskCompletionSource, orphaning the first caller for good — the watchdog only ever
    /// touches the current one. The MWA adapter already refused this with OperationInFlight.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkBusyGuardTests
    {
        private static PhantomDeepLink NewInstance()
        {
            // The ctor wires Unity player callbacks; every other test in this folder does the same.
            var instance = (PhantomDeepLink)FormatterServices
                .GetUninitializedObject(typeof(PhantomDeepLink));
            SetField(instance, "_deepLinksWalletOptions", new PhantomWalletOptions());
            return instance;
        }

        private static void SetField(object target, string name, object value)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare '{name}'.");
            field.SetValue(target, value);
        }

        private static object GetField(object target, string name)
        {
            var field = typeof(PhantomDeepLink).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"PhantomDeepLink must still declare '{name}'.");
            return field.GetValue(target);
        }

        private static Exception Invoke(PhantomDeepLink wallet, string method, object[] args)
        {
            var info = typeof(PhantomDeepLink).GetMethod(method,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(info, $"PhantomDeepLink must still declare '{method}'.");
            try
            {
                info.Invoke(wallet, args);
                return null;
            }
            catch (TargetInvocationException e)
            {
                return e.InnerException;
            }
        }

        [Test]
        public void ASecondSignMessage_IsRefused_WhileTheFirstIsStillInFlight()
        {
            var wallet = NewInstance();
            var firstCallersHandle = new TaskCompletionSource<byte[]>();
            SetField(wallet, "_signedMessageTaskCompletionSource", firstCallersHandle);
            SetField(wallet, "_operationPending", true);

            var thrown = Invoke(wallet, "SignMessage", new object[] { new byte[] { 1 } });

            Assert.IsInstanceOf<OperationInFlightException>(thrown,
                "A second round-trip must be refused, not queued behind the first.");
            Assert.AreSame(firstCallersHandle, GetField(wallet, "_signedMessageTaskCompletionSource"),
                "Refusing after overwriting the handle would still have orphaned the first caller.");
            Assert.IsFalse(firstCallersHandle.Task.IsCompleted,
                "The first caller's own round-trip must be left untouched.");
        }

    }
}

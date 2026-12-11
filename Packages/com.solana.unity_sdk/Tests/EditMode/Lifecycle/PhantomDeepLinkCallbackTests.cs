using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for <c>PhantomDeepLink</c>'s connect-callback recognition
    /// (PATCHES.md #9, #14). The first test is built from <c>CreateLoginDeepLink</c>'s own output
    /// so the two sides can never drift again; the helper is reached through reflection.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkCallbackTests
    {
        private const string Scheme = "thecollector";

        private static bool InvokeIsConnectCallback(string url)
        {
            var method = typeof(PhantomDeepLink)
                .GetMethod("IsConnectCallback",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must expose a static IsConnectCallback(string) so the connect " +
                "callback URL it actually registers is recognised when it comes back.");
            return (bool)method.Invoke(null, new object[] { url });
        }

        /// <summary>The regression that mattered: the redirect_link the SDK sends Phantom must be
        /// the same URL the SDK later recognises. Derived from CreateLoginDeepLink rather than
        /// hardcoded, so renaming the redirect on one side alone fails here.</summary>
        [Test]
        public void IsConnectCallback_Recognises_TheRedirectCreateLoginDeepLinkRegisters()
        {
            var loginUrl = Utils.CreateLoginDeepLink(
                baseUrl: "https://phantom.app",
                redirectScheme: Scheme,
                metadataUrl: "https://b05-dev.thecollector.fun/",
                apiVersion: "v1",
                connectionPublicKey: "11111111111111111111111111111111",
                cluster: RpcCluster.DevNet);

            // redirect_link is URL-escaped inside the outgoing deeplink; recover the host part
            // Phantom will actually call us back on.
            const string marker = "redirect_link=";
            int start = loginUrl.IndexOf(marker, System.StringComparison.Ordinal);
            Assert.Greater(start, -1, "CreateLoginDeepLink must send a redirect_link.");
            start += marker.Length;
            int end = loginUrl.IndexOf('&', start);
            var escaped = end < 0 ? loginUrl.Substring(start) : loginUrl.Substring(start, end - start);
            var callbackUrl = System.Uri.UnescapeDataString(escaped);

            Assert.IsTrue(callbackUrl.StartsWith(Scheme + "://", System.StringComparison.Ordinal),
                $"Expected the callback to use the configured scheme, got '{callbackUrl}'.");
            Assert.IsTrue(InvokeIsConnectCallback(callbackUrl + "?phantom_encryption_public_key=x&nonce=y&data=z"),
                $"The connect callback '{callbackUrl}' must be recognised — it is the exact URL the " +
                "SDK asked Phantom to return to. When it is not, ParseConnectionSuccessful never " +
                "runs and the login task never completes.");
        }

        [Test]
        public void IsConnectCallback_Recognises_TheLegacyOnConnectedSpelling()
        {
            Assert.IsTrue(InvokeIsConnectCallback(Scheme + "://onConnected?data=z"));
        }

        [Test]
        public void IsConnectCallback_RejectsTheOtherCallbacks()
        {
            // These have their own branches in OnDeepLinkActivated; matching them here would
            // route a signature result into the connect parser.
            Assert.IsFalse(InvokeIsConnectCallback(Scheme + "://messageSigned?data=z"));
            Assert.IsFalse(InvokeIsConnectCallback(Scheme + "://transactionSigned?data=z"));
            Assert.IsFalse(InvokeIsConnectCallback(Scheme + "://allTransactionsSigned?data=z"));
            Assert.IsFalse(InvokeIsConnectCallback(Scheme + "://disconnect"));
        }

        [Test]
        public void IsConnectCallback_IsSafeOnEmptyInput()
        {
            // Application.absoluteURL is empty on a normal cold start, and the constructor feeds
            // it straight in.
            Assert.IsFalse(InvokeIsConnectCallback(null));
            Assert.IsFalse(InvokeIsConnectCallback(string.Empty));
        }
    }
}

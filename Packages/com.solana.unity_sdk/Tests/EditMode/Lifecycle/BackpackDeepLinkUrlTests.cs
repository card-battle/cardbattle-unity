using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for Backpack's deeplink URLs (PATCHES.md "P16"). Backpack's protocol
    /// is Phantom's parameter for parameter, so the SAME builders serve both — what has to be
    /// pinned is the method segment (camelCase; a lower-cased variant 404s into a browser) and the
    /// options that redirect the whole family at backpack.app.</summary>
    [Category("Lifecycle")]
    public class BackpackDeepLinkUrlTests
    {
        private const string BackpackBaseUrl = "https://backpack.app";
        private const string Scheme = "thecollector";
        private const string ConnectionPublicKey = "CONNPUBKEY";

        private static byte[] Key(byte fill)
        {
            var bytes = new byte[32];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(fill + i);
            return bytes;
        }

        private static string RequestUrlPrefix(string baseUrl, string apiVersion, string method)
        {
            var m = typeof(Utils).GetMethod("RequestUrlPrefix",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(m,
                "Utils must expose the shared RequestUrlPrefix(baseUrl, apiVersion, method) — it is " +
                "what makes one set of builders serve both wallets instead of a cloned family.");
            return (string)m.Invoke(null, new object[] { baseUrl, apiVersion, method });
        }

        private static string MethodName(string constName)
        {
            var field = typeof(Utils).GetField(constName,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, $"Utils must declare the const '{constName}'.");
            return (string)field.GetRawConstantValue();
        }

        // ---------------- the six methods ----------------

        [TestCase("MethodConnect", "connect")]
        [TestCase("MethodSignMessage", "signMessage")]
        [TestCase("MethodSignTransaction", "signTransaction")]
        [TestCase("MethodSignAllTransactions", "signAllTransactions")]
        public void EachMethod_BuildsTheDocumentedBackpackEndpoint(string constName, string expected)
        {
            Assert.AreEqual(expected, MethodName(constName),
                "Both wallets' docs spell the method in camelCase; a lower-cased path is not a " +
                "route either wallet serves, so the universal link falls through to a browser.");
            Assert.AreEqual($"{BackpackBaseUrl}/ul/v1/{expected}",
                RequestUrlPrefix(BackpackBaseUrl, "v1", MethodName(constName)));
        }

        [Test]
        public void AllSixMethods_ExistAsBuilders()
        {
            foreach (var builder in new[]
                     {
                         "CreateLoginDeepLink", "CreateSignMessageDeepLink",
                         "CreateSignTransactionDeepLink", "CreateSignAllTransactionsDeepLink",
                     })
                Assert.IsNotNull(typeof(Utils).GetMethod(builder,
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public),
                    $"Utils.{builder} must exist — Backpack's protocol has all six.");
        }

        // ---------------- end-to-end, for the builders that need no Transaction type ----------------

        [Test]
        public void ConnectUrl_CarriesEveryParameterBackpackRequires()
        {
            var url = Utils.CreateLoginDeepLink(BackpackBaseUrl, Scheme, "https://b05-dev.thecollector.fun/",
                "v1", ConnectionPublicKey, RpcCluster.DevNet, operationToken: "TOKEN");

            Assert.IsTrue(url.StartsWith($"{BackpackBaseUrl}/ul/v1/connect?"), url);
            Assert.IsTrue(url.Contains($"dapp_encryption_public_key={ConnectionPublicKey}"), url);
            Assert.IsTrue(url.Contains("redirect_link="), url);
            Assert.IsTrue(url.Contains("app_url="), url);
            // The operation token rides the redirect PATH (PATCHES.md #31/#41), so an unsolicited
            // callback from any other app on the device cannot complete our pending connect.
            Assert.IsTrue(url.Contains("TOKEN"), url);
        }

        [Test]
        public void SignMessageUrl_IsAimedAtBackpackAndCarriesTheEncryptedPayload()
        {
            var url = Utils.CreateSignMessageDeepLink(new byte[] { 1, 2, 3 }, Key(1), Key(9),
                "SESSION", BackpackBaseUrl, Scheme, "v1", ConnectionPublicKey, RpcCluster.DevNet,
                operationToken: "TOKEN");

            Assert.IsTrue(url.StartsWith($"{BackpackBaseUrl}/ul/v1/signMessage?"), url);
            Assert.IsTrue(url.Contains($"dapp_encryption_public_key={ConnectionPublicKey}"), url);
            Assert.IsTrue(url.Contains("&nonce="), url);
            Assert.IsTrue(url.Contains("&payload="), url);
            Assert.IsTrue(url.Contains($"{Scheme}://messageSigned/TOKEN"), url);
        }

        // ---------------- the options that redirect the family ----------------

        [Test]
        public void BackpackOptions_PointTheWholeFamilyAtBackpack()
        {
            var options = new BackpackWalletOptions();

            Assert.AreEqual(BackpackBaseUrl, options.BaseUrl,
                "Every builder takes baseUrl, so this one field is what turns Phantom's six " +
                "requests into Backpack's six.");
            Assert.AreEqual("wallet", options.WalletName,
                "This is the RESPONSE-parsing prefix, not a display name: Backpack answers connect " +
                "with wallet_encryption_public_key where Phantom sends phantom_encryption_public_key.");
            Assert.AreEqual("backpack", options.SessionKeyPrefix,
                "Its own PlayerPrefs namespace — sharing Phantom's would log Phantom users out.");
            Assert.AreEqual(Scheme, options.DeeplinkUrlScheme);
            Assert.AreEqual("v1", options.ApiVersion);
        }

        [Test]
        public void BackpackConnectUrl_BuiltFromTheOptions_HitsBackpacksConnectEndpoint()
        {
            var options = new BackpackWalletOptions();
            var url = Utils.CreateLoginDeepLink(options.BaseUrl, options.DeeplinkUrlScheme,
                options.AppMetaDataUrl, options.ApiVersion, ConnectionPublicKey, RpcCluster.DevNet);

            Assert.IsTrue(url.StartsWith("https://backpack.app/ul/v1/connect"), url);
        }

        [Test]
        public void BackpackBaseUrl_ResolvesToTheBackpackAppForTheTargetedIntent()
        {
            var method = typeof(PhantomDeepLink).GetMethod("WalletPackageForBaseUrl",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must derive the launch package from the options' BaseUrl — a second " +
                "option for it would be one more thing to keep in sync.");

            var package = (string)method.Invoke(null, new object[] { new BackpackWalletOptions().BaseUrl });
            Assert.IsTrue(MwaWalletIdentity.IsBackpack(package),
                "Without a package the launcher hands a URL carrying dapp_encryption_public_key to " +
                "whatever the OS picks — which on an unverified install is a browser (PATCHES.md #43).");

            var phantomPackage = (string)method.Invoke(null, new object[] { new PhantomWalletOptions().BaseUrl });
            Assert.IsTrue(MwaWalletIdentity.IsPhantom(phantomPackage),
                "Phantom must still resolve to app.phantom — this is the pre-existing behaviour.");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a url")]
        [TestCase("https://phantom.example.com")]
        public void UnusableBaseUrl_ResolvesToNoPackageInsteadOfThrowing(string baseUrl)
        {
            var method = typeof(PhantomDeepLink).GetMethod("WalletPackageForBaseUrl",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNull((string)method.Invoke(null, new object[] { baseUrl }),
                "A throw here would happen inside the wallet's constructor and take down login.");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("https://phantom.example.com")]
        public void AnUnmappableBaseUrl_IsReportedAsAnError_NotSwallowed(string baseUrl)
        {
            // BaseUrl is scene-editable, and no package means every deeplink is handed to
            // Application.OpenURL — the browser leak of PATCHES.md #43. Nothing may throw inside
            // the wallet's constructor, so a loud log is the only defence available.
            var method = typeof(PhantomDeepLink).GetMethod("ResolveWalletPackageOrComplain",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "PhantomDeepLink must resolve its launch package through a helper that COMPLAINS " +
                "when the host maps to nothing; a silent null downgrades the launch to the OS.");

            LogAssert.Expect(LogType.Error, new Regex("no wallet app is mapped to BaseUrl"));
            Assert.IsNull((string)method.Invoke(null, new object[] { baseUrl }));
        }

        [Test]
        public void AMappableBaseUrl_IsResolvedQuietly()
        {
            var method = typeof(PhantomDeepLink).GetMethod("ResolveWalletPackageOrComplain",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            // No LogAssert.Expect: an unexpected error log fails the test by itself, which is the
            // assertion — the normal path must stay quiet or the log stops meaning anything.
            Assert.IsTrue(MwaWalletIdentity.IsBackpack(
                (string)method.Invoke(null, new object[] { BackpackBaseUrl })));
        }

    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #41: a callback anyone on the device can send used to
    /// throw out of the parsers — a pair with no '=', a repeated key, or a payload that will not
    /// decrypt — which left the operation flag open until the 120s watchdog.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkMalformedCallbackTests
    {
        private static Dictionary<string, string> Parse(string url)
        {
            var method = typeof(PhantomDeepLink).GetMethod("ParseQueryString",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "PhantomDeepLink.ParseQueryString must exist.");
            return (Dictionary<string, string>)method.Invoke(null, new object[] { url });
        }

        private static byte[] RequireDecrypted(byte[] plaintext)
        {
            var method = typeof(PhantomDeepLink).GetMethod("RequireDecrypted",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "PhantomDeepLink.RequireDecrypted must exist.");
            try
            {
                return (byte[])method.Invoke(null, new object[] { plaintext, "signing" });
            }
            catch (TargetInvocationException e)
            {
                throw e.InnerException ?? e;
            }
        }

        [Test]
        public void QueryString_ReadsAWellFormedCallback()
        {
            var parsed = Parse("thecollector://messageSigned/tok?nonce=abc&data=xyz");
            Assert.AreEqual("abc", parsed["nonce"]);
            Assert.AreEqual("xyz", parsed["data"]);
        }

        [Test]
        public void QueryString_IsEmpty_WhenThereIsNoQueryAtAll()
        {
            // Used to Substring(0) the whole URL and parse the scheme as a key.
            Assert.IsEmpty(Parse("thecollector://messageSigned/tok"));
            Assert.IsEmpty(Parse(""));
            Assert.IsEmpty(Parse(null));
        }

        [Test]
        public void QueryString_SkipsAPairThatCarriesNoValue()
        {
            // "?foo" indexed [1] of a one-element split — IndexOutOfRangeException.
            var parsed = Parse("thecollector://messageSigned/tok?foo&data=xyz");
            Assert.IsFalse(parsed.ContainsKey("foo"));
            Assert.AreEqual("xyz", parsed["data"]);
        }

        [Test]
        public void QueryString_KeepsTheFirstOfARepeatedKey()
        {
            // ToDictionary threw ArgumentException on the duplicate.
            var parsed = Parse("thecollector://messageSigned/tok?data=first&data=second");
            Assert.AreEqual("first", parsed["data"]);
        }

        [Test]
        public void Decrypted_PassesRealPlaintextThrough()
        {
            var plaintext = new byte[] { 1, 2, 3 };
            Assert.AreSame(plaintext, RequireDecrypted(plaintext));
        }

        [Test]
        public void Decrypted_ThrowsSomethingNamed_WhenTheSessionCannotOpenThePayload()
        {
            // TryDecrypt returns null on a wrong key; the old code handed that to GetString.
            var e = Assert.Throws<InvalidOperationException>(() => RequireDecrypted(null));
            StringAssert.Contains("could not be decrypted", e.Message);
        }
    }
}

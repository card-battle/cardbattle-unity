using System;
using System.Collections.Generic;
using System.Text;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (see PATCHES.md, "P12"). The four tags the wallet flow logs under, so
    /// one logcat filter reproduces a whole login:
    /// <c>adb logcat -s Unity | grep -E "Wallet(Pick|Route|Open|Done)"</c>.</summary>
    public static class WalletLog
    {
        /// <summary>Which wallets exist, which one was chosen, and why.</summary>
        public const string Pick = "[WalletPick]";

        /// <summary>Which protocol that wallet speaks.</summary>
        public const string Route = "[WalletRoute]";

        /// <summary>The single moment a wallet app is actually opened.</summary>
        public const string Open = "[WalletOpen]";

        /// <summary>How the round trip ended.</summary>
        public const string Done = "[WalletDone]";

        // Neither identifies anything: the port is a local loopback number and the cluster is
        // public. Every other value can carry key material, so it never reaches a log.
        private static readonly HashSet<string> LoggableQueryKeys = new() { "port", "cluster" };

        /// <summary>An openable URL reduced to what is safe to log: scheme, host, path and the
        /// query KEYS, with every value redacted bar the two harmless ones. Pure, and never
        /// throws — a log line must not be able to break a login.</summary>
        public static string RedactUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return "<none>";

            var queryStart = url.IndexOf('?');
            if (queryStart < 0)
                return url;

            var builder = new StringBuilder(url.Substring(0, queryStart + 1));
            var pairs = url.Substring(queryStart + 1).Split('&');

            for (var i = 0; i < pairs.Length; i++)
            {
                if (i > 0)
                    builder.Append('&');

                var pair = pairs[i];
                var equals = pair.IndexOf('=');
                if (equals < 0)
                {
                    builder.Append(pair);
                    continue;
                }

                var key = pair.Substring(0, equals);
                builder.Append(key).Append('=');
                builder.Append(LoggableQueryKeys.Contains(key)
                    ? pair.Substring(equals + 1)
                    : "<redacted>");
            }

            return builder.ToString();
        }
    }
}

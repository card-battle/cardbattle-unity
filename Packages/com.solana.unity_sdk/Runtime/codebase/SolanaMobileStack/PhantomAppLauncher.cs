using System;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>How a Phantom deeplink URL is handed to the OS.</summary>
    public enum PhantomLaunchRoute
    {
        /// <summary>Intent aimed at one package — cannot land in a browser.</summary>
        TargetedIntent,

        /// <summary>Whatever the OS picks for the URL (browser included).</summary>
        SystemDefault,
    }

    /// <summary>LOCAL PATCH (see PATCHES.md #43). Opens a Phantom universal link straight in the
    /// Phantom app instead of letting Android resolve it, which on an unverified install routed
    /// the connect URL — carrying dapp_encryption_public_key — through Chrome and phantom.com.</summary>
    public static class PhantomAppLauncher
    {
        private const string HelperClass = "com.solana.unity.mwa.MwaChooserHelper";
        private const string UnityPlayerClass = "com.unity3d.player.UnityPlayer";

        /// <summary>Compile-time, not <c>Application.platform</c>: that is a main-thread-only API
        /// and callers here are not all guaranteed to be on it
        /// (see PATCHES.md, "Why UnitySendMessage is structurally too late").</summary>
#if UNITY_ANDROID && !UNITY_EDITOR
        private const bool AndroidRuntime = true;
#else
        private const bool AndroidRuntime = false;
#endif

        /// <summary>Pure decision half of <see cref="Open"/>, so both branches are testable off
        /// device. A blank url or package means we have nothing to aim at, so aim at nothing.</summary>
        public static PhantomLaunchRoute PlanRoute(string url, string package, bool isAndroidRuntime)
        {
            if (!isAndroidRuntime || string.IsNullOrEmpty(url) || string.IsNullOrEmpty(package))
                return PhantomLaunchRoute.SystemDefault;

            return PhantomLaunchRoute.TargetedIntent;
        }

        /// <summary>Seam for tests: <paramref name="systemOpen"/> is the fallback handler, so a
        /// test can assert the fallback fires without actually launching a browser.</summary>
        public static void Open(string url, Action<string> systemOpen)
            => Open(url, MwaWalletIdentity.PhantomPackage, systemOpen);

        /// <summary>LOCAL PATCH (see PATCHES.md "P16"). Same launch for any deeplink wallet — the
        /// package is no longer hard-wired to Phantom.</summary>
        public static void Open(string url, string walletPackage)
            => Open(url, walletPackage, Application.OpenURL);

        public static void Open(string url, string walletPackage, Action<string> systemOpen)
        {
            var route = PlanRoute(url, walletPackage, AndroidRuntime);
            Debug.Log($"{WalletLog.Open} wallet deeplink via {route} → " +
                      $"package={walletPackage ?? "<none>"} url={WalletLog.RedactUrl(url)}");

            // Backpack ships two package ids and only one of them is installed, so a single
            // miss is not a reason to hand a URL carrying dapp_encryption_public_key to a browser.
            if (route == PhantomLaunchRoute.TargetedIntent)
            {
                foreach (var candidate in MwaWalletIdentity.LaunchPackageVariants(walletPackage))
                    if (TryLaunchTargeted(url, candidate))
                        return;
            }

            try
            {
                systemOpen?.Invoke(url);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[PhantomRoute] the OS could not open the deeplink: {e.Message}");
            }
        }

        // False (never a throw) on every failure, so Open() falls back. The JNI calls only exist
        // on device; the whole body is compiled out elsewhere.
        private static bool TryLaunchTargeted(string url, string package)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayer = new AndroidJavaClass(UnityPlayerClass);
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using var helper = new AndroidJavaClass(HelperClass);
                var launched = helper.CallStatic<bool>("launchTargeted", activity, url, package);
                if (!launched)
                {
                    Debug.LogWarning($"[PhantomRoute] {package} could not open the deeplink " +
                                     "(not installed?) — falling back to the OS handler.");
                }
                return launched;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[PhantomRoute] launchTargeted failed: {e.Message}");
                return false;
            }
#else
            // Unreachable off Android: PlanRoute never returns TargetedIntent there.
            return false;
#endif
        }
    }
}

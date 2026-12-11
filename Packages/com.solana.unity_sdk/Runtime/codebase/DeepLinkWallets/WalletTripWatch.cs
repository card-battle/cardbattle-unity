using System.Globalization;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>LOCAL PATCH (see PATCHES.md #45). The decision half of the two watchdogs on a
    /// wallet round-trip, kept free of Unity and of coroutines so it is testable in EditMode —
    /// same split as <c>WalletPickPlan.Decide</c> and <c>PhantomAppLauncher.PlanRoute</c>.</summary>
    internal static class WalletTripWatch
    {
        /// <summary>Ceiling on what one frame may add. The frame that resumes the app reports the
        /// whole background gap as its delta, which would otherwise blow the budget in one step —
        /// the very wall-clock counting this patch removes.</summary>
        internal const double MaxCountedFrameSeconds = 1.0;

        /// <summary>Adds one frame of FOREGROUND time. No frames run while Android holds the app
        /// in the background, so a paused app simply stops feeding this and the clock stands still.</summary>
        internal static double AddForegroundTime(double accumulated, double frameSeconds)
        {
            if (double.IsNaN(frameSeconds) || frameSeconds <= 0d) return accumulated;
            if (frameSeconds > MaxCountedFrameSeconds) frameSeconds = MaxCountedFrameSeconds;
            return accumulated + frameSeconds;
        }

        internal static bool TimedOut(double accumulatedSeconds, double timeoutSeconds)
            => accumulatedSeconds >= timeoutSeconds;

        /// <summary>Extra sentence for the "no operation is pending" WARN. Without it that line
        /// cannot tell a forged callback from a REAL signature that came back after the round-trip
        /// was already cancelled or timed out.</summary>
        internal static string DescribeRecentOperationEnd(string kind, string reason, double secondsAgo)
        {
            if (string.IsNullOrEmpty(reason)) return string.Empty;
            var age = secondsAgo < 0d ? 0d : secondsAgo;
            return $" The last {(string.IsNullOrEmpty(kind) ? "operation" : kind)} ended " +
                   age.ToString("F1", CultureInfo.InvariantCulture) + $"s ago ({reason}), so this " +
                   "may be a genuine answer that arrived too late rather than an unsolicited callback.";
        }
    }

    /// <summary>Decides whether the user came back from the wallet EMPTY-HANDED. Driven by pause /
    /// resume, never by focus: a notification shade or the wallet's own biometric screen takes
    /// focus without backgrounding the app, and used to be read as "pressed Back".</summary>
    internal sealed class WalletReturnWatcher
    {
        private readonly double _settleSeconds;
        private bool _leftAppForWallet;
        private bool _awaitingSettle;
        private double _settledFor;

        internal WalletReturnWatcher(double settleSeconds) => _settleSeconds = settleSeconds;

        internal void OnPauseChanged(bool paused)
        {
            if (paused)
            {
                // Pausing again mid-window means the player went back INTO the wallet; the
                // settle countdown must not survive that.
                _leftAppForWallet = true;
                _awaitingSettle = false;
                _settledFor = 0d;
                return;
            }
            if (!_leftAppForWallet) return;
            _awaitingSettle = true;
            _settledFor = 0d;
        }

        /// <summary>True exactly once, when the app has stayed in the foreground for the whole
        /// settle window after a resume — i.e. no callback and no second trip into the wallet.</summary>
        internal bool Tick(double frameSeconds)
        {
            if (!_awaitingSettle) return false;
            _settledFor = WalletTripWatch.AddForegroundTime(_settledFor, frameSeconds);
            if (_settledFor < _settleSeconds) return false;
            _awaitingSettle = false;
            _leftAppForWallet = false;
            return true;
        }
    }
}

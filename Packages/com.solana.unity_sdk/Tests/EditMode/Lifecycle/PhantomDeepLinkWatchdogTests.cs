using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK.Tests.EditMode.Lifecycle
{
    /// <summary>Edit mode tests for PATCHES.md #45. Two bugs threw away REAL wallet
    /// answers: a 120 s wall clock that ran while Android held the app suspended, and a
    /// focus-regain window that read a notification shade or a biometric prompt as "pressed Back".
    /// Internals are reached by reflection, so no InternalsVisibleTo is needed.</summary>
    [Category("Lifecycle")]
    public class PhantomDeepLinkWatchdogTests
    {
        private const double TimeoutSeconds = 120d;
        private const double SettleSeconds = 3d;

        // A plausible 60 fps frame, and the one frame that resumes the app: Unity reports the
        // whole background gap as that frame's unscaledDeltaTime.
        private const double Frame = 1d / 60d;
        private const double ResumeFrameAfterFiveMinutes = 300d;

        // ---------------- reflection plumbing ----------------

        private static Type WatchType(string name)
        {
            var type = typeof(PhantomDeepLink).Assembly.GetType("Solana.Unity.SDK." + name);
            Assert.IsNotNull(type,
                $"The runtime must keep {name}: the watchdog decisions live outside the " +
                "MonoBehaviour/coroutine precisely so they can be tested here.");
            return type;
        }

        private static double AddForegroundTime(double accumulated, double frameSeconds)
        {
            var method = WatchType("WalletTripWatch").GetMethod("AddForegroundTime",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "WalletTripWatch must expose AddForegroundTime(double,double).");
            return (double)method.Invoke(null, new object[] { accumulated, frameSeconds });
        }

        private static bool TimedOut(double accumulated, double timeoutSeconds)
        {
            var method = WatchType("WalletTripWatch").GetMethod("TimedOut",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, "WalletTripWatch must expose TimedOut(double,double).");
            return (bool)method.Invoke(null, new object[] { accumulated, timeoutSeconds });
        }

        private static string DescribeRecentOperationEnd(string kind, string reason, double secondsAgo)
        {
            var method = WatchType("WalletTripWatch").GetMethod("DescribeRecentOperationEnd",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method,
                "WalletTripWatch must expose DescribeRecentOperationEnd(string,string,double).");
            return (string)method.Invoke(null, new object[] { kind, reason, secondsAgo });
        }

        /// <summary>A live WalletReturnWatcher plus the two calls the coroutine makes on it.</summary>
        private sealed class Watcher
        {
            private readonly object _instance;
            private readonly MethodInfo _onPause;
            private readonly MethodInfo _tick;

            internal Watcher(double settleSeconds)
            {
                var type = WatchType("WalletReturnWatcher");
                _instance = Activator.CreateInstance(type,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new object[] { settleSeconds }, null);
                _onPause = type.GetMethod("OnPauseChanged",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                _tick = type.GetMethod("Tick",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                Assert.IsNotNull(_onPause, "WalletReturnWatcher must expose OnPauseChanged(bool).");
                Assert.IsNotNull(_tick, "WalletReturnWatcher must expose Tick(double).");
            }

            internal void Pause() => _onPause.Invoke(_instance, new object[] { true });
            internal void Resume() => _onPause.Invoke(_instance, new object[] { false });
            internal bool Tick(double frameSeconds)
                => (bool)_tick.Invoke(_instance, new object[] { frameSeconds });

            /// <summary>Runs frames for <paramref name="seconds"/> of foreground time and reports
            /// whether the watcher declared the trip abandoned during them.</summary>
            internal bool RunFrames(double seconds)
            {
                var abandoned = false;
                for (var elapsed = 0d; elapsed < seconds; elapsed += Frame)
                    if (Tick(Frame)) abandoned = true;
                return abandoned;
            }
        }

        // ---------------- issue 6: the clock must only count foreground time ----------------

        [Test]
        public void ForegroundClock_DoesNotCountTheBackgroundGap()
        {
            // 30 s in the app, five minutes inside Phantom, 30 s back in the app. The old
            // Task.Delay saw 6.5 minutes here and had already killed a live request.
            var accumulated = 0d;
            for (var i = 0; i < 30 * 60; i++) accumulated = AddForegroundTime(accumulated, Frame);
            accumulated = AddForegroundTime(accumulated, ResumeFrameAfterFiveMinutes);
            for (var i = 0; i < 30 * 60; i++) accumulated = AddForegroundTime(accumulated, Frame);

            Assert.Less(accumulated, TimeoutSeconds,
                "Five minutes spent approving inside the wallet must not expire the round-trip: " +
                "that is exactly the case where the signature is real and gets thrown away.");
            Assert.IsFalse(TimedOut(accumulated, TimeoutSeconds));
        }

        [Test]
        public void ForegroundClock_StillExpiresAfterTwoForegroundMinutes()
        {
            var accumulated = 0d;
            for (var i = 0; i < 121 * 60; i++) accumulated = AddForegroundTime(accumulated, Frame);

            Assert.IsTrue(TimedOut(accumulated, TimeoutSeconds),
                "The hard ceiling must survive the fix — a wallet that never answers still has to " +
                "release the \"waiting...\" screen.");
        }

        [Test]
        public void ForegroundClock_ClampsASingleFrameToOneSecond()
        {
            Assert.AreEqual(1d, AddForegroundTime(0d, ResumeFrameAfterFiveMinutes), 1e-9,
                "The resume frame reports the whole background gap as its delta; counting it " +
                "would put the wall clock straight back in.");
        }

        [Test]
        public void ForegroundClock_IgnoresNonPositiveAndNaNDeltas()
        {
            Assert.AreEqual(5d, AddForegroundTime(5d, 0d), 1e-9);
            Assert.AreEqual(5d, AddForegroundTime(5d, -1d), 1e-9);
            Assert.AreEqual(5d, AddForegroundTime(5d, double.NaN), 1e-9);
        }

        [Test]
        public void TimedOut_IsExactlyAtTheBoundary()
        {
            Assert.IsFalse(TimedOut(TimeoutSeconds - 0.001d, TimeoutSeconds));
            Assert.IsTrue(TimedOut(TimeoutSeconds, TimeoutSeconds));
        }

        // ---------------- issue 7: only a real pause may cancel ----------------

        [Test]
        public void Abandoned_WhenTheAppPausesResumesAndThenStaysInFront()
        {
            var watcher = new Watcher(SettleSeconds);
            watcher.Pause();
            watcher.Resume();

            Assert.IsTrue(watcher.RunFrames(SettleSeconds + 1d),
                "Wallet taken, wallet left, no callback and no second trip: this is the Back " +
                "button, and it is the one case that must still cancel.");
        }

        [Test]
        public void NotAbandoned_WhenTheAppPausesAgainInsideTheSettleWindow()
        {
            var watcher = new Watcher(SettleSeconds);
            watcher.Pause();
            watcher.Resume();

            Assert.IsFalse(watcher.RunFrames(1d), "precondition: the window has not elapsed yet.");
            watcher.Pause(); // the player went back into the wallet to finish approving

            Assert.IsFalse(watcher.RunFrames(SettleSeconds * 3d),
                "A second trip into the wallet must disarm the countdown, not let it run out " +
                "under a signature the player is still working on.");
        }

        [Test]
        public void NotAbandoned_WhenFocusMovesButTheAppIsNeverPaused()
        {
            // The notification shade, an incoming call and the wallet's biometric prompt all take
            // focus without a pause. The watcher is only ever fed pauses, so this is "no calls".
            var watcher = new Watcher(SettleSeconds);

            Assert.IsFalse(watcher.RunFrames(SettleSeconds * 5d),
                "Focus alone must no longer cancel anything — that was issue 7.");
        }

        [Test]
        public void NotAbandoned_OnAResumeThatFollowedNoPause()
        {
            var watcher = new Watcher(SettleSeconds);
            watcher.Resume();

            Assert.IsFalse(watcher.RunFrames(SettleSeconds * 2d),
                "Without a pause first there is nothing to conclude: the app never left.");
        }

        [Test]
        public void SettleWindow_DoesNotFireEarly()
        {
            var watcher = new Watcher(SettleSeconds);
            watcher.Pause();
            watcher.Resume();

            Assert.IsFalse(watcher.RunFrames(SettleSeconds - 0.5d),
                "The return intent races the resume; cancelling before the window is up is how " +
                "the 1500 ms version threw away answers that were already on their way.");
        }

        [Test]
        public void SettleWindow_FiresExactlyOnce()
        {
            var watcher = new Watcher(SettleSeconds);
            watcher.Pause();
            watcher.Resume();
            Assert.IsTrue(watcher.RunFrames(SettleSeconds + 1d));

            Assert.IsFalse(watcher.RunFrames(SettleSeconds * 3d),
                "A second true would abort whatever round-trip is current by then.");
        }

        [Test]
        public void SettleWindow_IsNotBurnedByALongBackgroundFrame()
        {
            // Pause, resume, and the resume frame carries a five-minute delta. Clamping is what
            // stops that single frame from consuming the whole window in one step.
            var watcher = new Watcher(SettleSeconds);
            watcher.Pause();
            watcher.Resume();

            Assert.IsFalse(watcher.Tick(ResumeFrameAfterFiveMinutes),
                "One frame may contribute at most a second, so the window still needs real " +
                "foreground time to elapse.");
        }

        // ---------------- issue 6/7 wiring: the late-callback log ----------------

        [Test]
        public void LateCallbackNote_NamesTheReasonAndTheAge()
        {
            var note = DescribeRecentOperationEnd("signTransaction", "it timed out", 7.24d);

            StringAssert.Contains("signTransaction", note);
            StringAssert.Contains("it timed out", note);
            StringAssert.Contains("7.2", note,
                "The age is the whole point: it tells the reader whether the callback plausibly " +
                "belongs to the round-trip that was just cancelled.");
        }

        [Test]
        public void LateCallbackNote_IsEmptyWhenNoOperationHasEndedYet()
        {
            Assert.IsEmpty(DescribeRecentOperationEnd(null, null, 0d));
            Assert.IsEmpty(DescribeRecentOperationEnd("connect", string.Empty, 3d));
        }

        // ---------------- wiring assertions ----------------

        /// <summary>B4: the focus handler is demoted to logging. Asserted against the source
        /// because there is no runtime tell — the method's only effect is a Debug line.</summary>
        [Test]
        public void OnFocusChanged_CannotCancelAnythingAnyMore()
        {
            var body = MethodBody("private void OnFocusChanged(bool hasFocus)");

            StringAssert.DoesNotContain("FailPendingOperation", body,
                "A focus regain also happens for the notification shade and for the wallet's own " +
                "biometric screen, so it must never abort a round-trip.");
            StringAssert.DoesNotContain("_returnWatcher", body,
                "Focus must not feed the pause/resume state machine either, or issue 7 comes back " +
                "through the side door.");
        }

        [Test]
        public void OnAppPauseChanged_IsTheOnlyThingThatArmsTheReturnWatcher()
        {
            var source = File.ReadAllText(FindPhantomDeepLinkSource());
            var armed = CountOccurrences(source, "_returnWatcher?.OnPauseChanged");

            Assert.AreEqual(1, armed,
                "Exactly one signal may arm \"came back empty-handed\", and it is the pause.");
            StringAssert.Contains("_returnWatcher?.OnPauseChanged",
                MethodBody("private void OnAppPauseChanged(bool paused)"),
                "…and that signal is OnApplicationPause, forwarded by AppPauseBridge.");
        }

        [Test]
        public void TheWallClockDelayIsGone()
        {
            var source = File.ReadAllText(FindPhantomDeepLinkSource());

            StringAssert.DoesNotContain("WatchFocusReturn", source,
                "The focus-driven cancel window is what issue 7 was.");
        }

        /// <summary>Handler-leak parity with PhantomDeepLinkTeardownTests: the pause subscription
        /// is a third Unity-global handler, and it has the same three-failed-logins problem.</summary>
        [Test]
        public void Teardown_GivesBackThePauseHandler()
        {
            var before = PauseSubscribers();
            var wallet = new PhantomDeepLink(new PhantomWalletOptions(), RpcCluster.DevNet);
            Assert.AreEqual(before + 1, PauseSubscribers(),
                "precondition: the ctor really does subscribe to the pause bridge.");

            wallet.Teardown();

            Assert.AreEqual(before, PauseSubscribers(),
                "Every discarded login attempt would otherwise leave a pause handler behind, each " +
                "one holding the state of a dead round-trip.");
        }

        private static int PauseSubscribers()
        {
            var type = WatchType("AppPauseBridge");
            var field = type.GetField("PauseChanged",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(field, "AppPauseBridge must keep the PauseChanged event.");
            var handlers = field.GetValue(null) as Delegate;
            return handlers?.GetInvocationList().Length ?? 0;
        }

        private static int CountOccurrences(string haystack, string needle)
        {
            var count = 0;
            for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
                 i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) count++;
            return count;
        }

        private static string MethodBody(string signature)
        {
            var source = File.ReadAllText(FindPhantomDeepLinkSource());
            var start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.Greater(start, -1, $"Could not find `{signature}` in PhantomDeepLink.cs.");
            var end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
            Assert.Greater(end, start, $"Could not find the end of `{signature}`'s body.");
            return source.Substring(start, end - start);
        }

        private static string FindPhantomDeepLinkSource()
        {
            var packages = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Packages"));
            var matches = new List<string>(Directory.GetFiles(packages, "PhantomDeepLink.cs",
                SearchOption.AllDirectories));
            Assert.AreEqual(1, matches.Count,
                $"Expected exactly one PhantomDeepLink.cs under {packages}, found {matches.Count}.");
            return matches[0];
        }
    }
}

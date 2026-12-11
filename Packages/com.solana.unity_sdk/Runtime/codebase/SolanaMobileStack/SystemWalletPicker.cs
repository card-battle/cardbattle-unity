using System;
using UnityEngine;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>What the system picker has answered so far.</summary>
    public enum SystemWalletPickStatus
    {
        /// <summary>Still up, or its answer has already been read. Not a final state.</summary>
        Pending,

        /// <summary>The user chose a wallet. <see cref="SystemWalletPick.Package"/> is set.</summary>
        Picked,

        /// <summary>Dismissed, or abandoned without choosing. Nothing may be opened.</summary>
        Cancelled,

        /// <summary>No system picker on this device, or the answer was unreadable.</summary>
        Unavailable,
    }

    /// <summary>What the caller must DO about an answer — one branch point, so a device without a
    /// picker and a broken answer cannot drift apart.</summary>
    public enum SystemWalletPickOutcome
    {
        /// <summary>Open the wallet in <see cref="SystemWalletPick.Package"/>, once.</summary>
        OpenChosen,

        /// <summary>Open nothing at all and go back to idle.</summary>
        NothingOpened,

        /// <summary>Hand the association intent to Android untargeted and let it resolve.</summary>
        UntargetedFallback,
    }

    /// <summary>One answer from the system picker.</summary>
    public readonly struct SystemWalletPick
    {
        public readonly SystemWalletPickStatus Status;

        /// <summary>The chosen package, only for <see cref="SystemWalletPickStatus.Picked"/>.</summary>
        public readonly string Package;

        public SystemWalletPick(SystemWalletPickStatus status, string package = null)
        {
            Status = status;
            Package = package;
        }

        public override string ToString() =>
            Status == SystemWalletPickStatus.Picked ? $"{Status}({Package})" : Status.ToString();
    }

    /// <summary>LOCAL PATCH (PATCHES.md, "P13"/"P14"). Android's own <c>ACTION_PICK_ACTIVITY</c>,
    /// which answers with a ComponentName instead of launching — so the wallet is known before
    /// anything opens. P14 keeps it as the BACK ROAD behind our sheet, and its shared vocabulary.</summary>
    public static class SystemWalletPicker
    {
        private const string ActivityClass = "com.solana.unity.mwa.WalletPickActivity";
        private const string UnityPlayerClass = "com.unity3d.player.UnityPlayer";

        // Must stay byte-identical to WalletPickActivity's RESULT_* constants.
        private const string PendingToken = "pending";
        private const string CancelledToken = "cancelled";
        private const string UnavailableToken = "unavailable";
        private const string PickedPrefix = "picked:";

        /// <summary>Shows the picker. False means it could not even be started (no manifest entry,
        /// or not Android), which waiting cannot fix — the caller must fall back at once.</summary>
        public static bool Launch()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayer = new AndroidJavaClass(UnityPlayerClass);
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using var picker = new AndroidJavaClass(ActivityClass);
                return picker.CallStatic<bool>("start", activity);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{WalletLog.Pick} could not start the system wallet picker: " +
                                 $"{e.Message}");
                return false;
            }
#else
            return false;
#endif
        }

        /// <summary>Reads (and clears) whatever the picker has recorded. Never throws: an
        /// unreadable answer reads as "unavailable", because a login that hears nothing about the
        /// pick waits forever.</summary>
        public static string ReadRawResult()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var picker = new AndroidJavaClass(ActivityClass);
                return picker.CallStatic<string>("consumeResult");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{WalletLog.Pick} could not read the system picker's answer: " +
                                 $"{e.Message}");
                return UnavailableToken;
            }
#else
            return UnavailableToken;
#endif
        }

        /// <summary>Whether <paramref name="raw"/> means "no answer yet", i.e. this resume/refocus
        /// happened while the picker is still up and must simply be ignored.</summary>
        public static bool IsPending(string raw) => raw == PendingToken;

        /// <summary>Parses <c>consumeResult</c>'s token. Pure, so all four states are testable off
        /// device. <c>null</c> is the login cancelling the pick itself; an unrecognised token is
        /// Unavailable, never Pending — a wrong guess there would hang the login.</summary>
        public static SystemWalletPick ParseResult(string raw)
        {
            if (raw == null)
                return new SystemWalletPick(SystemWalletPickStatus.Cancelled);

            var token = raw.Trim();
            if (token == PendingToken)
                return new SystemWalletPick(SystemWalletPickStatus.Pending);
            if (token == CancelledToken)
                return new SystemWalletPick(SystemWalletPickStatus.Cancelled);
            if (!token.StartsWith(PickedPrefix, StringComparison.Ordinal))
                return new SystemWalletPick(SystemWalletPickStatus.Unavailable);

            var package = token.Substring(PickedPrefix.Length).Trim();
            return package.Length == 0
                ? new SystemWalletPick(SystemWalletPickStatus.Cancelled)
                : new SystemWalletPick(SystemWalletPickStatus.Picked, package);
        }

        /// <summary>The answer token for a wallet tapped in OUR bottom sheet (P14), so an in-app
        /// answer and the system picker's go through ONE parser and one outcome table.</summary>
        public static string PickedAnswer(string package)
            => string.IsNullOrEmpty(package) ? CancelledToken : PickedPrefix + package.Trim();

        /// <summary>The answer token for a pick the user backed out of.</summary>
        public static string CancelledAnswer => CancelledToken;

        /// <summary>What to do about an answer. Pending maps to the fallback deliberately: it can
        /// only reach here through a bug, and falling back logs in where hanging does not.</summary>
        public static SystemWalletPickOutcome OutcomeFor(SystemWalletPickStatus status) =>
            status switch
            {
                SystemWalletPickStatus.Picked => SystemWalletPickOutcome.OpenChosen,
                SystemWalletPickStatus.Cancelled => SystemWalletPickOutcome.NothingOpened,
                _ => SystemWalletPickOutcome.UntargetedFallback,
            };
    }
}

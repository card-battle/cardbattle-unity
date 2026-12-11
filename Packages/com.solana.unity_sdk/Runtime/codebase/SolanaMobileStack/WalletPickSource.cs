// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>Who asks the user WHICH wallet.</summary>
    public enum WalletPickSource
    {
        /// <summary>Our own bottom sheet: real app icons, one tap, and it is ours to style.</summary>
        InAppSheet,

        /// <summary>P13's back road — Android's <c>ACTION_PICK_ACTIVITY</c>. Same answer, a dialog
        /// whose shape is the phone vendor's.</summary>
        SystemPicker,
    }

    /// <summary>LOCAL PATCH (PATCHES.md, "P14"). Which UI asks the wallet question. Pure, because
    /// the fallback must be decided the same way whether it is a device or a test asking.</summary>
    public static class WalletPickSourceChoice
    {
        /// <summary>The sheet is used only when it is actually on screen; anything else falls back
        /// to the system picker, which is worse-looking but proven.</summary>
        public static WalletPickSource Decide(bool sheetRegistered, bool sheetShown)
            => sheetRegistered && sheetShown ? WalletPickSource.InAppSheet
                                             : WalletPickSource.SystemPicker;

        /// <summary>Why that source, in log words — the fallback must never be silent.</summary>
        public static string Explain(bool sheetRegistered, bool sheetShown)
        {
            if (!sheetRegistered)
                return "no in-app sheet is registered (no login UI bound)";
            return sheetShown
                ? "the in-app sheet is up"
                : "FALLBACK — the in-app sheet could not be built";
        }
    }
}

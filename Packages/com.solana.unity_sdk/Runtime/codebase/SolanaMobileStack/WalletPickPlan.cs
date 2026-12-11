using System.Collections.Generic;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
    /// <summary>What the login flow should do about "which wallet".</summary>
    public enum WalletPickAction
    {
        /// <summary>A previous connect's wallet is still installed — reuse it, ask nothing.</summary>
        UseRemembered,

        /// <summary>Exactly one wallet is installed — a question with one answer is not a question.</summary>
        UseOnlyOne,

        /// <summary>Several wallets, no usable memory — the in-app picker has to run.</summary>
        AskUser,

        /// <summary>Nothing listable. The caller falls back to an untargeted association.</summary>
        NoWallet,
    }

    /// <summary>LOCAL PATCH (see PATCHES.md, "P12"). The wallet decision as a value: which wallet,
    /// how it was arrived at, and why — so the log can say WHY a wallet opened, and so the whole
    /// decision is unit-testable without a device.</summary>
    public readonly struct WalletPickPlan
    {
        public readonly WalletPickAction Action;

        /// <summary>The package to open, or null for <see cref="WalletPickAction.AskUser"/> and
        /// <see cref="WalletPickAction.NoWallet"/>.</summary>
        public readonly string Package;

        /// <summary>Human-readable justification, for the <c>[WalletPick]</c> log line.</summary>
        public readonly string Reason;

        private WalletPickPlan(WalletPickAction action, string package, string reason)
        {
            Action = action;
            Package = package;
            Reason = reason;
        }

        /// <summary>Decides between the remembered wallet, the only wallet, asking, and giving up.
        /// Pure. <paramref name="rememberedPackage"/> is only honored while that wallet is still
        /// installed — a remembered-but-uninstalled wallet must not silently target a dead package.</summary>
        public static WalletPickPlan Decide(string rememberedPackage,
            IReadOnlyList<InstalledWallet> installed)
        {
            var count = installed?.Count ?? 0;
            if (count == 0)
            {
                return new WalletPickPlan(WalletPickAction.NoWallet, null,
                    "no installed wallet answers the association intent");
            }

            var hasRemembered = !string.IsNullOrEmpty(rememberedPackage);
            if (hasRemembered && MwaInstalledWallets.Contains(installed, rememberedPackage))
            {
                return new WalletPickPlan(WalletPickAction.UseRemembered, rememberedPackage,
                    "remembered from a previous connect and still installed");
            }

            if (count == 1)
            {
                var only = installed[0].Package;
                return new WalletPickPlan(WalletPickAction.UseOnlyOne, only,
                    hasRemembered
                        ? $"the only installed wallet; remembered {rememberedPackage} is gone"
                        : "the only installed wallet, so there is nothing to ask");
            }

            return new WalletPickPlan(WalletPickAction.AskUser, null,
                hasRemembered
                    ? $"{count} wallets installed; remembered {rememberedPackage} is gone"
                    : $"{count} wallets installed and none remembered");
        }

        public override string ToString() =>
            $"action={Action} package={Package ?? "<none>"} ({Reason})";
    }
}

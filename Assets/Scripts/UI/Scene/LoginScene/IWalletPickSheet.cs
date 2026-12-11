using System.Collections.Generic;
using Solana.Unity.SDK;

/// <summary>The wallet question's in-app answer surface (P14's bottom sheet). LoginScene owns the
/// flow and knows nothing about how the sheet is drawn; a sheet that cannot be shown sends the
/// question to P13's system picker instead of stranding the login with no way to answer.</summary>
public interface IWalletPickSheet
{
    /// <summary>Shows the wallets for the user to tap. False means the sheet could not be put on
    /// screen at all — the caller must fall back, not wait.</summary>
    bool TryShow(IReadOnlyList<InstalledWallet> wallets);

    /// <summary>Takes the sheet down. Safe to call when nothing is showing.</summary>
    void Hide();
}

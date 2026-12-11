/// <summary>
/// 8-byte Anchor instruction discriminators, copied literally from scripts/lib/anchor.ts's
/// DISC table (the-collector-smart-contract repo) rather than recomputed at runtime, to
/// guarantee byte-for-byte parity with zero hash-domain risk. Only the 9 player-wallet-
/// signable instructions this client ports are included — see the port plan for the full
/// player-signable-vs-operator-only instruction breakdown.
/// </summary>
public static class CollectorDiscriminators
{
    public static readonly byte[] CreateAccount = { 99, 20, 130, 119, 196, 235, 131, 149 };
    public static readonly byte[] DepositCards = { 112, 201, 199, 52, 177, 193, 99, 39 };
    public static readonly byte[] WithdrawCards = { 15, 81, 105, 147, 46, 184, 175, 18 };
    public static readonly byte[] CreateTable = { 214, 142, 131, 250, 242, 83, 135, 185 };
    public static readonly byte[] JoinGame = { 107, 112, 18, 38, 56, 173, 60, 128 };
    public static readonly byte[] ClaimGame = { 50, 8, 191, 4, 209, 64, 146, 12 };
    public static readonly byte[] StopTable = { 86, 41, 82, 247, 205, 155, 39, 26 };
    public static readonly byte[] ReleaseStake = { 51, 5, 28, 250, 185, 168, 18, 53 };
    public static readonly byte[] QuickPlay = { 167, 118, 82, 98, 35, 170, 164, 193 };

    /// <summary>discriminator ‖ borsh-serialized args — the full instruction data payload.</summary>
    public static byte[] Data(byte[] discriminator, byte[] args)
    {
        var result = new byte[discriminator.Length + args.Length];
        discriminator.CopyTo(result, 0);
        args.CopyTo(result, discriminator.Length);
        return result;
    }
}

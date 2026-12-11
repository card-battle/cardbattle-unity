using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// create_account instruction, byte-exact port of createAccountIx in scripts/lib/account.ts
/// (the-collector-smart-contract repo). Requires an Ed25519 pre-instruction from the oracle
/// over CollectorOracleMessages.PlayerSeed(player, playerSeed, expiry) immediately before
/// this ix (see CollectorEd25519Program) — the (signature, expiry) pair comes from a
/// backend oracle-signing service, not from this client.
/// </summary>
public static class CollectorAccountInstructions
{
    public static TransactionInstruction CreateAccount(
        CollectorProgramConfig config,
        PublicKey player,
        byte[] playerSeed,
        long expiry)
    {
        var programId = config.ProgramId;
        var args = new CollectorBorshWriter().Fixed(playerSeed, 32).I64(expiry).Build();
        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(player, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(CollectorPda.Account(programId, player), false),
            AccountMeta.ReadOnly(CollectorPda.SysvarInstructions, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.Data(CollectorDiscriminators.CreateAccount, args),
        };
    }
}

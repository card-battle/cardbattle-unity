using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// create_table / stop_table / release_stake — byte-exact port of the matching builders in
/// scripts/lib/game.ts (the-collector-smart-contract repo). create_table requires an
/// Ed25519 pre-instruction from the oracle over CollectorOracleMessages.FmvCreate(...)
/// immediately before this ix (see CollectorEd25519Program).
/// </summary>
public static class CollectorTableInstructions
{
    public struct CreateTableArgs
    {
        public ulong TableNonce;
        public bool KeepAfterWin;
        public uint MinBps;
        public uint MaxBps;
        public byte NCards;
        public List<ulong> HostFmvs;
        public long Expiry;
    }

    /// <summary>
    /// host stakes cards. Does NOT create a Game PDA. The per-game server-seed commitment is no
    /// longer part of create_table — it's now an oracle-signed arg on join_game/quick_play instead
    /// (see CollectorGameInstructions), closing a consecutive-reuse griefing hole.
    /// </summary>
    public static TransactionInstruction CreateTable(
        CollectorProgramConfig config,
        PublicKey host,
        IReadOnlyList<PublicKey> hostCardMints,
        CreateTableArgs args)
    {
        var programId = config.ProgramId;
        var table = CollectorPda.Table(programId, host, args.TableNonce);
        var data = new CollectorBorshWriter()
            .U64(args.TableNonce)
            .Bool(args.KeepAfterWin)
            .U32(args.MinBps)
            .U32(args.MaxBps)
            .U8(args.NCards)
            .VecU64(args.HostFmvs)
            .I64(args.Expiry)
            .Build();

        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(host, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(table, false),
            AccountMeta.Writable(CollectorPda.GasStation(programId), false),
            AccountMeta.ReadOnly(CollectorPda.SysvarInstructions, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
        foreach (var mint in hostCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.Data(CollectorDiscriminators.CreateTable, data),
        };
    }

    /// <summary>No args. Sets Table.status -> Closed (only when idle, i.e. no live game).</summary>
    public static TransactionInstruction StopTable(CollectorProgramConfig config, PublicKey host, PublicKey table)
    {
        return new TransactionInstruction
        {
            ProgramId = config.ProgramId,
            Keys = new List<AccountMeta>
            {
                AccountMeta.ReadOnly(host, true),
                AccountMeta.Writable(table, false),
            },
            Data = CollectorDiscriminators.StopTable,
        };
    }

    /// <summary>No args. On a Closed table, flips host BagCard lifecycle -> Available.</summary>
    public static TransactionInstruction ReleaseStake(
        CollectorProgramConfig config,
        PublicKey host,
        PublicKey table,
        IReadOnlyList<PublicKey> hostCardMints)
    {
        var programId = config.ProgramId;
        var accounts = new List<AccountMeta>
        {
            AccountMeta.ReadOnly(host, true),
            AccountMeta.Writable(table, false),
        };
        foreach (var mint in hostCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.ReleaseStake,
        };
    }
}

using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// join_game / quick_play / claim_game instructions, byte-exact port of the matching
/// builders in scripts/lib/game.ts (the-collector-smart-contract repo).
///
/// join_game and quick_play both CREATE the Game PDA — the caller must read
/// Table.game_counter (join_game) or PlayerAccount.quick_play_counter (quick_play) on-chain
/// first via CollectorAccountDecoders and derive the Game PDA (CollectorPda.Game /
/// CollectorPda.QuickGame) before calling these builders; both also require an Ed25519
/// pre-instruction from the oracle (CollectorOracleMessages.FmvJoin / FmvQuickplay)
/// immediately before this ix.
/// </summary>
public static class CollectorGameInstructions
{
    public struct JoinGameArgs
    {
        public byte NCards;
        public List<ulong> HostFmvs;
        public List<ulong> JoinerFmvs;
        public byte[] ServerSeedHash; // 32 bytes; per-game commitment, rejected if it repeats Table.last_server_seed_hash
        public long Expiry;
    }

    public struct QuickPlayArgs
    {
        public byte NUser;
        public List<ulong> UserFmvs;
        public byte NHouse;
        public List<ulong> HouseFmvs;
        public byte[] ServerSeedHash; // 32 bytes
        public long Expiry;
    }

    /// <summary>joiner locks cards; CREATES the Game at game_index = table.game_counter.</summary>
    public static TransactionInstruction JoinGame(
        CollectorProgramConfig config,
        PublicKey joiner,
        PublicKey host,
        PublicKey table,
        PublicKey game,
        IReadOnlyList<PublicKey> joinerCardMints,
        JoinGameArgs args)
    {
        var programId = config.ProgramId;
        var data = new CollectorBorshWriter()
            .U8(args.NCards)
            .VecU64(args.HostFmvs)
            .VecU64(args.JoinerFmvs)
            .Fixed(args.ServerSeedHash, 32)
            .I64(args.Expiry)
            .Build();

        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(joiner, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(table, false),
            AccountMeta.Writable(game, false),
            AccountMeta.ReadOnly(CollectorPda.Account(programId, host), false),
            AccountMeta.ReadOnly(CollectorPda.Account(programId, joiner), false),
            AccountMeta.Writable(CollectorPda.GasStation(programId), false),
            AccountMeta.ReadOnly(CollectorPda.SysvarInstructions, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
        foreach (var mint in joinerCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.Data(CollectorDiscriminators.JoinGame, data),
        };
    }

    /// <summary>Single-tx PvE create+join vs the House. Game PDA = CollectorPda.QuickGame(user, quick_play_counter).</summary>
    public static TransactionInstruction QuickPlay(
        CollectorProgramConfig config,
        PublicKey user,
        PublicKey game,
        IReadOnlyList<PublicKey> userCardMints,
        IReadOnlyList<PublicKey> houseCardMints,
        QuickPlayArgs args)
    {
        var programId = config.ProgramId;
        var data = new CollectorBorshWriter()
            .U8(args.NUser)
            .VecU64(args.UserFmvs)
            .U8(args.NHouse)
            .VecU64(args.HouseFmvs)
            .Fixed(args.ServerSeedHash, 32)
            .I64(args.Expiry)
            .Build();

        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(user, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(CollectorPda.Account(programId, user), false),
            AccountMeta.Writable(game, false),
            AccountMeta.ReadOnly(CollectorPda.HouseMarker(programId), false),
            AccountMeta.ReadOnly(CollectorPda.SysvarInstructions, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
        // remaining_accounts: user cards first, then house cards (split point = n_user).
        foreach (var mint in userCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));
        foreach (var mint in houseCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.Data(CollectorDiscriminators.QuickPlay, data),
        };
    }

    /// <summary>
    /// Winner claims pot cards + optionally offsets the USDC rake with owned BagCards.
    /// table: pass null for a PvE (Quick Play) game — encoded as the program-id placeholder,
    /// matching Anchor's optional-account convention (omitting the slot would shift every
    /// later account and break discriminator matching).
    /// </summary>
    public static TransactionInstruction ClaimGame(
        CollectorProgramConfig config,
        PublicKey winner,
        PublicKey game,
        PublicKey table,
        PublicKey winnerUsdc,
        PublicKey treasuryUsdc,
        IReadOnlyList<PublicKey> offsetMints,
        IReadOnlyList<PublicKey> claimCardMints)
    {
        var programId = config.ProgramId;
        var data = new CollectorBorshWriter().VecPubkey(offsetMints).Build();

        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(winner, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(game, false),
            table != null
                ? AccountMeta.Writable(table, false)
                : AccountMeta.ReadOnly(programId, false),
            AccountMeta.Writable(winnerUsdc, false),
            AccountMeta.Writable(treasuryUsdc, false),
            AccountMeta.ReadOnly(CollectorPda.TokenProgram, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
        foreach (var mint in claimCardMints)
            accounts.Add(AccountMeta.Writable(CollectorPda.BagCard(programId, mint), false));

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.Data(CollectorDiscriminators.ClaimGame, data),
        };
    }
}

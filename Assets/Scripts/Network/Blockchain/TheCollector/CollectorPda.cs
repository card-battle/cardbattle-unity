using System;
using System.Text;
using Solana.Unity.Programs;
using Solana.Unity.Wallet;

/// <summary>
/// PDA derivation for the_collector program, byte-exact port of scripts/lib/anchor.ts's
/// SEED table + pda()/*Pda() helpers and scripts/lib/pnft.ts's Metaplex PDA finders
/// (the-collector-smart-contract repo, common/seeds.rs is the on-chain source of truth).
/// </summary>
public static class CollectorPda
{
    // "the-collector" seed prefix + sub-seeds (common/seeds.rs).
    private static readonly byte[] SeedProgram = Encoding.UTF8.GetBytes("the-collector");
    private static readonly byte[] SeedConfig = Encoding.UTF8.GetBytes("config");
    private static readonly byte[] SeedGasStation = Encoding.UTF8.GetBytes("gas-station");
    private static readonly byte[] SeedEscrowAuth = Encoding.UTF8.GetBytes("escrow-auth");
    private static readonly byte[] SeedHouse = Encoding.UTF8.GetBytes("house");
    private static readonly byte[] SeedSystem = Encoding.UTF8.GetBytes("system");
    private static readonly byte[] SeedAccount = Encoding.UTF8.GetBytes("account");
    private static readonly byte[] SeedBagCard = Encoding.UTF8.GetBytes("bag-card");
    private static readonly byte[] SeedTable = Encoding.UTF8.GetBytes("table");
    private static readonly byte[] SeedGame = Encoding.UTF8.GetBytes("game");
    private static readonly byte[] SeedQuick = Encoding.UTF8.GetBytes("quick");

    // Metaplex Token Metadata seeds (metadata / edition / token_record PDAs).
    private static readonly byte[] SeedMetadata = Encoding.UTF8.GetBytes("metadata");
    private static readonly byte[] SeedEdition = Encoding.UTF8.GetBytes("edition");
    private static readonly byte[] SeedTokenRecord = Encoding.UTF8.GetBytes("token_record");

    // Canonical, cluster-invariant program IDs — verified equal on mainnet and devnet (see
    // common/constants.rs `mpl::AUTH_RULES_PROGRAM` and scripts/lib/pnft.ts's PNFT_PROGRAMS).
    // Only Config.ProgramId / Config.UsdcMint actually differ per cluster.
    public static readonly PublicKey TokenMetadataProgram = new("metaqbxxUerdq28cj1RbAWkYQm3ybzjb6a8bt518x1s");
    public static readonly PublicKey AuthRulesProgram = new("auth9SigNpDKz4sJJ1DfCTuZrZNSAgh9sFD3rboVmgg");
    public static readonly PublicKey TokenProgram = new("TokenkegQfeZyiNwAJbNbGKPFXCWuBvf9Ss623VQ5DA");
    public static readonly PublicKey AtaProgram = new("ATokenGPvbdGVxr1b2hvZbsiqW5xWH25efTNsLJA8knL");
    public static readonly PublicKey SystemProgram = new("11111111111111111111111111111111");
    public static readonly PublicKey SysvarInstructions = new("Sysvar1nstructions1111111111111111111111111");

    private static PublicKey Find(PublicKey programId, params byte[][] seeds)
    {
        if (!PublicKey.TryFindProgramAddress(seeds, programId, out var address, out _))
            throw new Exception($"PDA derivation failed for program {programId} (exhausted bump range)");
        return address;
    }

    public static PublicKey Config(PublicKey programId) => Find(programId, SeedProgram, SeedConfig);
    public static PublicKey GasStation(PublicKey programId) => Find(programId, SeedProgram, SeedGasStation);
    public static PublicKey EscrowAuth(PublicKey programId) => Find(programId, SeedProgram, SeedEscrowAuth);
    public static PublicKey HouseMarker(PublicKey programId) => Find(programId, SeedProgram, SeedHouse);
    public static PublicKey SystemMarker(PublicKey programId) => Find(programId, SeedProgram, SeedSystem);

    public static PublicKey Account(PublicKey programId, PublicKey wallet) =>
        Find(programId, SeedProgram, SeedAccount, wallet.KeyBytes);

    public static PublicKey BagCard(PublicKey programId, PublicKey mint) =>
        Find(programId, SeedProgram, SeedBagCard, mint.KeyBytes);

    /// <summary>[PROGRAM_SEED, "table", host, table_nonce.to_le_bytes()].</summary>
    public static PublicKey Table(PublicKey programId, PublicKey host, ulong tableNonce) =>
        Find(programId, SeedProgram, SeedTable, host.KeyBytes, CollectorLe.U64(tableNonce));

    /// <summary>PvP game: [PROGRAM_SEED, "game", table, game_index.to_le_bytes()].</summary>
    public static PublicKey Game(PublicKey programId, PublicKey table, ulong gameIndex) =>
        Find(programId, SeedProgram, SeedGame, table.KeyBytes, CollectorLe.U64(gameIndex));

    /// <summary>PvE/Quick Play game: [PROGRAM_SEED, "game", "quick", user, quick_play_counter.to_le_bytes()].</summary>
    public static PublicKey QuickGame(PublicKey programId, PublicKey user, ulong counter) =>
        Find(programId, SeedProgram, SeedGame, SeedQuick, user.KeyBytes, CollectorLe.U64(counter));

    // ── Metaplex pNFT PDAs (scripts/lib/pnft.ts) ──────────────────────────────────
    public static PublicKey Metadata(PublicKey mint) =>
        Find(TokenMetadataProgram, SeedMetadata, TokenMetadataProgram.KeyBytes, mint.KeyBytes);

    public static PublicKey MasterEdition(PublicKey mint) =>
        Find(TokenMetadataProgram, SeedMetadata, TokenMetadataProgram.KeyBytes, mint.KeyBytes, SeedEdition);

    public static PublicKey TokenRecord(PublicKey mint, PublicKey tokenAccount) =>
        Find(TokenMetadataProgram, SeedMetadata, TokenMetadataProgram.KeyBytes, mint.KeyBytes, SeedTokenRecord, tokenAccount.KeyBytes);

    /// <summary>Standard ATA(owner, mint) via the SDK's own tested helper (matches ataFor() in pnft.ts).</summary>
    public static PublicKey Ata(PublicKey owner, PublicKey mint) =>
        AssociatedTokenAccountProgram.DeriveAssociatedTokenAccount(owner, mint);
}

using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// deposit_cards / withdraw_cards instructions, byte-exact port of scripts/lib/bag.ts +
/// scripts/lib/pnft.ts (the-collector-smart-contract repo). Both instructions take NO
/// borsh args — all per-card data rides in an 8-slot remaining_accounts layout appended
/// after the static accounts, in the exact order the #[derive(Accounts)] structs in
/// deposit_cards.rs / withdraw_cards.rs expect. Reordering breaks Anchor's positional
/// account matching, so this is the highest-bug-risk file in the port — verify against
/// pnft.ts/bag.ts directly before trusting a change here.
/// </summary>
public static class CollectorBagInstructions
{
    public struct DepositCardAccounts
    {
        public PublicKey Mint;
        public PublicKey UserAta;
        public PublicKey EscrowAta;
        public PublicKey Metadata;
        public PublicKey MasterEdition;
        public PublicKey UserTokenRecord;
        public PublicKey EscrowTokenRecord;
        public PublicKey BagCard;
    }

    public struct WithdrawCardAccounts
    {
        public PublicKey Mint;
        public PublicKey EscrowAta;
        public PublicKey DestAta;
        public PublicKey Metadata;
        public PublicKey MasterEdition;
        public PublicKey EscrowTokenRecord;
        public PublicKey DestTokenRecord;
        public PublicKey BagCard;
    }

    /// <summary>Derive every deposit-side account for a single card mint (user = depositor wallet).</summary>
    public static DepositCardAccounts DeriveDepositCard(CollectorProgramConfig config, PublicKey user, PublicKey mint)
    {
        var programId = config.ProgramId;
        var escrowAuth = CollectorPda.EscrowAuth(programId);
        var userAta = CollectorPda.Ata(user, mint);
        var escrowAta = CollectorPda.Ata(escrowAuth, mint);
        return new DepositCardAccounts
        {
            Mint = mint,
            UserAta = userAta,
            EscrowAta = escrowAta,
            Metadata = CollectorPda.Metadata(mint),
            MasterEdition = CollectorPda.MasterEdition(mint),
            UserTokenRecord = CollectorPda.TokenRecord(mint, userAta),
            EscrowTokenRecord = CollectorPda.TokenRecord(mint, escrowAta),
            BagCard = CollectorPda.BagCard(programId, mint),
        };
    }

    /// <summary>Derive every withdraw-side account for a single card mint (dest = destination wallet).</summary>
    public static WithdrawCardAccounts DeriveWithdrawCard(CollectorProgramConfig config, PublicKey dest, PublicKey mint)
    {
        var programId = config.ProgramId;
        var escrowAuth = CollectorPda.EscrowAuth(programId);
        var escrowAta = CollectorPda.Ata(escrowAuth, mint);
        var destAta = CollectorPda.Ata(dest, mint);
        return new WithdrawCardAccounts
        {
            Mint = mint,
            EscrowAta = escrowAta,
            DestAta = destAta,
            Metadata = CollectorPda.Metadata(mint),
            MasterEdition = CollectorPda.MasterEdition(mint),
            EscrowTokenRecord = CollectorPda.TokenRecord(mint, escrowAta),
            DestTokenRecord = CollectorPda.TokenRecord(mint, destAta),
            BagCard = CollectorPda.BagCard(programId, mint),
        };
    }

    // Shared static-account tail (token programs, sysvar, auth-rules, system).
    private static List<AccountMeta> ProgramTail()
    {
        return new List<AccountMeta>
        {
            AccountMeta.ReadOnly(CollectorPda.TokenMetadataProgram, false),
            AccountMeta.ReadOnly(CollectorPda.TokenProgram, false),
            AccountMeta.ReadOnly(CollectorPda.AtaProgram, false),
            AccountMeta.ReadOnly(CollectorPda.SysvarInstructions, false),
            AccountMeta.ReadOnly(CollectorPda.AuthRulesProgram, false),
            // authorization_rules account: for a ruleSet=None pNFT there is no rules account.
            // MPL's "None" sentinel for an optional account is the token-metadata program id
            // itself (passing the auth-rules PROGRAM here instead yields IncorrectOwner).
            AccountMeta.ReadOnly(CollectorPda.TokenMetadataProgram, false),
            AccountMeta.ReadOnly(CollectorPda.SystemProgram, false),
        };
    }

    private static void AddDepositCardMetas(List<AccountMeta> accounts, DepositCardAccounts c)
    {
        accounts.Add(AccountMeta.ReadOnly(c.Mint, false));
        accounts.Add(AccountMeta.Writable(c.UserAta, false));
        accounts.Add(AccountMeta.Writable(c.EscrowAta, false));
        accounts.Add(AccountMeta.Writable(c.Metadata, false));
        accounts.Add(AccountMeta.ReadOnly(c.MasterEdition, false));
        accounts.Add(AccountMeta.Writable(c.UserTokenRecord, false));
        accounts.Add(AccountMeta.Writable(c.EscrowTokenRecord, false));
        accounts.Add(AccountMeta.Writable(c.BagCard, false));
    }

    private static void AddWithdrawCardMetas(List<AccountMeta> accounts, WithdrawCardAccounts c)
    {
        accounts.Add(AccountMeta.ReadOnly(c.Mint, false));
        accounts.Add(AccountMeta.Writable(c.EscrowAta, false));
        accounts.Add(AccountMeta.Writable(c.DestAta, false));
        accounts.Add(AccountMeta.Writable(c.Metadata, false));
        accounts.Add(AccountMeta.ReadOnly(c.MasterEdition, false));
        accounts.Add(AccountMeta.Writable(c.EscrowTokenRecord, false));
        accounts.Add(AccountMeta.Writable(c.DestTokenRecord, false));
        accounts.Add(AccountMeta.Writable(c.BagCard, false));
    }

    /// <summary>Build a deposit_cards instruction for a batch of already-derived cards.</summary>
    public static TransactionInstruction DepositCards(
        CollectorProgramConfig config,
        PublicKey user,
        IReadOnlyList<DepositCardAccounts> cards)
    {
        var programId = config.ProgramId;
        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(user, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(CollectorPda.GasStation(programId), false),
            AccountMeta.ReadOnly(CollectorPda.EscrowAuth(programId), false),
        };
        accounts.AddRange(ProgramTail());
        foreach (var c in cards) AddDepositCardMetas(accounts, c);

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.DepositCards,
        };
    }

    /// <summary>Build a withdraw_cards instruction for a batch of already-derived cards.</summary>
    public static TransactionInstruction WithdrawCards(
        CollectorProgramConfig config,
        PublicKey authority,
        PublicKey destination,
        IReadOnlyList<WithdrawCardAccounts> cards)
    {
        var programId = config.ProgramId;
        var accounts = new List<AccountMeta>
        {
            AccountMeta.Writable(authority, true),
            AccountMeta.ReadOnly(CollectorPda.Config(programId), false),
            AccountMeta.Writable(CollectorPda.GasStation(programId), false),
            AccountMeta.ReadOnly(CollectorPda.EscrowAuth(programId), false),
            AccountMeta.Writable(destination, false),
        };
        accounts.AddRange(ProgramTail());
        foreach (var c in cards) AddWithdrawCardMetas(accounts, c);

        return new TransactionInstruction
        {
            ProgramId = programId,
            Keys = accounts,
            Data = CollectorDiscriminators.WithdrawCards,
        };
    }
}

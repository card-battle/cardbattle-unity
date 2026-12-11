using System;
using System.Collections.Generic;
using Solana.Unity.Wallet;

/// <summary>
/// Minimal account decoders, byte-exact port of scripts/lib/decode.ts and the OFF_* /
/// read*() helpers in scripts/lib/anchor.ts + scripts/lib/game.ts (the-collector-smart-
/// contract repo). Needed client-side because join_game must read Table.game_counter and
/// quick_play must read PlayerAccount.quick_play_counter on-chain before deriving the Game
/// PDA (CollectorPda.Game / CollectorPda.QuickGame).
/// </summary>
public static class CollectorAccountDecoders
{
    // ── Config (state/config.rs): disc(8) ‖ 7×Pubkey(224) ‖ 4×u16(8) ‖ 2×u32(8) ‖ 2×i64(16) ‖
    // 4×u8(4) ‖ Vec<Pubkey> ‖ [u8;60]. Account size = 588. ──────────────────────────
    public struct ConfigView
    {
        public PublicKey Admin;
        public PublicKey OracleAuthority;
        public PublicKey HouseAuthority;
        public PublicKey SystemOperator;
        public PublicKey Treasury;
        public PublicKey HouseWallet;
        public PublicKey SystemWallet;
        public ushort PvpMakerBps;
        public ushort PvpTakerBps;
        public ushort PveMakerBps;
        public ushort PveTakerBps;
        public uint MinBpsFloor;   // system floor (FR-12) — create_table admission rail
        public uint MaxBpsCeiling; // create_table admission rail
        public long SettleWindow;
        public long ClaimWindow;
        public byte Bump;
        public byte EscrowAuthBump;
        public byte HouseMarkerBump;
        public byte SystemMarkerBump;
        public List<PublicKey> AllowedCollections;
    }

    // Account size = 8 (disc) + Config::INIT_SPACE (580) = 588. Guards against a stale
    // binary/IDL silently misdecoding: the pre-widening Config was 582 bytes both before and
    // after that change, so a size check would have caught nothing there — this one now differs,
    // so an actual assertion closes that class of bug (contract team's own handoff calls this out).
    private const int ConfigAccountSize = 588;

    public static ConfigView DecodeConfig(byte[] data)
    {
        if (data.Length != ConfigAccountSize)
            throw new ArgumentException($"DecodeConfig: expected account size {ConfigAccountSize}, got {data.Length} (stale binary/IDL?)");

        var r = new CollectorBorshReader(data, 8);
        var view = new ConfigView
        {
            Admin = r.ReadPubkey(),
            OracleAuthority = r.ReadPubkey(),
            HouseAuthority = r.ReadPubkey(),
            SystemOperator = r.ReadPubkey(),
            Treasury = r.ReadPubkey(),
            HouseWallet = r.ReadPubkey(),
            SystemWallet = r.ReadPubkey(),
            PvpMakerBps = r.ReadU16(),
            PvpTakerBps = r.ReadU16(),
            PveMakerBps = r.ReadU16(),
            PveTakerBps = r.ReadU16(),
            MinBpsFloor = r.ReadU32(),
            MaxBpsCeiling = r.ReadU32(),
            SettleWindow = r.ReadI64(),
            ClaimWindow = r.ReadI64(),
            Bump = r.ReadU8(),
            EscrowAuthBump = r.ReadU8(),
            HouseMarkerBump = r.ReadU8(),
            SystemMarkerBump = r.ReadU8(),
        };
        view.AllowedCollections = r.ReadVecPubkey();
        return view;
    }

    // ── Table (state/table.rs): disc(8) ‖ host(32) ‖ table_nonce(8) ‖ status(1) ‖ … ──
    public const int OffTableStatus = 8 + 32 + 8; // 48
    // OFF_TABLE_STATUS(48) + status(1) + keep_after_win(1) = 50; both u32.
    public const int OffTableMinBps = OffTableStatus + 1 + 1; // 50
    public const int OffTableMaxBps = OffTableMinBps + 4; // 54
    // current_game is Option<Pubkey> (borsh: None=1 byte, Some=1+32) — every field AFTER it
    // (game_counter, open_games) SHIFTS by 32 bytes depending on the tag, so the
    // counter/open_games offsets are computed dynamically from the tag, not assumed Some.
    // OFF_TABLE_STATUS(48) + status(1) + keep_after_win(1) + min_bps u32(4) + max_bps u32(4)
    // + host_cards_count(1) + host_card_mints(256) + host_fmv_total(8) + last_server_seed_hash(32) = 355.
    public const int OffTableCurrentGameTag = 355;

    // Account size = 8 (disc) + Table::INIT_SPACE (417) = 425.
    private const int TableAccountSize = 425;

    private static void AssertTableSize(byte[] data)
    {
        if (data.Length != TableAccountSize)
            throw new ArgumentException($"Table reader: expected account size {TableAccountSize}, got {data.Length} (stale binary/IDL?)");
    }

    private static int TableTailBase(byte[] data)
    {
        AssertTableSize(data);
        return OffTableCurrentGameTag + 1 + (data[OffTableCurrentGameTag] == 1 ? 32 : 0);
    }

    public static ulong ReadTableGameCounter(byte[] data) =>
        CollectorLe.ReadU64(data, TableTailBase(data));

    public static uint ReadTableOpenGames(byte[] data) =>
        CollectorLe.ReadU32(data, TableTailBase(data) + 8);

    public static byte ReadTableStatus(byte[] data)
    {
        AssertTableSize(data);
        return data[OffTableStatus];
    }

    // ── Game (state/game.rs): disc(8) ‖ table:Option<Pk>(1+32) ‖ game_index(8) ‖ mode(1) ‖
    // state(1) ‖ … ────────────────────────────────────────────────────────────────
    public const int OffGameState = 8 + 33 + 8 + 1; // 50

    public static byte ReadGameState(byte[] data)
    {
        // Game.table Option<Pubkey> @8 shifts all later fields: PvP(Some)=OFF, PvE(None)=OFF-32.
        var shift = data[8] == 1 ? 0 : -32;
        return data[OffGameState + shift];
    }

    // ── PlayerAccount (state/account.rs): disc(8) ‖ owner(32) ‖ player_seed(32) ‖
    // quick_play_counter(8) ‖ … ──────────────────────────────────────────────────────
    public const int OffAccountQuickCounter = 72;

    public static ulong ReadQuickPlayCounter(byte[] data) => CollectorLe.ReadU64(data, OffAccountQuickCounter);

    // ── BagCard (state/bag_card.rs): disc(8) ‖ mint(32) ‖ logical_owner(32) ‖
    // collection(32) ‖ lifecycle(1) ‖ … ──────────────────────────────────────────────
    public const int OffBagCardLogicalOwner = 40;
    public const int OffBagCardLifecycle = 8 + 32 + 32 + 32; // 104
    public const int OffBagCardLockedTable = 8 + 32 + 32 + 32 + 1; // 105 (Option<Pubkey>: tag, then 32)

    public static byte ReadBagCardLifecycle(byte[] data) => data[OffBagCardLifecycle];

    public static PublicKey ReadBagCardLogicalOwner(byte[] data) =>
        new CollectorBorshReader(data, OffBagCardLogicalOwner).ReadPubkey();

    // ── Enum ints (state/*.rs) ───────────────────────────────────────────────────
    public const byte TableOpen = 0;
    public const byte TableLocked = 1;
    public const byte TableClosed = 2;
    public const byte GameCreated = 0;
    public const byte GameJoined = 1;
    public const byte GameSettled = 2;
    public const byte GameVoided = 3;
    public const byte GameCancelled = 4;
    public const byte LifecycleAvailable = 0;
    public const byte LifecycleInTable = 1;
}

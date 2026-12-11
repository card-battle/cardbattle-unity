using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Plain data backing a single LobbyTable tile, built from PvpTableState (see
/// RoomTableSocketModels.cs / RoomTableSocketClient.cs). P1/P2Cards map 1:1 from
/// PvpPlayerSlot.Cards (PvpTableCard: cardMint/name/imageUrl/insuredValue — confirmed
/// against a live response, see SocketSharedModels.cs) straight into CardTileData; no
/// CardDataCache lookup needed since the table push already carries everything a tile needs
/// to render. P1BetAmountText/P2BetAmountText are each side's own card values summed (see
/// SumInsuredValue) — there's no dedicated "bet amount" field on PvpTableState itself, only
/// per-card insuredValue, so this is a client-side derivation, not a passthrough.
/// MinValuePct/MaxValuePct feed LobbyTableUI/JoinTableViewUI's own "$min - $max" join-price-range
/// text — both derive it against P1BetAmountText themselves rather than this class doing it once,
/// since the two need different wording ("Need $X - $Y to join" vs "Reqs: $X - $Y").
/// </summary>
[Serializable]
public class LobbyTableData
{
    public string TableId;
    public string MatchId;
    public LobbyTableUiState State;

    // Recency order from LobbyManager.GetTableIndex (position in pvp:join-room's state.Tables,
    // then bumped to a fresh, higher value on every pvp:table-update push for that table) —
    // TableId is a random UUID with no chronological meaning, so FilterHelper.SortTables'
    // "newest first" option sorts by this instead. -1 when built from a table LobbyManager
    // never assigned an order to (e.g. LobbySceneUI.HandleTableClicked's one-off
    // FromPvpTableState call).
    public int Index = -1;

    // Full wallet address, not shortened — StringFormat.ShortenWallet is applied at the UI
    // layer right before display (see LobbyTableUI/JoinTableViewUI), not here, since
    // JoinTableViewUI needs the real address to build a PublicKey for join_game's host account.
    public string P1WalletDisplay;
    public bool P1Present;
    public List<CardTileData> P1Cards = new();
    public string P1AvatarUrl;

    public string P2WalletDisplay;
    public bool P2Present;
    public List<CardTileData> P2Cards = new();
    public string P2AvatarUrl;
    public bool HostWin;
    public bool IsMine;

    // Absolute deadline, computed once at receipt (JoinTableViewUI.HandleTableUpdate's
    // "eos_committed" case: DateTime.UtcNow.AddSeconds(evt.SecondsRemaining), anchored to the
    // client's own clock — falls back to parsing evt.StartsAt, the server's absolute timestamp,
    // only if SecondsRemaining is missing, since that's vulnerable to client/server clock drift)
    // rather than carried as a raw seconds count — a raw count goes stale by however long the
    // join→GameScene handoff takes (network round trip + scene load), so GameSceneUI re-derives
    // "seconds remaining" from this deadline at the moment it actually shows CountdownPopup
    // instead of trusting a number that's already partly elapsed. Null if the "eos_committed"
    // push carried neither field.
    public DateTime? StartsAt;

    // The reserved-but-not-yet-joined seat (see PvpSeat's own doc comment) — null/default
    // when nobody currently holds a reservation on this table (table.Seat == null).
    public string SeatWalletAddress;
    public string SeatUserId;
    public string SeatExpiresAt; // ISO datetime
    public int SeatTimeoutSec;
    public string SeatAvatarUrl;

    public string P1BetAmountText;
    public string P2BetAmountText;

    // P2 band floor/ceiling as a % of the host's stake (PvpTableState.MinValuePct/MaxValuePct)
    // — null if the table push didn't carry them. JoinTableViewUI turns these into the actual
    // $min - $max requirement text against the host's own staked amount (P1BetAmountText).
    public double? MinValuePct;
    public double? MaxValuePct;

    public static LobbyTableData FromPvpTableState(PvpTableState table, string myWalletAddress, int index = -1)
    {
        if (table == null) return null;

        bool p1Present = table.P1 != null && !string.IsNullOrEmpty(table.P1.WalletAddress);
        bool p2Present = table.P2 != null && !string.IsNullOrEmpty(table.P2.WalletAddress);
        bool isMine = IsMyWallet(table.P1?.WalletAddress, myWalletAddress) ||
                      IsMyWallet(table.P2?.WalletAddress, myWalletAddress) ||
                      IsMyWallet(table.Seat?.WalletAddress, myWalletAddress);

        var p1Cards = ResolveCards(table.P1?.Cards);
        var p2Cards = ResolveCards(table.P2?.Cards);

        return new LobbyTableData
        {
            TableId = table.TableId,
            MatchId = table.MatchId,
            Index = index,
            State = ResolveUiState(table.Status, table.Seat != null),
            P1WalletDisplay = table.P1?.WalletAddress,
            P1Present = p1Present,
            P1Cards = p1Cards,
            P1AvatarUrl = table.P1?.Avatar,
            P1BetAmountText = FilterHelper.SumInsuredValue(p1Cards),
            MinValuePct = table.MinValuePct,
            MaxValuePct = table.MaxValuePct,
            P2WalletDisplay = table.P2?.WalletAddress,
            P2Present = p2Present,
            P2Cards = p2Cards,
            P2AvatarUrl = table.P2?.Avatar,
            P2BetAmountText = FilterHelper.SumInsuredValue(p2Cards),
            IsMine = isMine,
            HostWin = table.HostWin ?? false,
            SeatWalletAddress = table.Seat?.WalletAddress,
            SeatUserId = table.Seat?.UserId,
            SeatExpiresAt = table.Seat?.ExpiresAt,
            SeatTimeoutSec = table.Seat?.TimeoutSec ?? 0,
            SeatAvatarUrl = table.Seat?.Avatar,
        };
    }

    /// <summary>Case-sensitive wallet match (base58 Solana addresses are case-sensitive), both sides required non-empty — exposed (not just used internally by FromPvpTableState) so callers like LobbySceneUI.HandleTableClicked can check a specific side (P1/P2/Seat) against the local wallet the same way IsMine is computed.</summary>
    public static bool IsMyWallet(string wallet, string myWalletAddress) =>
        !string.IsNullOrEmpty(wallet) && !string.IsNullOrEmpty(myWalletAddress) &&
        string.Equals(wallet, myWalletAddress, StringComparison.Ordinal);

    /// <summary>Maps PvpPlayerSlot.Cards straight into CardTileData — the table push already carries name/imageUrl/insuredValue per card, so no CardDataCache round-trip is needed (unlike an earlier version of this method, written before the item shape was confirmed). BackImageUrl/CollectionAddress/MetadataUrl/Category pass through PvpTableCard's newer fields (see its own doc comment) the same way CardDataCache.MapBagCards derives them from BagCard.</summary>
    private static List<CardTileData> ResolveCards(List<PvpTableCard> cards)
    {
        if (cards == null) return new List<CardTileData>();

        return cards
            .Where(card => card != null)
            .Select(card => new CardTileData
            {
                TokenId = card.CardMint,
                Name = card.Name,
                ImageUrl = card.ImageUrl,
                BackImageUrl = card.Files?.Count > 1 ? card.Files[1] : null,
                CollectionAddress = card.CollectionAddress,
                MetadataUrl = card.MetadataUrl,
                CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue, Category = card.Category },
            })
            .ToList();
    }

    /// <summary>
    /// PvpTableState.Status is open | seated | starting | in_progress | finished | cancelled |
    /// closed (Endpoint-Design.xlsx) — mapped onto the lobby wireframe's UI states.
    /// open/seated/starting split into Waiting vs Preparing by whether a seat reservation
    /// exists yet: hasSeat is table.Seat != null, the "reserved-but-not-yet-joined" seat
    /// pvp:sitdown creates (see PvpTableState.Seat's own doc comment) — a table is genuinely
    /// open (Waiting) only while status is "open" AND nobody has reserved a seat on it yet;
    /// any of the three with a seat reserved counts as Preparing (someone's mid-join).
    /// in_progress is Live; finished is Ended (the wireframe's "win/lose" board state).
    /// cancelled/closed map to None instead of Ended — those never finished as a match, so
    /// there's no win/lose board to show, and LobbyMainUI.RefreshLists skips None entirely
    /// (not shown anywhere in the Lobby, mine or not) rather than render it broken.
    /// Anything else (including the wire's own p2_sitting/eliminating/claimable/claimed —
    /// see PvpTableState.Status's own doc comment — which this switch doesn't have a specific
    /// UI state for) also maps to None rather than Waiting: defaulting to Waiting made an
    /// eliminating/claimable/claimed table render as an open, joinable one, which is worse than
    /// just not showing it.
    /// </summary>
    private static LobbyTableUiState ResolveUiState(string status, bool hasSeat)
    {
        switch (status)
        {
            case "open":
            case "seated":
            case "starting":
                return hasSeat ? LobbyTableUiState.Preparing : LobbyTableUiState.Waiting;
            case "in_progress":
                return LobbyTableUiState.Live;
            case "finished":
            case "closed":
                return LobbyTableUiState.Ended;
            case "cancelled":
            default:
                return LobbyTableUiState.None;
        }
    }
}

public enum LobbyTableUiState
{
    None,
    Waiting,
    Preparing,
    Live,
    Ended,
}
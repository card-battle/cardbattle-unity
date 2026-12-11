/// <summary>
/// Socket.IO event names. Primary source: Docs/PostmanDoc/Endpoint-Design.xlsx, whose sheets
/// (Bag Flow, PvP Flow, PvE Flow, Game Realtime, Blockchain, Game State Machine, Supporting
/// Events, Claim API (REST)) give exact request/response JSON per event — see the matching
/// *SocketModels.cs file per group (e.g. BagSocketModels.cs, PvpMatchSocketModels.cs) for the
/// DTOs built from them, and *SocketClient.cs for the typed Emit/On wrapper methods. Where
/// this disagrees with the older Postman collection prose (Docs/PostmanDoc/postman/...), the
/// xlsx is treated as authoritative and the conflict is noted in a comment. (The sibling
/// Docs/PostmanDoc/socket-events.xlsx referenced by earlier revisions of this file no longer
/// exists in the repo; Endpoint-Design.xlsx is its successor. Docs/PostmanDoc/
/// Endpoint_Events.xlsx, despite the similar name, is an unrelated product backlog with no
/// protocol content — don't confuse the two. "Quick Play Flow" was renamed to "PvE Flow" and
/// its bot:* design replaced wholesale with pve:*, all Implemented — see PveSocketModels.cs.
/// The "Claim Verify" sheet this comment used to cite no longer exists in the workbook at all
/// — see the Verify section below.)
///
/// Grouped by function rather than by source sheet — e.g. me:card (Supporting Events sheet)
/// sits under Account & Inventory next to portfolio:list (same sheet), since both are "what
/// cards does this account have" regardless of which sheet documented them.
/// </summary>
public static class SocketEvents
{
    // ================ Account & Inventory ================
    // "What cards does this account have" — portfolio is account-wide, me:card is the same
    // idea scoped to the Bag Available card picker for create/join/Quick Play.

    // Implemented.
    public const string PortfolioList = "portfolio:list"; // C<->S, auth required, user-room
    public const string PortfolioSync = "portfolio:sync"; // C->S, auth required, user-room

    // To-Do. Available-card picker for create/join/Quick Play — draws from Bag Available
    // (status == available) only. Replaces the old pvp:inventory event, which the current
    // sheet no longer documents.
    public const string MeCard = "me:card"; // C<->S, auth required, me:{userId}

    // ================ Bag ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Bag Flow" sheet. bag:state/bag:deposit/
    // bag:withdraw are Implemented; bag:deposit-confirm/bag:withdraw-confirm are Removed
    // (deposit/withdraw are now single-call operations — see BagSocketModels.cs). The single
    // wallet-like card inventory that replaced the old Desk staging-area concept — cards move
    // between pending_deposit|available|in_table|pending_withdraw|fee_escrow|deposit_failed|
    // invalid via deposit/withdraw operations. All require auth, room bag:{userId}.

    public const string BagState = "bag:state"; // subscribe/unsubscribe; also the snapshot + per-card delta push
    public const string BagDeposit = "bag:deposit"; // create/resume/cancel a batch deposit operation
    public const string BagWithdraw = "bag:withdraw"; // create/resume/cancel a batch withdrawal operation

    // Listen only. Not a distinct emitted event — per-card deltas arrive folded into
    // bag:state's {type:"update"} push (changedCards/removedMints), never on this event name.
    // Kept only because the sheet's Event Index still lists it as Implemented; see BagState.
    public const string BagCardUpdated = "bag:card-updated";

    // No dedicated bag:error channel exists — errors for a given action arrive back on
    // whichever event was just emitted (BagGateway.toOperationError for bag:deposit/
    // bag:withdraw, already modeled as their own Type == "error" branch; toStateError for
    // bag:state, modeled as BagStatePayload's Type == "error" branch). Don't register a
    // listener on a "bag:error" event name — it will never fire.

    // ================ Room / Table (Lobby) ================
    // Getting into a PvP match: browsing the lobby, creating/joining a table, reserving a
    // seat. Once a match actually starts, control moves to game:state (PvP Match below).

    // Emit to request; also listened to by both P1 (table creator) and P2 (joiner). No auth
    // required per the sheet (unusual among these events — double check if that's intended).
    public const string PvpJoinRoom = "pvp:join-room"; // subscribe/unsubscribe; response also carries snapshot

    // Listen only.
    public const string PvpTableUpdate = "pvp:table-update";

    // Emit to request; also listened to for the direct ack. Auth required.
    public const string PvpCreateTable = "pvp:create-table"; // P1
    public const string PvpSitdown = "pvp:sitdown"; // P2
    public const string PvpStandup = "pvp:standup"; // P2 (or server-triggered timeout)
    public const string PvpJoinTable = "pvp:join-table"; // P2

    // Phase 5: Implemented. Host-only, works pre-join (Open, no P2) and post-match (Closed).
    // Ack carries an unsigned stop_table+release_stake instruction pair, signed together in one
    // atomic tx by ContractManager.SubmitCancelTableAsync (see RoomTableSocketModels.
    // PvpCancelTableResponse). pvp:close-table below is still To-Do: gateway always replies
    // pvp:error {code:"ONCHAIN_ACTION_REQUIRED"} for it (close_table on-chain wiring not shipped).
    public const string PvpCancelTable = "pvp:cancel-table"; // P1, pre-join or post-match
    public const string PvpCloseTable = "pvp:close-table"; // P1, after win when keepUntilHostLoses ON (or anytime Open no seat)

    // Listen only. Also used for game:error's identical error shape.
    public const string PvpError = "pvp:error";

    // Listen only. Implemented. Documented on the "Supporting Events" sheet (not PvP Flow) as
    // "PvP table created", but grouped here with the rest of Room/Table since it's the same
    // PvpTableState the lobby already models — a global toast, not account/community scoped.
    // No auth, no subscribe — broadcast to every connected socket the instant a table finishes
    // create_table confirmation and status flips to "open" (server: PvpGateway.handleTableUpdate,
    // gated on change=="created" && table.status=="open"). No usage wired up yet.
    public const string PvpNewGame = "pvp:new-game";

    // Listen only. Implemented. Documented on the "Supporting Events" sheet as "PvP P2 joined",
    // grouped here with the rest of Room/Table for the same reason as PvpNewGame above. Auth
    // required — personal room user:{hostUserId}, auto-joined at handshake via JWT (no subscribe
    // needed); hostUserId itself is stripped from the payload before it reaches the client
    // (routing only). Fires only for the table host (P1), only once P2's join transaction is
    // confirmed on-chain and the projection DB commit succeeds — NOT at sitdown/seat-hold time,
    // and not for a rejected/blocked join. Replaces pvp:host-table-sitdown outright (no old
    // alias): totalFmv is now the combined P1+P2 FMV of the confirmed join (was host-only), and
    // the seat-hold deadline (joiner.expiresAt/timeoutSec) is gone, since by the time this fires
    // the seat is no longer provisional. See RoomTableSocketModels.PvpP2JoinedEvent.
    public const string PvpP2Joined = "pvp:p2-joined";

    // ================ PvP Match / Gameplay ================
    // Once a table is joined and started, the actual match — countdown, card eliminations,
    // final result — all arrives on this one channel.

    // Emit to subscribe/unsubscribe; also the channel every subsequent server push
    // (snapshot, countdown, elimination, result) arrives on. Auth required. The full
    // countdown -> elimination -> result cycle (the settle pipeline: commit_eos_block ->
    // submit_eos_hash -> elimination -> settle_game) is live in production — see
    // PvpBattleUI/BattleMainUI for the client side driving it.
    public const string GameState = "game:state";

    // Listen only. Same payload shape as pvp:error per the sheet.
    public const string GameError = "game:error";

    // The "Gameplay Overview" sheet's event index also lists "game:replay" (module "game",
    // C->S, no auth, To-Do), but no sheet gives it a request/response shape — same situation
    // as leaderboard:weekly-updated below. Intentionally not modeled here yet.

    // ================ Verify (Settlement) ================
    // The "Claim Verify" sheet this section used to cite no longer exists in the workbook at
    // all (Docs/PostmanDoc/Endpoint-Design.xlsx now has 9 sheets, none named that) — it used to
    // document both verify:game/verify:error AND claim:state/claim:error (a subscribe/
    // assign_fee socket design). The claim:state/claim:error design was already marked
    // Superseded before the sheet itself disappeared: that design was never implemented
    // server-side, and Phase 5 claiming shipped instead as REST-only (GET /pvp/claimable, GET
    // /pvp/matches/:matchId/claim, POST /pvp/matches/:matchId/claims — see RestService.cs;
    // client signs the claim_game tx itself). Their constants/DTOs/client methods have been
    // deleted rather than kept as a dead shim. The chain-confirm push for a claim now arrives
    // on the existing game:state {type:"claim_progress"} channel (see PvpMatchSocketModels.cs's
    // GameStateEvent), not here. verify:game/verify:error survive only in the Gameplay
    // Overview sheet's Event Index (Status=To-Do) — there's no per-event detail sheet left to
    // confirm or update ClaimVerifySocketModels.cs's shape against, so treat that file's DTOs
    // as frozen/unverifiable rather than current until a replacement detail sheet appears.

    public const string VerifyGame = "verify:game"; // C<->S, no auth required, user-room
    public const string VerifyError = "verify:error"; // S->C only, user-room

    // ================ PvE (vs House) ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "PvE Flow" sheet — renamed from "Quick Play Flow"
    // and rebuilt: the old bot:vault/bot:quote/bot:card-lock/bot:select/bot:error design below
    // was Status=To-Do and never shipped; the sheet replaced it wholesale with these pve:*
    // events, every one of them now Status=Implemented. The Gameplay Overview sheet's flow
    // narrative and Event Index both still describe the old bot:* names (Status=To-Do) — that's
    // stale prose lagging this detail sheet, the same "trust the detailed sheet" call as
    // BagErrorCode/GameState's own doc comments make elsewhere in this file, not a live
    // contradiction to reconcile. See PveSocketModels.cs for the DTOs and PveSocketClient.cs
    // for the typed wrappers. After pve:create's prepare succeeds, the client itself builds and
    // signs the QuickPlay instruction on Solana (Assets/Scripts/Network/Blockchain/
    // TheCollector/Instructions/CollectorGameInstructions.cs — same builder the old bot:*
    // design was always going to end up calling, just under a different event name); the old
    // "quickgame" read-only legacy channel this section used to also list isn't mentioned
    // anywhere in the current sheet at all and has been dropped along with bot:*.

    public const string PveVault = "pve:vault"; // C<->S, auth required, pve-vault-room
    public const string PveCardLock = "pve:card-lock"; // C->S (side effect: broadcasts PveVault update to pve-vault-room), auth required
    public const string PveQuote = "pve:quote"; // C->S, auth required, request socket only
    public const string PveCreate = "pve:create"; // C<->S, auth required, request socket + pve-user:{userId} join
    public const string PveGame = "pve:game"; // S->C (joined push to pve-user:{userId}) then C<->S (subscribe/unsubscribe + realtime pushes on pve-game:{gameId})
    public const string PveError = "pve:error"; // S->C only, request socket

    // ================ Chat ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Supporting Events" sheet. Status=To-Do. Single
    // event for subscribe/unsubscribe, send, and all replies including errors — the sheet's
    // 3 rows (subscribe/state, send/message, error) all share this one name, discriminated
    // by the request's "action" and the response's "type". See ChatSocketModels.cs.

    public const string GlobalChat = "global.chat"; // C<->S, auth required, chat-global-room (error replies: S->C only, user-room)

    // ================ Community / Live Feed ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Supporting Events" sheet.

    // Implemented (mock — 5 entries server-side;
    // PvpGateway/PveGateway.handleResult later). Same event name for request and response,
    // per convention with bag:state/pvp:join-room.
    public const string LiveWin = "live:win"; // C<->S, no auth required, live:win room
    public const string Notification = "notification"; // S->C only, auth required, user-room

    // Implemented. Same event name for request and response, per convention with live:win/
    // bag:state. No room/subscribe: client emits with no payload to fetch whatever message is
    // currently set (type="state", data nullable); server also broadcasts type="new" to every
    // connected client (no auth) whenever an admin posts a fresh one. Request errors (type=
    // "error") return only to the requesting socket. See CommunitySocketModels.SystemMessageEvent.
    public const string SystemMessage = "system:message"; // C<->S, no auth required, global broadcast

    // ================ Leaderboard ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Supporting Events" sheet. Weekly leaderboard: top
    // 100 by score + the viewer's own rank. Auth optional — anonymous viewers get me=null,
    // authed viewers (JWT via handshake) get their rank. Subscribe returns the current state on
    // leaderboard:weekly. See LeaderboardSocketModels.cs.
    //
    // The sheet's prose mentions a "leaderboard:weekly-updated" push event but gives it no row
    // or payload spec, so it's intentionally not modeled here yet.
    public const string LeaderboardWeekly = "leaderboard:weekly"; // C<->S, auth optional; subscribe/unsubscribe + state snapshot
}

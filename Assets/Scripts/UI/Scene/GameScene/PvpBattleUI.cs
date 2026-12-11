using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using AGame.Core;
using Cysharp.Threading.Tasks;

/// <summary>
/// GameScene's own PvP battle-screen coordinator — everything that used to live directly on
/// GameSceneUI before it was split into shared chrome (GameSceneUI) + this PvP-specific
/// script + the PvE equivalent (PveBattleUI). Follows PveBattleUI's own StartMatch/StopMatch
/// convention (explicit calls from GameScene.Start()/OnDestroy(), not Unity's OnEnable/OnDisable)
/// instead of GameSceneUI's old always-on wiring, so GameScene no longer needs to disable
/// anything when a visit turns out to be PvE — this script simply never starts in that case.
///
/// StartMatch(table) must subscribe to MatchManager.OnGameStateEvent/OnInitialized BEFORE calling
/// MatchManager.Instance.Initialize(table) — OnInitialized fires synchronously *inside*
/// Initialize() itself (before even its own NetworkManager check), so a subscription added
/// afterward would miss it entirely and _pendingTable would never get set, silently breaking the
/// countdown-from-StartsAt resume path in HandleGameStateEvent's "state" case. This mirrors
/// PveBattleUI.StartMatch's own subscribe-then-Initialize shape exactly. _started guards against
/// a redundant StartMatch call silently missing OnInitialized the same way (MatchManager.Initialize
/// itself no-ops without firing OnInitialized if already started) — a real risk now that starting
/// is an explicit call rather than tied to Unity's own enable/disable cycle.
///
/// WinPopup/LosePopup now live on the shared GameSceneUI (see its own class doc comment) —
/// PveBattleUI shows them too for its own "result" push, so this class reaches them via
/// _sharedUI.WinPopup/_sharedUI.LosePopup rather than owning its own SerializeField pointers.
/// Their own OnBackToLobbyClicked/OnFairClicked/OnCloseTableClicked/OnClaimClicked still wire
/// directly to this class's own handlers, not through GameSceneUI.OnBackClicked/OnFairClicked
/// (those two cover only the shared chrome's own buttons).
/// </summary>
public class PvpBattleUI : MonoBehaviour
{
    [SerializeField] private GameScene _gameScene;
    [SerializeField] private GameSceneUI _sharedUI;

    /// <summary>Tracks the current match across game:state pushes — see HandleGameStateEvent's doc comment for the create-vs-update split.</summary>
    private BattleMatchData _battleMatchData;

    /// <summary>Stashed by HandleInitialized until the first game:state "state" push actually lands (see HandleGameStateEvent's "state" case) — null once consumed, so the shared CountdownPopup only ever gets shown off StartsAt once per match.</summary>
    private LobbyTableData _pendingTable;

    // Set once a scene change has started (Back, Leave, Claim, or a successful Close Table) —
    // BaseScene.LoadSceneAsync has no re-entrancy guard, so a double tap (or Claim then Back)
    // otherwise kicked off two concurrent Addressables preloads + scene loads.
    private bool _leaving;

    // Close Table's tap-to-prepared gap — same double-sign hazard LobbyTableUI's cancel had (a
    // loading overlay couldn't cover it here anyway: every game:state push hides it). A rejection
    // arrives as pvp:error, which this view doesn't listen to, so the request phase simply
    // expires (see SubmitAttempt).
    private readonly SubmitAttempt _cancelAttempt = new(PopupLoading.ExtendedMaxShowSeconds);

    // Which match's result presentation already ran — a redelivered "result" push would otherwise
    // replay ShowResult (mascot restored to a mid-tween position, "end game" twice) and re-open
    // WinPopup/LosePopup. PvE has the same guard (PveBattleUI's hadWinner check).
    private string _resultShownFor;

    private bool _started;

    /// <summary>Wires every subscription for a fresh match — see class doc comment for the OnInitialized-before-Initialize ordering requirement. No-ops (with a warning) if already started.</summary>
    public void StartMatch(LobbyTableData table)
    {
        if (_started)
        {
            GameLog.LogWarning("[PvpBattleUI] StartMatch called while already started — ignoring.");
            return;
        }

        _started = true;
        GameLog.Log($"[PvpBattleUI] StartMatch — tableId={table?.TableId}, matchId={table?.MatchId}, state={table?.State}");

        if (_sharedUI != null)
        {
            _sharedUI.OnBackClicked += HandleBackToLobbyClicked;
            _sharedUI.OnFairClicked += HandleFairClicked;
        }

        if (_sharedUI?.WinPopup != null)
        {
            _sharedUI.WinPopup.OnBackToLobbyClicked += HandleBackToLobbyClicked;
            _sharedUI.WinPopup.OnFairClicked += HandleFairClicked;
            _sharedUI.WinPopup.OnCloseTableClicked += HandleCloseTableClicked;
            _sharedUI.WinPopup.OnClaimClicked += HandleClaimClicked;
        }

        if (_sharedUI?.LosePopup != null)
        {
            _sharedUI.LosePopup.OnBackToLobbyClicked += HandleBackToLobbyClicked;
            _sharedUI.LosePopup.OnFairClicked += HandleFairClicked;
        }

        // Must subscribe before Initialize() — see class doc comment.
        MatchManager.Instance.OnGameStateEvent += HandleGameStateEvent;
        MatchManager.Instance.OnInitialized += HandleInitialized;
        MatchManager.Instance.OnGameError += HandleGameError;
        MatchManager.Instance.Initialize(table);

        // Deliberately last: NetworkManager.On (which this and Initialize() above both funnel
        // into) throws if NetworkManager's own socket was never constructed (e.g. no ServerConfig
        // assigned — testing GameScene directly without the real Login boot flow). Keeping this
        // after the subscriptions above means that failure mode still leaves MatchManager's own
        // event wiring intact instead of aborting StartMatch before it gets there — same ordering
        // GameSceneUI's old OnEnable relied on. Safe despite LobbyManager also wrapping this same
        // event name — LobbyScene.OnDestroy() calls LobbyManager.Shutdown(), which Offs
        // PvpCancelTable before GameScene (and this StartMatch) is ever reached.
        RoomTableSocketClient.OnPvpCancelTable(HandleCancelTableResponse);
    }

    /// <summary>Same self-teardown as PveBattleUI.OnDestroy — GameScene.OnDestroy's own `if (_pvpBattleUI != null)` check can't reach a component Unity already destroyed, and StopMatch's _started guard makes the double call harmless.</summary>
    private void OnDestroy() => StopMatch();

    /// <summary>Tears down every subscription this screen owns — mirrors PveBattleUI.StopMatch. No-ops if never started.</summary>
    public void StopMatch()
    {
        if (!_started) return;
        _started = false;
        GameLog.Log("[PvpBattleUI] StopMatch");

        if (_sharedUI != null)
        {
            _sharedUI.OnBackClicked -= HandleBackToLobbyClicked;
            _sharedUI.OnFairClicked -= HandleFairClicked;
        }

        if (_sharedUI?.WinPopup != null)
        {
            _sharedUI.WinPopup.OnBackToLobbyClicked -= HandleBackToLobbyClicked;
            _sharedUI.WinPopup.OnFairClicked -= HandleFairClicked;
            _sharedUI.WinPopup.OnCloseTableClicked -= HandleCloseTableClicked;
            _sharedUI.WinPopup.OnClaimClicked -= HandleClaimClicked;
        }

        if (_sharedUI?.LosePopup != null)
        {
            _sharedUI.LosePopup.OnBackToLobbyClicked -= HandleBackToLobbyClicked;
            _sharedUI.LosePopup.OnFairClicked -= HandleFairClicked;
        }

        MatchManager.Instance.OnGameStateEvent -= HandleGameStateEvent;
        MatchManager.Instance.OnInitialized -= HandleInitialized;
        MatchManager.Instance.OnGameError -= HandleGameError;
        MatchManager.Instance.Shutdown();

        if (NetworkManager.HasInstance) NetworkManager.Instance.Off(SocketEvents.PvpCancelTable);

        _battleMatchData = null;
        _pendingTable = null;
    }

    /// <summary>Only warns "the game will continue even if you leave" when _battleMatchData actually has a GameId, i.e. a match has really started (the first "state" push landed) — before that (still waiting on the opponent / countdown never reached game:state), there's no live match to warn about, so this leaves straight away. Subscribed to GameSceneUI.OnBackClicked (the shared button) and each ResultPopup's own OnBackToLobbyClicked.</summary>
    private void HandleBackToLobbyClicked()
    {
        if (_gameScene == null)
        {
            GameLog.LogError("[PvpBattleUI] No GameScene assigned.");
            return;
        }

        if (_leaving) return;

        if (string.IsNullOrEmpty(_battleMatchData?.Status) || _battleMatchData?.Status == "starting" ||
            _battleMatchData?.Status == "finished")
        {
            LeaveAsync(_gameScene.LoadLobby).Forget();
            return;
        }

        UIManager.Instance.ShowPopupConfirm(
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE_GAME_CONFIRM", "Are you sure you want to leave the game?\nThe game will continue even if you leave."),
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE_GAME_CONFIRM_TITLE", "Leaving the game?"),
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE", "Leave"),
            onConfirm: () => LeaveAsync(_gameScene.LoadLobby).Forget(),
            confirmText2: LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "RESUME", "Resume"),
            confirmSpriteColor: PopupConfirm.ButtonSpriteColor.Red);
    }

    /// <summary>Opens the shared PopupFairness off the live-tracked _battleMatchData (see PopupFairness.Show(BattleMatchData) for which fields may still be "-" this early — result-only fields like ServerSeed/EosBlockNumber/EosBlockHash aren't populated until a "result" push actually lands). Subscribed to GameSceneUI.OnFairClicked (the shared button) and each ResultPopup's own OnFairClicked.</summary>
    private void HandleFairClicked()
    {
        _sharedUI?.ShowFairness(_battleMatchData);
    }

    /// <summary>Re-renders the shared PopupFairness in place while it's already open — see GameSceneUI.RefreshFairnessPopupIfShown's own doc comment. Called from HandleGameStateEvent's "elimination"/"result" cases.</summary>
    private void RefreshFairnessPopupIfShown()
    {
        _sharedUI?.RefreshFairnessPopupIfShown(_battleMatchData);
    }

    /// <summary>
    /// pvp:cancel-table, not pvp:close-table — cancel-table is the one actually Implemented
    /// (Phase 5); close-table still always errors ONCHAIN_ACTION_REQUIRED server-side. Fire-and-
    /// forget here, same split as LobbyTableUI.HandleCancelClicked: this only sends the request;
    /// HandleCancelTableResponse below signs+broadcasts the response's unsigned
    /// stop_table+release_stake instruction pair, mirroring LobbySceneUI's own handling of the
    /// same event in Lobby scene.
    /// </summary>
    private void HandleCloseTableClicked()
    {
        string tableId = _battleMatchData?.TableId;
        if (string.IsNullOrEmpty(tableId))
        {
            GameLog.LogWarning("[PvpBattleUI] Cannot cancel table — no TableId.");
            return;
        }

        if (!NetworkManager.HasInstance || !NetworkManager.Instance.IsConnected)
        {
            GameLog.LogWarning("[PvpBattleUI] Cannot cancel table — not connected.");
            return;
        }

        if (_cancelAttempt.IsBusy)
        {
            GameLog.Log($"[PvpBattleUI] Close Table tapped while a cancel is still {_cancelAttempt.Current} — ignored.");
            return;
        }

        // Guard only, no loading overlay: a rejection arrives as pvp:error, which nothing in
        // GameScene listens to, so an overlay would sit there until its auto-hide on every
        // rejection. CancelTableHelper shows its own overlay once there's something to sign.
        _cancelAttempt.Begin();
        GameLog.Log($"[PvpBattleUI] {SocketEvents.PvpCancelTable} -> tableId={tableId}");
        RoomTableSocketClient.EmitPvpCancelTable(tableId);
    }

    /// <summary>WinPopup's Claim button — stashes _battleMatchData.MatchId (the id ClaimPopup's list/ClaimDetailViewUI actually key off, not GameId/TableId/MatchNumberId — see BattleMatchData's own field doc comments) via GameManager.SetPendingClaimMatchId, then leaves GameScene for HomeScene the same fire-and-forget way HandleBackToLobbyClicked does. HomeSceneUI.Start() is what actually opens ClaimPopup (and, matchId permitting, drills into this match's detail) once HomeScene finishes loading.</summary>
    private void HandleClaimClicked()
    {
        if (_gameScene == null)
        {
            GameLog.LogError("[PvpBattleUI] No GameScene assigned.");
            return;
        }

        if (_leaving) return;
        if (GameManager.HasInstance) GameManager.Instance.SetPendingClaimMatchId(_battleMatchData?.MatchId);
        LeaveAsync(_gameScene.LoadHome).Forget();
    }

    /// <summary>Runs one scene change at a time (see _leaving). Clears the latch again if the load
    /// returns with this scene still alive — a failed preload/load leaves the player here, and they
    /// must be able to try again; on success this object is destroyed with the scene.</summary>
    private async UniTaskVoid LeaveAsync(Func<UniTask> load)
    {
        if (_leaving) return;
        _leaving = true;
        try
        {
            await load();
        }
        finally
        {
            if (this != null) _leaving = false;
        }
    }

    /// <summary>RoomTableSocketClient.OnPvpCancelTable passthrough — pvp:cancel-table's immediate {type:"prepared", instructions} ack for HandleCloseTableClicked's fire-and-forget emit. Same shape as LobbySceneUI.HandleCancelTableResponse; the actual sign+broadcast is shared via CancelTableHelper.</summary>
    private void HandleCancelTableResponse(PvpCancelTableResponse response)
    {
        GameLog.Log($"[PvpBattleUI] {SocketEvents.PvpCancelTable} <- {JsonConvert.SerializeObject(response)}");

        // Only sign the response to this view's own still-waiting request — a duplicate (double
        // tap before this guard existed server-side, or a late answer after the request expired)
        // would otherwise open a second wallet prompt for a table already being cancelled.
        if (!_cancelAttempt.IsAwaiting(SubmitAttempt.Phase.Requesting))
        {
            GameLog.LogWarning($"[PvpBattleUI] {SocketEvents.PvpCancelTable} response arrived with no cancel waiting — ignored.");
            return;
        }

        _cancelAttempt.Enter(SubmitAttempt.Phase.Signing);
        SubmitCancelTable(response, _cancelAttempt.Id).Forget();
    }

    private async UniTaskVoid SubmitCancelTable(PvpCancelTableResponse response, int attemptId)
    {
        bool success;
        try
        {
            success = await CancelTableHelper.SubmitCancelTableAsync(response, "PvpBattleUI");
        }
        finally
        {
            _cancelAttempt.End(attemptId);
        }

        if (success && this != null) HandleBackToLobbyClicked();
    }

    /// <summary>
    /// game:state's "state" push is the first payload carrying the real gameId (GameScene.Start()
    /// only has tableId when it kicks off MatchManager.Initialize) — refresh once that arrives.
    /// Tracks _battleMatchData across pushes: "state" is the only Type carrying Players, so it
    /// replaces _battleMatchData wholesale via BattleMatchData.FromGameStateSnapshot (create new);
    /// every other Type that BattleMatchData tracks fields for (currently just "elimination")
    /// layers onto the existing instance via MergeFrom instead, so fields only a "state" push set
    /// (Bottom/TopCards etc.) aren't lost.
    /// </summary>
    private void HandleGameStateEvent(GameStateEvent evt)
    {
        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;

        // A "state" push whose Status is "awaiting_eos_commit" means the Operator hasn't
        // committed the EOS block yet — no countdown/elimination/result will arrive until it
        // does (see Docs/unity-socket-connection.md). Every push here first closes whatever
        // loading overlay a prior "state" push opened for that, then the "state" case below
        // re-opens it only if THIS push is itself still awaiting_eos_commit — so it stays up
        // exactly until the next game:state push of any kind.
        if (UIManager.HasInstance) UIManager.Instance.HideLoading();

        switch (evt?.Type)
        {
            case "state":
                // A later "state" push (e.g. status "finished", which can arrive shortly after
                // "result" for the same match) carries no loser field and only a reduced winner
                // shape — but MergeFrom's own guarded merge only ever applies Winner/Loser from an
                // actual "result" push (see its doc comment), so merging this push in is still
                // safe and is what lets Status actually reach "finished" (HandleBackToLobbyClicked
                // needs that to skip its leave-confirm prompt post-match). Only the very first
                // "state" push (no instance yet) builds fresh via FromGameStateSnapshot.
                if (_battleMatchData == null) _battleMatchData = BattleMatchData.FromGameStateSnapshot(evt, myWallet);
                else _battleMatchData.MergeFrom(evt, myWallet);

                _sharedUI?.RefreshGameTag(_battleMatchData.MatchNumberId);
                RefreshBattleView(true);

                if (evt.Status == "finished")
                {
                    // The "result" push already handled (or is about to handle) the actual match
                    // outcome — don't re-run the awaiting_eos_commit/countdown logic below for a
                    // match that's already over.
                    break;
                }

                if (evt.Status == "awaiting_eos_commit")
                {
                    if (UIManager.HasInstance)
                        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LOADING_WAITING_MATCH_START", "Waiting for match to start..."),
                            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
                }
                else
                {
                    _sharedUI?.RefreshGameWave(evt.Wave ?? 0);
                    if (_pendingTable != null)
                    {
                        if (_pendingTable.StartsAt.HasValue)
                        {
                            GameLog.Log(
                                $"[PvpBattleUI] Show countdown based on table remaining: {_pendingTable.StartsAt.Value} (now: {DateTime.UtcNow})");
                            int remaining =
                                (int)Math.Floor((_pendingTable.StartsAt.Value - DateTime.UtcNow).TotalSeconds);
                            if (remaining > 0) _sharedUI?.CountdownPopup?.Show(remaining);
                        }

                        _pendingTable = null;
                    }
                }

                break;
            case "countdown":
                _battleMatchData?.MergeFrom(evt, myWallet);
                _sharedUI?.RefreshGameWave(evt.Wave ?? _battleMatchData?.Wave ?? 0);
                GameLog.Log($"[PvpBattleUI] Show countdown based on game:countdown: {evt.SecondsRemaining}");
                _sharedUI?.CountdownPopup?.Show(evt.SecondsRemaining ?? 0);
                break;
            case "elimination":
                _battleMatchData?.MergeFrom(evt, myWallet);
                _sharedUI?.RefreshGameWave(_battleMatchData?.Wave ?? 0);
                RefreshBattleView();
                if (_sharedUI?.BattleMainUI != null && _battleMatchData != null)
                    _sharedUI.BattleMainUI.PlayEliminationEffectAsync(_battleMatchData, _sharedUI.MascotChatUI, _sharedUI.MascotSpine, _sharedUI.EffectAttack).Forget();
                RefreshFairnessPopupIfShown();
                break;
            case "result":
                _battleMatchData?.MergeFrom(evt, myWallet);
                RefreshBattleView();
                string resultKey = _battleMatchData?.GameId ?? _battleMatchData?.MatchId ?? _battleMatchData?.TableId ?? string.Empty;
                if (_resultShownFor != resultKey)
                {
                    _resultShownFor = resultKey;
                    ShowBattleResultAsync(myWallet).Forget();
                }
                else
                {
                    GameLog.Log($"[PvpBattleUI] Duplicate {SocketEvents.GameState} result for {resultKey} — presentation already ran.");
                }
                RefreshFairnessPopupIfShown();
                break;
            case "claim_progress":
                break;
        }
    }

    /// <summary>
    /// MatchManager.OnInitialized fired — Table/TableId/GameId are known synchronously here,
    /// right from GameScene.Start(), before game:state's first (async, possibly-never-arriving)
    /// "state" push. Just stashes table rather than acting on it immediately: showing the shared
    /// CountdownPopup off table.StartsAt only actually happens once that first "state" push lands
    /// (see HandleGameStateEvent's "state" case), so this stays gated on game:state actually
    /// confirming the match instead of racing ahead of it.
    /// </summary>
    private void HandleInitialized(LobbyTableData table)
    {
        _pendingTable = table;
    }

    /// <summary>Surfaces a mid-match game:error push (see PvpErrorPayload's own doc comment for the code enum) as a toast rather than dropping it silently — this event had no UI subscriber before.</summary>
    private void HandleGameError(PvpErrorPayload error)
    {
        // Server text is English and technical — logged, not shown; the player gets the localized
        // copy for the code (see ServerErrorMessages).
        GameLog.LogWarning($"[PvpBattleUI] game:error {error?.Code}: {error?.Message}");
        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(ServerErrorMessages.ForOrGeneric(error?.Code), ToastMessage.ToastType.Error);
    }

    /// <summary>Hides BattleMainUI's board only while there's neither a confirmed gameId nor even a tableId — MatchManager.TableId is set by Initialize() as soon as GameScene starts, before game:state's first "state" snapshot arrives, so a table context alone is enough to show the board.</summary>
    private void RefreshBattleView(bool init = false)
    {
        if (_sharedUI?.BattleMainUI == null || _battleMatchData == null) return;
        _sharedUI.BattleMainUI.RefreshFromSnapshot(_battleMatchData, init);
    }

    /// <summary>Calls BattleMainUI.ShowResult (the board's own Win banner/Survived overlay plus its "game_result" mascot line/Spine reaction) and waits for it to actually finish before WinPopup/LosePopup covers it, instead of a fixed delay guess. Cancels on this object's own destroy (same idiom as LoginSceneUI/LoginScene/ChatPopup) so a scene teardown mid-wait doesn't resume into a destroyed _sharedUI/WinPopup — Unity's fake-null wouldn't be caught by a plain null-conditional call.</summary>
    private async UniTaskVoid ShowBattleResultAsync(string myWallet)
    {
        if (_sharedUI?.BattleMainUI != null && _battleMatchData != null)
        {
            await _sharedUI.BattleMainUI.ShowResult(_battleMatchData, _sharedUI.MascotChatUI, _sharedUI.MascotSpine)
                .AttachExternalCancellation(this.GetCancellationTokenOnDestroy());
        }

        UpdateBattleResult(myWallet);
    }

    /// <summary>
    /// Shows WinPopup when myWallet matches Winner.WalletAddress, LosePopup when it matches
    /// Loser.WalletAddress — neither for a spectator (matches neither). WinPopup's cards/value
    /// come straight off Winner.WinningCards/NetWinnings, both directly confirmed by a real
    /// captured "result" push (see GameResultWinner's doc comment). LosePopup has no such
    /// fields of its own on the wire — Loser only ever carries WalletAddress — so its cards/
    /// value are derived instead from the loser's own original hand (BattleMatchData.
    /// BottomCards/TopCards, whichever side's wallet matches Loser.WalletAddress) and the sum
    /// of those cards' InsuredValue, on the reasoning that everything staked is everything lost.
    /// This is a best-effort mapping, not something the "result" push itself confirms — revisit
    /// if the backend ever adds an explicit loser-side cards/value field.
    /// </summary>
    /// <summary>NetWinnings is "string | number" on the wire — as a number, JToken.ToString()
    /// formats with the device culture ("12,5" on a comma-decimal locale), which ResultPopup's
    /// invariant re-parse reads as 125. Numbers are formatted invariant; strings pass through.</summary>
    private static string InvariantAmount(Newtonsoft.Json.Linq.JToken token)
    {
        if (token == null || token.Type == Newtonsoft.Json.Linq.JTokenType.Null) return null;
        if (token.Type is Newtonsoft.Json.Linq.JTokenType.Integer or Newtonsoft.Json.Linq.JTokenType.Float)
            return ((decimal)token).ToString(CultureInfo.InvariantCulture);
        if (token.Type == Newtonsoft.Json.Linq.JTokenType.String) return (string)token;
        return token.ToString(); // unexpected shape — same as the old code did, rather than throwing
    }

    private void UpdateBattleResult(string myWallet)
    {
        if (_battleMatchData == null) return;

        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.game_result);

        var winner = _battleMatchData.Winner;
        var loser = _battleMatchData.Loser;

        if (LobbyTableData.IsMyWallet(winner?.WalletAddress, myWallet))
        {
            var cards = ResolveWinningCards(winner.WinningCards);
            // BattleMatchData.Bottom is always "my" side (see its own doc comment), so p1-ness
            // (host, per BattleMatchData.FromGameStateSnapshot's p1/p2 mapping) just flips on
            // whether that side landed as p2.
            bool isHost = !_battleMatchData.BottomIsP2;
            _sharedUI?.WinPopup?.Show(cards, InvariantAmount(winner.NetWinnings), cards.Count, _battleMatchData.MatchNumberId,
                _battleMatchData.KeepUntilHostLoses, isHost);
            if (isHost) _sharedUI?.WinPopup?.SetKeepTable(_battleMatchData.KeepUntilHostLoses);
        }
        else if (LobbyTableData.IsMyWallet(loser?.WalletAddress, myWallet))
        {
            bool loserIsBottom = LobbyTableData.IsMyWallet(_battleMatchData.BottomWalletDisplay, loser.WalletAddress);
            var loserCards = loserIsBottom ? _battleMatchData.BottomCards : _battleMatchData.TopCards;
            var cards = ResolveLostCards(loserCards);
            // Invariant both ways: ResultPopup re-parses this with FilterHelper.ParseNumeric
            // (InvariantCulture), so a culture-dependent parse/ToString here turned "12.5" into 125
            // on a comma-decimal device.
            string lossValue = cards
                .Sum(card => (decimal)FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue))
                .ToString(CultureInfo.InvariantCulture);
            _sharedUI?.LosePopup?.Show(cards, lossValue, cards.Count, _battleMatchData.MatchNumberId);
        }
        else if (winner != null)
        {
            // Spectator — myWallet matched neither side, so WinPopup's own "mine" avatar/name
            // don't apply; resolve the winner's avatar off whichever side (Bottom/Top) their
            // wallet lands on and show that instead (see WinPopup.ShowSpectator).
            var cards = ResolveWinningCards(winner.WinningCards);
            bool winnerIsBottom = LobbyTableData.IsMyWallet(_battleMatchData.BottomWalletDisplay, winner.WalletAddress);
            string winnerAvatarUrl = winnerIsBottom ? _battleMatchData.BottomAvatarUrl : _battleMatchData.TopAvatarUrl;
            string winnerName = StringFormat.ShortenWallet(winner.WalletAddress);
            _sharedUI?.WinPopup?.ShowSpectator(cards, InvariantAmount(winner.NetWinnings), cards.Count, _battleMatchData.MatchNumberId,
                winnerAvatarUrl, winnerName);
        }
    }

    private static List<CardTileData> ResolveWinningCards(List<GameEliminatedCard> cards)
    {
        if (cards == null) return new List<CardTileData>();

        return cards
            .Where(card => card != null)
            .Select(card => new CardTileData
            {
                TokenId = card.Mint,
                Name = card.Name,
                ImageUrl = card.ImageUrl,
                CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue?.ToString() },
            })
            .ToList();
    }

    private static List<CardTileData> ResolveLostCards(List<PvpTableCard> cards)
    {
        if (cards == null) return new List<CardTileData>();

        return cards
            .Where(card => card != null)
            .Select(card => new CardTileData
            {
                TokenId = card.CardMint,
                Name = card.Name,
                ImageUrl = card.ImageUrl,
                CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue },
            })
            .ToList();
    }
}

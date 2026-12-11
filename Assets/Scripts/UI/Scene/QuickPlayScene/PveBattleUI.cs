using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using AGame.Core;
using Cysharp.Threading.Tasks;

/// <summary>
/// GameScene's own PvE battle-screen coordinator — mirrors PvpBattleUI's orchestration role for
/// the PvP equivalent, but reuses GameSceneUI's own BattleMainUI/PopupFairness/CardDetailUI/
/// CountdownPopup completely unchanged (see PveBattleMatchData's own class doc comment for why
/// that's possible) via the shared _sharedUI reference, rather than owning any rendering itself —
/// only one of PvpBattleUI/PveBattleUI is ever started per GameScene visit (see GameScene.Start()'s
/// own PvE/PvP branch), so there's no risk of both reacting to the same shared widgets at once.
///
/// StartMatch(gameId) is the entry point once QuickTableGroup2UI's own
/// OnPveMatchJoined has fired (relayed through QuickTableViewUI/QuickPlayUI/GameManager's own
/// pending-PvE-match handoff). No card lists are needed here: pve:game's own first push after
/// subscribing is always a "state" snapshot carrying both sides' hands (see PveGameEvent's own
/// doc comment), unlike PvP's pre-match LobbyTableData handoff.
///
/// pve:error is not a per-screen concern elsewhere in this codebase (VaultManager owns the one
/// shared channel; QuickTableViewUI is its sole subscriber for the pre-match wizard) — this
/// class owns its own subscription while the battle screen is active instead of relying on that
/// wizard's popup still being open, duplicating the same HandlePveError/ExtractDetailsMessage
/// shape QuickTableViewUI/LobbySceneUI already use (an already-accepted duplication in this
/// codebase, not a new pattern).
///
/// HandlePveGameEvent now mirrors PvpBattleUI.HandleGameStateEvent's own per-Type reactions where
/// a PvE equivalent actually exists: an unconditional UIManager.HideLoading() before every push
/// (closing whatever a prior "state" push opened), re-opened only while THIS "state" push's own
/// Status is "EOS_COMMIT_BLOCKED" (PvE's exact equivalent of PvP's "awaiting_eos_commit" — the
/// operator hasn't committed the EOS block yet); TryResumeCountdown for a "state" push arriving
/// mid-COUNTDOWN-phase (e.g. a reconnect) off pve:game's own NextWaveAt timing directly, falling
/// back to ShowPendingStartCountdown (StartMatch's own _pendingStartsAt stash — see its doc
/// comment) for the plain first-time-through case, mirroring PvP's own _pendingTable/StartsAt
/// resume in PvpBattleUI.HandleGameStateEvent; PlayEliminationEffectAsync on "elimination" (the mascot
/// wave_result/last_card/card_out lines, and — this part isn't cosmetic — the only place that
/// actually flips a board slot to Dead; RefreshFromSnapshot's own init:false branch deliberately
/// skips that, see BattleMainUI.RefreshFromSnapshot's own doc comment); and
/// RefreshFairnessPopupIfShown on "elimination"/"result" so an already-open Fair popup live-
/// updates instead of going stale; and RefreshGameWave on "state"/"countdown"/"elimination" (the
/// shared wave counter text) — mirroring PvpBattleUI's own three call sites exactly, since
/// PveBattleMatchData already tracks Wave. RefreshGameTag (the match-number tag) is called on
/// "state" the same way PvpBattleUI does, now that pve:game carries its own gameNumber
/// (PveGameEvent.GameNumber, renamed from matchNumberId in PR #90 — parity with GameStateEvent's
/// own MatchNumberId field for PvP) for PveBattleMatchData to merge onto its inherited
/// MatchNumberId field.
///
/// "eos_committed" (NEW in PR #90 — see PveGameEvent's own doc comment) has no case of its own in
/// HandlePveGameEvent's switch below — this screen never actually receives that push itself (it
/// fires before GameScene/PveBattleUI even exist; see QuickTableGroup2UI.HandlePveGameEvent's own
/// "eos_committed" case), only its SecondsRemaining/StartsAt deadline, relayed through
/// GameManager.SetPendingPveMatch and consumed once via ShowPendingStartCountdown above. A
/// reconnect that missed the original push still gets the same signal via a "state" snapshot's own
/// Phase=="EOS_COMMITTED"/"COUNTDOWN" (TryResumeCountdown's own NextWaveAt path).
///
/// ShowResult/ShowBattleResultAsync/UpdateBattleResult mirror PvpBattleUI's own result flow
/// exactly (both wait on BattleMainUI.ShowResult itself finishing so its Win banner/Survived
/// overlays sit on screen before the shared WinPopup/LosePopup covers it) — but PveGameResultEvent
/// never carries a per-side WinningCards list the way a PvP "result" push's GameResultWinner
/// does, so both outcomes fall back to the same derivation PvpBattleUI's own LosePopup path
/// already uses: sum each side's own original hand's InsuredValue. A PvE win/loss transfers the
/// entire opposing stake (REQ-23/REQ-26 — no partial "pot"), so that hand is simply _data.TopCards
/// (the House's stake, shown as winnings on a win) or _data.BottomCards (the user's own stake,
/// shown as lost cards on a loss) — no separate PotMints tracking needed. keepUntilHostLoses:false/
/// isHost:false go to WinPopup.Show since neither PvP concept applies here (CloseTableButton never
/// shows). OnClaimClicked is wired to HandleClaimClicked below, same
/// GameManager.SetPendingClaimMatchId-then-LoadHome shape as PvpBattleUI's own handler, keyed off
/// _data.OnchainGameAddress (PvE has no MatchId) — see that method's doc comment.
/// OnCloseTableClicked stays deliberately unsubscribed — there's no PvE close-table concept at all.
/// </summary>
public class PveBattleUI : MonoBehaviour
{
    [SerializeField] private GameScene _gameScene;
    [SerializeField] private GameSceneUI _sharedUI;

    private PveBattleMatchData _data;

    /// <summary>Stashed by StartMatch until the first "state" push actually lands (see HandlePveGameEvent's "state" case) — null once consumed, so the shared CountdownPopup only ever gets shown off it once per match. Mirrors PvpBattleUI's own _pendingTable/StartsAt stash exactly, just carrying a bare DateTime? instead of a whole LobbyTableData (see QuickTableGroup2UI.HandlePveGameEvent's "eos_committed" case for where this deadline comes from).</summary>
    private DateTime? _pendingStartsAt;

    /// <summary>Guards StartMatch/StopMatch against a double call, so OnDestroy below and GameScene.OnDestroy can both fire StopMatch safely — mirrors PvpBattleUI's own field of the same name.</summary>
    private bool _started;

    // Set once a scene change has started (Back, Leave, Claim) — BaseScene.LoadSceneAsync has no
    // re-entrancy guard, so a double tap otherwise started two concurrent loads. Same as
    // PvpBattleUI's field of the same name.
    private bool _leaving;

    // "voided" only needs saying once — without this, every push that followed (a later "state",
    // "countdown") re-ran the voided branch and re-showed the toast.
    private bool _voidedShown;

    /// <summary>Wires every subscription for a fresh match and shows this screen. gameId is what pve:game's own subscribe keys off, as the signal a match is actually ready to subscribe to (see PveMatchManager) — it's tracked from here on by PveMatchManager itself off the pushes that carry it. startsAt is the eos_committed push's own client-clock-anchored deadline (see GameManager.SetPendingPveMatch) — null if that push carried neither SecondsRemaining nor StartsAt.</summary>
    public void StartMatch(string gameId, DateTime? startsAt)
    {
        if (_started)
        {
            GameLog.LogWarning($"[PveBattleUI] StartMatch({gameId}) called while already started — ignoring.");
            return;
        }

        _started = true;
        GameLog.Log($"[PveBattleUI] StartMatch — gameId={gameId}, startsAt={startsAt?.ToString("O") ?? "none"}, sharedUI={(_sharedUI != null ? "ok" : "MISSING")}");

        _data = new PveBattleMatchData { GameId = gameId };
        _pendingStartsAt = startsAt;
        _voidedShown = false;

        if (_sharedUI != null)
        {
            if (_sharedUI.BattleMainUI != null) _sharedUI.BattleMainUI.OnCardClicked += HandleCardClicked;
            _sharedUI.OnBackClicked += HandleBackClicked;
            _sharedUI.OnFairClicked += HandleFairClicked;
        }

        if (_sharedUI?.WinPopup != null)
        {
            _sharedUI.WinPopup.OnBackToLobbyClicked += HandleBackClicked;
            _sharedUI.WinPopup.OnFairClicked += HandleFairClicked;
            _sharedUI.WinPopup.OnClaimClicked += HandleClaimClicked;
        }

        if (_sharedUI?.LosePopup != null)
        {
            _sharedUI.LosePopup.OnBackToLobbyClicked += HandleBackClicked;
            _sharedUI.LosePopup.OnFairClicked += HandleFairClicked;
        }

        PveMatchManager.Instance.OnPveGameEvent += HandlePveGameEvent;
        PveMatchManager.Instance.Initialize(gameId);

        // Listens on the socket directly rather than through VaultManager.OnError: that
        // passthrough only fires while VaultManager is started, and QuickPlayScene.OnDestroy
        // shut it down (Off(pve:error) included) on the way into this scene — so every pve:error
        // reaching a live battle screen, GAME_NOT_FOUND on our own subscribe above first among
        // them, was being swallowed with no toast and no log. Same "this screen owns its own
        // pve:error subscription" intent the class doc comment already describes.
        PveSocketClient.OnPveError(HandlePveError);

        gameObject.SetActive(true);
    }

    /// <summary>Tears down every subscription this screen owns and hides it — called once the player leaves the battle screen (back to vault picking, or a future "play again"), mirroring GameScene.OnDestroy()'s PveMatchManager.Shutdown() call.</summary>
    public void StopMatch()
    {
        if (!_started) return;
        _started = false;
        GameLog.Log($"[PveBattleUI] StopMatch — gameId={_data?.GameId}");

        if (_sharedUI != null)
        {
            if (_sharedUI.BattleMainUI != null) _sharedUI.BattleMainUI.OnCardClicked -= HandleCardClicked;
            _sharedUI.OnBackClicked -= HandleBackClicked;
            _sharedUI.OnFairClicked -= HandleFairClicked;
        }

        if (_sharedUI?.WinPopup != null)
        {
            _sharedUI.WinPopup.OnBackToLobbyClicked -= HandleBackClicked;
            _sharedUI.WinPopup.OnFairClicked -= HandleFairClicked;
            _sharedUI.WinPopup.OnClaimClicked -= HandleClaimClicked;
        }

        if (_sharedUI?.LosePopup != null)
        {
            _sharedUI.LosePopup.OnBackToLobbyClicked -= HandleBackClicked;
            _sharedUI.LosePopup.OnFairClicked -= HandleFairClicked;
        }

        PveMatchManager.Instance.OnPveGameEvent -= HandlePveGameEvent;
        PveMatchManager.Instance.Shutdown();

        // Blunt remove-all for the event name, the same way VaultManager.Shutdown and
        // HomeSceneUI's own probe drop theirs — nothing else listens on pve:error while a battle
        // screen is up.
        if (NetworkManager.HasInstance) NetworkManager.Instance.Off(SocketEvents.PveError);

        gameObject.SetActive(false);
        _data = null;
        _pendingStartsAt = null;
    }

    /// <summary>Tears this screen down even when GameScene.OnDestroy can't reach it — destruction order inside an unloading scene isn't defined, so its `if (_pveBattleUI != null) _pveBattleUI.StopMatch()` silently skips whenever Unity destroyed this component first, leaving PveMatchManager (a Singleton that outlives the scene) subscribed to a dead match and refusing the next one. StopMatch's own _started guard makes the double call harmless when GameScene does get there first.</summary>
    private void OnDestroy() => StopMatch();

    /// <summary>PveMatchManager.OnPveGameEvent — merges every push into _data, then reacts per Type; see class doc comment for the full per-case breakdown (EOS_COMMIT_BLOCKED loading, countdown resume, elimination effect, fairness refresh). "voided" and a newly-appeared Winner (whether from a live "result" push or one already embedded in a reconnect's own "state" snapshot — see PveBattleMatchData.MergeState) each get their own one-shot reaction below, after the switch.</summary>
    private void HandlePveGameEvent(PveGameEvent evt)
    {
        if (evt == null || _data == null) return;

        // Mirrors PvpBattleUI.HandleGameStateEvent's own unconditional HideLoading() — closes
        // whatever a prior "state" push's EOS_COMMIT_BLOCKED status opened; the "state" case below
        // re-opens it only if THIS push is itself still blocked, so it stays up exactly until the
        // next pve:game push of any kind.
        if (UIManager.HasInstance) UIManager.Instance.HideLoading();

        bool hadWinner = _data.Winner != null;
        _data.MergeFrom(evt);

        switch (evt.Type)
        {
            case "state":
                _sharedUI?.BattleMainUI?.RefreshFromSnapshot(_data, init: true);
                _sharedUI?.RefreshGameTag(_data.MatchNumberId);

                if (evt.Status == "EOS_COMMIT_BLOCKED")
                {
                    if (UIManager.HasInstance)
                        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LOADING_WAITING_MATCH_START", "Waiting for match to start..."),
                            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
                }
                else if (evt.Status != "FINISHED" && evt.Status != "VOIDED")
                {
                    _sharedUI?.RefreshGameWave(evt.CurrentWave ?? 0);
                    if (!TryResumeCountdown(evt)) ShowPendingStartCountdown();
                }

                break;
            case "countdown":
                _sharedUI?.RefreshGameWave(evt.Wave ?? _data?.Wave ?? 0);
                _sharedUI?.CountdownPopup?.Show(evt.SecondsRemaining ?? 0);
                break;
            case "elimination":
                _sharedUI?.RefreshGameWave(_data?.Wave ?? 0);
                _sharedUI?.BattleMainUI?.RefreshFromSnapshot(_data, init: false);
                if (_sharedUI?.BattleMainUI != null)
                    _sharedUI.BattleMainUI.PlayEliminationEffectAsync(_data, _sharedUI.MascotChatUI, _sharedUI.MascotSpine).Forget();
                RefreshFairnessPopupIfShown();
                break;
        }

        if (_data.Voided)
        {
            if (!_voidedShown)
            {
                _voidedShown = true;
                ShowVoided();
            }
            return;
        }

        // MergeFrom's own eventId dedupe means Winner only actually changes once, so this only
        // fires the result reaction the first time it becomes non-null — whether that's a live
        // "result" push or a "state" snapshot that already embeds one.
        if (!hadWinner && _data.Winner != null) ShowResult();
    }

    /// <summary>Resumes an in-flight countdown off a "state" snapshot's own NextWaveAt (e.g. after a reconnect mid-COUNTDOWN-phase) — see class doc comment for why this needs no _pendingTable-style stash the way PvpBattleUI's own resume does. No-op outside Phase=="COUNTDOWN", if NextWaveAt is missing/unparseable, or if it's already in the past (the next real-time "countdown" push will drive the popup from here). Returns whether it actually showed the popup, so the "state" case above only falls back to ShowPendingStartCountdown when this one has nothing to resume.</summary>
    private bool TryResumeCountdown(PveGameEvent evt)
    {
        if (evt.Phase != "COUNTDOWN" || string.IsNullOrEmpty(evt.NextWaveAt)) return false;

        if (!DateTime.TryParse(evt.NextWaveAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var nextWaveAt))
            return false;

        int remaining = (int)Math.Ceiling((nextWaveAt - DateTime.UtcNow).TotalSeconds);
        if (remaining <= 0) return false;

        _sharedUI?.CountdownPopup?.Show(remaining);
        return true;
    }

    /// <summary>Shows the shared CountdownPopup off the eos_committed deadline StartMatch stashed (see _pendingStartsAt's own doc comment) — mirrors PvpBattleUI.HandleGameStateEvent's own _pendingTable.StartsAt handling exactly. Only ever consumes _pendingStartsAt once (null after), on whichever "state" push is the first to reach here — TryResumeCountdown above already covers a reconnect mid-COUNTDOWN-phase, so this is the plain first-time-through path instead.</summary>
    private void ShowPendingStartCountdown()
    {
        if (!_pendingStartsAt.HasValue) return;

        int remaining = (int)Math.Floor((_pendingStartsAt.Value - DateTime.UtcNow).TotalSeconds);
        if (remaining > 0) _sharedUI?.CountdownPopup?.Show(remaining);
        _pendingStartsAt = null;
    }

    /// <summary>Re-renders the shared PopupFairness in place while it's already open — see GameSceneUI.RefreshFairnessPopupIfShown's own doc comment. Called from HandlePveGameEvent's "elimination" case and ShowResult.</summary>
    private void RefreshFairnessPopupIfShown()
    {
        _sharedUI?.RefreshFairnessPopupIfShown(_data);
    }

    private void ShowResult()
    {
        ShowBattleResultAsync().Forget();
        RefreshFairnessPopupIfShown();
    }

    /// <summary>Calls BattleMainUI.ShowResult (the board's own Win banner/Survived overlay plus its "game_result" mascot line/Spine reaction) and waits for it to actually finish before WinPopup/LosePopup covers it, instead of a fixed delay guess — same as PvpBattleUI.ShowBattleResultAsync, including its destroy guard: cancels on this object's own destroy so a scene teardown mid-wait doesn't resume into a destroyed _sharedUI/WinPopup (Unity's fake-null wouldn't be caught by a plain null-conditional call).</summary>
    private async UniTaskVoid ShowBattleResultAsync()
    {
        if (_sharedUI?.BattleMainUI != null)
        {
            await _sharedUI.BattleMainUI.ShowResult(_data, _sharedUI.MascotChatUI, _sharedUI.MascotSpine)
                .AttachExternalCancellation(this.GetCancellationTokenOnDestroy());
        }

        UpdateBattleResult();
    }

    /// <summary>Shows WinPopup when the user's own wallet (_data.BottomWalletDisplay) is the winner, LosePopup otherwise — see class doc comment for why both derive their cards/value from each side's own original hand (_data.TopCards/BottomCards) rather than any per-side WinningCards list.</summary>
    private void UpdateBattleResult()
    {
        if (_data?.Winner == null) return;

        bool userWon = LobbyTableData.IsMyWallet(_data.Winner.WalletAddress, _data.BottomWalletDisplay);
        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.game_result);
        if (userWon)
        {
            var cards = ResolveCards(_data.TopCards);
            string winValue = SumInsuredValue(cards).ToString(CultureInfo.InvariantCulture);
            _sharedUI?.WinPopup?.Show(cards, winValue, cards.Count, _data.MatchNumberId,
                keepUntilHostLoses: false, isHost: false, isPve: true);
        }
        else
        {
            var cards = ResolveCards(_data.BottomCards);
            string lossValue = SumInsuredValue(cards).ToString(CultureInfo.InvariantCulture);
            _sharedUI?.LosePopup?.Show(cards, lossValue, cards.Count, _data.MatchNumberId, isPve: true);
        }
    }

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
                CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue },
            })
            .ToList();
    }

    /// <summary>Invariant both ways (see the ToString calls above): WinPopup/LosePopup re-parse this
    /// with FilterHelper.ParseNumeric (InvariantCulture), so a culture-dependent parse/format turned
    /// "12.5" into 125 on a comma-decimal device. Same fix as PvpBattleUI.UpdateBattleResult.</summary>
    private static decimal SumInsuredValue(List<CardTileData> cards)
    {
        return cards.Sum(card => (decimal)FilterHelper.ParseNumeric(card.CardDetailData?.InsuredValue));
    }

    private void ShowVoided()
    {
        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.GameScene,
                "QUICK_PLAY_VOIDED", "This match was voided — your cards have been returned."), ToastMessage.ToastType.Notice);
    }

    /// <summary>GameSceneUI.OnBackClicked (the shared button) — mirrors PvpBattleUI.HandleBackToLobbyClicked's "still live, are you sure" guard: skips the confirm while there's no live match to abandon yet/anymore (no push landed, still STARTING, or already FINISHED/VOIDED), otherwise warns that the match continues server-side even if the player leaves. Unlike PvP there's no table/host state and no LobbyScene to return to, so both the direct and confirmed paths leave for Home.</summary>
    private void HandleBackClicked()
    {
        if (_gameScene == null)
        {
            GameLog.LogError("[PveBattleUI] No GameScene assigned.");
            return;
        }

        if (_leaving) return;

        // _data.Voided too: a "voided" push sets that flag but never Status (see
        // PveBattleMatchData.MergeFrom), so the Status check alone still asked "the game will
        // continue…" about a match that was already called off.
        if (_data == null || _data.Voided || string.IsNullOrEmpty(_data.Status) || _data.Status == "STARTING" ||
            _data.Status == "FINISHED" || _data.Status == "VOIDED")
        {
            LeaveAsync(_gameScene.LoadHome).Forget();
            return;
        }

        UIManager.Instance.ShowPopupConfirm(
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE_GAME_CONFIRM", "Are you sure you want to leave the game?\nThe game will continue even if you leave."),
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE_GAME_CONFIRM_TITLE", "Leaving the game?"),
            LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "LEAVE", "Leave"),
            onConfirm: () => LeaveAsync(_gameScene.LoadHome).Forget(),
            confirmText2: LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "RESUME", "Resume"),
            confirmSpriteColor: PopupConfirm.ButtonSpriteColor.Red);
    }

    /// <summary>GameSceneUI.OnFairClicked (the shared button) — opens the shared PopupFairness off the live-tracked _data, same "whatever's been merged so far" reasoning as PvpBattleUI.HandleFairClicked.</summary>
    private void HandleFairClicked()
    {
        _sharedUI?.ShowFairness(_data);
    }

    /// <summary>WinPopup's Claim button — stashes this game's on-chain address via
    /// GameManager.SetPendingClaimMatchId, then leaves for Home, where HomeSceneUI.Start() opens
    /// ClaimPopup (which lists PvE claims alongside PvP ones, keyed off the game address) and
    /// drills into this game when it's there.</summary>
    private void HandleClaimClicked()
    {
        if (_gameScene == null)
        {
            GameLog.LogError("[PveBattleUI] No GameScene assigned.");
            return;
        }

        if (_leaving) return;
        if (GameManager.HasInstance) GameManager.Instance.SetPendingClaimMatchId(_data?.OnchainGameAddress);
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

    private void HandleCardClicked(CardTileData data)
    {
        if (data == null) return;
        _sharedUI?.CardDetailUI?.Show(data);
    }

    /// <summary>Same shape as QuickTableViewUI.HandlePveError/ExtractDetailsMessage for the shared pve:error channel — see that class's own doc comment for why this is a deliberate duplication rather than a new shared utility.</summary>
    private void HandlePveError(PveErrorPayload error)
    {
        // GAME_NOT_FOUND here means PveMatchManager.Initialize's own fresh subscribe (issued a
        // moment ago, see StartMatch) found the match no longer STARTING/IN_PROGRESS by the time
        // this scene got around to asking — the match already reached a terminal state during the
        // popup-teardown/Addressables-preload/scene-load gap behind QuickTableGroup2UI's own
        // earlier subscribe (see its HandlePveGameEvent "joined" case). If that earlier subscribe's
        // own {type:"state"} snapshot was captured and already rendered this screen (_data.Status
        // is only ever set by a merged "state" push — see PveBattleMatchData.MergeState — so it
        // being non-null here means that already happened), showing an error toast over an
        // otherwise-populated battle screen would read as broken when it isn't; just log it
        // instead. A GAME_NOT_FOUND with nothing rendered yet — the early subscribe never got a
        // response in time either — still needs the visible error below, since the screen really
        // would otherwise stay blank with no explanation.
        if (error?.Code == "GAME_NOT_FOUND" && _data?.Status != null)
        {
            GameLog.LogWarning(
                $"[PveBattleUI] {SocketEvents.PveGame} resubscribe came back GAME_NOT_FOUND (gameId={_data?.GameId}) " +
                "but this screen already has a snapshot from the pre-match subscribe — not showing an error for it.");
            return;
        }

        // Server text is English and technical — logged, not shown; the player gets the localized
        // copy for the code (see ServerErrorMessages).
        string serverMessage = ExtractDetailsMessage(error?.Details);
        if (string.IsNullOrEmpty(serverMessage)) serverMessage = error?.Message;
        GameLog.LogWarning($"[PveBattleUI] {SocketEvents.PveError} {error?.Code}: {serverMessage}");

        if (!UIManager.HasInstance) return;
        UIManager.Instance.HideLoading();
        UIManager.Instance.ShowToast(ServerErrorMessages.ForOrGeneric(error?.Code), ToastMessage.ToastType.Error);
    }

    private static string ExtractDetailsMessage(JToken details)
    {
        if (details == null) return null;

        if (details.Type == JTokenType.Array)
        {
            return string.Join("\n", details
                .Select(item => (string)item["message"])
                .Where(message => !string.IsNullOrEmpty(message)));
        }

        return details.Type == JTokenType.Object ? (string)details["message"] : null;
    }
}

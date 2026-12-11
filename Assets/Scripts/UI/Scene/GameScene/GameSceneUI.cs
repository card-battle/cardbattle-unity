using UnityEngine;
using UnityEngine.UI;
using AGame.Core;
using System;
using TMPro;

/// <summary>
/// GameScene's own shared battle-screen chrome — the widgets and cross-cutting reactions BOTH
/// PvpBattleUI (PvP) and PveBattleUI (PvE) use, since only one of those two mode-specific
/// coordinators is ever actually driving a match at a time in a given GameScene visit. Always
/// active (unlike the two mode-specific coordinators, which explicitly StartMatch/StopMatch) —
/// there's nothing here that reacts to a match existing at all, only to the shared widgets being
/// tapped or the countdown finishing, so there's no "wrong mode" state to guard against.
///
/// Deliberately owns the *button wiring* (_backToLobbyButton/_fairButton) but not what tapping
/// them actually does — OnBackClicked/OnFairClicked are raised for whichever mode-specific
/// script is currently live to react to (different destination for "back": LobbyScene for PvP,
/// Home for PvE; different tracked BattleMatchData for "fair": PvpBattleUI's own vs
/// PveBattleUI's own PveBattleMatchData).
///
/// BattleMainUI/PopupFairness/CardDetailUI/CountdownPopup/MascotChatUI/WinPopup/LosePopup are
/// exposed as public properties (not just private fields) so PvpBattleUI/PveBattleUI can call
/// methods on them directly — safe because BattleMainUI.RefreshFromSnapshot/ShowResult/
/// PlayEliminationEffectAsync and PopupFairness.Show all already accept the base BattleMatchData
/// type, so both a PvP BattleMatchData and a PveBattleMatchData (: BattleMatchData) work
/// polymorphically with no casting needed on either side. WinPopup/LosePopup themselves are
/// shared too (PveBattleUI shows them for its own "result" push using TopCards/BottomCards as
/// the pot — a PvE win/loss transfers the entire opposing stake, so there's no separate "pot
/// mints" list to track — passing keepUntilHostLoses:false/isHost:false to WinPopup.Show, since
/// neither PvP-specific concept applies to PvE); each mode-specific script wires their own
/// OnBackToLobbyClicked/OnFairClicked/OnClaimClicked/OnCloseTableClicked subscriptions directly
/// (not routed through this class's own OnBackClicked/OnFairClicked, which cover only the shared
/// chrome's own buttons) since only PvpBattleUI's own claim/close-table handlers exist so far —
/// tapping Claim during a PvE win is a known no-op for now (no PvE claim flow implemented yet).
/// </summary>
public class GameSceneUI : MonoBehaviour
{
    [SerializeField] private Button _backToLobbyButton;
    [SerializeField] private Button _fairButton;
    [SerializeField] private GameObject _gameTag;
    [SerializeField] private GameObject _gameWave;
    [SerializeField] private TextMeshProUGUI _gameTagText;
    [SerializeField] private TextMeshProUGUI _gameWaveText;
    [SerializeField] private CountdownPopup _countdownPopup;
    [SerializeField] private ChatBubbleText _textChat;
    [SerializeField] private BattleMainUI _battleMainUI;
    [SerializeField] private CardDetailUI _cardDetailUI;
    [SerializeField] private MascotChatUI _mascotChatUI;
    [SerializeField] private PopupFairness _popupFairness;
    [SerializeField] private WinPopup _winPopup;
    [SerializeField] private LosePopup _losePopup;
    [SerializeField] private SpineAnimationPlayer _mascotSpine;
    [SerializeField] private SpineAnimationPlayer _effectAttack;

    public BattleMainUI BattleMainUI => _battleMainUI;
    public PopupFairness PopupFairness => _popupFairness;
    public CardDetailUI CardDetailUI => _cardDetailUI;
    public CountdownPopup CountdownPopup => _countdownPopup;
    public MascotChatUI MascotChatUI => _mascotChatUI;
    public SpineAnimationPlayer MascotSpine => _mascotSpine;
    public SpineAnimationPlayer EffectAttack => _effectAttack;
    public WinPopup WinPopup => _winPopup;
    public LosePopup LosePopup => _losePopup;

    /// <summary>Fired when the shared BackToLobbyButton is tapped — whichever mode-specific coordinator is currently running (PvpBattleUI/PveBattleUI) subscribes in its own StartMatch and decides the actual destination/confirm-prompt.</summary>
    public event Action OnBackClicked;

    /// <summary>Fired when the shared FairButton is tapped — whichever mode-specific coordinator is currently running calls ShowFairness with its own tracked BattleMatchData in response.</summary>
    public event Action OnFairClicked;

    private void OnEnable()
    {
        if (_backToLobbyButton != null) _backToLobbyButton.onClick.AddListener(HandleBackButtonClicked);
        else GameLog.LogError("[GameSceneUI] No BackToLobbyButton assigned.");
        if (_fairButton != null) _fairButton.onClick.AddListener(HandleFairButtonClicked);
        else GameLog.LogError("[GameSceneUI] No FairButton assigned.");

        if (_battleMainUI != null) _battleMainUI.OnCardClicked += HandleCardClicked;
        if (_countdownPopup != null) _countdownPopup.OnCountdownComplete += HandleCountdownComplete;
        if (_winPopup != null) _winPopup.OnCardClicked += HandleCardClicked;
        if (_losePopup != null) _losePopup.OnCardClicked += HandleCardClicked;
        if (_mascotChatUI != null)
        {
            _mascotChatUI.OnMessageShown += HandleMascotMessageShown;
            _mascotChatUI.OnMessageFinished += HandleMascotMessageFinished;
        }
    }

    private void OnDisable()
    {
        if (_backToLobbyButton != null) _backToLobbyButton.onClick.RemoveListener(HandleBackButtonClicked);
        if (_fairButton != null) _fairButton.onClick.RemoveListener(HandleFairButtonClicked);

        if (_battleMainUI != null) _battleMainUI.OnCardClicked -= HandleCardClicked;
        if (_countdownPopup != null) _countdownPopup.OnCountdownComplete -= HandleCountdownComplete;
        if (_winPopup != null) _winPopup.OnCardClicked -= HandleCardClicked;
        if (_losePopup != null) _losePopup.OnCardClicked -= HandleCardClicked;
        if (_mascotChatUI != null)
        {
            _mascotChatUI.OnMessageShown -= HandleMascotMessageShown;
            _mascotChatUI.OnMessageFinished -= HandleMascotMessageFinished;
        }
    }

    private void HandleBackButtonClicked() => OnBackClicked?.Invoke();

    private void HandleFairButtonClicked() => OnFairClicked?.Invoke();

    /// <summary>MascotChatUI.OnMessageShown passthrough — starts the mascot's "talk" loop as soon as a line starts typing out, for every trigger key (game_start/game_result/wave_result/last_card/card_out). Kept looping (not PlayOnce/PlayTransition) since neither the typed reveal nor the bubble's hold time afterward have a fixed duration — HandleMascotMessageFinished crossfades back out once MascotChatUI reports the bubble actually gone.</summary>
    private void HandleMascotMessageShown()
    {
        _mascotSpine?.PlayLoop("talk");
    }

    /// <summary>MascotChatUI.OnMessageFinished passthrough — settles the mascot back into "idle wave" once the chat bubble actually hides (forwarded from ChatBubbleText.OnHidden: typed reveal finished, then its auto-hide delay elapsed), so "talk" keeps going for as long as the line is still up on screen, not just while it's being typed. Crossfades via whatever mix duration is configured between the two clips on the SkeletonDataAsset.</summary>
    private void HandleMascotMessageFinished()
    {
        _mascotSpine?.PlayLoop("idle wave");
    }

    /// <summary>BattleMainUI.OnCardClicked/WinPopup.OnCardClicked/LosePopup.OnCardClicked passthrough — tapping any of the 16 board slots (either side, either wave) or a card in the end-of-match recap's cards row opens CardDetailUI off that slot's CardTileData, same "tap a tile to inspect it" behavior as PocketPopup's grids. Shared regardless of which mode is live, since BattleMainUI/WinPopup/LosePopup are all shared.</summary>
    private void HandleCardClicked(CardTileData data)
    {
        if (_cardDetailUI == null)
        {
            GameLog.LogError("[GameSceneUI] No CardDetailUI assigned.");
            return;
        }

        _cardDetailUI.Show(data);
    }

    /// <summary>Fires the "game_start" mascot line right as the match begins — see CountdownPopup.OnCountdownComplete's own doc comment for why this is driven off that event instead of a delay guessed here. Unconditional regardless of mode: a PvE match showing the countdown popup gets this same line, even though nothing else currently drives mascot chat for PvE.</summary>
    private void HandleCountdownComplete()
    {
        _mascotChatUI?.ShowMessage("game_start");
    }

    /// <summary>Opens _popupFairness off whichever BattleMatchData (or PveBattleMatchData) the caller is currently tracking — see class doc comment for why this works polymorphically with no casting.</summary>
    public void ShowFairness(BattleMatchData data)
    {
        if (_popupFairness == null)
        {
            GameLog.LogError("[GameSceneUI] No PopupFairness assigned.");
            return;
        }

        _popupFairness.Show(data);
    }

    /// <summary>Re-renders _popupFairness in place while it's already open, off whatever push the caller just merged into its own tracked data — a no-op if the player hasn't opened it. Callers: PvpBattleUI on "elimination"/"result" (fairness's own ServerSeed/EosBlockNumber/EosBlockHash "-" until "result"), PveBattleUI could do the same on "elimination"/"result".</summary>
    public void RefreshFairnessPopupIfShown(BattleMatchData data)
    {
        if (_popupFairness != null && _popupFairness.IsShown && data != null)
            _popupFairness.Show(data);
    }

    /// <summary>gameTag is whichever match-number-ish string the caller has — only known once a real push lands. Disables _gameTag while it's still empty (e.g. before that push arrives) instead of showing it blank. Public so either mode-specific coordinator can call it.</summary>
    public void RefreshGameTag(string gameTag)
    {
        if (_gameTag == null) return;
        bool hasGameNumberId = !string.IsNullOrEmpty(gameTag);
        _gameTag.SetActive(hasGameNumberId);
        if (_gameTagText == null) return;
        _gameTagText.text = hasGameNumberId ? $"#{gameTag}" : string.Empty;
    }

    /// <summary>Public so either mode-specific coordinator can call it — only PvpBattleUI does today (PveBattleUI doesn't show a wave UI yet, though PveBattleMatchData already tracks Wave if that's wanted later).</summary>
    public void RefreshGameWave(int wave)
    {
        if (_gameWave == null) return;
        _gameWave.SetActive(true);
        if (_gameWaveText == null) return;
        _gameWaveText.text = LanguageManager.Localized(LanguageManager.StringTableId.GameScene, "WAVE_NUMBER", $"Wave {wave}", wave);
    }
}

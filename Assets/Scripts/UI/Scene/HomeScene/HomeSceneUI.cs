using UnityEngine;
using UnityEngine.UI;
using Cysharp.Threading.Tasks;
using AGame.Core;

/// <summary>
/// HomeScene's own scene-level UI wiring (chrome living directly in HomeScene.unity) —
/// mirrors LobbySceneUI's shape. QuickPlayButton/ArenaButton both live directly in
/// HomeScene.unity (no wrapping prefab the way LobbyMain wraps LobbyMainUI's Back button), so
/// this owns the Button references itself — ArenaButton calls HomeScene.LoadLobby() for the
/// normal PvP LobbyScene; QuickPlayButton probes pve:game first (see HandleQuickPlayClicked)
/// before deciding between resuming an in-progress match (GameScene) or opening the PvE-only
/// QuickPlayScene wizard.
/// </summary>
public class HomeSceneUI : MonoBehaviour
{
    [SerializeField] private HomeScene _homeScene;
    [SerializeField] private Button _quickPlayButton;
    [SerializeField] private Button _arenaButton;
    [SerializeField] private Button _treasuryButton;
    [SerializeField] private CardClaimUI _cardClaimUI;
    [SerializeField] private SpineAnimationPlayer _arenaSpine;

    /// <summary>Guards HandleQuickPlayClicked's probe against a double-tap before the first probe
    /// resolves — NetworkManager.On appends rather than replaces, so a second click before
    /// StopQuickPlayProbe runs would stack a second OnPveGame/OnPveError listener and the single
    /// server response would then double-fire LoadGame()/LoadQuickPlay().</summary>
    private bool _quickPlayProbeInFlight;

    /// <summary>How long the QuickPlay probe waits for pve:game/pve:error before giving up — well
    /// under the loading overlay's own 30s auto-hide, so the overlay never outlives the probe.</summary>
    private const float QuickPlayProbeTimeoutSeconds = 15f;

    /// <summary>Bumped per probe so a timeout left over from an earlier probe (answered in time)
    /// can't cancel a newer one.</summary>
    private int _quickPlayProbeId;

    /// <summary>Consumes GameManager.PendingClaimMatchId (set by GameSceneUI.HandleClaimClicked right before this scene loaded) — null means HomeScene was entered some other way, so ClaimPopup stays closed like any normal Home visit; otherwise (possibly empty string — see the field's own doc comment) opens it via CardClaimUI, same chip the top bar's own Claim button uses.</summary>
    private void Start()
    {
        if (!GameManager.HasInstance) return;

        // _arenaSpine's own Inspector config (_playOnEnable + a Transition of "appear" -> "idle")
        // already fired from its OnEnable earlier this same frame — that's the desired "play
        // transition like normal" behavior the first time this session sees HomeScene. Once
        // GameManager.ArenaIntroPlayed is true (a later Home visit, e.g. back from LobbyScene),
        // override it here with a straight idle loop so the intro doesn't replay every time;
        // ArenaIntroPlayed only resets on a fresh app open or logout (GameManager.ClearData()).
        if (_arenaSpine != null)
        {
            if (GameManager.Instance.ArenaIntroPlayed) _arenaSpine.PlayLoop("idle");
            else
            {
                GameManager.Instance.MarkArenaIntroPlayed();
                _arenaSpine.Play();
            }
        }

        string matchId = GameManager.Instance.PendingClaimMatchId;
        GameManager.Instance.ClearPendingClaimMatchId();
        if (matchId == null) return;

        if (_cardClaimUI != null) _cardClaimUI.ShowClaimPopup(matchId);
        else GameLog.LogError("[HomeSceneUI] No CardClaimUI assigned.");
    }

    private void OnEnable()
    {
        if (_quickPlayButton != null) _quickPlayButton.onClick.AddListener(HandleQuickPlayClicked);
        else GameLog.LogError("[HomeSceneUI] No QuickPlayButton assigned.");
        if (_arenaButton != null) _arenaButton.onClick.AddListener(HandleArenaClicked);
        else GameLog.LogError("[HomeSceneUI] No ArenaButton assigned.");
        if (_treasuryButton != null) _treasuryButton.onClick.AddListener(HandleTreasuryClicked);
        else GameLog.LogError("[HomeSceneUI] No TreasuryButton assigned.");
    }

    private void OnDisable()
    {
        if (_quickPlayButton != null) _quickPlayButton.onClick.RemoveListener(HandleQuickPlayClicked);
        else GameLog.LogError("[HomeSceneUI] No QuickPlayButton assigned.");
        if (_arenaButton != null) _arenaButton.onClick.RemoveListener(HandleArenaClicked);
        else GameLog.LogError("[HomeSceneUI] No ArenaButton assigned.");
        if (_treasuryButton != null) _treasuryButton.onClick.RemoveListener(HandleTreasuryClicked);
        else GameLog.LogError("[HomeSceneUI] No TreasuryButton assigned.");

        // Leaving Home with the probe still unanswered: its listeners would otherwise outlive this
        // scene, and a later pve:game push in GameScene would run this destroyed object's handler —
        // whose StopQuickPlayProbe Off()s every pve:game listener, PveMatchManager's included.
        if (_quickPlayProbeInFlight) StopQuickPlayProbe();
    }

    private void HandleArenaClicked()
    {
        if (_homeScene == null)
        {
            GameLog.LogError("[HomeSceneUI] No HomeScene assigned.");
            return;
        }

        if (_arenaSpine != null)
            _arenaSpine.PlayOnce("click", () => _homeScene.LoadLobby().Forget());
        else
            _homeScene.LoadLobby().Forget();
    }
    
    private void HandleTreasuryClicked()
    {
        UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Common, "COMING_SOON", "Coming soon"));
    }

    /// <summary>
    /// QuickPlayButton — rather than always opening the wizard, first probes pve:game with a
    /// bare {action:"subscribe"} (no id: PR #90 made subscribe owner-only, resolved server-side
    /// from the caller's JWT — see PveMatchManager's own class doc comment for the same
    /// contract). The response is always a full {type:"state"} snapshot when this player has an
    /// active match (no separate ack to branch on, also PR #90), so a response carrying a GameId
    /// means exactly that: this player already has a match in progress. This stashes it on
    /// GameManager (the same handoff role QuickPlayUI.HandlePveMatchJoined plays once a *new*
    /// match is confirmed — see GameManager.SetPendingPveMatch) and jumps straight to GameScene
    /// instead of reopening the wizard on top of it; pve:error (GAME_NOT_FOUND "No active Quick
    /// Play game", or any other failure) falls back to the normal LoadQuickPlay flow. This is a
    /// one-shot probe, not a live subscription — both handlers below tear themselves down as soon
    /// as either fires, since PveMatchManager owns the real pve:game subscription once GameScene
    /// actually starts. Listens on PveSocketClient directly rather than through VaultManager
    /// (VaultManager's own OnGameEvent/OnError passthroughs only wire up once
    /// QuickPlayScene.Start() calls VaultManager.Initialize(), which hasn't happened yet from
    /// here).
    /// </summary>
    private void HandleQuickPlayClicked()
    {
        if (_homeScene == null)
        {
            GameLog.LogError("[HomeSceneUI] No HomeScene assigned.");
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            _homeScene.LoadQuickPlay().Forget();
            return;
        }

        if (_quickPlayProbeInFlight) return;

        // Offline, the emit below is dropped and no answer will ever come — arming the probe would
        // leave _quickPlayProbeInFlight stuck true (QuickPlay dead for the rest of this visit).
        // Still emit, unarmed: the dropped emit is what raises NetworkManager.OnEmitDropped, the
        // same "you're offline" feedback every other offline tap gets.
        if (!NetworkManager.Instance.IsConnected)
        {
            GameLog.LogWarning("[HomeSceneUI] QuickPlay clicked while offline — not probing.");
            PveSocketClient.EmitPveGameSubscribe();
            return;
        }

        _quickPlayProbeInFlight = true;
        int probeId = ++_quickPlayProbeId;

        GameLog.Log("[HomeSceneUI] QuickPlay clicked — probing pve:game for an active match.");

        UIManager.Instance.ShowLoadingLogo();
        PveSocketClient.OnPveGame(HandlePveGameProbe);
        PveSocketClient.OnPveError(HandlePveErrorProbe);
        PveSocketClient.EmitPveGameSubscribe();
        QuickPlayProbeTimeoutAsync(probeId).Forget();
    }

    /// <summary>Connected but never answered (server stall, a drop right after the emit): gives up
    /// after QuickPlayProbeTimeoutSeconds so the button works again, instead of staying dead until
    /// the next Home visit. Deliberately does NOT fall back to LoadQuickPlay like pve:error does —
    /// no answer means we don't know whether a match is in progress, and opening the wizard on top
    /// of one is the exact thing this probe exists to prevent. The player just taps again.</summary>
    private async UniTaskVoid QuickPlayProbeTimeoutAsync(int probeId)
    {
        bool cancelled = await UniTask.Delay(System.TimeSpan.FromSeconds(QuickPlayProbeTimeoutSeconds),
            cancellationToken: this.GetCancellationTokenOnDestroy()).SuppressCancellationThrow();
        if (cancelled || !_quickPlayProbeInFlight || probeId != _quickPlayProbeId) return;

        GameLog.LogWarning($"[HomeSceneUI] QuickPlay probe got no {SocketEvents.PveGame}/{SocketEvents.PveError} " +
                           $"answer within {QuickPlayProbeTimeoutSeconds}s — giving up.");
        StopQuickPlayProbe();
        UIManager.Instance.HideLoading();
        UIManager.Instance.ShowToast(
            LanguageManager.Localized(LanguageManager.StringTableId.Message, "GENERIC_SERVER_FAILED",
                "Something went wrong. Please try again."), ToastMessage.ToastType.Error);
    }

    /// <summary>pve:game's response to HandleQuickPlayClicked's probe subscribe — GameId non-empty means an active match exists.</summary>
    private void HandlePveGameProbe(PveGameEvent evt)
    {
        GameLog.Log($"[HomeSceneUI] {SocketEvents.PveGame} <- type={evt?.Type} gameId={evt?.GameId}");

        StopQuickPlayProbe();
        UIManager.Instance.HideLoading();

        if (!string.IsNullOrEmpty(evt?.GameId))
        {
            GameLog.Log($"[HomeSceneUI] Active PvE match found (gameId={evt.GameId}) — resuming into GameScene.");
            // No startsAt here — this is an already-in-progress match's own "state" snapshot, not
            // a fresh eos_committed push, so PveBattleUI's TryResumeCountdown (off this same
            // snapshot's own NextWaveAt) is what resumes any in-flight countdown, not
            // ShowPendingStartCountdown.
            GameManager.Instance.SetPendingPveMatch(evt.GameId, null);
            _homeScene.LoadGame().Forget();
        }
        else
        {
            GameLog.Log("[HomeSceneUI] No active PvE match — opening QuickPlayScene.");
            _homeScene.LoadQuickPlay().Forget();
        }
    }

    /// <summary>pve:error firing for HandleQuickPlayClicked's probe subscribe (e.g. no active match) — same fallback as a GameId-less response.</summary>
    private void HandlePveErrorProbe(PveErrorPayload error)
    {
        GameLog.Log(
            $"[HomeSceneUI] {SocketEvents.PveError} <- {error?.Code} {error?.Message} — opening QuickPlayScene.");

        StopQuickPlayProbe();
        UIManager.Instance.HideLoading();
        _homeScene.LoadQuickPlay().Forget();
    }

    /// <summary>NetworkManager.Off(eventName) removes every listener registered for that event
    /// name, not just this class's own — safe here only because nothing else listens on
    /// PveGame/PveError while HomeScene's probe is in flight (PveMatchManager/QuickTableGroup2UI's
    /// own subscriptions don't exist yet at this point in the flow).</summary>
    private void StopQuickPlayProbe()
    {
        _quickPlayProbeInFlight = false;
        if (!NetworkManager.HasInstance) return;
        NetworkManager.Instance.Off(SocketEvents.PveGame);
        NetworkManager.Instance.Off(SocketEvents.PveError);
    }
}
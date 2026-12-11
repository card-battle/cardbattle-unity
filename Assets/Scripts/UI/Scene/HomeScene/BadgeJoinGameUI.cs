using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Cysharp.Threading.Tasks;
using AGame.Core;

/// <summary>
/// HomeScene's "player joined your table" toast (Assets/Prefabs/HomeScene/BadgeJoinGame.prefab)
/// — listens for SocketEvents.PvpP2Joined (see RoomTableSocketClient.OnPvpP2Joined) and shows the
/// joiner's name plus the confirmed join's combined FMV with a Join/View button. Fires only once
/// P2's join transaction is confirmed on-chain (not at sitdown/seat-hold time), private to the
/// host (P1) — the event only ever arrives in their personal user:{hostUserId} room, unlike
/// BadgeNewGameUI's unconditional global broadcast. Still listen-only (no subscribe/unsubscribe
/// contract), so OnEnable/OnDisable just register/unregister the raw listener, mirroring
/// BadgeNewGameUI/SystemMessageUI's own shape.
///
/// Unlike BadgeNewGameUI (which still has to route through LobbyManager.QueueJoin, since a table
/// it's advertising may not be joined/confirmed yet), Join here goes straight to GameScene: the
/// match is already confirmed on-chain by the time this badge shows at all, so there's nothing
/// left to "go confirm" in Lobby. Mirrors HomeSceneUI's PvE resume path (SetPendingPveMatch +
/// LoadGame) rather than LobbySceneUI.HandleTableClicked/LobbyManager.JumpIntoOwnMatch's full
/// LobbyTableData snapshot — MatchManager only actually needs TableId to subscribe to
/// game:state, and PvpBattleUI's board fully rebuilds off the first game:state "state" push
/// anyway, so a bare TableId is enough.
/// </summary>
public class BadgeJoinGameUI : MonoBehaviour
{
    // A badge must stay on screen at least MinDisplayTime before a newer one can overwrite it,
    // and never stays longer than MaxDisplayTime even with no replacement — see class doc.
    private const float MinDisplayTime = 3f;
    private const float MaxDisplayTime = 8f;

    [SerializeField] private GameObject _bar;
    [SerializeField] private TextMeshProUGUI _mainText;
    [SerializeField] private TextMeshProUGUI _dataText;
    [SerializeField] private Button _joinButton;
    [SerializeField] private HomeScene _homeScene;

    private string _tableId;
    private bool _isShowing;
    private float _showStartTime;
    private PvpP2JoinedEvent _pendingEvent;

    private void OnEnable()
    {
        if (_joinButton != null) _joinButton.onClick.AddListener(HandleJoinClicked);

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[BadgeJoinGameUI] No NetworkManager — pvp:p2-joined unavailable.");
            return;
        }
        _bar.SetActive(false);
        _isShowing = false;
        _pendingEvent = null;
        RoomTableSocketClient.OnPvpP2Joined(HandleP2Joined);
    }

    private void OnDisable()
    {
        if (_joinButton != null) _joinButton.onClick.RemoveListener(HandleJoinClicked);

        if (NetworkManager.HasInstance) NetworkManager.Instance.Off(SocketEvents.PvpP2Joined);

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingEvent));
        _isShowing = false;
        _pendingEvent = null;
    }

    private void HandleP2Joined(PvpP2JoinedEvent evt)
    {
        if (evt == null || string.IsNullOrEmpty(evt.TableId))
        {
            GameLog.LogWarning("[BadgeJoinGameUI] pvp:p2-joined push with no table — ignoring.");
            return;
        }

        if (!_isShowing)
        {
            ShowEvent(evt);
            return;
        }

        float elapsed = Time.time - _showStartTime;
        if (elapsed >= MinDisplayTime)
        {
            ShowEvent(evt);
            return;
        }

        // Current badge hasn't hit its minimum display time yet — queue this one and let it
        // overwrite once that minimum is reached, rather than cutting the current badge short.
        _pendingEvent = evt;
        CancelInvoke(nameof(ShowPendingEvent));
        Invoke(nameof(ShowPendingEvent), MinDisplayTime - elapsed);
    }

    private void ShowPendingEvent()
    {
        if (_pendingEvent == null) return;
        var evt = _pendingEvent;
        _pendingEvent = null;
        ShowEvent(evt);
    }

    private void ShowEvent(PvpP2JoinedEvent evt)
    {
        _tableId = evt.TableId;

        if (_mainText != null)
        {
            // Player-supplied name, escaped (see StringFormat.EscapeRichText); our own fallback isn't.
            string name = !string.IsNullOrEmpty(evt.Joiner?.DisplayName)
                ? StringFormat.EscapeRichText(evt.Joiner.DisplayName)
                : LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "SOMEONE", "Someone");
            _mainText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "PLAYER_JOINED_TABLE", $"{name} has joined your table", name);
        }

        if (_dataText != null)
        {
            _dataText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "TABLE_VALUE", $"Table value: ${evt.TotalFmv}", evt.TotalFmv);
        }

        if (_bar != null) _bar.SetActive(true);
        _isShowing = true;
        _showStartTime = Time.time;
        _pendingEvent = null;

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingEvent));
        Invoke(nameof(HideBar), MaxDisplayTime);
    }

    private void HandleJoinClicked()
    {
        if (string.IsNullOrEmpty(_tableId))
        {
            GameLog.LogWarning("[BadgeJoinGameUI] Join clicked with no table id cached — ignoring.");
            return;
        }

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingEvent));
        _pendingEvent = null;
        HideBar();

        if (GameManager.HasInstance) GameManager.Instance.SetPendingMatch(new LobbyTableData { TableId = _tableId });

        if (_homeScene != null) _homeScene.LoadGame().Forget();
        else GameLog.LogError("[BadgeJoinGameUI] No HomeScene assigned — cannot navigate to GameScene.");
    }

    private void HideBar()
    {
        if (_bar != null) _bar.SetActive(false);
        _isShowing = false;
    }
}

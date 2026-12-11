using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// HomeScene's global "new PvP table opened" toast (Assets/Prefabs/HomeScene/BadgeNewGame.prefab)
/// — listens for SocketEvents.PvpNewGame (see RoomTableSocketClient.OnPvpNewGame) and shows the
/// host's wallet + total staked FMV with a Join button. No subscribe/unsubscribe contract for
/// this event (unlike pvp:join-room) — it's an unconditional global broadcast, so OnEnable/
/// OnDisable just register/unregister the raw listener, mirroring pvp:table-update/pvp:error's
/// own listen-only shape rather than LiveWinsBillboardUI's RegisterSubscription pattern.
///
/// Join has no in-scene destination of its own (JoinTableViewUI/pvp:sitdown only exist in
/// LobbyScene) — clicking it just hands the table id to LobbyManager.QueueJoin, the same
/// "navigate Home -> Lobby, wait for pvp:join-room's first sync, then pvp:sitdown" pipeline
/// DeepLinkManager's invite links already use, so this component owns no navigation/timing logic
/// of its own.
/// </summary>
public class BadgeNewGameUI : MonoBehaviour
{
    // A badge must stay on screen at least MinDisplayTime before a newer one can overwrite it,
    // and never stays longer than MaxDisplayTime even with no replacement — see class doc.
    private const float MinDisplayTime = 3f;
    private const float MaxDisplayTime = 8f;

    [SerializeField] private GameObject _bar;
    [SerializeField] private TextMeshProUGUI _dataText;
    [SerializeField] private Button _joinButton;

    private string _tableId;
    private bool _isShowing;
    private float _showStartTime;
    private PvpTableState _pendingTable;

    private void OnEnable()
    {
        if (_joinButton != null) _joinButton.onClick.AddListener(HandleJoinClicked);

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[BadgeNewGameUI] No NetworkManager — pvp:new-game unavailable.");
            return;
        }
        _bar.SetActive(false);
        _isShowing = false;
        _pendingTable = null;
        RoomTableSocketClient.OnPvpNewGame(HandleNewGame);
    }

    private void OnDisable()
    {
        if (_joinButton != null) _joinButton.onClick.RemoveListener(HandleJoinClicked);

        if (NetworkManager.HasInstance) NetworkManager.Instance.Off(SocketEvents.PvpNewGame);

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingTable));
        _isShowing = false;
        _pendingTable = null;
    }

    private void HandleNewGame(PvpNewGameEvent evt)
    {
        var table = evt?.Table;
        if (table == null || string.IsNullOrEmpty(table.TableId))
        {
            GameLog.LogWarning("[BadgeNewGameUI] pvp:new-game push with no table — ignoring.");
            return;
        }

        if (!_isShowing)
        {
            ShowTable(table);
            return;
        }

        float elapsed = Time.time - _showStartTime;
        if (elapsed >= MinDisplayTime)
        {
            ShowTable(table);
            return;
        }

        // Current badge hasn't hit its minimum display time yet — queue this one and let it
        // overwrite once that minimum is reached, rather than cutting the current badge short.
        _pendingTable = table;
        CancelInvoke(nameof(ShowPendingTable));
        Invoke(nameof(ShowPendingTable), MinDisplayTime - elapsed);
    }

    private void ShowPendingTable()
    {
        if (_pendingTable == null) return;
        var table = _pendingTable;
        _pendingTable = null;
        ShowTable(table);
    }

    private void ShowTable(PvpTableState table)
    {
        _tableId = table.TableId;

        if (_dataText != null)
        {
            string fmv = FilterHelper.SumInsuredValue(table.P1?.Cards);
            _dataText.text = LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "TABLE_VALUE", $"Table value: ${fmv}", fmv);
        }

        if (_bar != null) _bar.SetActive(true);
        _isShowing = true;
        _showStartTime = Time.time;
        _pendingTable = null;

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingTable));
        Invoke(nameof(HideBar), MaxDisplayTime);
    }

    private void HandleJoinClicked()
    {
        if (string.IsNullOrEmpty(_tableId))
        {
            GameLog.LogWarning("[BadgeNewGameUI] Join clicked with no table id cached — ignoring.");
            return;
        }

        CancelInvoke(nameof(HideBar));
        CancelInvoke(nameof(ShowPendingTable));
        _pendingTable = null;
        HideBar();
        LobbyManager.Instance.QueueJoin(_tableId);
    }

    private void HideBar()
    {
        if (_bar != null) _bar.SetActive(false);
        _isShowing = false;
    }
}

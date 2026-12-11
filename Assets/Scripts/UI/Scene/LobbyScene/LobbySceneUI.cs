using System.Linq;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using AGame.Core;

/// <summary>
/// LobbyScene's own scene-level UI wiring (chrome living directly in LobbyScene.unity,
/// outside LobbyMain.prefab) — mirrors HomeProfileUI's shape (a LobbyScene reference
/// plus whatever widget-specific fields/wiring this ends up owning). Listens for
/// LobbyMainUI.OnBackClicked (its own Back button, inside LobbyMain.prefab) and calls
/// LobbyScene.LoadHome() to return to HomeScene. Also listens for
/// LobbyMainUI.OnCreateTableClicked to show CreateTableViewUI, and for
/// CreateTableViewUI.OnBackClicked to hide it again — this script owns the show/hide
/// since neither popup nor trigger button lives in the same prefab. LobbyMainUI.OnJoinClicked
/// (bubbled up from an Open Tables row's Join button) sends pvp:sitdown to reserve the seat
/// first (see HandleJoinClicked) — JoinTableViewUI.Show only happens off that response's "ok"
/// (see HandleSitdownResponse), built from the table it echoes back (which now carries this
/// player's own seat), not the row's original snapshot. Unlike CreateTableViewUI, JoinTableViewUI
/// owns its own show/hide for the back path — it releases the reserved seat via pvp:standup
/// itself before hiding (see its HandleBackClicked), so it has no OnBackClicked for this script
/// to react to.
///
/// PvE (Quick Play) has its own dedicated QuickPlayScene/QuickPlayUI now, not a mode inside this
/// scene — see QuickPlayScene's own class doc comment for why that split exists.
/// </summary>
public class LobbySceneUI : MonoBehaviour
{
    [SerializeField] private LobbyScene _lobbyScene;
    [SerializeField] private LobbyMainUI _lobbyMainUI;
    [SerializeField] private CreateTableViewUI _createTableViewUI;
    [SerializeField] private JoinTableViewUI _joinTableViewUI;
    [SerializeField] private CardDetailUI _cardDetailUI;

    private void OnEnable()
    {
        if (_lobbyMainUI != null)
        {
            _lobbyMainUI.OnBackClicked += HandleBackClicked;
            _lobbyMainUI.OnCreateTableClicked += HandleCreateTableClicked;
            _lobbyMainUI.OnJoinClicked += HandleJoinClicked;
            _lobbyMainUI.OnTableClicked += HandleTableClicked;
            _lobbyMainUI.OnCardClicked += HandleCardClicked;
        }
        else GameLog.LogError("[LobbySceneUI] No LobbyMainUI assigned.");

        if (_createTableViewUI != null)
        {
            _createTableViewUI.OnBackClicked += HandleCreateTableBackClicked;
            _createTableViewUI.OnTableCreated += HandleTableCreated;
            _createTableViewUI.OnCardClicked += HandleCardClicked;
        }

        if (_joinTableViewUI != null)
        {
            _joinTableViewUI.OnMatchJoined += HandleMatchJoined;
            _joinTableViewUI.OnCardClicked += HandleCardClicked;
        }

        LobbyManager.Instance.OnSitdownResponse += HandleSitdownResponse;
        LobbyManager.Instance.OnPvpError += HandlePvpError;
        LobbyManager.Instance.OnCancelTableResponse += HandleCancelTableResponse;
        LobbyManager.Instance.OnPendingJoinSeatFound += HandlePendingJoinSeatFound;
    }

    private void OnDisable()
    {
        if (_lobbyMainUI != null)
        {
            _lobbyMainUI.OnBackClicked -= HandleBackClicked;
            _lobbyMainUI.OnCreateTableClicked -= HandleCreateTableClicked;
            _lobbyMainUI.OnJoinClicked -= HandleJoinClicked;
            _lobbyMainUI.OnTableClicked -= HandleTableClicked;
            _lobbyMainUI.OnCardClicked -= HandleCardClicked;
        }

        if (_createTableViewUI != null)
        {
            _createTableViewUI.OnBackClicked -= HandleCreateTableBackClicked;
            _createTableViewUI.OnTableCreated -= HandleTableCreated;
            _createTableViewUI.OnCardClicked -= HandleCardClicked;
        }

        if (_joinTableViewUI != null)
        {
            _joinTableViewUI.OnMatchJoined -= HandleMatchJoined;
            _joinTableViewUI.OnCardClicked -= HandleCardClicked;
        }

        LobbyManager.Instance.OnSitdownResponse -= HandleSitdownResponse;
        LobbyManager.Instance.OnPvpError -= HandlePvpError;
        LobbyManager.Instance.OnCancelTableResponse -= HandleCancelTableResponse;
        LobbyManager.Instance.OnPendingJoinSeatFound -= HandlePendingJoinSeatFound;
    }

    private void HandleBackClicked()
    {
        if (_lobbyScene == null)
        {
            GameLog.LogError("[LobbySceneUI] No LobbyScene assigned.");
            return;
        }

        _lobbyScene.LoadHome().Forget();
    }

    private void HandleCreateTableClicked()
    {
        if (_createTableViewUI == null)
        {
            GameLog.LogError("[LobbySceneUI] No CreateTableViewUI assigned.");
            return;
        }

        _createTableViewUI.Show();
    }

    private void HandleCreateTableBackClicked()
    {
        if (_createTableViewUI != null) _createTableViewUI.Hide();
    }

    /// <summary>
    /// LobbyMainUI.OnTableClicked fired — any LobbyTable tile tap (tab list or carousel).
    /// Live is the only state anyone can click into GameScene from — the match is actually
    /// happening, so there's something to load regardless of whether this player is a
    /// participant or just watching (no match/table context is passed through yet — GameScene.cs
    /// is still an empty stub with nothing to receive one). None/Ended have nothing left to do
    /// (cancelled/closed tables and finished matches — see LobbyTableData.ResolveUiState), so no
    /// tap does anything there. Otherwise (Waiting/Preparing, i.e. the match hasn't started yet)
    /// only this player's own reserved-but-not-yet-joined seat (data.SeatWalletAddress, see
    /// LobbyTableUI's own P2-as-seat-holder fallback) means anything — open JoinTableViewUI
    /// directly rather than re-sending pvp:sitdown (the seat is already theirs). Anyone else
    /// tapping a Waiting/Preparing tile gets no action — HandleJoinClicked's own Join button is
    /// the actual entry point for joining someone else's open table.
    /// </summary>
    private void HandleTableClicked(LobbyTableData data)
    {
        if (data == null) return;

        if (data.State == LobbyTableUiState.None || data.State == LobbyTableUiState.Ended)
        {
            GameLog.Log($"[LobbySceneUI] Table tile clicked for table {data.TableId} ({data.State}) — no action.");
            return;
        }

        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;
        if (data.State == LobbyTableUiState.Live || LobbyTableData.IsMyWallet(data.P1WalletDisplay, myWallet) ||
            LobbyTableData.IsMyWallet(data.P2WalletDisplay, myWallet))
        {
            if (_lobbyScene == null)
            {
                GameLog.LogError("[LobbySceneUI] No LobbyScene assigned.");
                return;
            }

            if (GameManager.HasInstance) GameManager.Instance.SetPendingMatch(data);
            GameLog.Log($"[LobbySceneUI] Table tile clicked for table {data.TableId} — loading GameScene.");
            _lobbyScene.LoadGame().Forget();
            return;
        }

        if (LobbyTableData.IsMyWallet(data.SeatWalletAddress, myWallet))
        {
            if (_joinTableViewUI == null)
            {
                GameLog.LogError("[LobbySceneUI] No JoinTableViewUI assigned.");
                return;
            }

            GameLog.Log(
                $"[LobbySceneUI] Table tile clicked for table {data.TableId} (seat holder) — opening JoinTableViewUI.");
            _joinTableViewUI.Show(data);
        }
    }

    /// <summary>LobbyManager.OnPendingJoinSeatFound — a deep link or the pvp:new-game toast (see LobbyManager.QueueJoin) resolved to a table this player already has a reserved-but-not-yet-joined seat on. Opens JoinTableViewUI straight off the data LobbyManager already built, same as HandleTableClicked's own seat-holder tap case (no pvp:sitdown to re-send — the seat is already theirs).</summary>
    private void HandlePendingJoinSeatFound(LobbyTableData data)
    {
        if (data == null) return;

        if (_joinTableViewUI == null)
        {
            GameLog.LogError("[LobbySceneUI] No JoinTableViewUI assigned.");
            return;
        }

        GameLog.Log($"[LobbySceneUI] Pending join for table {data.TableId} is an existing seat — opening JoinTableViewUI.");
        _joinTableViewUI.Show(data);
    }

    /// <summary>LobbyMainUI.OnCardClicked/JoinTableViewUI.OnCardClicked/CreateTableViewUI.OnCardClicked passthrough — tapping any table row/carousel tile's card slot, or a read-only GroupOnTable/GroupJoin/GroupHost preview slot, opens CardDetailUI off that slot's CardTileData, same "tap a tile to inspect it" behavior as GameSceneUI's own battle-board handling.</summary>
    private void HandleCardClicked(CardTileData data)
    {
        if (_cardDetailUI == null)
        {
            GameLog.LogError("[LobbySceneUI] No CardDetailUI assigned.");
            return;
        }

        _cardDetailUI.Show(data);
    }

    /// <summary>
    /// JoinTableViewUI.OnMatchJoined fired — pvp:table-update's "joined" broadcast confirmed
    /// this player's join_game landed on-chain. Stashes the whole LobbyTableData on GameManager
    /// (see GameManager.SetPendingMatch's doc comment — GameScene.cs has no other way to receive
    /// load-context) and switches to GameScene, mirroring HandleTableClicked's own LoadGame()
    /// call for tapping into an already-live table.
    /// </summary>
    private void HandleMatchJoined(LobbyTableData table)
    {
        if (_lobbyScene == null)
        {
            GameLog.LogError("[LobbySceneUI] No LobbyScene assigned.");
            return;
        }

        if (GameManager.HasInstance) GameManager.Instance.SetPendingMatch(table);

        GameLog.Log(
            $"[LobbySceneUI] Match joined — tableId={table?.TableId}, matchId={table?.MatchId} — loading GameScene.");
        _lobbyScene.LoadGame().Forget();
    }

    /// <summary>CreateTableViewUI.OnTableCreated fired — create_table actually landed on-chain, so switch LobbyMainUI to My Tables so the host immediately sees it rather than staying on Open Tables.</summary>
    private void HandleTableCreated()
    {
        if (_lobbyMainUI == null)
        {
            GameLog.LogError("[LobbySceneUI] No LobbyMainUI assigned.");
            return;
        }

        _lobbyMainUI.SelectMyTablesTab();
    }

    /// <summary>Reserves this player's seat via pvp:sitdown before ever showing JoinTableViewUI — the row's own LobbyTableData snapshot is intentionally not passed through; HandleSitdownResponse builds a fresh one off the response's own table instead.</summary>
    private void HandleJoinClicked(LobbyTableData data)
    {
        if (data == null || string.IsNullOrEmpty(data.TableId))
        {
            GameLog.LogWarning("[LobbySceneUI] Join clicked with no table data — not sending pvp:sitdown.");
            return;
        }

        if (!NetworkManager.HasInstance)
        {
            GameLog.LogWarning("[LobbySceneUI] No NetworkManager — cannot send pvp:sitdown.");
            return;
        }

        GameLog.Log($"[LobbySceneUI] {SocketEvents.PvpSitdown} -> tableId={data.TableId}");
        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_JOINING_TABLE", "Joining table..."));
        RoomTableSocketClient.EmitPvpSitdown(data.TableId);
    }

    /// <summary>
    /// pvp:sitdown's response to the seat-reserve request fired from HandleJoinClicked — only
    /// "ok" opens JoinTableViewUI. The response's own "table" is an incomplete echo (missing
    /// fields JoinTableViewUI needs), so only its tableId is used here; the full PvpTableState
    /// is instead looked up from LobbyManager.Tables, which pvp:table-update keeps live with the
    /// complete shape. Anything else just hides the loading indicator; pvp:sitdown has no
    /// dedicated error shape of its own — failures surface via the shared pvp:error instead
    /// (see HandlePvpError, which reacts to LobbyManager.OnPvpError separately).
    /// </summary>
    private void HandleSitdownResponse(PvpSitdownResponse response)
    {
        UIManager.Instance.HideLoading();

        string tableId = response?.Table?.TableId;
        if (response?.Type != "ok" || string.IsNullOrEmpty(tableId))
        {
            GameLog.LogWarning(
                $"[LobbySceneUI] {SocketEvents.PvpSitdown} response was not a usable \"ok\" — not opening JoinTableViewUI.");
            return;
        }

        if (_joinTableViewUI == null)
        {
            GameLog.LogError("[LobbySceneUI] No JoinTableViewUI assigned.");
            return;
        }

        if (!LobbyManager.Instance.Tables.TryGetValue(tableId, out var table))
        {
            GameLog.LogWarning(
                $"[LobbySceneUI] Table {tableId} not found in LobbyManager.Tables — not opening JoinTableViewUI.");
            return;
        }

        string myWallet = GameManager.HasInstance ? GameManager.Instance.UserProfile?.WalletAddress : null;
        _joinTableViewUI.Show(LobbyTableData.FromPvpTableState(table, myWallet));
    }

    /// <summary>
    /// LobbyManager.OnPvpError passthrough — some rejections tied to an in-flight
    /// pvp:sitdown/pvp:create-table/pvp:join-table prepare arrive on this shared channel
    /// instead of that request's own response (e.g. VALUE_RANGE_VIOLATION, "Joiner FMV is
    /// above the frozen maximum" — a server-side revalidation failure, not something
    /// CreateTableViewUI/JoinTableViewUI's own response switches ever see), so without this
    /// nothing would hide the loading overlay that request left showing, or tell the user why
    /// it failed. Toast text prefers "details[].message" (e.g. VALIDATION_ERROR's zod issue
    /// list, joined by line if there's more than one), then falls back to the error's top-level
    /// "message", then a generic string if both are empty.
    /// </summary>
    private void HandlePvpError(PvpErrorPayload error)
    {
        UIManager.Instance.HideLoading();

        // The server's own Details/Message is English and technical — logged; the player gets the
        // localized copy for the code (see ServerErrorMessages).
        string serverMessage = ExtractDetailsMessage(error?.Details);
        if (string.IsNullOrEmpty(serverMessage)) serverMessage = error?.Message;
        GameLog.LogWarning($"[LobbySceneUI] pvp:error {error?.Code}: {serverMessage}");

        UIManager.Instance.ShowToast(ServerErrorMessages.ForOrGeneric(error?.Code), ToastMessage.ToastType.Error);
    }

    /// <summary>
    /// Pulls "message" out of PvpErrorPayload.Details, which per the sheet is either a single
    /// object (most codes) or an array of zod issue objects (VALIDATION_ERROR) — joins all
    /// present messages by newline when it's an array.
    /// </summary>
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

    /// <summary>
    /// LobbyManager.OnCancelTableResponse passthrough — pvp:cancel-table's immediate
    /// {type:"prepared", instructions} ack for LobbyTableUI.HandleCancelClicked's fire-and-forget
    /// emit. Signs+sends the ack's stop_table+release_stake instruction pair via
    /// ContractManager.SubmitCancelTableAsync — the actual table removal from the lobby list
    /// still arrives separately via the existing pvp:table-update {change:"closed"} broadcast
    /// (LobbyManager.HandleTableUpdate), not from this response, so success here doesn't touch
    /// the table list itself. Logs the full response (not just tableId/type) so
    /// response.Instructions' raw programAddress/dataBase64/accounts stay visible for debugging.
    /// </summary>
    private void HandleCancelTableResponse(PvpCancelTableResponse response)
    {
        GameLog.Log($"[LobbySceneUI] {SocketEvents.PvpCancelTable} <- {JsonConvert.SerializeObject(response)}");
        CancelTableHelper.SubmitCancelTableAsync(response, "LobbySceneUI").Forget();
    }
}
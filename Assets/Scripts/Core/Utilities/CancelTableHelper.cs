using Cysharp.Threading.Tasks;
using AGame.Core;

/// <summary>
/// Signs+broadcasts pvp:cancel-table's {type:"prepared", instructions} ack via
/// ContractManager.SubmitCancelTableAsync, with the loading/error-alert UI both
/// LobbySceneUI and GameSceneUI need around it — shared here instead of duplicated per
/// scene. Each caller still owns its own subscription to RoomTableSocketClient.
/// OnPvpCancelTable (LobbySceneUI via LobbyManager.OnCancelTableResponse, GameSceneUI
/// direct since GameScene has no LobbyManager) and decides its own post-success action
/// off the returned bool (e.g. GameSceneUI leaving GameScene; LobbySceneUI doing nothing
/// extra since it's already there — the actual table removal arrives separately via
/// pvp:table-update {change:"closed"}).
/// </summary>
public static class CancelTableHelper
{
    public static async UniTask<bool> SubmitCancelTableAsync(PvpCancelTableResponse response, string logTag)
    {
        if (!ContractManager.HasInstance)
        {
            GameLog.LogError($"[{logTag}] No ContractManager — cannot sign cancel_table.");
            return false;
        }

        UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.LobbyScene, "LOADING_CANCEL_TABLE", "Canceling table..."),
            maxShowSeconds: PopupLoading.ExtendedMaxShowSeconds);
        ChainSubmitResult result;
        try
        {
            result = await ContractManager.Instance.SubmitCancelTableAsync(response);
        }
        finally
        {
            UIManager.Instance.HideLoading();
        }

        if (!result.Success)
        {
            GameLog.LogWarning($"[{logTag}] cancel_table failed at {result.FailureStage}: {result.ErrorMessage}");

            // Always the localized copy: the transaction's own ErrorMessage is the wallet's or RPC's
            // English text (logged just above), not something to show the player as-is.
            string message = LanguageManager.Localized(LanguageManager.StringTableId.Message, "CANCEL_TABLE_FAILED", "We couldn't cancel this table. Please try again.");
            UIManager.Instance.ShowPopupConfirm(
                message,
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "TRY_AGAIN", "Try Again"),
                title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "CANCEL_TABLE_FAILED_TITLE", "Cancel failed"));
            return false;
        }

        GameLog.Log($"[{logTag}] cancel_table tx submitted: {result.Signature}");
        return true;
    }
}

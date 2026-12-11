using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using AGame.Core;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

/// <summary>
/// Receives Android App Link invites (see AndroidManifest.xml's "/join" intent-filter) and
/// routes them into LobbyScene's existing pvp:sitdown flow via LobbyManager.QueueJoin — that
/// method owns the actual "wait for Lobby, wait for pvp:join-room's first sync, then decide
/// sitdown vs already-mine" pipeline (shared with BadgeNewGameUI's pvp:new-game toast); this
/// class is purely a receiver that turns a deeplink URL into a tableId and hands it off. The
/// outbound half (building/copying the link) is LobbyTableUI.HandleInviteClicked, whose format
/// (base url + "table={TableId}", e.g. ".../join/table=ABC123" — base is Application.absoluteURL
/// on WebGL, GameManager.InviteDeeplinkBaseUrl elsewhere) this class's parser must stay in sync
/// with; it's not a real query string, so don't swap in Uri.Query parsing without updating both
/// sides.
///
/// QueueJoin only acts immediately when the active scene is already Home or Lobby — a deeplink
/// arriving on some other scene (Game, Login, Bootstrap) just leaves it queued on LobbyManager,
/// so this class re-invokes QueueJoin off SceneManager.sceneLoaded once a relevant scene is
/// actually reached (LobbyManager.HasPendingJoin is the "is there still something queued" check;
/// GameScene is deliberately never one of the scenes this reacts to — forcing a player out of a
/// live match to consume a queued invite would silently abandon it, so it just stays queued
/// until the player leaves on their own, which routes through Home/Lobby the normal way anyway).
/// </summary>
public class DeepLinkManager : SingletonMono<DeepLinkManager>
{
    private const string TableParam = "table=";

    protected override void Awake()
    {
        base.Awake();

        Application.deepLinkActivated += HandleDeepLinkActivated;
        SceneManager.sceneLoaded += HandleSceneLoaded;

        // Cold start: the app was launched directly via the link, so no deepLinkActivated
        // event will fire for it — Application.absoluteURL already has it by this point.
        if (!string.IsNullOrEmpty(Application.absoluteURL)) HandleDeepLinkActivated(Application.absoluteURL);
    }

    protected override void OnDestroy()
    {
        Application.deepLinkActivated -= HandleDeepLinkActivated;
        SceneManager.sceneLoaded -= HandleSceneLoaded;

        base.OnDestroy();
    }

    private void HandleDeepLinkActivated(string url)
    {
        string tableId = ParseTableId(url);
        if (string.IsNullOrEmpty(tableId))
        {
            GameLog.LogWarning($"[DeepLinkManager] Received deeplink with no table id: {url}");
            return;
        }

        GameLog.Log($"[DeepLinkManager] Deeplink for table {tableId} (from {url}).");
        LobbyManager.Instance.QueueJoin(tableId);
    }

    /// <summary>Retries LobbyManager.QueueJoin once a relevant scene is reached later — covers a deeplink that arrived while sitting on Login/Bootstrap/Game and only now lands on Home or Lobby.</summary>
    private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (!LobbyManager.Instance.HasPendingJoin) return;
        if (scene.name != Constant.HomeScene && scene.name != Constant.LobbyScene) return;

        LobbyManager.Instance.QueueJoin(LobbyManager.Instance.PendingJoinTableId);
    }

    private static string ParseTableId(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;

        int index = url.IndexOf(TableParam, StringComparison.Ordinal);
        if (index < 0) return null;

        string tableId = url.Substring(index + TableParam.Length).Trim('/', ' ');
        return string.IsNullOrEmpty(tableId) ? null : Uri.UnescapeDataString(tableId);
    }
}

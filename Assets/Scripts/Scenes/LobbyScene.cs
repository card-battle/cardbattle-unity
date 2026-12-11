using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;

public class LobbyScene : BaseScene
{
    /// <summary>Starts LobbyManager's socket wiring (pvp:join-room/pvp:table-update/pvp:error/pvp:create-table) for this Lobby visit — the reliable scene-lifecycle hook, not left to some UI component's Awake/OnEnable firing (see HomeScene.Start's equivalent BagManager touch for why that's unreliable). PvE (pve:vault) lives entirely in its own QuickPlayScene now, not here — see QuickPlayScene's own class doc comment for why that split exists.</summary>
    private void Start()
    {
        GameManager.Instance.SetState(GameManager.GameState.Lobby);
        LobbyManager.Instance.Initialize();
    }

    /// <summary>Tears down LobbyManager's socket wiring when leaving LobbyScene — pvp:join-room in particular has a real unsubscribe contract, so this must run even though LobbyManager itself (a plain Singleton, not SingletonMono) keeps existing in memory until the app closes.</summary>
    private void OnDestroy() => LobbyManager.Instance.Shutdown();

    /// <summary>Preloads Constant.PreloadLabel's Addressables (same ones HomeScene itself needs) and switches to HomeScene — see BaseScene.LoadSceneAsync. Called by LobbySceneUI's Back button.</summary>
    public async UniTask LoadHome()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.HomeScene);
            if (!await LoadSceneAsync(Constant.HomeScene, Constant.PreloadLabel))
                GameLog.LogError("[LobbyScene] Failed to load HomeScene — see console.");
        }
        catch (Exception e)
        {
            // async method with no caller to catch it — cover the whole body, or an
            // exception here would propagate as a crash instead of a logged error.
            Debug.LogException(e);
        }
    }

    /// <summary>
    /// Preloads "Game"'s Addressables (mirrors HomeScene.LoadLobby's inline-label shape,
    /// not Constant.PreloadLabel — Game isn't Home/Lobby's shared "Common"+"Home" set) and
    /// switches to GameScene — see BaseScene.LoadSceneAsync. Called by
    /// LobbySceneUI.HandleTableClicked (any LobbyTable tile tap, tab list or carousel — see
    /// LobbyMainUI.OnTableClicked). No match/table id is threaded through yet: GameScene.cs
    /// is still an empty stub with no load-context entry point to receive one.
    /// </summary>
    public async UniTask LoadGame()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.GameScene);
            if (!await LoadSceneAsync(Constant.GameScene, new[] { "Game" }))
                GameLog.LogError("[LobbyScene] Failed to load GameScene — see console.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }
}

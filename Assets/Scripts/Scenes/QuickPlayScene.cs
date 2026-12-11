using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;

/// <summary>
/// PvE (play vs. the House) scene — split out from LobbyScene so VaultManager's pve:vault
/// subscribe never has to share a visit with LobbyManager's pvp:* wiring, which this flow never
/// touches (see LobbyScene.Start's own doc comment history for why that conditional-init
/// approach was dropped in favor of a dedicated scene). QuickPlayUI owns showing
/// QuickTableViewUI — there's no other content in this scene, unlike LobbyScene's own
/// Lobby-browsing-vs-PvE-wizard split.
/// </summary>
public class QuickPlayScene : BaseScene
{
    /// <summary>Starts VaultManager's socket wiring (pve:vault) for this visit — the reliable scene-lifecycle hook, not left to QuickTableViewUI's own Awake/OnEnable firing (see HomeScene.Start's equivalent BagManager touch for why that's unreliable).</summary>
    private void Start()
    {
        GameManager.Instance.SetState(GameManager.GameState.QuickPlay);
        VaultManager.Instance.Initialize();
    }

    /// <summary>Tears down VaultManager's socket wiring when leaving QuickPlayScene — pve:vault has a real unsubscribe contract, so this must run even though VaultManager itself (a plain Singleton, not SingletonMono) isn't destroyed when the scene unloads.</summary>
    private void OnDestroy() => VaultManager.Instance.Shutdown();

    /// <summary>Preloads Constant.PreloadLabel's Addressables (same ones HomeScene itself needs) and switches to HomeScene — see BaseScene.LoadSceneAsync. Called by QuickTableViewUI's own exit button, via QuickPlayUI.</summary>
    public async UniTask LoadHome()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.HomeScene);
            if (!await LoadSceneAsync(Constant.HomeScene, Constant.PreloadLabel))
                GameLog.LogError("[QuickPlayScene] Failed to load HomeScene — see console.");
        }
        catch (Exception e)
        {
            // async method with no caller to catch it — cover the whole body, or an
            // exception here would propagate as a crash instead of a logged error.
            Debug.LogException(e);
        }
    }

    /// <summary>Preloads "Game"'s Addressables (mirrors LobbyScene.LoadGame's own inline-label shape, not Constant.PreloadLabel — Game isn't Home/Lobby's shared "Common"+"Home" set) and switches to GameScene — see BaseScene.LoadSceneAsync. Called by QuickPlayUI.HandlePveMatchJoined once GameManager.SetPendingPveMatch has stashed the gameId GameScene.Start() picks up.</summary>
    public async UniTask LoadGame()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.GameScene);
            if (!await LoadSceneAsync(Constant.GameScene, new[] { "Game" }))
                GameLog.LogError("[QuickPlayScene] Failed to load GameScene — see console.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }
}

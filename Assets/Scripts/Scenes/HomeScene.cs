using System;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using AGame.Core;

/// <summary>
/// Orchestrates HomeScene's startup actions. The profile fetch that used to run here has moved
/// entirely into LoginScene (GameManager.FetchAndCacheProfile), so GameManager.UserProfile is
/// already populated by the time this scene loads — HomeProfileUI reads it directly instead of
/// waiting on an event from here.
///
/// The wallet card fetch that used to run here (GetAssetsByOwner, populating
/// CardDataCache.WalletCardData) has moved to LoginScene's own step sequence — see
/// LoginScene.StartWalletAssetsStep — so it's already resolved by the time this scene loads.
/// GetAssetsViaSolanaSdk below is unrelated leftover manual-QA harness code, not called from
/// Start.
///
/// Also forces BagManager's self-instantiation in Start and (re)sends bag:state's subscribe on
/// every Home entry — including the first — so it exists (and CardDataCache.BagCardData is
/// fresh) as soon as Home loads, for any BagManager.HasInstance check (e.g. ClaimPopup) even
/// before the user opens a bag-consuming popup. PocketPopup/CreateTableViewUI/JoinTableViewUI
/// each also call BagManager.Instance.ResubscribeBagState() in their own OnEnable — redundant
/// with this on first open, but ResubscribeBagState is just a re-emit of bag:state's subscribe
/// (no local state to double-fire), so the overlap is harmless.
/// </summary>
public class HomeScene : BaseScene
{
    private void Start()
    {
        GameManager.Instance.SetState(GameManager.GameState.Home);

        BagManager.Instance.ResubscribeBagState();

        // Kicks off PocketViewUI's _usdcText data (WalletViewUI/ProcessPocketViewUI) — GameManager
        // caches the result and raises OnUsdcBalanceChanged, so those just subscribe rather than
        // fetching themselves. CardBarUI's own "USDC" chip no longer reads this — it's derived
        // from CardDataCache's combined card value instead, see CardBarUI's class doc comment.
        // Fire and forget: FetchAndCacheUsdcBalance already logs and swallows its own failures.
        // _ = GameManager.Instance.FetchAndCacheUsdcBalance();
    }

    /// <summary>Preloads Constant.PreloadLabel's Addressables (same ones LobbyScene itself needs) and switches to LobbyScene — see BaseScene.LoadSceneAsync. Called by HomeSceneUI's Arena button.</summary>
    public async UniTask LoadLobby()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.LobbyScene);
            if (!await LoadSceneAsync(Constant.LobbyScene, new[] { "Lobby" }))
                GameLog.LogError("[HomeScene] Failed to load LobbyScene — see console.");
        }
        catch (Exception e)
        {
            // async method with no caller to catch it — cover the whole body, or an
            // exception here would propagate as a crash instead of a logged error.
            Debug.LogException(e);
        }
    }

    /// <summary>Preloads the same "Lobby" Addressables label as LoadLobby (QuickTableView.prefab and its dependencies live under Assets/Prefabs/LobbyScene, tagged "Lobby" regardless of which scene actually places them) and switches to QuickPlayScene instead — see BaseScene.LoadSceneAsync. Called by HomeSceneUI's QuickPlay button.</summary>
    public async UniTask LoadQuickPlay()
    {
        try
        {
            // QuickPlayScene has no String Table of its own — its UI (QuickTableViewUI) is
            // already treated as Lobby content for Addressables purposes (see this method's own
            // doc comment), so it reuses LobbyScene's table the same way.
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.LobbyScene);
            if (!await LoadSceneAsync(Constant.QuickPlayScene, new[] { "Lobby" }))
                GameLog.LogError("[HomeScene] Failed to load QuickPlayScene — see console.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    /// <summary>Preloads "Game"'s Addressables (mirrors QuickPlayScene.LoadGame's own inline-label shape, not Constant.PreloadLabel — Game isn't Home/Lobby's shared "Common"+"Home" set) and switches to GameScene — see BaseScene.LoadSceneAsync. Called by HomeSceneUI's QuickPlay button once its pve:game probe (see HandleQuickPlayClicked) finds this player already has a match in progress and GameManager.SetPendingPveMatch has stashed the gameId GameScene.Start() picks up.</summary>
    public async UniTask LoadGame()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.GameScene);
            if (!await LoadSceneAsync(Constant.GameScene, new[] { "Game" }))
                GameLog.LogError("[HomeScene] Failed to load GameScene — see console.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    /// <summary>Switches back to LoginScene on logout — mirrors LoadLobby's shape, no preload
    /// label (LoginScene needs none — see BootstrapScene's own unlabeled LoadSceneAsync call).
    /// Deliberately doesn't call GameManager.Instance.ClearData() itself: that's only safe once
    /// this scene's own UI (still alive here) is torn down, and LoginScene.Start() already
    /// calls it unconditionally as soon as it loads. Called by HomeMenuUI on MenuPopup's
    /// OnLogoutRequested.</summary>
    public async UniTask LoadLogin()
    {
        try
        {
            await PreloadLanguageTablesAsync(LanguageManager.StringTableId.LoginScene);
            if (!await LoadSceneAsync(Constant.LoginScene))
                GameLog.LogError("[HomeScene] Failed to load LoginScene — see console.");
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }
}
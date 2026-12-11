using UnityEngine;

public static class Constant
{
    #region SCENE_NAME

    public const string LoginScene = "LoginScene";
    public const string HomeScene = "HomeScene";
    public const string LobbyScene = "LobbyScene";
    public const string GameScene = "GameScene";
    public const string QuickPlayScene = "QuickPlayScene";

    #endregion

    #region ADDRESSABLES_LABELS

    /// <summary>Assign this label to any Addressable that should be downloaded before Home loads.</summary>
    public static readonly string[] PreloadLabel = { "Common", "Language", "Home" };

    /// <summary>
    /// Everything LoginScene's Stage.LoadAddressable pulls down in one pass, so the rest of the
    /// session never waits on content again — the union of every label the scene transitions use
    /// (see BaseScene.LoadSceneAsync's call sites), not just the "before Home" subset above, plus
    /// "Audio" for SoundManager's clip pool (loaded independently at Boot(), not via a scene
    /// transition, but still needed before the player can do anything).
    /// Each later transition still runs its own preload, which then finds nothing to fetch and
    /// returns immediately; that stays as the retry path for a startup that ran degraded, and for
    /// a cache the OS evicted mid-session.
    /// </summary>
    public static readonly string[] StartupPreloadLabel = { "Common", "Language", "Home", "Lobby", "Game", "Audio" };

    #endregion
}
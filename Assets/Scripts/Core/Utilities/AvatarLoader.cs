using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Resolves a profile's Avatar path against the current environment's AvatarUrl
/// (ServerEnvironmentConfig, exposed via NetworkManager) and applies it to an Image
/// via ImageCache.ApplyTo — shared by any UI that renders a player's avatar
/// (HomeProfileUI's top bar, PopupProfile's VIP card, etc.) instead of duplicating the
/// URL-prefixing logic in each.
/// </summary>
public static class AvatarLoader
{
    /// <summary>Resolves avatarPath against AvatarUrl and applies it to target via ImageCache.ApplyTo. owner is whichever MonoBehaviour called this — checked after the download so a destroyed/disabled caller doesn't touch a stale target.</summary>
    public static void Apply(Image target, string avatarPath, MonoBehaviour owner)
    {
        if (string.IsNullOrEmpty(avatarPath)) return;

        var prefix = NetworkManager.Instance.AvatarUrl;
        if (string.IsNullOrEmpty(prefix)) return;

        var avatarUrl = $"{prefix.TrimEnd('/')}/{avatarPath.TrimStart('/')}";
        ImageCache.ApplyTo(target, avatarUrl, owner);
    }
}

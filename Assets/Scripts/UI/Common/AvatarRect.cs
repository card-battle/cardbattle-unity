using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// AvatarRect.prefab's avatar image — set directly via a Sprite, or by URL (resolved
/// against the current environment's AvatarUrl and cached via AvatarLoader/ImageCache,
/// same path HomeProfileUI uses for the top-bar avatar).
/// </summary>
public class AvatarRect : MonoBehaviour
{
    [SerializeField] private Image _avatar;
    [SerializeField] private Image _avatarHouse;

    public void SetAvatar(Sprite sprite)
    {
        if (_avatar == null) return;
        ShowAvatar();
        _avatar.sprite = sprite;
    }

    public void SetAvatar(string avatarPath)
    {
        if (_avatar == null) return;
        ShowAvatar();
        AvatarLoader.Apply(_avatar, avatarPath, this);
    }

    // Undoes SetAvatarHouse — a reused AvatarRect that last showed the house would otherwise
    // keep _avatarHouse up alongside the player's own avatar.
    private void ShowAvatar()
    {
        _avatar.gameObject.SetActive(true);
        if (_avatarHouse != null) _avatarHouse.gameObject.SetActive(false);
    }
    
    public void SetAvatarHouse()
    {
        if (_avatar == null) return;
        if (_avatarHouse == null) return;
        _avatar.gameObject.SetActive(false);
        _avatarHouse.gameObject.SetActive(true);
    }
}

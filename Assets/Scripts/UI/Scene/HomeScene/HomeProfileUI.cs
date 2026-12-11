using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine.UI;
using UnityEngine;
using AGame.Core;

/// <summary>
/// HomeScene's top-bar avatar/wallet address display — renders from GameManager.UserProfile on
/// enable (already populated by LoginScene's profile fetch by the time HomeScene loads) and again
/// whenever PopupProfile.OnProfileUpdated fires (username/avatar changed via the popup this same
/// avatar tap opens) — this component only re-renders on its own OnEnable otherwise, so without
/// that event the top bar would keep showing the pre-edit name/avatar until the next Home visit.
/// Tapping the avatar opens PopupProfile via RefreshAndShow, which re-fetches GET /users/me first.
/// </summary>
public class HomeProfileUI : MonoBehaviour
{
    [SerializeField] private AvatarRect _avatarRect;
    [SerializeField] private TextMeshProUGUI _walletAddressText;
    [SerializeField] private Button _avatarButton;
    [SerializeField] private PopupProfile _popupProfile;

    private void OnEnable()
    {
        if (_avatarButton != null) _avatarButton.onClick.AddListener(HandleAvatarClicked);
        if (_popupProfile != null) _popupProfile.OnProfileUpdated += HandleProfileUpdated;

        RenderProfile();
    }

    private void OnDisable()
    {
        if (_avatarButton != null) _avatarButton.onClick.RemoveListener(HandleAvatarClicked);
        if (_popupProfile != null) _popupProfile.OnProfileUpdated -= HandleProfileUpdated;
    }

    private void HandleProfileUpdated(UserProfile profile) => RenderProfile();

    private void RenderProfile()
    {
        var profile = GameManager.Instance.UserProfile;

        if (_walletAddressText != null) _walletAddressText.text = profile?.ShortWalletAddress ?? "";
        if (_avatarRect != null) _avatarRect.SetAvatar(profile?.Avatar);
    }

    private void HandleAvatarClicked()
    {
        if (_popupProfile == null)
        {
            GameLog.LogError("[HomeProfileUI] No PopupProfile assigned.");
            return;
        }

        _popupProfile.RefreshAndShow().Forget();
    }
}

using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// HomeScene's "About" popup (PopupAbout.prefab), nested directly under MenuPopup's own prefab
/// and shown by it (see MenuPopup._aboutPopup/HandleAboutClicked) rather than forwarded out to
/// HomeMenuUI the way OnHistoryClicked is. Deliberately owns no content — the prefab's copy/art
/// is static — so this class is just Show/Hide plus closing on a scrim tap, the minimal end of
/// HistoryPopup/ClaimPopup's own scrim-button wiring.
/// </summary>
public class PopupAbout : MonoBehaviour
{
    [SerializeField] private Button _scrimButton;

    private void Awake()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
    }

    private void OnDestroy()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
    }

    public void Show() => gameObject.SetActive(true);

    public void Hide() => gameObject.SetActive(false);
}

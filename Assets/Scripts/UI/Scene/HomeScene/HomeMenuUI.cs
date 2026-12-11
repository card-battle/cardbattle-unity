using UnityEngine.UI;
using UnityEngine;
using Cysharp.Threading.Tasks;
using AGame.Core;

/// <summary>HomeScene's top-bar menu button — opens <see cref="MenuPopup"/> on click, and
/// forwards its OnLogoutRequested into HomeScene.LoadLogin (same _homeScene-reference pattern
/// HomeSceneUI uses for its own Arena/QuickPlay buttons). Also forwards OnHistoryClicked into
/// <see cref="HistoryPopup"/>.Show() — MenuPopup deliberately doesn't close itself on that click
/// (see its own doc comment), so HistoryPopup opens on top of it. About us is instead owned
/// directly by MenuPopup itself (see its own <see cref="PopupAbout"/> field) rather than
/// forwarded here, since that popup nests under MenuPopup in the prefab.</summary>
public class HomeMenuUI : MonoBehaviour
{
    [SerializeField] private HomeScene _homeScene;
    [SerializeField] private Button _menuButton;
    [SerializeField] private MenuPopup _menuPopup;
    [SerializeField] private HistoryPopup _historyPopup;
    private void OnEnable()
    {
        if (_menuButton != null) _menuButton.onClick.AddListener(HandleMenuClicked);
        if (_menuPopup != null)
        {
            _menuPopup.OnLogoutRequested += HandleLogoutRequested;
            _menuPopup.OnHistoryClicked += HandleHistoryClicked;
        }
    }

    private void OnDisable()
    {
        if (_menuButton != null) _menuButton.onClick.RemoveListener(HandleMenuClicked);
        if (_menuPopup != null)
        {
            _menuPopup.OnLogoutRequested -= HandleLogoutRequested;
            _menuPopup.OnHistoryClicked -= HandleHistoryClicked;
        }
    }

    private void HandleMenuClicked()
    {
       if(_menuPopup!=null) _menuPopup.Show();
    }

    private void HandleLogoutRequested()
    {
        if (_homeScene == null)
        {
            GameLog.LogError("[HomeMenuUI] No HomeScene assigned.");
            return;
        }
        _homeScene.LoadLogin().Forget();
    }

    private void HandleHistoryClicked()
    {
        if (_historyPopup != null) _historyPopup.Show();
        else GameLog.LogError("[HomeMenuUI] No HistoryPopup assigned.");
    }
}

using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.UI;
using AGame.Core;
using AGame.ContentPipeline;

/// <summary>
/// HomeScene's hamburger menu, matching MenuPopup.prefab (Panel > GroupMain: History/
/// Fairness/About us/Wiki rows; GroupOther: Logout plus GroupCheck's Language dropdown, Sound
/// toggle, and the X/Telegram rows). HomeMenuUI's menu button calls Show() on this.
///
/// Fairness/Wiki/X/Telegram each resolve their target URL from Firebase Remote Config (see
/// OpenRemoteConfigLink) instead of a hardcoded constant, so the destination can be repointed
/// without a build — see FirebaseRemoteConfigManager.
///
/// History instead just raises its own event without closing the menu, so a screen can be
/// wired up on the listening side without touching this file — HomeMenuUI wires
/// OnHistoryClicked to HistoryPopup.Show(). About us is the other exception — it's shown
/// directly via _aboutPopup (see HandleAboutClicked) rather than raising an event, since
/// PopupAbout nests under this same prefab instead of living as a sibling popup HomeMenuUI
/// would need to reach.
/// </summary>
public class MenuPopup : MonoBehaviour
{
    public event Action OnHistoryClicked;

    /// <summary>Fires after the wallet/socket are torn down and the saved session forgotten
    /// (see LogoutAsync's ClearSavedSession call). Deliberately does not call
    /// GameManager.Instance.ClearData() itself — its own doc comment documents that as safe
    /// only once the prior scene's UI (i.e. this popup, still on screen here) is already torn
    /// down. The actual navigation to LoginScene is left to the subscriber; LoginScene.Start()
    /// already calls ClearData() unconditionally once it loads.</summary>
    public event Action OnLogoutRequested;

    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _historyButton;
    [SerializeField] private Button _fairnessButton;
    [SerializeField] private Button _aboutButton;
    [SerializeField] private Button _wikiButton;
    [SerializeField] private Button _twitterButton;
    [SerializeField] private Button _telegramButton;
    [SerializeField] private Button _logoutButton;
    [SerializeField] private Toggle _soundToggle;
    [SerializeField] private TMP_Dropdown _languageDropdown;

    // Nests under this same MenuPopup prefab rather than a sibling HomeMenuUI reaches — see
    // class doc comment for why About us is handled directly instead of via its own event.
    [SerializeField] private PopupAbout _aboutPopup;

    // "v1.0.0-22" — app version plus this build's own number, filled once in Awake (neither
    // half can change while the app is running). See BuildInfo/BuildNumberStamper.
    [SerializeField] private TextMeshProUGUI _textVersion;

    [Header("Remote Config Link Keys")]
    [SerializeField] private string _fairnessLinkKey = "fairness_link";
    [SerializeField] private string _wikiLinkKey = "wiki_link";
    [SerializeField] private string _twitterLinkKey = "twitter_link";
    [SerializeField] private string _telegramLinkKey = "telegram_link";

    private ToggleSwitch _soundToggleSwitch;

    /// <summary>Filled by SyncLanguageDropdown, in the same order as _languageDropdown's options — HandleLanguageChanged indexes into this to resolve the Locale the user picked.</summary>
    private List<Locale> _availableLocales;

    /// <summary>Display order for _languageDropdown's options — LanguageManager.AvailableLocales'
    /// own order just reflects Addressables load order, not anything curated. Locale codes not
    /// listed here (e.g. a new locale shipped before this list is updated) sort after all of
    /// these, alphabetically by code.</summary>
    private static readonly List<string> LanguagePreferenceOrder = new() { "en", "ja", "ko", "zh" };

    private void Awake()
    {
        if (_soundToggle != null) _soundToggleSwitch = _soundToggle.GetComponent<ToggleSwitch>();
        if (_textVersion != null) _textVersion.text = BuildInfo.Display;
    }

    private void OnEnable()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_historyButton != null) _historyButton.onClick.AddListener(HandleHistoryClicked);
        if (_fairnessButton != null) _fairnessButton.onClick.AddListener(HandleFairnessClicked);
        if (_aboutButton != null) _aboutButton.onClick.AddListener(HandleAboutClicked);
        if (_wikiButton != null) _wikiButton.onClick.AddListener(HandleWikiClicked);
        if (_twitterButton != null) _twitterButton.onClick.AddListener(HandleTwitterClicked);
        if (_telegramButton != null) _telegramButton.onClick.AddListener(HandleTelegramClicked);
        if (_logoutButton != null) _logoutButton.onClick.AddListener(HandleLogoutClicked);
        if (_soundToggle != null) _soundToggle.onValueChanged.AddListener(HandleSoundToggled);
        if (_languageDropdown != null) _languageDropdown.onValueChanged.AddListener(HandleLanguageChanged);
    }

    private void OnDisable()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_historyButton != null) _historyButton.onClick.RemoveListener(HandleHistoryClicked);
        if (_fairnessButton != null) _fairnessButton.onClick.RemoveListener(HandleFairnessClicked);
        if (_aboutButton != null) _aboutButton.onClick.RemoveListener(HandleAboutClicked);
        if (_wikiButton != null) _wikiButton.onClick.RemoveListener(HandleWikiClicked);
        if (_twitterButton != null) _twitterButton.onClick.RemoveListener(HandleTwitterClicked);
        if (_telegramButton != null) _telegramButton.onClick.RemoveListener(HandleTelegramClicked);
        if (_logoutButton != null) _logoutButton.onClick.RemoveListener(HandleLogoutClicked);
        if (_soundToggle != null) _soundToggle.onValueChanged.RemoveListener(HandleSoundToggled);
        if (_languageDropdown != null) _languageDropdown.onValueChanged.RemoveListener(HandleLanguageChanged);
    }

    /// <summary>Opens the menu, syncing the Sound toggle and Language dropdown to their
    /// persisted/current values via the WithoutNotify setters so reopening doesn't re-fire
    /// HandleSoundToggled/HandleLanguageChanged for a value that didn't actually change.</summary>
    public void Show()
    {
        if (_root != null) _root.SetActive(true);

        if (_soundToggle != null)
        {
            bool soundEnabled = !SoundManager.HasInstance || SoundManager.Instance.IsSoundOn;
            _soundToggle.SetIsOnWithoutNotify(soundEnabled);
            _soundToggleSwitch?.SetImmediate(soundEnabled);
        }

        SyncLanguageDropdown();
    }

    /// <summary>Fills _languageDropdown from LanguageManager.AvailableLocales and syncs its
    /// selection to the current SelectedLocale. No-ops (leaving the dropdown as it was) if
    /// LanguageManager isn't in the scene yet or hasn't finished loading its Locales.</summary>
    // Each language's name written in that language (an autonym), so a player who can't read the
    // current UI language can still find their own — which is why these aren't string-table
    // entries: "日本語" must read the same whatever the selected locale. Unlisted codes fall back
    // to the capitalized code.
    private static readonly Dictionary<string, string> NativeLanguageNames = new()
    {
        { "en", "English" },
        { "ja", "Japanese" },
        { "ko", "Korean" },
        { "zh", "Chinese" },
    };

    private void SyncLanguageDropdown()
    {
        if (_languageDropdown == null || !LanguageManager.HasInstance || !LanguageManager.Instance.IsInitialized) return;

        _availableLocales = new List<Locale>(LanguageManager.Instance.AvailableLocales);
        _availableLocales.Sort((a, b) =>
        {
            int rankA = LanguagePreferenceOrder.IndexOf(a.Identifier.Code);
            int rankB = LanguagePreferenceOrder.IndexOf(b.Identifier.Code);
            if (rankA < 0) rankA = LanguagePreferenceOrder.Count;
            if (rankB < 0) rankB = LanguagePreferenceOrder.Count;
            return rankA != rankB ? rankA.CompareTo(rankB) : string.CompareOrdinal(a.Identifier.Code, b.Identifier.Code);
        });

        var labels = new List<string>(_availableLocales.Count);
        foreach (var locale in _availableLocales)
        {
            string code = locale.Identifier.Code;
            labels.Add(NativeLanguageNames.TryGetValue(code, out var nativeName)
                ? nativeName
                : code.Length > 0 ? char.ToUpperInvariant(code[0]) + code.Substring(1).ToLowerInvariant() : code);
        }

        _languageDropdown.ClearOptions();
        _languageDropdown.AddOptions(labels);

        int selectedIndex = _availableLocales.IndexOf(LanguageManager.Instance.SelectedLocale);
        if (selectedIndex >= 0) _languageDropdown.SetValueWithoutNotify(selectedIndex);
    }

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
    }

    private void HandleHistoryClicked()
    {
        Hide();
        OnHistoryClicked?.Invoke();
    }

    private void HandleFairnessClicked() => OpenRemoteConfigLink(_fairnessLinkKey, appendUserId: true);

    private void HandleAboutClicked()
    {
        if (_aboutPopup != null) _aboutPopup.Show();
        else GameLog.LogError("[MenuPopup] No PopupAbout assigned.");
    }

    private void HandleWikiClicked() => OpenRemoteConfigLink(_wikiLinkKey);

    private void HandleTwitterClicked() => OpenRemoteConfigLink(_twitterLinkKey);

    private void HandleTelegramClicked() => OpenRemoteConfigLink(_telegramLinkKey);

    /// <summary>Looks up <paramref name="key"/> in Firebase Remote Config and opens it if the
    /// value is a well-formed http(s) URL; logs and no-ops for an unset key or a non-link
    /// value instead of crashing on Application.OpenURL. <paramref name="appendUserId"/> tacks
    /// the caller's own user id onto the query string (see AppendUserId) — only Fairness needs
    /// that; Wiki/X/Telegram open their link as configured.</summary>
    private void OpenRemoteConfigLink(string key, bool appendUserId = false)
    {
#if AGAME_FIREBASE_REMOTE_CONFIG || UNITY_WEBGL
        if (!FirebaseRemoteConfigManager.HasInstance)
        {
            GameLog.LogWarning($"[MenuPopup] No FirebaseRemoteConfigManager instance; cannot resolve '{key}'.");
            return;
        }

        string value = FirebaseRemoteConfigManager.Instance.GetString(key);
        bool isLink = Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        if (isLink) Application.OpenURL(appendUserId ? AppendUserId(uri) : value);
        else GameLog.LogWarning($"[MenuPopup] Remote Config key '{key}' is not a link: '{value}'.");
#else
        GameLog.LogWarning(
            $"[MenuPopup] Firebase Remote Config unavailable on this platform; cannot resolve '{key}'.");
#endif
    }

    /// <summary>Adds user_id=&lt;UserProfile.Id&gt; to <paramref name="uri"/>'s query string
    /// (merging with any params the configured link already carries, and leaving a #fragment
    /// where it belongs — hence UriBuilder rather than string concatenation). When the profile
    /// isn't cached yet the link still opens, just without the param (rather than a dangling
    /// empty one, or not opening at all): the id only exists after
    /// GameManager.FetchAndCacheProfile's GET /users/me, and ClearData()/logout wipes it again.</summary>
    private static string AppendUserId(Uri uri)
    {
        if (!GameManager.HasInstance || !GameManager.Instance.ProfileFetched)
        {
            GameLog.LogWarning("[MenuPopup] No cached profile; opening the fairness link without user_id.");
            return uri.ToString();
        }

        string userId = Uri.EscapeDataString(GameManager.Instance.UserProfile.Id);
        string existingQuery = uri.Query.TrimStart('?');
        var builder = new UriBuilder(uri)
        {
            Query = string.IsNullOrEmpty(existingQuery) ? $"user_id={userId}" : $"{existingQuery}&user_id={userId}",
        };
        return builder.Uri.ToString();
    }

    private void HandleLogoutClicked()
    {
        Hide();
        LogoutAsync().Forget();
    }

    private async UniTaskVoid LogoutAsync()
    {
        if (WalletConnect.HasInstance)
        {
            try
            {
                await WalletConnect.Instance.DisconnectWallet();
            }
            catch (Exception e)
            {
                // Logged, not rethrown: the rest of the logout (socket, saved session, screen
                // change) must still happen, or the user is stuck on Home believing they left.
                GameLog.LogError($"[MenuPopup] Disconnecting the wallet failed: {e}");
            }
        }
        if (NetworkManager.HasInstance) NetworkManager.Instance.Disconnect("User logout");
        // Forget the saved session too — without this, LoginScene.Start()'s returning-user
        // shortcut (ResumeFromAccessToken) would just silently sign the user back in with the
        // same token this logout is trying to end.
        if (GameManager.HasInstance) GameManager.Instance.ClearSavedSession();
        OnLogoutRequested?.Invoke();
    }

    /// <summary>AudioListener.volume still mutes immediately/globally — SoundManager.IsSoundOn
    /// alone doesn't yet gate BGM (only future PlaySFX calls), so this keeps both in sync until
    /// that gap is closed.</summary>
    private void HandleSoundToggled(bool isOn)
    {
        AudioListener.volume = isOn ? 1f : 0f;
        if (SoundManager.HasInstance) SoundManager.Instance.SetSoundOn(isOn);
    }

    private void HandleLanguageChanged(int index)
    {
        if (_availableLocales == null || index < 0 || index >= _availableLocales.Count) return;
        if (!LanguageManager.HasInstance) return;

        LanguageManager.Instance.SetLocale(_availableLocales[index]);
    }
}

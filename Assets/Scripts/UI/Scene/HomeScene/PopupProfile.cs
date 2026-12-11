using System;
using System.Linq;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// "Player Profile" popup — matches the wireframe's Popup · VIP card (member/business
/// card style: avatar + name, stats row of Plays/Vol/Points (Points is a static "Coming
/// soon" placeholder — no server data backs it yet), Save/Share actions),
/// opened by tapping the avatar in HomeProfileUI's top bar (own profile, via RefreshAndShow)
/// or a leaderboard/live-wins row (another player's profile, via ShowOther). Show renders
/// straight from GameManager.UserProfile or a passed-in UserProfile without fetching;
/// RefreshAndShow and ShowOther both fetch first — GET /users/me and GET /users/{userId}
/// respectively — before rendering.
///
/// Save/Share (wireframe: client-side PNG capture of the card) would grab a screenshot of
/// <see cref="_captureRoot"/> (the "Card" panel, minus the Save/Share row itself) via
/// NativeGallery/NativeShare (github.com/yasirkula) — SaveImageToGallery for Save, a native share
/// sheet with the image attached for Share. Commented out below (HandleSaveClicked/
/// HandleShareClicked/SaveCardAsync/ShareCardAsync/CaptureCardAsync/CropScreenToRect, plus the
/// _saveButton/_shareButton listener wiring) — the app doesn't use this feature right now.
/// </summary>
public class PopupProfile : MonoBehaviour
{
    /// <summary>Fires after a successful username or avatar update (own profile only — see
    /// SaveNameAsync/ChangeAvatarAsync) with the just-updated GameManager.Instance.UserProfile,
    /// so other always-on displays of it (e.g. HomeProfileUI's top bar) can refresh without
    /// polling or waiting for their own next OnEnable/re-fetch.</summary>
    public event Action<UserProfile> OnProfileUpdated;

    [SerializeField] private GameObject _root;
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _closeButton;
    // Wired to Save/Share below, currently commented out — the app doesn't use this feature
    // right now. Left assigned rather than removed so the prefab's serialized references aren't
    // silently orphaned.
    [SerializeField] private Button _saveButton;
    [SerializeField] private Button _shareButton;
    [SerializeField] private Image _avatarImg;
    [SerializeField] private TextMeshProUGUI _nameText;
    [SerializeField] private TextMeshProUGUI _playText;
    [SerializeField] private TextMeshProUGUI _volText;
    [SerializeField] private TextMeshProUGUI _pointText;
    [SerializeField] private GameObject _bgMine;
    [SerializeField] private GameObject _bgOther;
    [SerializeField] private GameObject _groupMine;
    [SerializeField] private GameObject _groupOther;
    [SerializeField] private TextMeshProUGUI _cardAmount;
    [SerializeField] private TextMeshProUGUI _cashAmount;

    [SerializeField] private TMP_InputField _myNameText;
    [SerializeField] private TextMeshProUGUI _myWalletAddressText;
    [SerializeField] private GameObject _selectedMyName;
    [SerializeField] private Button _editNameBtn;
    [SerializeField] private Button _saveNameBtn;
    [SerializeField] private Button _copyAddressBtn;
    [SerializeField] private Button _changeAvaBtn;

    /// <summary>The profile Show() last rendered — lets the edit-name/copy-address handlers
    /// (mine-only) read/mutate WalletAddress/Username without re-fetching.</summary>
    private UserProfile _currentProfile;

    /// <summary>True between HandleEditNameClicked and ExitNameEditMode — gates the
    /// PointerClick re-focus wired up in OnEnable (see _nameFieldClickTrigger) so a stray
    /// click on the field/highlight while not editing doesn't activate the input.</summary>
    private bool _isEditingName;

    /// <summary>_captureRoot's anchoredPosition captured the moment editing starts (see
    /// HandleEditNameClicked) — Update()'s keyboard-avoidance below shifts the card up from
    /// this resting position rather than an accumulating one, and ExitNameEditMode restores it.</summary>
    private Vector2 _cardRestingAnchoredPosition;
    private bool _cardRestingPositionCaptured;

    /// <summary>Extra clearance kept between the on-screen keyboard's top edge and NameField's
    /// bottom edge, in the Card panel's own canvas units.</summary>
    private const float KeyboardAvoidMargin = 20f;

    /// <summary>Shared keyboard-height/grace-period/SmoothDamp logic — see ChatPopup.cs, the
    /// first place this was solved, and KeyboardAvoidTracker's own doc comment for why this
    /// isn't reimplemented here from scratch.</summary>
    private KeyboardAvoidTracker _keyboardAvoidTracker;

    /// <summary>_captureRoot's Canvas ancestor — cached once (it can't change at runtime) instead
    /// of GetComponentInParent'd on every Update() frame while editing.</summary>
    private Canvas _rootCanvas;

    /// <summary>Reused across every GetKeyboardOverlapInCanvasUnits call — GetWorldCorners only
    /// overwrites the array's contents, so there's no need to allocate a fresh one per frame.</summary>
    private readonly Vector3[] _cornersScratch = new Vector3[4];

    [Tooltip("The \"Card\" panel to screenshot for Save/Share — everything but the Scrim, " +
             "i.e. background art + avatar/name/stats, so the exported image doesn't include " +
             "the Save/Share row itself (that row is hidden during capture regardless).")]
    [SerializeField]
    private RectTransform _captureRoot;

    private void Awake()
    {
        _keyboardAvoidTracker = new KeyboardAvoidTracker();
        if (_captureRoot != null) _rootCanvas = _captureRoot.GetComponentInParent<Canvas>();
    }

    private void OnEnable()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_closeButton != null) _closeButton.onClick.AddListener(Hide);
        // Save/Share disabled — see the class doc comment / HandleSaveClicked's own comment.
        // if (_saveButton != null) _saveButton.onClick.AddListener(HandleSaveClicked);
        // if (_shareButton != null) _shareButton.onClick.AddListener(HandleShareClicked);
        if (_editNameBtn != null) _editNameBtn.onClick.AddListener(HandleEditNameClicked);
        if (_saveNameBtn != null) _saveNameBtn.onClick.AddListener(HandleSaveNameClicked);
        if (_copyAddressBtn != null) _copyAddressBtn.onClick.AddListener(HandleCopyAddressClicked);
        if (_changeAvaBtn != null) _changeAvaBtn.onClick.AddListener(HandleChangeAvatarClicked);

        // Default is true, which reverts .text to whatever it was when editing started as soon
        // as the mobile keyboard reports Status.Canceled (e.g. dismissed by tapping away/back
        // button, as opposed to Done) — we want cancel and Done to both just leave the typed
        // text in place (committing to the server only happens via the explicit Save button).
        if (_myNameText != null) _myNameText.restoreOriginalTextOnEscape = false;

        // The Highlight overlay (_selectedMyName) has Raycast Target on and sits above
        // NameField while editing, so a click that lands on it never reaches the
        // TMP_InputField's own click-to-activate handling — wire both up to force
        // re-focus instead of touching the prefab's raycast settings.
        AddNameFieldClickTrigger(_myNameText != null ? _myNameText.gameObject : null);
        AddNameFieldClickTrigger(_selectedMyName);
    }

    private void OnDisable()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_closeButton != null) _closeButton.onClick.RemoveListener(Hide);
        // if (_saveButton != null) _saveButton.onClick.RemoveListener(HandleSaveClicked);
        // if (_shareButton != null) _shareButton.onClick.RemoveListener(HandleShareClicked);
        if (_editNameBtn != null) _editNameBtn.onClick.RemoveListener(HandleEditNameClicked);
        if (_saveNameBtn != null) _saveNameBtn.onClick.RemoveListener(HandleSaveNameClicked);
        if (_copyAddressBtn != null) _copyAddressBtn.onClick.RemoveListener(HandleCopyAddressClicked);
        if (_changeAvaBtn != null) _changeAvaBtn.onClick.RemoveListener(HandleChangeAvatarClicked);

        RemoveNameFieldClickTrigger(_myNameText != null ? _myNameText.gameObject : null);
        RemoveNameFieldClickTrigger(_selectedMyName);
    }

    private void AddNameFieldClickTrigger(GameObject target)
    {
        if (target == null) return;

        var trigger = target.GetComponent<EventTrigger>();
        if (trigger == null) trigger = target.AddComponent<EventTrigger>();

        var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
        entry.callback.AddListener(_ => HandleNameFieldClicked());
        trigger.triggers.Add(entry);
    }

    private void RemoveNameFieldClickTrigger(GameObject target)
    {
        if (target == null) return;

        var trigger = target.GetComponent<EventTrigger>();
        trigger?.triggers.RemoveAll(e => e.eventID == EventTriggerType.PointerClick);
    }

    /// <summary>Re-focuses the name input while editing — see the OnEnable wiring comment
    /// for why a plain click doesn't already do this via TMP_InputField's own handling.</summary>
    private void HandleNameFieldClicked()
    {
        if (!_isEditingName || _myNameText == null) return;

        _myNameText.Select();
        _myNameText.ActivateInputField();
    }

    public void Show(UserProfile userProfile = null, bool isMine = true)
    {
        if (_root != null) _root.SetActive(true);

        var profile = userProfile ?? GameManager.Instance.UserProfile;
        _currentProfile = profile;
        if (_nameText != null) _nameText.text = profile?.ShortWalletAddress ?? "";

        var stats = profile?.Stats;
        if (_playText != null) _playText.text = $"{stats?.Plays ?? 0}";
        if (_volText != null) _volText.text = $"${NumberFormat.Shorten(stats?.Vol ?? "0")}";
        if (_pointText != null) _pointText.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "COMING_SOON", "Coming soon");
        AvatarLoader.Apply(_avatarImg, profile?.Avatar, this);

        if (_bgMine != null) _bgMine.SetActive(isMine);
        if (_bgOther != null) _bgOther.SetActive(!isMine);
        if (_groupMine != null) _groupMine.SetActive(isMine);
        if (_groupOther != null) _groupOther.SetActive(!isMine);
        if (_changeAvaBtn != null) _changeAvaBtn.gameObject.SetActive(isMine);

        if (_cardAmount != null) _cardAmount.text = $"{stats?.Bag?.CardCount ?? 0}";
        if (_cashAmount != null) _cashAmount.text = stats?.Bag?.TotalFmv ?? "0";

        if (isMine)
        {
            SetNameFieldText(profile?.ShortWalletAddress ?? "");
            if (_myWalletAddressText != null) _myWalletAddressText.text = profile?.WalletAddress ?? "";
        }

        ExitNameEditMode();
    }

    public void Hide()
    {
        if (_root != null) _root.SetActive(false);
    }

    /// <summary>Invalidates GameManager's cached profile and re-fetches GET /users/me before rendering via Show — used for the "own profile" avatar-tap flow in HomeProfileUI, so the popup reflects this tap's latest stats rather than this session's first-login snapshot.</summary>
    public async UniTaskVoid RefreshAndShow()
    {
        if (UIManager.HasInstance) UIManager.Instance.ShowLoadingLogo();

        ProfileFetchOutcome outcome;
        try
        {
            if (!GameManager.HasInstance) return;
            GameManager.Instance.InvalidateProfile();
            outcome = await GameManager.Instance.FetchAndCacheProfile();
        }
        catch (Exception e)
        {
            GameLog.LogError($"[PopupProfile] RefreshAndShow failed: {e.Message}");
            if (UIManager.HasInstance)
                UIManager.Instance.ShowPopupConfirm(
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED", "Failed to load profile."),
                    confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                    title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED_TITLE", "Profile Error"));
            return;
        }
        finally
        {
            if (UIManager.HasInstance) UIManager.Instance.HideLoading();
        }

        if (outcome != ProfileFetchOutcome.Success)
        {
            GameLog.LogError($"[PopupProfile] RefreshAndShow failed: {outcome}");
            if (UIManager.HasInstance)
                UIManager.Instance.ShowPopupConfirm(
                    LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED", "Failed to load profile."),
                    confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                    title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED_TITLE", "Profile Error"));
            return;
        }

        Show();
    }

    /// <summary>Fetches GET /users/{userId} and renders it via Show — used for the "view another player's profile" flow from a leaderboard/live-wins row tap.</summary>
    public async UniTaskVoid ShowOther(string userId)
    {
        UIManager.Instance.ShowLoadingLogo();

        UserProfileResponse response;
        try
        {
            response = await RestService.GetProfileOther(
                NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), userId);
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupProfile] ShowOther({userId}) failed: {e.Message}");
            UIManager.Instance.ShowPopupConfirm(
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED", "Failed to load profile."),
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "PROFILE_LOAD_FAILED_TITLE", "Profile Error"));
            return;
        }

        UIManager.Instance.HideLoading();

        Show(new UserProfile
        {
            Id = response.Id,
            WalletAddress = response.WalletAddress,
            Username = response.Username,
            Avatar = response.Avatar,
            DisplayName = response.DisplayName,
            Stats = response.Stats,
        }, response.Id == GameManager.Instance.UserProfile?.Id);
    }

    // Save/Share disabled — the app doesn't use this feature right now. See SaveCardAsync/
    // ShareCardAsync/CaptureCardAsync/CropScreenToRect further down for the rest.
    // private void HandleSaveClicked()
    // {
    //     SaveCardAsync().Forget();
    // }
    //
    // private void HandleShareClicked()
    // {
    //     ShareCardAsync().Forget();
    // }

    private void HandleEditNameClicked()
    {
        _isEditingName = true;

        if (_captureRoot != null)
        {
            _cardRestingAnchoredPosition = _captureRoot.anchoredPosition;
            _cardRestingPositionCaptured = true;
        }

        if (_myNameText != null)
        {
            _myNameText.interactable = true;
            _myNameText.Select();
            _myNameText.ActivateInputField();
        }

        if (_selectedMyName != null) _selectedMyName.SetActive(true);
        if (_editNameBtn != null) _editNameBtn.gameObject.SetActive(false);
        if (_saveNameBtn != null) _saveNameBtn.gameObject.SetActive(true);
    }

    /// <summary>While editing, keeps NameField clear of the on-screen mobile keyboard by
    /// pushing the whole Card panel up — KeyboardAvoidTracker's height read only updates once
    /// the keyboard is actually visible (and animates in over a few frames), so this has to poll
    /// every frame rather than react once off HandleEditNameClicked.</summary>
    private void Update()
    {
        if (!_isEditingName || _captureRoot == null || _myNameText == null || !_cardRestingPositionCaptured) return;

        var overlap = GetKeyboardOverlapInCanvasUnits();
        var target = _cardRestingAnchoredPosition + new Vector2(0f, overlap);
        _captureRoot.anchoredPosition = GameManager.HasInstance
            ? _keyboardAvoidTracker.SmoothTo(_captureRoot.anchoredPosition, target, GameManager.Instance.KeyboardAvoidSmoothTime)
            : target;
    }

    /// <summary>How far (in _captureRoot's own canvas units) the on-screen keyboard currently
    /// overlaps _myNameText's bottom edge — 0 if the keyboard isn't showing or doesn't reach the
    /// field. Derived from KeyboardAvoidTracker's height alone (no raw TouchScreenKeyboard.area
    /// position read here) since on-screen keyboards are always docked to the bottom of the
    /// screen — "how tall the keyboard is" and "how much of the screen's bottom edge it covers"
    /// are the same number, so the field is covered exactly when its own screen-space bottom
    /// edge sits below that height.</summary>
    private float GetKeyboardOverlapInCanvasUnits()
    {
        if (_rootCanvas == null) return 0f;

        var scale = _rootCanvas.scaleFactor > 0f ? _rootCanvas.scaleFactor : 1f;
        float keyboardHeightCanvasUnits = _keyboardAvoidTracker.GetKeyboardHeightInCanvasUnits(scale);
        if (keyboardHeightCanvasUnits <= 0f) return 0f;

        var camera = _rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _rootCanvas.worldCamera;
        ((RectTransform)_myNameText.transform).GetWorldCorners(_cornersScratch);
        float fieldBottomScreenY = RectTransformUtility.WorldToScreenPoint(camera, _cornersScratch[0]).y;

        float overlapScreenPixels = keyboardHeightCanvasUnits * scale - fieldBottomScreenY + KeyboardAvoidMargin;
        return overlapScreenPixels > 0f ? overlapScreenPixels / scale : 0f;
    }

    private void HandleSaveNameClicked()
    {
        SaveNameAsync().Forget();
    }

    /// <summary>PATCH /users/me { username } (multipart, no avatar section — see
    /// RestService.UpdateProfile) — partial update, so a failure (including a server-side
    /// rejection of an invalid/too-long name) is reported generically rather than guessing
    /// the server's validation rules client-side.</summary>
    private async UniTaskVoid SaveNameAsync()
    {
        var newName = _myNameText != null ? _myNameText.text?.Trim() ?? "" : "";
        var previousName = _currentProfile?.ShortWalletAddress ?? "";

        if (string.IsNullOrEmpty(newName))
        {
            SetNameFieldText(previousName);
            ExitNameEditMode();
            if (UIManager.HasInstance)
                UIManager.Instance.ShowToast(GetMessage("PROFILE_NAME_UPDATE_FAILED",
                    "Can't update your display name. Please try again."), ToastMessage.ToastType.Error);
            return;
        }

        UIManager.Instance.ShowLoading();

        UserProfileResponse response;
        try
        {
            response = await RestService.UpdateProfile(
                NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(), username: newName);
        }
        catch (ApiException e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupProfile] UpdateProfile(username={newName}) failed: {e.Message}");
            SetNameFieldText(previousName);
            ExitNameEditMode();
            UIManager.Instance.ShowToast(ExtractServerErrorMessage(e) ?? GetMessage("PROFILE_NAME_UPDATE_FAILED",
                "Can't update your display name. Please try again."), ToastMessage.ToastType.Error);
            return;
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupProfile] UpdateProfile(username={newName}) failed: {e.Message}");
            SetNameFieldText(previousName);
            ExitNameEditMode();
            UIManager.Instance.ShowToast(GetMessage("PROFILE_NAME_UPDATE_FAILED",
                "Can't update your display name. Please try again."), ToastMessage.ToastType.Error);
            return;
        }

        UIManager.Instance.HideLoading();

        if (_currentProfile != null) _currentProfile.Username = response.Username;
        // The name-edit UI only ever shows for "my profile" (GroupMine), but _currentProfile
        // isn't always literally GameManager.Instance.UserProfile — ShowOther builds its own
        // UserProfile copy even when the viewed user turns out to be yourself (e.g. tapping your
        // own leaderboard row). Update the actual cached singleton explicitly so it can't drift
        // out of sync with what's shown here.
        if (GameManager.HasInstance && GameManager.Instance.UserProfile != null)
            GameManager.Instance.UserProfile.Username = response.Username;
        var updatedName = _currentProfile?.ShortWalletAddress ?? response.Username ?? newName;
        if (_nameText != null) _nameText.text = updatedName;
        SetNameFieldText(updatedName);
        ExitNameEditMode();
        UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "NAME_UPDATE_SUCCESS", "Update display name success."), ToastMessage.ToastType.Success);

        if (GameManager.HasInstance) OnProfileUpdated?.Invoke(GameManager.Instance.UserProfile);
    }

    /// <summary>Resolves a Message_Strings entry's copy via LanguageManager, falling back to
    /// <paramref name="fallback"/> when the key isn't available — same pattern as
    /// LoginSceneUI.HandleLoginError.</summary>
    private static string GetMessage(string messageId, string fallback)
    {
        return LanguageManager.Localized(LanguageManager.StringTableId.Message, messageId, fallback);
    }

    /// <summary>Best-effort read of the server's own message out of a PATCH /users/me error body
    /// (NestJS-style <c>{"message": "..."}</c>, <c>{"message": ["...", ...]}</c> for validation
    /// errors, or the Zod-style <c>{"message": "Validation failed", "errors": [{"message": "..."}]}</c>
    /// shape — the per-field messages under <c>errors</c> are the ones worth surfacing, since the
    /// top-level "message" there is just the generic "Validation failed") — null if the body isn't
    /// JSON or carries no usable message, so callers fall back to the generic Failed-Message-Pool
    /// copy instead. Only used for the "true" server-side rejection case (ApiException, a real
    /// non-2xx response) — a plain Exception (network drop, timeout) has no server message to show,
    /// so those callers keep the generic toast unconditionally.</summary>
    private static string ExtractServerErrorMessage(ApiException e)
    {
        if (string.IsNullOrEmpty(e.ResponseBody)) return null;

        try
        {
            var root = JToken.Parse(e.ResponseBody);

            if (root["errors"] is JArray errors)
            {
                var joined = string.Join(" ", errors
                    .Select(err => err["message"]?.Value<string>())
                    .Where(s => !string.IsNullOrEmpty(s)));
                if (!string.IsNullOrEmpty(joined)) return joined;
            }

            var message = root["message"];
            if (message == null) return null;

            if (message.Type == JTokenType.Array)
            {
                var joined = string.Join(" ", message.Values<string>().Where(s => !string.IsNullOrEmpty(s)));
                return string.IsNullOrEmpty(joined) ? null : joined;
            }

            var text = message.Value<string>();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void HandleCopyAddressClicked()
    {
        if (_currentProfile == null || string.IsNullOrEmpty(_currentProfile.WalletAddress)) return;

        ClipboardHelper.CopyToClipboard(_currentProfile.WalletAddress);
        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Common, "COPIED_TO_CLIPBOARD", "Copied to clipboard."), ToastMessage.ToastType.Notice);
    }

    private void HandleChangeAvatarClicked()
    {
        ChangeAvatarAsync().Forget();
    }

    /// <summary>Picks an image (device photo library via yasirkula/UnityNativeGallery, or the
    /// browser's own file picker on WebGL — see PickAvatarSourceTextureAsync), lets the user crop
    /// it to a square (yasirkula/UnityImageCropper — package fully self-contained, see
    /// Packages/manifest.json; pure Unity UI with no native-mobile dependency, so it needs no
    /// WebGL-specific handling of its own), then PATCHes the cropped PNG to /users/me's avatar
    /// (multipart, no username section — see RestService.UpdateProfile). A null source texture
    /// covers every early-out (permission denied, picker busy, user cancelled, or a genuine
    /// failure already toasted by PickAvatarSourceTextureAsync) with nothing further to do — same
    /// for a null croppedTexture (user backed out of the crop screen instead of confirming).</summary>
    private async UniTaskVoid ChangeAvatarAsync()
    {
        var sourceTexture = await PickAvatarSourceTextureAsync();
        if (sourceTexture == null) return;

        var croppedTexture = await CropToSquareAsync(sourceTexture);
        Destroy(sourceTexture);
        if (croppedTexture == null) return;

        var avatarBytes = croppedTexture.EncodeToPNG();
        Destroy(croppedTexture);

        UIManager.Instance.ShowLoading();

        UserProfileResponse response;
        try
        {
            response = await RestService.UpdateProfile(
                NetworkManager.Instance.BaseUrl, GameManager.Instance.GetAccessToken(),
                avatarBytes: avatarBytes, avatarFileName: "avatar.png");
        }
        catch (ApiException e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupProfile] UpdateProfile(avatar) failed: {e.Message}");
            UIManager.Instance.ShowToast(ExtractServerErrorMessage(e) ?? GetMessage("PROFILE_AVATAR_FAILED",
                "Couldn't update your avatar. Please try again."), ToastMessage.ToastType.Error);
            return;
        }
        catch (Exception e)
        {
            UIManager.Instance.HideLoading();
            GameLog.LogError($"[PopupProfile] UpdateProfile(avatar) failed: {e.Message}");
            UIManager.Instance.ShowToast(GetMessage("PROFILE_AVATAR_FAILED",
                "Couldn't update your avatar. Please try again."), ToastMessage.ToastType.Error);
            return;
        }

        UIManager.Instance.HideLoading();

        if (_currentProfile != null) _currentProfile.Avatar = response.Avatar;
        if (GameManager.HasInstance && GameManager.Instance.UserProfile != null)
            GameManager.Instance.UserProfile.Avatar = response.Avatar;

        AvatarLoader.Apply(_avatarImg, response.Avatar, this);
        UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.HomeScene, "AVATAR_UPDATE_SUCCESS", "Avatar updated!"), ToastMessage.ToastType.Success);

        if (GameManager.HasInstance) OnProfileUpdated?.Invoke(GameManager.Instance.UserProfile);
    }

    /// <summary>Picks an avatar source image and decodes it to a Texture2D, or returns null on
    /// cancel (silent) or on a genuine decode/load failure (toasted here, since ChangeAvatarAsync
    /// can't tell the two apart from a bare null and shouldn't need to). WebGL has no local file
    /// path a picked file lives at — browsers don't expose one — so ImagePickerWebGL hands back
    /// raw bytes to decode directly instead of a path for NativeGallery.LoadImageAtPath to read.</summary>
    private static async UniTask<Texture2D> PickAvatarSourceTextureAsync()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        var bytes = await ImagePickerWebGL.PickImageAsync();
        if (bytes == null) return null; // cancelled

        var texture = new Texture2D(2, 2);
        if (texture.LoadImage(bytes)) return texture;

        Destroy(texture);
        GameLog.LogError("[PopupProfile] Texture2D.LoadImage failed on the picked file's bytes.");
#else
        var path = await PickImageFromGalleryAsync();
        if (string.IsNullOrEmpty(path)) return null; // cancelled/denied/picker busy

        try
        {
            var texture = NativeGallery.LoadImageAtPath(path, maxSize: 2048);
            if (texture != null) return texture;
        }
        catch (Exception e)
        {
            GameLog.LogError($"[PopupProfile] Loading picked image at {path} failed: {e.Message}");
        }
#endif

        if (UIManager.HasInstance)
            UIManager.Instance.ShowToast(GetMessage("PROFILE_AVATAR_FAILED",
                "Couldn't update your avatar. Please try again."), ToastMessage.ToastType.Error);
        return null;
    }

    /// <summary>Wraps NativeGallery.GetImageFromGallery's callback in a UniTask — resolves with
    /// the picked image's local path, or null on cancel/denied-permission/picker-busy (see
    /// GetImageFromGallery's own early-outs, all of which invoke the callback with null). Not used
    /// on WebGL — see PickAvatarSourceTextureAsync.</summary>
    private static UniTask<string> PickImageFromGalleryAsync()
    {
        var tcs = new UniTaskCompletionSource<string>();
        NativeGallery.GetImageFromGallery(path => tcs.TrySetResult(path));
        return tcs.Task;
    }

    /// <summary>Wraps ImageCropper.Instance.Show's callback in a UniTask, locked to a 1:1
    /// selection (selectionMinAspectRatio == selectionMaxAspectRatio == 1) — resolves with the
    /// cropped Texture2D, or null if the user backed out instead of confirming. Output must stay
    /// readable (markTextureNonReadable = false, unlike the package's own default) since
    /// EncodeToPNG back in ChangeAvatarAsync requires it.</summary>
    private static UniTask<Texture2D> CropToSquareAsync(Texture image)
    {
        var tcs = new UniTaskCompletionSource<Texture2D>();
        var settings = new ImageCropper.Settings
        {
            selectionMinAspectRatio = 1f,
            selectionMaxAspectRatio = 1f,
            markTextureNonReadable = false,
        };

        ImageCropper.Instance.Show(image, (result, originalImage, croppedImage) =>
            tcs.TrySetResult(result ? croppedImage : null), settings);

        return tcs.Task;
    }

    /// <summary>Sets the name field's text and resets its scroll/caret to the start.
    /// TMP_InputField doesn't reset its internal scroll offset when .text is set in code, so
    /// after typing a name long enough to overflow the field, reverting or committing a new
    /// value would otherwise still show the tail end of the old scroll position instead of the
    /// start of the new text. MoveTextStart/ForceLabelUpdate reset the logical caret/selection,
    /// but the actual horizontal scroll is implemented by shifting the inner Text child's own
    /// RectTransform (textComponent.rectTransform.anchoredPosition.x) — that offset is only
    /// recalculated while the field is focused, so it has to be reset directly here for the
    /// (unfocused) view-mode case.</summary>
    private void SetNameFieldText(string value)
    {
        if (_myNameText == null) return;

        _myNameText.text = value;
        _myNameText.MoveTextStart(false);
        _myNameText.ForceLabelUpdate();

        if (_myNameText.textComponent != null)
        {
            var textRect = _myNameText.textComponent.rectTransform;
            var pos = textRect.anchoredPosition;
            pos.x = 0f;
            textRect.anchoredPosition = pos;
        }
    }

    /// <summary>Resets the Display name row to its default (non-editing) look — called both
    /// after a Save (success or failure) and every time Show() opens the popup, so reopening
    /// after an abandoned edit (closed without saving) doesn't leave stale edit-mode UI.</summary>
    private void ExitNameEditMode()
    {
        _isEditingName = false;

        if (_cardRestingPositionCaptured && _captureRoot != null)
            _captureRoot.anchoredPosition = _cardRestingAnchoredPosition;
        _cardRestingPositionCaptured = false;
        _keyboardAvoidTracker?.Reset();

        if (_myNameText != null) _myNameText.interactable = false;
        if (_selectedMyName != null) _selectedMyName.SetActive(false);
        if (_editNameBtn != null) _editNameBtn.gameObject.SetActive(true);
        if (_saveNameBtn != null) _saveNameBtn.gameObject.SetActive(false);
    }

    // Save/Share disabled — the app doesn't use this feature right now (see the class doc comment).
    // Kept commented out rather than deleted since CaptureCardAsync/CropScreenToRect are a
    // reasonably complete "export the card panel as a PNG" implementation that'd need redoing if
    // this comes back later.
    /*
    private async UniTaskVoid SaveCardAsync()
    {
        var texture = await CaptureCardAsync();
        if (texture == null) return;

        var bytes = texture.EncodeToPNG();
        Destroy(texture);

        NativeGallery.SaveImageToGallery(bytes, "The Collector", $"profile-{DateTime.UtcNow:yyyyMMddHHmmss}.png",
            (success, path) =>
            {
                if (success)
                    UIManager.Instance.ShowPopupConfirm(GetMessage("IMAGE_SAVED", "Saved to your gallery."),
                        confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                        title: GetMessage("IMAGE_SAVED_TITLE", "Saved"));
                else
                {
                    GameLog.LogError("[PopupProfile] SaveImageToGallery failed.");
                    UIManager.Instance.ShowPopupConfirm(
                        LanguageManager.Localized(LanguageManager.StringTableId.Message, "IMAGE_SAVE_FAILED", "Failed to save image."),
                        confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                        title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "IMAGE_SAVE_FAILED_TITLE", "Save Error"));
                }
            });
    }

    private async UniTaskVoid ShareCardAsync()
    {
        var texture = await CaptureCardAsync();
        if (texture == null) return;

        new NativeShare().AddFile(texture).SetSubject(LanguageManager.Localized(LanguageManager.StringTableId.HomeScene,
            "PROFILE_SHARE_SUBJECT", "My Collector Profile")).Share();
        Destroy(texture);
    }

    /// <summary>Screenshots <see cref="_captureRoot"/>, hiding the Save/Share (and Other-tag) row for
    /// the duration so the exported image is just the card's background/avatar/name/stats.</summary>
    private async UniTask<Texture2D> CaptureCardAsync()
    {
        if (_captureRoot == null)
        {
            GameLog.LogError("[PopupProfile] _captureRoot not assigned — cannot export card image.");
            UIManager.Instance.ShowPopupConfirm(
                LanguageManager.Localized(LanguageManager.StringTableId.Message, "IMAGE_EXPORT_FAILED", "Unable to export card image."),
                confirmText: LanguageManager.Localized(LanguageManager.StringTableId.Common, "OK", "OK"),
                title: LanguageManager.Localized(LanguageManager.StringTableId.Message, "IMAGE_EXPORT_FAILED_TITLE", "Error"));
            return null;
        }

        var groupMineWasActive = _groupMine != null && _groupMine.activeSelf;
        var groupOtherWasActive = _groupOther != null && _groupOther.activeSelf;
        if (_groupMine != null) _groupMine.SetActive(false);
        if (_groupOther != null) _groupOther.SetActive(false);

        await UniTask.WaitForEndOfFrame(this);

        Texture2D result;
        try
        {
            result = CropScreenToRect(_captureRoot);
        }
        finally
        {
            if (_groupMine != null) _groupMine.SetActive(groupMineWasActive);
            if (_groupOther != null) _groupOther.SetActive(groupOtherWasActive);
        }

        return result;
    }

    private static Texture2D CropScreenToRect(RectTransform rect)
    {
        var canvas = rect.GetComponentInParent<Canvas>();
        var camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;

        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        var bottomLeft = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
        var topRight = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);

        int x = Mathf.Clamp(Mathf.RoundToInt(bottomLeft.x), 0, Screen.width);
        int y = Mathf.Clamp(Mathf.RoundToInt(bottomLeft.y), 0, Screen.height);
        int width = Mathf.Clamp(Mathf.RoundToInt(topRight.x) - x, 1, Screen.width - x);
        int height = Mathf.Clamp(Mathf.RoundToInt(topRight.y) - y, 1, Screen.height - y);

        var screen = ScreenCapture.CaptureScreenshotAsTexture();
        var pixels = screen.GetPixels(x, y, width, height);
        Destroy(screen);

        var cropped = new Texture2D(width, height, TextureFormat.RGBA32, false);
        cropped.SetPixels(pixels);
        cropped.Apply();
        return cropped;
    }
    */
}
using System;
using System.Collections.Generic;
using AGame.Core;
using Solana.Unity.SDK;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>The wallet picker as a BOTTOM SHEET: dim, a panel on the bottom edge, and a row of the
/// wallets' REAL launcher icons. Built in code because this step sits ahead of the Figma design —
/// see PATCHES.md, "P14", for why ours and not the system's, and how to replace it with a prefab.</summary>
public class LoginWalletSheetView : MonoBehaviour, IWalletPickSheet
{
    // Canvas units at the project's 1200x2670 reference resolution, read off the design reference
    // screenshot of the old ACTION_CHOOSER sheet: icon pitch 240, icon 140, panel ~470 tall.
    private const float PanelHeight = 470f;
    private const float PanelCornerRadius = 40f;
    private const float HandleWidth = 200f;
    private const float HandleHeight = 10f;
    private const float IconSize = 140f;
    private const float ItemWidth = 183f;
    private const float ItemSpacing = 50f;
    private const float SidePadding = 48f;
    private const float LabelFontSize = 30f;

    private static readonly Color DimColor = new(0f, 0f, 0f, 0.55f);
    private static readonly Color PanelColor = new(0.13f, 0.14f, 0.16f, 0.98f);
    private static readonly Color HandleColor = new(1f, 1f, 1f, 0.35f);
    private static readonly Color PlaceholderColor = new(0.35f, 0.37f, 0.42f, 1f);

    private LoginScene _loginScene;
    private GameObject _root;

    // Every texture/sprite this view generated, destroyed with the sheet: the wallet list is
    // rescanned per attempt, so nothing here is worth caching across shows.
    private readonly List<UnityEngine.Object> _generated = new();

    /// <summary>Called by LoginSceneUI right after AddComponent — not in OnEnable, which
    /// AddComponent runs synchronously, before a LoginScene could have been supplied.</summary>
    public void Bind(LoginScene loginScene)
    {
        if (loginScene == null)
        {
            GameLog.LogError("[WalletSheet] Bound to a null LoginScene — the sheet is disabled and " +
                             "the wallet pick will use the system picker.");
            return;
        }

        _loginScene = loginScene;
        _loginScene.RegisterWalletPickSheet(this);
    }

    private void OnDestroy() => Hide();

    // ---------------- IWalletPickSheet ----------------

    public bool TryShow(IReadOnlyList<InstalledWallet> wallets)
    {
        Hide();

        if (_loginScene == null || wallets == null || wallets.Count == 0)
        {
            GameLog.LogWarning($"{WalletLog.Pick} the sheet has nothing to show " +
                               $"(bound={_loginScene != null}, wallets={wallets?.Count ?? 0}).");
            return false;
        }

        try
        {
            BuildSheet(wallets);
            return true;
        }
        catch (Exception e)
        {
            // The sheet is decoration around a decision; the decision must survive it failing.
            GameLog.LogWarning($"{WalletLog.Pick} the bottom sheet could not be built: {e.Message}");
            Hide();
            return false;
        }
    }

    public void Hide()
    {
        if (_root != null)
        {
            Destroy(_root);
            _root = null;
        }

        for (var i = 0; i < _generated.Count; i++)
        {
            if (_generated[i] != null)
                Destroy(_generated[i]);
        }
        _generated.Clear();
    }

    // Back is a key event, not a wait: nothing here polls for the answer, which arrives through
    // ChooseWallet/CancelWalletPick. Keyboard.current is null on a device with no key events.
    private void Update()
    {
        if (_root == null) return;

        var escape = Keyboard.current?.escapeKey;
        if (escape != null && escape.wasPressedThisFrame)
            Cancel("Back");
    }

    // ---------------- runtime UI assembly ----------------

    private void BuildSheet(IReadOnlyList<InstalledWallet> wallets)
    {
        var canvas = GetComponentInParent<Canvas>();
        if (canvas == null)
            throw new InvalidOperationException("no Canvas above LoginSceneUI");

        _root = NewRect("WalletSheet", canvas.transform, stretch: true);
        _root.transform.SetAsLastSibling(); // above whatever the login screen already drew

        BuildDim(_root.transform);
        var panel = BuildPanel(_root.transform);
        BuildHandle(panel.transform);
        BuildRow(panel.transform, wallets);
    }

    // Eats every tap that misses the panel, so the button underneath cannot be reached and
    // "tap outside to dismiss" costs no extra hit-test logic.
    private void BuildDim(Transform parent)
    {
        var dim = NewRect("Dim", parent, stretch: true);
        var image = dim.AddComponent<Image>();
        image.color = DimColor;

        var button = dim.AddComponent<Button>();
        button.targetGraphic = image;
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(() => Cancel("tapped outside"));
    }

    private GameObject BuildPanel(Transform parent)
    {
        var panel = NewRect("Panel", parent, stretch: false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = new Vector2(0f, PanelHeight);

        var image = panel.AddComponent<Image>();
        image.sprite = Track(RoundedRectSprite.Create(PanelCornerRadius, PanelColor,
            RoundedCorners.TopOnly));
        image.type = Image.Type.Sliced; // or the generated corners stretch with the panel
        return panel; // the Image itself absorbs taps, so they never reach the dim behind it
    }

    private void BuildHandle(Transform parent)
    {
        var handle = NewRect("Handle", parent, stretch: false);
        var rect = (RectTransform)handle.transform;
        rect.anchorMin = new Vector2(0.5f, 1f);
        rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -24f);
        rect.sizeDelta = new Vector2(HandleWidth, HandleHeight);

        var image = handle.AddComponent<Image>();
        image.sprite = Track(RoundedRectSprite.Create(HandleHeight * 0.5f, HandleColor));
        image.type = Image.Type.Sliced;
        image.raycastTarget = false;
    }

    // A ScrollRect even for three wallets: the list is whatever the phone has installed, and a
    // sixth wallet must scroll rather than shrink every icon.
    private void BuildRow(Transform parent, IReadOnlyList<InstalledWallet> wallets)
    {
        var scroll = NewRect("Row", parent, stretch: false);
        var scrollRect = (RectTransform)scroll.transform;
        scrollRect.anchorMin = new Vector2(0f, 0f);
        scrollRect.anchorMax = new Vector2(1f, 1f);
        scrollRect.offsetMin = new Vector2(0f, 110f);
        scrollRect.offsetMax = new Vector2(0f, -80f);

        var view = scroll.AddComponent<ScrollRect>();
        view.horizontal = true;
        view.vertical = false;
        view.movementType = ScrollRect.MovementType.Elastic;
        view.scrollSensitivity = 0f; // touch drag only; a mouse wheel here scrolls nothing

        // Mask, NOT RectMask2D: RectMask2D sets a clip keyword on the shared UI material and
        // makes text elsewhere on the screen flicker on Vulkan.
        var viewport = NewRect("Viewport", scroll.transform, stretch: true);
        var viewportImage = viewport.AddComponent<Image>();
        viewportImage.color = new Color(1f, 1f, 1f, 0.004f); // Mask needs a graphic to clip against
        var mask = viewport.AddComponent<Mask>();
        mask.showMaskGraphic = false;

        var content = NewRect("Content", viewport.transform, stretch: false);
        var contentRect = (RectTransform)content.transform;
        contentRect.anchorMin = new Vector2(0f, 0f);
        contentRect.anchorMax = new Vector2(0f, 1f);
        contentRect.pivot = new Vector2(0f, 0.5f);

        var layout = content.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = ItemSpacing;
        layout.padding = new RectOffset((int)SidePadding, (int)SidePadding, 0, 0);
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        layout.childControlWidth = true;
        layout.childControlHeight = true;

        var fitter = content.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        view.viewport = (RectTransform)viewport.transform;
        view.content = contentRect;

        var withIcon = 0;
        for (var i = 0; i < wallets.Count; i++)
        {
            if (BuildItem(content.transform, wallets[i]))
                withIcon++;
        }

        GameLog.Log($"{WalletLog.Pick} sheet built with {wallets.Count} wallet(s); {withIcon} " +
                    $"real icon(s), {wallets.Count - withIcon} placeholder(s).");
    }

    // True when this wallet drew its real launcher icon; false when it fell back to a placeholder
    // tile — the layout keeps its shape either way, which is why a missing icon is not an error.
    private bool BuildItem(Transform parent, InstalledWallet wallet)
    {
        var package = wallet.Package;
        var name = WalletConnect.DisplayNameFor(package, wallet.Label);

        var item = NewRect($"Wallet_{package}", parent, stretch: false);
        var element = item.AddComponent<LayoutElement>();
        element.preferredWidth = ItemWidth;
        element.minWidth = ItemWidth;

        var hit = item.AddComponent<Image>();
        hit.color = new Color(1f, 1f, 1f, 0f); // invisible, still tappable
        var button = item.AddComponent<Button>();
        button.targetGraphic = hit;
        button.onClick.AddListener(() => Choose(package));

        var column = item.AddComponent<VerticalLayoutGroup>();
        column.spacing = 20f;
        column.childAlignment = TextAnchor.MiddleCenter;
        column.childForceExpandWidth = true;
        column.childForceExpandHeight = false;
        column.childControlHeight = true;
        column.childControlWidth = true;

        var sprite = Track(WalletIcons.Load(package));
        AddIcon(item.transform, sprite, name);
        AddLabel(item.transform, name);
        return sprite != null;
    }

    private void AddIcon(Transform parent, Sprite sprite, string name)
    {
        var go = NewRect("Icon", parent, stretch: false);
        var element = go.AddComponent<LayoutElement>();
        element.preferredWidth = IconSize;
        element.preferredHeight = IconSize;

        var image = go.AddComponent<Image>();
        image.raycastTarget = false;
        image.preserveAspect = true;

        if (sprite != null)
        {
            image.sprite = sprite;
            return;
        }

        // No icon: a rounded tile with the wallet's initial, so the row never has a hole in it.
        image.sprite = Track(RoundedRectSprite.Create(IconSize * 0.22f, PlaceholderColor));
        image.type = Image.Type.Sliced;
        AddInitial(go.transform, name);
    }

    private static void AddInitial(Transform parent, string name)
    {
        var go = NewRect("Initial", parent, stretch: true);
        var label = go.AddComponent<TextMeshProUGUI>();
        label.text = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
        label.fontSize = IconSize * 0.5f;
        label.alignment = TextAlignmentOptions.Center;
        label.color = Color.white;
        label.raycastTarget = false;
    }

    private static void AddLabel(Transform parent, string name)
    {
        // NO LayoutElement height here: a hard-coded box 0.4 units shorter than the font's line
        // height makes Ellipsis cull the whole line — 0 characters, nothing drawn (see P15). The
        // text reports its own preferred height, so Ellipsis only ever trims sideways.
        var go = NewRect("Label", parent, stretch: false);

        var label = go.AddComponent<TextMeshProUGUI>();
        label.text = name;
        label.fontSize = LabelFontSize;
        label.alignment = TextAlignmentOptions.Center;
        label.color = Color.white;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.raycastTarget = false;
    }

    // ---------------- answers ----------------

    private void Choose(string walletPackage)
    {
        GameLog.Log($"{WalletLog.Pick} sheet tapped: {walletPackage}");
        if (_loginScene != null)
            _loginScene.ChooseWallet(walletPackage);
    }

    private void Cancel(string how)
    {
        GameLog.Log($"{WalletLog.Pick} sheet dismissed ({how}) — no wallet was opened.");
        if (_loginScene != null)
            _loginScene.CancelWalletPick();
    }

    // ---------------- plumbing ----------------

    // Sprites AND their textures: a generated texture outlives the Sprite that wraps it, and the
    // list is rebuilt per show, so anything left untracked leaks once per wallet pick.
    private Sprite Track(Sprite sprite)
    {
        if (sprite == null)
            return null;

        _generated.Add(sprite);
        if (sprite.texture != null)
            _generated.Add(sprite.texture);
        return sprite;
    }

    private static GameObject NewRect(string name, Transform parent, bool stretch)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, worldPositionStays: false);
        rect.localScale = Vector3.one;
        if (stretch)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
        return go;
    }
}

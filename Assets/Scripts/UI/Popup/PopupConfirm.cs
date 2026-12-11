using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

public class PopupConfirm : MonoBehaviour
{
    public enum ButtonSpriteColor
    {
        Blue,
        Green,
        Red,
        Orange,
    }

    /// <summary>Normal + Pressed/Disabled sprite pair for an action button (Button's Transition
    /// is SpriteSwap — see PopupConfirm.prefab's Action1/Action2). Pressed is reused for Disabled too,
    /// matching how the prefab's own blue/green button sprites are already wired. Color is how
    /// SetupConfirm callers pick one out of _buttonSpriteSets.</summary>
    [Serializable]
    public struct ButtonSpriteSet
    {
        public ButtonSpriteColor Color;
        public Sprite Normal;
        public Sprite Pressed;
    }

    [Header("UI")] [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _messageText;

    [SerializeField] private Button _actionButton1;
    [SerializeField] private TMP_Text _actionButtonText1;

    [SerializeField] private Button _actionButton2;
    [SerializeField] private TMP_Text _actionButtonText2;

    [SerializeField] private Button _scrimButton;

    [Header("Style Defaults")]
    [Tooltip("Title text color used unless a Setup call passes its own titleColor. Matches the prefab's current title color.")]
    [SerializeField] private Color _titleColor = new Color(0.9921569f, 0.3843137f, 0.3254902f, 1f);

    [Tooltip("Sprite sets selectable per-button from SetupConfirm by ButtonSpriteColor. If a Setup " +
        "call doesn't pass a color for a button (or no set is configured for that color here), that " +
        "button keeps its own prefab sprite (blue/green).")]
    [SerializeField] private List<ButtonSpriteSet> _buttonSpriteSets = new();

    private Action _onAction1;
    private Action _onAction2;
    private Action _onClosed;

    // Prefab's own (blue/green) sprite + spriteState for each action button, captured once
    // before any SetupConfirm call can touch them — this instance is shared/reused across
    // every ShowPopupConfirm caller (see UIManager.popup), so ApplyButtonSpriteSet needs a
    // real "default" to fall back to, not just "leave whatever the previous popup set."
    private Sprite _action1DefaultSprite;
    private SpriteState _action1DefaultSpriteState;
    private Sprite _action2DefaultSprite;
    private SpriteState _action2DefaultSpriteState;

    private void Awake()
    {
        _actionButton1.onClick.AddListener(OnAction1Clicked);
        _actionButton2.onClick.AddListener(OnAction2Clicked);
        if (_scrimButton != null) _scrimButton.onClick.AddListener(OnScrimClicked);
        // gameObject.SetActive(false);

        _action1DefaultSprite = ButtonSprite(_actionButton1);
        _action1DefaultSpriteState = _actionButton1.spriteState;
        _action2DefaultSprite = ButtonSprite(_actionButton2);
        _action2DefaultSpriteState = _actionButton2.spriteState;
    }

    private static Sprite ButtonSprite(Button button) =>
        button.targetGraphic is Image image ? image.sprite : null;

    private void OnDestroy()
    {
        _actionButton1.onClick.RemoveListener(OnAction1Clicked);
        _actionButton2.onClick.RemoveListener(OnAction2Clicked);
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(OnScrimClicked);
    }

    /// <summary>
    /// One popup shape for both alert (single button) and confirm (up to two actions) — pass
    /// null/empty actionText2 to hide Action2, same as actionText1 already controls Action1's
    /// visibility. There's no separate cancel button (tap the scrim to dismiss instead).
    /// </summary>
    public void SetupConfirm(
        string message,
        string title = null,
        string actionText1 = "OK",
        Action onAction1 = null,
        string actionText2 = null,
        Action onAction2 = null,
        Action onClosed = null,
        Color? titleColor = null,
        ButtonSpriteColor? action1SpriteColor = null,
        ButtonSpriteColor? action2SpriteColor = null)
    {
        _onAction1 = onAction1;
        _onAction2 = onAction2;
        _onClosed = onClosed;

        _titleText.gameObject.SetActive(!string.IsNullOrEmpty(title));
        _titleText.text = title ?? "";
        _titleText.color = titleColor ?? _titleColor;

        _messageText.text = message;

        bool showAction1 = !string.IsNullOrEmpty(actionText1);
        _actionButton1.gameObject.SetActive(showAction1);
        if (showAction1) _actionButtonText1.text = actionText1;

        bool showAction2 = !string.IsNullOrEmpty(actionText2);
        _actionButton2.gameObject.SetActive(showAction2);
        if (showAction2) _actionButtonText2.text = actionText2;

        ApplyButtonSpriteSet(_actionButton1, action1SpriteColor, _action1DefaultSprite, _action1DefaultSpriteState);
        ApplyButtonSpriteSet(_actionButton2, action2SpriteColor, _action2DefaultSprite, _action2DefaultSpriteState);
    }

    // This instance is reused across every ShowPopupConfirm call (see UIManager.popup), so a
    // spriteColor of null (or one with no configured set) must reset to the button's own
    // prefab default rather than leaving whatever sprite a previous, unrelated popup applied.
    private void ApplyButtonSpriteSet(Button button, ButtonSpriteColor? spriteColor, Sprite defaultSprite, SpriteState defaultState)
    {
        ButtonSpriteSet? spriteSet = null;
        if (spriteColor != null)
        {
            int index = _buttonSpriteSets.FindIndex(s => s.Color == spriteColor.Value);
            if (index >= 0) spriteSet = _buttonSpriteSets[index];
            else GameLog.LogWarning($"[PopupConfirm] No ButtonSpriteSet configured for color {spriteColor.Value} — using the button's default sprite.");
        }

        if (button.targetGraphic is Image image) image.sprite = spriteSet?.Normal ?? defaultSprite;

        var state = button.spriteState;
        state.pressedSprite = spriteSet?.Pressed ?? defaultState.pressedSprite;
        state.disabledSprite = spriteSet?.Pressed ?? defaultState.disabledSprite;
        button.spriteState = state;
    }

    // Close in a finally so a throwing action can't leave this popup up with UIManager still
    // counting it as showing (every later popup would queue behind it). Action still runs first,
    // same order as before, so an action that queues a follow-up popup sees this one still open.
    private void OnAction1Clicked()
    {
        try { _onAction1?.Invoke(); }
        finally { Close(); }
    }

    private void OnAction2Clicked()
    {
        try { _onAction2?.Invoke(); }
        finally { Close(); }
    }

    private void OnScrimClicked()
    {
        Close();
    }

    // Deactivate before invoking _onClosed, not after: UIManager's onClosed wrapper
    // (OnPopupClosed → DisplayNextPopup) re-activates and re-populates this same GameObject for the
    // next queued popup synchronously, so a trailing SetActive(false) would immediately hide that
    // next popup while UIManager still counts it as showing — every later popup then queues behind
    // an invisible one forever.
    private void Close()
    {
        gameObject.SetActive(false);
        _onClosed?.Invoke();
    }
}

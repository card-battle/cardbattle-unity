using System;
using System.Collections.Generic;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

public class ToastMessage : MonoBehaviour
{
    public enum ToastType
    {
        Notice,
        Success,
        Error,
    }

    /// <summary>Per-type background sprite for the ToastBar — same list-of-sets shape as
    /// PopupConfirm's ButtonSpriteSet, so any subset of ToastType can be configured in the
    /// inspector without fixed per-type fields.</summary>
    [Serializable]
    public struct ToastSpriteSet
    {
        public ToastType Type;
        public Sprite Sprite;
    }

    // ToastBar's resting anchoredPosition.y is -125 in the prefab; hidden position is off the
    // top of the screen at 500 so it drops in and lifts back out.
    [SerializeField] private float HiddenY = 500f;
    [SerializeField] private float ShownY = -125f;
    [SerializeField] private float MoveDuration = .5f;
    [SerializeField] private float StayDuration = 3f;

    [SerializeField] private Image _toastBar;
    [SerializeField] private TMP_Text _messageText;

    [Header("Sprites by Type")] [SerializeField]
    private List<ToastSpriteSet> _toastSprites = new();

    private Sequence _sequence;

    private void Awake()
    {
        // gameObject.SetActive(false);
    }

    private void OnDisable()
    {
        _sequence?.Kill();
        _sequence = null;
    }

    /// <summary>Calling this again while a toast is mid-animation kills the in-flight sequence
    /// (before its OnComplete fires) and snaps back to HiddenY, so the new message/type always
    /// gets the full drop-in/stay/lift-out cycle instead of continuing the old one.</summary>
    public void Show(string message, ToastType type = ToastType.Notice)
    {
        _messageText.text = message;
        _toastBar.sprite = SpriteFor(type);

        _sequence?.Kill();

        var rect = _toastBar.rectTransform;
        gameObject.SetActive(true);
        rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, HiddenY);

        _sequence = DOTween.Sequence()
            .Append(rect.DOAnchorPosY(ShownY, MoveDuration))
            .AppendInterval(StayDuration)
            .Append(rect.DOAnchorPosY(HiddenY, MoveDuration))
            .OnComplete(() => gameObject.SetActive(false));
    }

    /// <summary>animate = false (e.g. across a scene change) skips the lift-out and deactivates
    /// immediately instead — there's no point animating a toast that's about to be torn down
    /// along with the rest of the scene.</summary>
    public void Hide(bool animate = true)
    {
        if (!gameObject.activeSelf) return;

        _sequence?.Kill();

        if (!animate)
        {
            gameObject.SetActive(false);
            return;
        }

        var rect = _toastBar.rectTransform;
        _sequence = DOTween.Sequence()
            .Append(rect.DOAnchorPosY(HiddenY, MoveDuration))
            .OnComplete(() => gameObject.SetActive(false));
    }

    private Sprite SpriteFor(ToastType type)
    {
        int index = _toastSprites.FindIndex(s => s.Type == type);
        if (index < 0)
        {
            GameLog.LogWarning($"[ToastMessage] No sprite configured for toast type {type}.");
            return null;
        }

        return _toastSprites[index].Sprite;
    }
}
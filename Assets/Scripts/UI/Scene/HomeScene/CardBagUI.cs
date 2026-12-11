using TMPro;
using UnityEngine.UI;
using UnityEngine;
using AGame.Core;

/// <summary>HomeScene's top-bar USDC chip — no wallet/portfolio popup yet, so it just logs for now.</summary>
public class CardBagUI : MonoBehaviour
{
    [SerializeField] private Button _bagButton;
    [SerializeField] private PocketPopup _pocketPopup;
    [SerializeField] private SpineAnimationPlayer _bagSpine;

    private void OnEnable()
    {
        if (_bagButton != null) _bagButton.onClick.AddListener(HandleBagClicked);
    }

    private void OnDisable()
    {
        if (_bagButton != null) _bagButton.onClick.RemoveListener(HandleBagClicked);
    }

    private void HandleBagClicked()
    {
        if (_bagSpine != null)
        {
            _bagSpine.PlayOnce("click", () =>
            {
                if (_pocketPopup != null)
                    _pocketPopup.Show(1);
            });
        }
        else if (_pocketPopup != null)
        {
            _pocketPopup.Show(1);
        }
    }
}
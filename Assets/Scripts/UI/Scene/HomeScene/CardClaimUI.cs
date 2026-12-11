using System;
using TMPro;
using UnityEngine.UI;
using UnityEngine;

/// <summary>HomeScene's top-bar Claim chip — opens ClaimPopup, mirroring CardBarUI's Cards chip -> PocketPopup wiring.</summary>
public class CardClaimUI : MonoBehaviour
{
    [SerializeField] private Button _claimChip;
    [SerializeField] private GameObject _notifyGO;
    [SerializeField] private TextMeshProUGUI _notifyText;
    [SerializeField] private ClaimPopup _claimPopup;
    [SerializeField] private SpineAnimationPlayer _claimSpine;

    public Action<int> OnShowNotify;

    private void OnEnable()
    {
        if (_claimChip != null) _claimChip.onClick.AddListener(HandleClaimClicked);
    }

    private void OnDisable()
    {
        if (_claimChip != null) _claimChip.onClick.RemoveListener(HandleClaimClicked);
    }

    private void HandleClaimClicked() => ShowClaimPopup();

    /// <summary>Same ClaimPopup.Show this chip's own click uses, exposed so HomeSceneUI can trigger it directly (with an optional matchId to auto-open) when HomeScene was entered via WinPopup's Claim button — see GameManager.PendingClaimMatchId.</summary>
    public void ShowClaimPopup(string autoOpenMatchId = null)
    {
        if (_claimSpine != null)
        {
            _claimSpine.PlayOnce("click", () =>
            {
                if (_claimPopup != null) _claimPopup.Show(autoOpenMatchId);
            });
        }
        else if (_claimPopup != null)
        {
            _claimPopup.Show(autoOpenMatchId);
        }
    }

    public void SetNotify(int amount)
    {
        bool show = amount > 0;
        if (_notifyGO != null) _notifyGO.SetActive(show);
        if (_notifyText != null) _notifyText.text = amount.ToString();
    }
}
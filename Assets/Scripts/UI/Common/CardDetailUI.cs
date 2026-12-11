using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.UIElements;
using Button = UnityEngine.UI.Button;

/// <summary>
/// Full-screen card detail popup — CardTile preview (name/price/image) + a scrollable
/// Grading/Metadata/Population/Contract info/Vault details info panel. Field layout mirrors
/// CardDetails.prefab's hierarchy exactly (Scrim, nested CardTile, DetailGroup/Scroll View/
/// Viewport/InfoContent's Header_*/Row_* per section — see that prefab). Row Labels
/// ("Grading company:", etc.) are static text baked into the prefab; only each row's Value
/// and the CardTile portion are driven by SetData/Show.
///
/// Toggles its own GameObject active state rather than a separate "_root" child — unlike
/// PocketPopup, CardDetails.prefab's root has no extra wrapper panel to target.
/// </summary>
public class CardDetailUI : MonoBehaviour
{
    [SerializeField] private Button _scrimButton;
    [SerializeField] private Button _backBtn;
    [SerializeField] private CardTile _cardTile;
    [SerializeField] private CardTileBase _cardTileBaseFront;
    [SerializeField] private CardTileBase _cardTileBaseBack;
    [SerializeField] private Button _swapBtn;
    [SerializeField] private ScrollRect _detailView;

    // Deposit/Withdraw for the card currently shown — mutually exclusive (see SetData), and
    // both only ever shown at all when this Show() was opened with showTransferButton true
    // (PocketPopup's Wallet/Bag tabs; every other caller — LobbySceneUI's board tiles,
    // GameSceneUI's battle board — leaves it false, since depositing/withdrawing an opponent's
    // or an in-table card makes no sense there). Which of the two (if either) actually shows
    // still further depends on data.ListType once shown (see SetData/HandleTransferClicked).
    [SerializeField] private Button _depositBtn;
    [SerializeField] private Button _withdrawBtn;

    [SerializeField] private TextMeshProUGUI _mainGradingCompanyValue;
    [SerializeField] private TextMeshProUGUI _mainGradingIdValue;
    [SerializeField] private TextMeshProUGUI _mainNameValue;
    [SerializeField] private TextMeshProUGUI _mainInsuredValueValue;
    
    [SerializeField] private float _scaleMain = 2f;
    [SerializeField] private float _scaleSub = 1f;

    [Header("Grading")] [SerializeField] private TextMeshProUGUI _gradingCompanyValue;
    [SerializeField] private TextMeshProUGUI _gradingIdValue;
    [SerializeField] private TextMeshProUGUI _gradeValue;
    [SerializeField] private TextMeshProUGUI _genericGradeValue;
    [SerializeField] private TextMeshProUGUI _authenticatedValue;
    [SerializeField] private TextMeshProUGUI _insuredValueValue;

    [Header("Metadata")] [SerializeField] private TextMeshProUGUI _typeValue;
    [SerializeField] private TextMeshProUGUI _categoryValue;
    [SerializeField] private TextMeshProUGUI _yearValue;
    [SerializeField] private TextMeshProUGUI _setValue;
    [SerializeField] private TextMeshProUGUI _serialValue;
    [SerializeField] private TextMeshProUGUI _cardNameValue;
    [SerializeField] private TextMeshProUGUI _descriptionValue;
    [SerializeField] private TextMeshProUGUI _gemrateGradeValue;
    [SerializeField] private TextMeshProUGUI _gemrateIdValue;
    [SerializeField] private TextMeshProUGUI _gemrateUniversalIdValue;
    [SerializeField] private TextMeshProUGUI _setUrlValue;

    [Header("Population")] [SerializeField] private TextMeshProUGUI _gradePopulationValue;
    [SerializeField] private TextMeshProUGUI _populationHigherValue;
    [SerializeField] private TextMeshProUGUI _totalGradedValue;
    [SerializeField] private TextMeshProUGUI _gemTotalValue;
    [SerializeField] private TextMeshProUGUI _gemRateValue;
    [SerializeField] private TextMeshProUGUI _gradeQualifiersValue;
    [SerializeField] private TextMeshProUGUI _lastGemValue;
    [SerializeField] private TextMeshProUGUI _popReportValue;

    [Header("Contract info")] [SerializeField] private TextMeshProUGUI _tokenIdValue;
    [SerializeField] private TextMeshProUGUI _blockchainValue;

    [Header("Vault details")] [SerializeField] private TextMeshProUGUI _vaultValue;
    [SerializeField] private TextMeshProUGUI _vaultIdValue;
    [SerializeField] private TextMeshProUGUI _locationValue;

    // The last data passed to SetData — HandleSwapClicked needs it to flip _cardTile back to
    // its front image (CardTileBase/CardTile have no SetAsFront: re-running SetData with the
    // same data reloads the front url instead, per CardTileBase's own same-url check).
    private CardTileData _currentData;

    // True once _swapBtn has flipped to the back — reset to false on every fresh SetData so a
    // popup reopened (even on the same card) always starts front-first.
    private bool _showingBack;

    // Set by Show() — whether _depositBtn/_withdrawBtn should ever appear for this open at all
    // (see their own field doc comment). Read by SetData, which still further gates on which
    // one (if either) based on data.ListType.
    private bool _showTransferButton;

    // Stamped onto each Show() and bumped again by Hide(), so an in-flight ShowAfterMetadataAsync
    // can tell its open was superseded by a newer Show() or dismissed before it ever became
    // visible (see its own doc comment) and bail out instead of activating the popup for a card
    // that is no longer the one wanted.
    private int _showToken;

    private void Awake()
    {
        if (_scrimButton != null) _scrimButton.onClick.AddListener(Hide);
        if (_backBtn != null) _backBtn.onClick.AddListener(Hide);
        if (_swapBtn != null) _swapBtn.onClick.AddListener(HandleSwapClicked);
        if (_cardTileBaseFront != null) _cardTileBaseFront.OnClicked += HandleFrontTileClicked;
        if (_cardTileBaseBack != null) _cardTileBaseBack.OnClicked += HandleBackTileClicked;
        if (_depositBtn != null) _depositBtn.onClick.AddListener(HandleTransferClicked);
        if (_withdrawBtn != null) _withdrawBtn.onClick.AddListener(HandleTransferClicked);
    }

    private void OnDestroy()
    {
        if (_scrimButton != null) _scrimButton.onClick.RemoveListener(Hide);
        if (_backBtn != null) _backBtn.onClick.RemoveListener(Hide);
        if (_swapBtn != null) _swapBtn.onClick.RemoveListener(HandleSwapClicked);
        if (_cardTileBaseFront != null) _cardTileBaseFront.OnClicked -= HandleFrontTileClicked;
        if (_cardTileBaseBack != null) _cardTileBaseBack.OnClicked -= HandleBackTileClicked;
        if (_depositBtn != null) _depositBtn.onClick.RemoveListener(HandleTransferClicked);
        if (_withdrawBtn != null) _withdrawBtn.onClick.RemoveListener(HandleTransferClicked);
    }

    /// <summary>Populates every field from data, then shows the popup. showTransferButton is PocketPopup's own opt-in for _depositBtn/_withdrawBtn (see their field doc comment) — every other caller leaves it false. A bag card whose off-chain metadata hasn't been fetched yet defers activation until that fetch resolves (see ShowAfterMetadataAsync), so the popup opens already-complete instead of appearing blank and filling its Grading/Population/Vault rows in a beat later.</summary>
    public void Show(CardTileData data, bool showTransferButton = false)
    {
        _showTransferButton = showTransferButton;
        int token = ++_showToken;

        // Bag cards' Grading/Population/Vault/etc. rows aren't in bag:state's own payload —
        // data.MetadataUrl (see CardTileData) is left set by CardDataCache.MapBagCards until
        // this off-chain fetch actually succeeds, so this only defers for a bag card whose
        // detail hasn't been fetched yet. Wallet cards are already fully enriched by
        // HeliusService/SolanaNft, so MetadataUrl is always null for them and they open
        // straight away with no fetch and no loading overlay at all.
        if (!string.IsNullOrEmpty(data?.MetadataUrl))
        {
            ShowAfterMetadataAsync(data, token).Forget();
            return;
        }

        ActivateAndRender(data);
    }

    /// <summary>
    /// Activates this popup and renders data into it. Activation (and forcing the pending
    /// layout pass to run immediately) has to happen before SetData, not after:
    /// ResizeRowToFitText reads each Value's RectTransform.rect.width to compute wrapped-text
    /// height, and that width is stale/zero while this hierarchy is inactive — Unity only
    /// rebuilds layout for active hierarchies, and never synchronously mid-frame without a
    /// forced update.
    /// </summary>
    private void ActivateAndRender(CardTileData data)
    {
        gameObject.SetActive(true);
        Canvas.ForceUpdateCanvases();
        _detailView.verticalNormalizedPosition = 1f;
        SetData(data);
    }

    /// <summary>
    /// Fetches data's off-chain metadata JSON and only then opens the popup, so a bag card's
    /// detail view appears complete in one step rather than opening blank and visibly filling
    /// in once the fetch lands. UIManager's shared logo loading overlay covers the wait.
    ///
    /// Opens the popup either way: FetchBagCardMetadataDetail swallows its own failures and
    /// returns null (it logs a warning), and a failed metadata fetch shouldn't turn a card tap
    /// into a no-op — the popup just opens without the rows that fetch would have filled, same
    /// as it looked before this fetch existed.
    ///
    /// token is this open's own stamp off _showToken, which Hide() and every newer Show() both
    /// bump — so a fetch resolving after the player dismissed the popup or tapped a different
    /// card bails out instead of activating onto a stale card. This replaces the old
    /// `_currentData == data` re-render guard, which only worked because the popup was already
    /// open and rendered before the fetch started.
    ///
    /// Known accepted risk, unchanged: PopupLoading is a single on/off flag, not
    /// reference-counted, so an unrelated overlay raised inside this window shares that flag and
    /// this HideLoading() can dismiss it. Narrow (one quick GET), deemed acceptable rather than
    /// adding reference-counting to UIManager for it.
    /// </summary>
    private async UniTaskVoid ShowAfterMetadataAsync(CardTileData data, int token)
    {
        UIManager.Instance.ShowLoadingLogo();

        var detail = await CardDataCache.Instance.FetchBagCardMetadataDetail(data.MetadataUrl);

        UIManager.Instance.HideLoading();

        // Dismissed via Hide(), or superseded by a newer Show(), while the fetch was in flight.
        if (token != _showToken) return;

        if (detail != null) data.ApplyMetadataDetail(detail);

        ActivateAndRender(data);
    }

    public void Hide()
    {
        // Bump so an in-flight ShowAfterMetadataAsync knows this open was dismissed before it
        // ever became visible, and won't activate the popup once its fetch resolves.
        _showToken++;
        gameObject.SetActive(false);
        // Otherwise the currently-shown image's ImageCache reference stays acquired until
        // the next Show() call — indefinitely if this popup is never reopened this session.
        if (_cardTile != null) _cardTile.ReleaseImage();
        if (_cardTileBaseFront != null) _cardTileBaseFront.ReleaseImage();
        if (_cardTileBaseBack != null) _cardTileBaseBack.ReleaseImage();
    }

    private void SetData(CardTileData data)
    {
        if (data == null) return;
        // Not every CardTileData source fills CardDetailData (CardTile itself treats it as
        // nullable) — an empty one renders every detail row hidden instead of throwing
        // halfway through an already-activated popup.
        var detailData = data.CardDetailData ?? new CardDetailData();
        _currentData = data;
        _showingBack = false;

        // Only shown at all if this open opted in (_showTransferButton — see Show) AND the card
        // actually has a ListType (Wallet/Bag) to act on — a board/opponent card (ListType null)
        // has nothing sensible to deposit/withdraw even if some future caller passed true.
        // Mutually exclusive: Wallet shows _depositBtn, Bag shows _withdrawBtn, never both.
        bool showTransfer = _showTransferButton && data.ListType.HasValue;
        bool showWithdraw = showTransfer && data.ListType == CardListType.Bag;
        bool showDeposit = showTransfer && !showWithdraw;

        if (_depositBtn != null)
        {
            _depositBtn.gameObject.SetActive(showDeposit);
            _depositBtn.interactable = true;
        }

        if (_withdrawBtn != null)
        {
            _withdrawBtn.gameObject.SetActive(showWithdraw);
            _withdrawBtn.interactable = true;
        }

        if (_cardTile != null) _cardTile.SetData(data,_scaleMain);

        if (_cardTileBaseFront != null)
        {
            _cardTileBaseFront.SetData(data, _scaleSub);
            _cardTileBaseFront.ShowBorderExtra(true);
        }

        // Only Collector Crypt cards whose off-chain metadata actually carried a second
        // (properties.files[1]) file get a BackImageUrl — see HeliusService.FromHeliusAsset/
        // SolanaNft.FetchOneNft. Nothing to swap to otherwise, so hide the button entirely
        // rather than flipping to a blank/failed tile.
        bool hasBackImage = !string.IsNullOrEmpty(data.BackImageUrl);
        if (_swapBtn != null) _swapBtn.gameObject.SetActive(hasBackImage);

        if (_cardTileBaseBack != null)
        {
            if (hasBackImage)
            {
                _cardTileBaseBack.SetData(data, _scaleSub);
                _cardTileBaseBack.SetAsBack();
                _cardTileBaseBack.ShowBorderExtra(true);
            }
            else
            {
                _cardTileBaseBack.ReleaseImage();
            }
        }

        ApplySwapVisibility(hasBackImage);

        if (_mainNameValue != null) _mainNameValue.text = data.Name;
        if (_mainInsuredValueValue != null) _mainInsuredValueValue.text = $"${NumberFormat.Shorten(detailData.InsuredValue)}";
        if (_mainGradingCompanyValue != null)
            _mainGradingCompanyValue.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "GRADING_COMPANY_LABEL", $"Grading Company: {detailData.GradingCompany}", detailData.GradingCompany);
        if (_mainGradingIdValue != null)
            _mainGradingIdValue.text = LanguageManager.Localized(LanguageManager.StringTableId.Common, "GRADING_ID_LABEL", $"Grading Id: {detailData.GradingId}", detailData.GradingId);

        // SetRow(_gradingCompanyValue, detailData.GradingCompany); // now shown via _mainGradingCompanyValue instead
        // SetRow(_gradingIdValue, detailData.GradingId); // now shown via _mainGradingIdValue instead
        SetRow(_gradeValue, detailData.Grade);
        SetRow(_genericGradeValue, detailData.GenericGrade);
        SetRow(_authenticatedValue, detailData.Authenticated);
        // SetRow(_insuredValueValue, detailData.InsuredValue); // now shown via _mainInsuredValueValue instead

        SetRow(_typeValue, detailData.Type);
        SetRow(_categoryValue, detailData.Category);
        SetRow(_yearValue, detailData.Year);
        SetRow(_setValue, detailData.Set);
        ResizeRowToFitText(_setValue);
        SetRow(_serialValue, detailData.Serial);
        SetRow(_cardNameValue, detailData.CardName);
        SetRow(_descriptionValue, detailData.Description);
        ResizeRowToFitText(_descriptionValue);
        SetRow(_gemrateGradeValue, detailData.GemrateGrade);
        SetRow(_gemrateIdValue, detailData.GemrateId, shorten: true);
        SetRow(_gemrateUniversalIdValue, detailData.GemrateUniversalId, shorten: true);
        SetRow(_setUrlValue, detailData.SetUrl, shorten: true);

        SetRow(_gradePopulationValue, detailData.GradePopulation);
        SetRow(_populationHigherValue, detailData.PopulationHigher);
        SetRow(_totalGradedValue, detailData.TotalGraded);
        SetRow(_gemTotalValue, detailData.GemTotal);
        SetRow(_gemRateValue, detailData.GemRate);
        SetRow(_gradeQualifiersValue, detailData.GradeQualifiers);
        SetRow(_lastGemValue, detailData.LastGem);
        SetRow(_popReportValue, detailData.PopReport);

        SetRow(_tokenIdValue, data.TokenId, shorten: true);
        SetRow(_blockchainValue, detailData.Blockchain);

        SetRow(_vaultValue, detailData.Vault);
        SetRow(_vaultIdValue, detailData.VaultId, shorten: true);
        SetRow(_locationValue, detailData.Location);
        ResizeRowToFitText(_locationValue);

        // SetRow toggles rows active/inactive and ResizeRowToFitText changes some rows' heights,
        // but the ScrollView's Content VerticalLayoutGroup/ContentSizeFitter only recompute on
        // their own next layout pass — force it now so the scrollable area's height (and thus
        // its scrollable range) matches this data's rows immediately instead of one frame late.
        if (_detailView != null && _detailView.content != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(_detailView.content);
        }
    }

    /// <summary>_swapBtn — always flips which side is currently showing.</summary>
    private void HandleSwapClicked()
    {
        if (_currentData == null) return;
        ShowSide(!_showingBack);
    }

    /// <summary>_cardTileBaseFront tapped — selects the front side specifically (no-op if it's already showing), unlike _swapBtn's unconditional toggle.</summary>
    private void HandleFrontTileClicked(CardTileData data) => ShowSide(false);

    /// <summary>_cardTileBaseBack tapped — selects the back side specifically (no-op if it's already showing). Only reachable while this thumbnail is visible, which SetData already gates on hasBackImage.</summary>
    private void HandleBackTileClicked(CardTileData data) => ShowSide(true);

    /// <summary>
    /// Shared by _swapBtn and the _cardTileBaseFront/_cardTileBaseBack thumbnails: shows the
    /// requested side on the main _cardTile, no-oping if that side is already showing.
    /// _cardTileBaseFront/Back each already hold their own loaded image (set once in SetData)
    /// so they need no swap of their own; _cardTile is a single shared tile, so its image is
    /// swapped in place instead — CardTileBase.SetAsBack for the back, or a plain re-SetData
    /// (reloads the front url, since there's no SetAsFront) to go back to front.
    /// </summary>
    private void ShowSide(bool showBack)
    {
        if (_currentData == null || _showingBack == showBack) return;

        _showingBack = showBack;

        if (_showingBack) _cardTile?.SetAsBack();
        else _cardTile?.SetData(_currentData, _scaleMain);
    }

    /// <summary>Shows exactly one of _cardTileBaseFront/_cardTileBaseBack per _showingBack — called from both SetData (always front-first) and HandleSwapClicked (toggled).</summary>
    private void ApplySwapVisibility(bool showingBack)
    {
        if (_cardTileBaseBack != null) _cardTileBaseBack.gameObject.SetActive(showingBack);
    }

    /// <summary>
    /// _depositBtn/_withdrawBtn — deposits (Wallet card) or withdraws (Bag card) exactly this one
    /// card, mirroring BagViewUI.SubmitWithdraw/ProcessPocketViewUI.HandleConfirmClicked but for a
    /// single card with no selection/retry UI of its own. Both buttons share this one handler —
    /// SetData already makes them mutually exclusive, so whichever fired says which action via
    /// _currentData.ListType, same as SetData used to decide which button to show. No-ops if the
    /// card has no ListType — shouldn't happen while either button is visible at all (see
    /// SetData), but this is still the same click path a slow double-tap after SetData could
    /// otherwise race.
    ///
    /// Deliberately fire-and-forget from here on: PocketPopup's own ProcessPocketViewUI/BagViewUI
    /// are already the app's sole, always-on subscribers to BagManager.OnBagDeposit/OnBagWithdraw
    /// for the whole of HomeScene — each unconditionally runs TransferSubmitFlow's actual
    /// build/sign/send for every response that arrives (regardless of who sent it — that's what
    /// lets a resumed operation started elsewhere still get processed), so this request's
    /// "prepared" response is already covered by one of those the moment it comes back. This
    /// class must NOT also subscribe to those events and process the response itself — doing so
    /// previously (see CardDetailUI's history) meant ProcessPocketViewUI/BagViewUI AND this class
    /// both ran ProcessPreparedDepositAsync over the same payload.Operation.Items concurrently:
    /// signing/sending the transaction twice, and racing two enumerations of the same shared List
    /// (InvalidOperationException: Collection was modified). Closes this popup the instant the
    /// create request is actually sent (not once its response comes back) — whichever of
    /// ProcessPocketViewUI/BagViewUI's own TransferProgressContentUI shows the sign/send progress
    /// is its own overlay, not nested under this popup, so it stays fully visible regardless.
    /// </summary>
    private void HandleTransferClicked()
    {
        if (_currentData == null || !_currentData.ListType.HasValue) return;

        if (GameManager.HasInstance && GameManager.Instance.SolBalance < GameManager.Instance.SolTransfer)
        {
            UIManager.Instance.ShowToast(LanguageManager.Localized(LanguageManager.StringTableId.Message, "INSUFFICIENT_SOL_BALANCE", "User does not have enough SOL balance."), ToastMessage.ToastType.Error);
            return;
        }

        if (TransferSubmitFlow.TryPromptActiveOperation()) return;

        var mints = new List<string> { _currentData.TokenId };

        if (_currentData.ListType == CardListType.Bag)
        {
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "WITHDRAWING", "Withdrawing..."));
            BagSocketClient.EmitBagWithdrawCreate(mints);
        }
        else
        {
            UIManager.Instance.ShowLoading(LanguageManager.Localized(LanguageManager.StringTableId.Common, "DEPOSITING", "Depositing..."));
            BagSocketClient.EmitBagDepositCreate(mints);
        }

        Hide();
    }

    // Head/tail lengths for Shorten — matches the "1234567890...123456" convention (10 head
    // chars, 6 tail chars) used for long identifiers (Gemrate/Token/Vault ids, URLs).
    private const int ShortenHeadLength = 10;
    private const int ShortenTailLength = 6;

    /// <summary>Sets a row's Value text and hides the whole row (Value's parent) when the value is empty. When shorten is true, long values are truncated to "head...tail" so ids/URLs don't blow out the row's layout.</summary>
    private static void SetRow(TextMeshProUGUI valueLabel, string value, bool shorten = false)
    {
        if (valueLabel == null) return;
        bool hasValue = !string.IsNullOrEmpty(value);
        valueLabel.transform.parent.gameObject.SetActive(hasValue);
        if (hasValue) valueLabel.text = shorten ? Shorten(value) : value;
    }

    /// <summary>Truncates value to "head...tail" (e.g. "1234567890...123456") if it's longer than the shown head+tail length; returns it unchanged otherwise, since shortening a string to the same or greater length would be pointless.</summary>
    private static string Shorten(string value)
    {
        if (value.Length <= ShortenHeadLength + ShortenTailLength) return value;
        return $"{value.Substring(0, ShortenHeadLength)}...{value.Substring(value.Length - ShortenTailLength)}";
    }

    // Every row in CardDetails.prefab is built with a LayoutElement fixed at this height —
    // used as the floor so a short/empty value doesn't shrink a resized row below what every
    // other (non-resizing) row already uses.
    private const float AutoSizeRowSingleLineHeight = 55f;

    /// <summary>
    /// Grows valueLabel's row (its RectTransform parent) to fit however many lines its value
    /// text word-wraps to, instead of the fixed single-line height most rows use. Only call
    /// this for rows whose Value TMP has overflow set to Overflow (not Ellipsis) and is
    /// stretch-anchored to fill the row in the prefab — currently Row_Set, Row_Description,
    /// and Row_Location — so it grows for free once the row itself is taller; this only needs to
    /// drive the row's own LayoutElement/RectTransform height, which is why it isn't just
    /// another SetRow(shorten:) flag.
    /// </summary>
    private static void ResizeRowToFitText(TextMeshProUGUI valueLabel)
    {
        if (valueLabel == null) return;

        // SetRow toggles the row (this Value's parent), not valueLabel's own GameObject — an
        // empty value leaves the row inactive, nothing to resize.
        var rowRect = valueLabel.transform.parent as RectTransform;
        if (rowRect == null || !rowRect.gameObject.activeSelf) return;

        var layoutElement = rowRect.GetComponent<LayoutElement>();
        if (layoutElement == null) return;

        float width = ((RectTransform)valueLabel.transform).rect.width;
        float preferredHeight = valueLabel.GetPreferredValues(valueLabel.text, width, 0f).y;
        float height = Mathf.Max(AutoSizeRowSingleLineHeight, preferredHeight);

        layoutElement.minHeight = height;
        layoutElement.preferredHeight = height;
        rowRect.sizeDelta = new Vector2(rowRect.sizeDelta.x, height);
    }
}
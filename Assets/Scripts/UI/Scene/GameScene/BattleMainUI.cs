using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using AGame.Core;

/// <summary>
/// GameScene's battle board (BattleMainUI.prefab, referenced directly in GameScene.unity — its
/// root GameObject had no script attached before this). Layout: GroupCardTop/GroupCardBottom
/// each hold a fixed 8-slot grid of CardTileBattle instances (one board per side — see
/// CardTileBattle.cs for why that wrapper type, not bare CardTile/CardTileBase, is what these
/// slots hold); GroupInfo is the middle bar with each side's name/avatar/FMV text plus a VS
/// icon flanked by two "Rate" images inside ProgressBorder. Doesn't subscribe to
/// MatchManager.Instance.OnGameStateEvent itself — GameSceneUI owns that subscription and calls
/// RefreshFromSnapshot/ShowResult directly for whichever push Type it cares about ("state" via
/// init=true, "elimination" via init=false, "result" via ShowResult — see each method's own doc
/// comment); countdown/claim_progress are left for whoever owns those flows elsewhere.
///
/// GamePlayerSlot.Side ("p1"/"p2") maps to Blue/Red the same way LobbyTableUI's P1/P2 already
/// render as Blue/Red (see its BlueWin/RedWin naming) — a fixed UI color convention, not itself
/// part of the server contract. BattleMatchData.BottomDisplayName/TopDisplayName (GamePlayerSlot.
/// Username if the server sent one, else a shortened WalletAddress) drives both sides' name text
/// and every mascot "player_name" tag in this class; avatar comes from
/// GamePlayerSlot.Avatar (BattleMatchData.BottomAvatarUrl/TopAvatarUrl) the same way
/// LobbyTableData.P1AvatarUrl/P2AvatarUrl feeds InitFromTable's pre-match path, falling back to
/// GameManager.UserProfile.Avatar (the same source CreateTableViewUI's own host avatar uses)
/// only for whichever side is "mine" and the server didn't send one. GamePlayerSlot.Cards
/// (PvpTableCard: cardMint/name/imageUrl/insuredValue, same shape as
/// the pre-match PvpPlayerSlot.Cards) feeds the two 8-slot card grids via UpdateMatchCards, and
/// EliminatedCard(s)/WinChance feed the Survived/Dead outcome overlays and ProgressBorder Rate
/// images via UpdateEliminatedCard(s)/UpdateWinChance — see RefreshFromSnapshot's own doc comment
/// for the init=true ("state") vs init=false ("elimination") split. FMV text live-updates off
/// BattleMatchData.BottomFMV/TopFMV — a client-side sum of that side's own Cards' InsuredValue
/// (GamePlayerSlot carries no bet-amount field of its own, unlike LobbyTableData's pre-match
/// P1/P2BetAmountText) — so it tracks each wave's remaining stake instead of staying frozen at
/// whatever InitFromTable's pre-match snapshot showed.
/// </summary>
public class BattleMainUI : MonoBehaviour
{
    /// <summary>One side's GroupInfo widgets (avatar/name/FMV/rate) — grouped so InitFromTable/RefreshSide can set a whole side's data through one call instead of one field at a time.</summary>
    [Serializable]
    private class SideUI
    {
        [SerializeField] private AvatarRect _avatar;
        [SerializeField] private TextMeshProUGUI _nameText;
        [SerializeField] private TextMeshProUGUI _fmvText;
        [SerializeField] private TextMeshProUGUI _rateText;
        [SerializeField] private Image _rateImage;

        /// <summary>RateImage's own width — the full travel span VsIcon's boundary position is computed against in UpdateVsIconPosition, since RateImage/VsIcon share the same centered RectTransform layout inside ProgressBorder (see BattleMainUI class doc comment).</summary>
        public float RateImageWidth => _rateImage != null ? _rateImage.rectTransform.rect.width : 0f;

        /// <summary>
        /// Sets Name (blank when displayName is empty, e.g. an empty seat) and toggles
        /// Avatar/NameText/FmvText active off present (empty seat, e.g. no P2 yet, shows none of
        /// the three instead of showing them blank). displayName is shown verbatim — callers
        /// resolve it first (username if available, else StringFormat.ShortenWallet on the raw
        /// wallet address; see BattleMatchData.BottomDisplayName/TopDisplayName), since a chosen
        /// username shouldn't be run through wallet-shortening the way InitFromTable's pre-match,
        /// username-less LobbyTableData wallets still are. fmv/avatarUrl are optional: pass null
        /// for either to leave that widget's current content untouched while still toggling its
        /// active state — used by RefreshFromSnapshot's live game:state path, which has no FMV
        /// equivalent of its own (derived client-side, see BattleMatchData.BottomFMV/TopFMV
        /// instead) unlike avatarUrl, which now has a real per-player source (see its call site).
        /// RateText
        /// is handled separately by SetRateActive — a rate/percentage only makes sense once both
        /// sides exist, not just this one.
        /// </summary>
        public void SetData(string displayName, string fmv, string avatarUrl, bool present, bool isHouse = false)
        {
            if (_nameText != null)
            {
                _nameText.gameObject.SetActive(present);
                // Server username — player-editable — in a rich-text label; escaped so tags in it
                // render as typed (see StringFormat.EscapeRichText).
                _nameText.text = StringFormat.EscapeRichText(displayName);
            }

            if (_avatar != null)
            {
                _avatar.gameObject.SetActive(present);
                if (present)
                {
                    if (isHouse) _avatar.SetAvatarHouse();
                    else if (!string.IsNullOrEmpty(avatarUrl)) _avatar.SetAvatar(avatarUrl);
                }
            }

            if (_fmvText != null)
            {
                _fmvText.gameObject.SetActive(present);
                if (fmv != null) _fmvText.text = $"${NumberFormat.Shorten(fmv)}";
            }
        }

        /// <summary>Toggles just RateText — called for both sides with the same value (bottomPresent && topPresent), since a one-sided rate/percentage is meaningless while the other seat is still empty.</summary>
        public void SetRateActive(bool active)
        {
            if (_rateText != null) _rateText.gameObject.SetActive(active);
        }

        /// <summary>Sets this side's win% from an "elimination" push's winChance (e.g. {"p1": 57, "p2": 43}) — RateImage is assumed Filled (Horizontal/Radial), per the two "Rate" images flanking VS icon (see class doc comment), so fillAmount is percent/100. No-ops on a null percent (winChance can be null on the sheet, or this side's half missing).</summary>
        public void SetRateValue(int? percent)
        {
            if (!percent.HasValue) return;
            if (_rateText != null) _rateText.text = $"{percent}%";
            if (_rateImage != null) _rateImage.fillAmount = percent.Value / 100f;
        }
    }

    private const int CardsPerSide = 8;

    /// <summary>
    /// Ceiling on every mascot line/Spine-transition wait below (ShowResult, PlayEliminationEffectAsync).
    /// Both wait on a completion signal (MascotChatUI.OnMessageFinished, a Spine TrackEntry.Complete)
    /// that only fires if nothing else interrupts it first — a later "elimination"/"result" push's own
    /// PlayTransition/PlayLoop call reassigning the same Spine track before the current one reaches its
    /// natural end (a real race between server push timing and animation length, not a hypothetical —
    /// see PlayEliminationEffectAsync's own doc comment) silently drops that Complete event forever,
    /// same as a chat bubble disabled mid-message never firing OnHidden. Without a bound here, that
    /// leaves ShowResult stuck forever and WinPopup/LosePopup never shown. Generous on purpose — normal
    /// completion should always win this race — this is only a safety net for the interrupted case.
    /// </summary>
    private const int MascotWaitTimeoutSeconds = 8;

    /// <summary>
    /// The server's animationTiming.nextWaveDelayMs (7000ms) — the gap between one "elimination" push
    /// and the next. ApplyEliminationResult waits for "wave_result"'s chat line plus
    /// _projectileStartDelay + _projectileTravelDuration + _projectileHoldDuration; if that runs past
    /// the next push, the newer push cancels this one before it applies and that wave's
    /// "card_out"/"last_card" line is lost (the Dead overlay still catches up via the next "state"
    /// push's EliminatedCards). OnValidate warns when the projectile timings alone eat more than
    /// ProjectileBudgetFraction of it, leaving too little for the chat line.
    /// </summary>
    private const float NextWaveDelaySeconds = 7f;
    private const float ProjectileBudgetFraction = 0.5f;

    [Header("Board Slots")]
    [SerializeField] private CardTileBattle[] _topCardSlots = new CardTileBattle[CardsPerSide];
    [SerializeField] private CardTileBattle[] _bottomCardSlots = new CardTileBattle[CardsPerSide];

    [Header("Match Info")]
    [SerializeField] private SideUI _blueSide;
    [SerializeField] private SideUI _redSide;
    [SerializeField] private Image _vsIcon;
    [SerializeField] private GameObject _topWin;
    [SerializeField] private GameObject _btmWin;
    [SerializeField] private float _scaleReduce;

    [Header("End Game Mascot Highlight")]
    [Tooltip(
        "Where mascotSpine's RectTransform tweens to while \"end game\" plays — a world-space " +
        "move (RectTransform.position/DOMove), not an anchored-position one, since mascotSpine " +
        "doesn't share this component's parent (or its pivot convention): place an empty " +
        "RectTransform wherever the highlight should land and assign it here.")]
    [SerializeField] private RectTransform _mascotCenterTarget;
    [Tooltip("Added to _mascotCenterTarget's world position (in canvas/world units, not pixels) — fine-tune without moving the target marker itself.")]
    [SerializeField] private Vector2 _mascotCenterOffset;
    [Tooltip("Multiplier applied to mascotSpine's own localScale (captured beforehand) for the highlight.")]
    [SerializeField] private float _mascotCenterScaleMultiplier = 1.5f;
    [Tooltip("Tween duration, in seconds, for both the move-to-center and the move-back.")]
    [SerializeField] private float _mascotCenterTweenDuration = 0.3f;

    [Header("Attack Projectile")]
    [Tooltip(
        "Whatever visual represents the projectile (Image/ParticleSystem/Spine — this script only " +
        "moves its Transform, never touches its rendering) — placed inactive in the prefab, " +
        "activated/positioned/deactivated by FireProjectile. Left unassigned, PlayEliminationEffectAsync " +
        "skips the projectile entirely.")]
    [SerializeField] private Transform _projectile;
    [Tooltip(
        "Added to mascotSpine's world position for the projectile's start point — mascotSpine's " +
        "Transform origin isn't necessarily where the Spine art visually reads as \"centered\" " +
        "(unlike a card slot's RectTransform, there's no rect to compute a true center from), so " +
        "this fudges it by eye.")]
    [SerializeField] private Vector2 _projectileStartOffset;
    [Tooltip("Seconds to wait after the \"attack\" Spine animation starts before actually launching the projectile — lets it sync to a windup frame instead of firing on frame 0.")]
    [SerializeField] private float _projectileStartDelay = 0f;
    [Tooltip("How long, in seconds, the projectile takes to travel from mascotSpine to _projectileFinalPosition — tune this to land roughly when the \"attack\" Spine animation finishes.")]
    [SerializeField] private float _projectileTravelDuration = 0.4f;
    [Tooltip("Fixed world position the projectile always travels to. Left unassigned, PlayEliminationEffectAsync skips the projectile entirely — same idiom as leaving _projectile itself unassigned.")]
    [SerializeField] private Transform _projectileFinalPosition;
    [Tooltip("Local scale the projectile snaps to right as it's fired.")]
    [SerializeField] private Vector3 _projectileStartScale = Vector3.one;
    [Tooltip("Local scale the projectile tweens to over _projectileTravelDuration, alongside its move.")]
    [SerializeField] private Vector3 _projectileFinalScale = Vector3.one;
    [Tooltip("Seconds the projectile stays active at _projectileFinalPosition after its move finishes, before being deactivated — lets whatever visual it is (e.g. an impact/burst) keep playing there instead of vanishing the instant it arrives.")]
    [SerializeField] private float _projectileHoldDuration = 0f;
    [Tooltip("Seconds to wait after the \"attack\" Spine animation starts before enabling effectAttack — separate from _projectileStartDelay since the burst effect and the projectile don't necessarily land on the same windup frame.")]
    [SerializeField] private float _effectStartDelay = 1f;

    [Header("Dead Spine")]
    [Tooltip("Seconds every eliminated slot's Dead (Spine) takes to fly to the mascot's centered position once the mascot itself has finished tweening there — see ShowResult.")]
    [SerializeField] private float _deadSpineCollectDuration = 0.3f;
    [SerializeField] private Ease _deadSpineCollectEase = Ease.OutQuad;
    [Tooltip("Added to the mascot's own end-game world position for every collected Dead (Spine)'s destination — fine-tune where they land relative to the mascot without moving _mascotCenterTarget itself.")]
    [SerializeField] private Vector2 _deadSpineCollectOffset;

    /// <summary>Last data RefreshFromSnapshot was called with — re-applied by OnEnable so a SetActive(false)/(true) toggle (see GameSceneUI.RefreshBattleView) re-renders the same match instead of going blank until the next push.</summary>
    private BattleMatchData _lastMatchData;

    /// <summary>Fires when any of the 16 board slots (both sides) is tapped — GameSceneUI listens to open CardDetailUI, same role as PocketViewUI.OnCardTileClicked for the pooled grids.</summary>
    public event Action<CardTileData> OnCardClicked;

    /// <summary>Cancel-then-restart guard for PlayEliminationEffectAsync — see that method's own doc comment for why a still-running previous call must be cancelled rather than left to read post-merge _battleMatchData once it wakes up.</summary>
    private CancellationTokenSource _eliminationEffectCts;

    // Completed once the current elimination effect has applied its result (or was superseded /
    // torn down) — ShowResult waits on it so the final elimination lands before the result plays.
    private UniTaskCompletionSource _eliminationEffectDone;

    /// <summary>Whichever mascot-highlight tween (see TweenMascotRect) is currently running — killed before starting a new one, same idiom as CountdownPopup's own _popTween.</summary>
    private Tween _mascotHighlightTween;

    /// <summary>Whichever projectile move tween (see FireProjectile) is currently running — killed before starting a new one, same idiom as _mascotHighlightTween.</summary>
    private Tween _projectileTween;

    /// <summary>Whichever projectile scale tween (see FireProjectile) is currently running — killed before starting a new one, same idiom as _projectileTween.</summary>
    private Tween _projectileScaleTween;

    /// <summary>The DOVirtual.DelayedCall (see FireProjectile) counting down _projectileHoldDuration before deactivating the projectile after it arrives — killed before starting a new one, same idiom as _projectileTween.</summary>
    private Tween _projectileDeactivateTween;

    /// <summary>Last effectAttack PlayEliminationEffectAsync was handed (owned by GameSceneUI) — kept so OnDisable/ShowResult can hide it too, not only the elimination flow itself.</summary>
    private SpineAnimationPlayer _effectAttack;

    /// <summary>Game this board's outcome overlays belong to — RefreshFromSnapshot clears every slot's Survived/Dead when a "state" push arrives with a different GameId, since CardTileBattle.SetData deliberately keeps them for a repeat of the same mint.</summary>
    private string _boardGameId;

#if UNITY_EDITOR
    private void OnValidate()
    {
        float projectileTotal = _projectileStartDelay + _projectileTravelDuration + _projectileHoldDuration;
        float budget = NextWaveDelaySeconds * ProjectileBudgetFraction;
        if (projectileTotal > budget)
        {
            GameLog.LogWarning($"[BattleMainUI] Projectile start delay + travel + hold = {projectileTotal:0.##}s, over the {budget:0.##}s budget (half the server's {NextWaveDelaySeconds:0.#}s wave gap). The elimination result may not apply before the next wave's push cancels it — see NextWaveDelaySeconds.");
        }
    }
#endif

    private void OnEnable()
    {
        SubscribeCardClicks(_topCardSlots);
        SubscribeCardClicks(_bottomCardSlots);
    }

    private void OnDisable()
    {
        UnsubscribeCardClicks(_topCardSlots);
        UnsubscribeCardClicks(_bottomCardSlots);
        _eliminationEffectCts?.Cancel();
        _eliminationEffectDone?.TrySetResult();
        _mascotHighlightTween?.Kill();
        _projectileTween?.Kill();
        _projectileScaleTween?.Kill();
        _projectileDeactivateTween?.Kill();
        if (_projectile != null) _projectile.gameObject.SetActive(false);
        HideAttackEffect();
    }

    private void HideAttackEffect()
    {
        if (_effectAttack != null) _effectAttack.gameObject.SetActive(false);
    }

    private void SubscribeCardClicks(CardTileBattle[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.OnClicked += HandleCardClicked;
        }
    }

    private void UnsubscribeCardClicks(CardTileBattle[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.OnClicked -= HandleCardClicked;
        }
    }

    private void HandleCardClicked(CardTileData data) => OnCardClicked?.Invoke(data);


    /// <summary>
    /// Populates the board straight from the LobbyTableData GameSceneUI got off
    /// MatchManager.OnInitialized — before game:state's first "state" push, this is the only
    /// data available. Unlike RefreshFromSnapshot's fixed P1=Blue/P2=Red mapping, this is
    /// player-perspective: bottom board/Red is always "my" side (matched against
    /// P1WalletDisplay/P2WalletDisplay), Top board/Blue is always the other side. Defaults to
    /// P1-as-bottom when myWalletAddress matches neither (e.g. spectating a live table tapped
    /// from the lobby list, not a participant). Avatars for both sides come straight from
    /// table.P1AvatarUrl/P2AvatarUrl (a real per-side source LobbyTableData carries, unlike
    /// GamePlayerSlot's live game:state shape — see class doc comment), so unlike RefreshSide's
    /// local-player-only avatar, both sides render here regardless of which one is "mine".
    /// </summary>
    public void InitFromTable(LobbyTableData table, string myWalletAddress)
    {
        if (table == null) return;

        bool p1IsMine = LobbyTableData.IsMyWallet(table.P1WalletDisplay, myWalletAddress);
        bool p2IsMine = LobbyTableData.IsMyWallet(table.P2WalletDisplay, myWalletAddress);
        bool bottomIsP2 = p2IsMine && !p1IsMine;

        string bottomWallet = bottomIsP2 ? table.P2WalletDisplay : table.P1WalletDisplay;
        string bottomFmv = bottomIsP2 ? table.P2BetAmountText : table.P1BetAmountText;
        string bottomAvatarUrl = bottomIsP2 ? table.P2AvatarUrl : table.P1AvatarUrl;
        bool bottomPresent = bottomIsP2 ? table.P2Present : table.P1Present;
        List<CardTileData> bottomCards = bottomIsP2 ? table.P2Cards : table.P1Cards;

        string topWallet = bottomIsP2 ? table.P1WalletDisplay : table.P2WalletDisplay;
        string topFmv = bottomIsP2 ? table.P1BetAmountText : table.P2BetAmountText;
        string topAvatarUrl = bottomIsP2 ? table.P1AvatarUrl : table.P2AvatarUrl;
        bool topPresent = bottomIsP2 ? table.P1Present : table.P2Present;
        List<CardTileData> topCards = bottomIsP2 ? table.P1Cards : table.P2Cards;

        SetCardSlots(_bottomCardSlots, bottomCards);
        SetCardSlots(_topCardSlots, topCards);

        // Pre-match LobbyTableData carries no username (only game:state's live GamePlayerSlot
        // does — see BattleMatchData.BottomDisplayName/TopDisplayName), so this path always
        // shortens the raw wallet, unlike RefreshFromSnapshot's live path below.
        _redSide?.SetData(StringFormat.ShortenWallet(bottomWallet), bottomFmv, bottomAvatarUrl, bottomPresent);
        _blueSide?.SetData(StringFormat.ShortenWallet(topWallet), topFmv, topAvatarUrl, topPresent);

        bool bothPresent = bottomPresent && topPresent;
        _redSide?.SetRateActive(bothPresent);
        _blueSide?.SetRateActive(bothPresent);
    }

    /// <summary>Fills each fixed slot from cards (index-aligned), releasing any slot beyond cards' length so a shorter side (or none at all) doesn't leave a stale card showing from whatever this board displayed before.</summary>
    private static void SetCardSlots(CardTileBattle[] slots, List<CardTileData> cards)
    {
        if (slots == null) return;

        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] == null) continue;
            if (cards != null && i < cards.Count && cards[i] != null)
            {
                slots[i].gameObject.SetActive(true);
                slots[i].SetData(cards[i]);
            }
            else
            {
                slots[i].ReleaseImage();
                slots[i].gameObject.SetActive(false);
            }
        }
    }

    /// <summary>
    /// init=true (GameSceneUI's "state" path — a genuinely fresh snapshot) gates this board's
    /// active state on whether data now carries a confirmed match context (hasMatchContext),
    /// refreshes both boards' card slots from Bottom/TopCards via UpdateMatchCards (a "state"
    /// push's Players.cards is the live source of truth for the match, superseding InitFromTable's
    /// pre-match art), re-applies EliminatedCards — the cumulative list a "state" push carries —
    /// via UpdateEliminatedCards (so a resync fully catches up Dead overlays in one shot rather
    /// than relying on having seen every past "elimination" push individually), and refreshes
    /// each side's Rate visibility (SetRateActive) plus Name/Avatar/FmvText (SetData) straight
    /// off BattleMatchData's own Bottom/Top split. Bottom/Top are already player-perspective
    /// (Bottom is always "mine" when BottomIsMine is set, Top never is), same Bottom=Red/Top=Blue
    /// convention InitFromTable uses, so there's no p1/p2-by-Side split to redo here — data may be
    /// null before the first "state" push arrives, or while spectating a match neither side
    /// belongs to (BottomIsMine false). SetData's fmv/avatarUrl are passed null (a "state" push
    /// carries neither — see SetData's own doc comment) except the local player's own avatar,
    /// resolved from GameManager.UserProfile.Avatar since GamePlayerSlot carries no avatar URL of
    /// its own; present still toggles Avatar/NameText/FmvText active regardless.
    ///
    /// init=false (e.g. "elimination") skips all of that — an "elimination" push carries no
    /// Players.cards/BottomPresent/TopPresent to refresh from. Unlike the init=true branch, it
    /// deliberately does nothing here: WinChance (only ever carried by an "elimination" push,
    /// same as EliminatedCard) is applied later by PlayEliminationEffectAsync instead, once the
    /// elimination effect finishes, so the rate bar updates in step with the fixed slot flipping
    /// to Dead rather than jumping to the new percentages the instant the push arrives, before
    /// the card that caused the change has even visually died — see PlayEliminationEffectAsync's
    /// own doc comment for the same reasoning already applied to EliminatedCard.
    /// </summary>
    public void RefreshFromSnapshot(BattleMatchData data, bool init = false)
    {
        _lastMatchData = data;

        if (!init) return;

        bool hasMatchContext = !string.IsNullOrEmpty(data?.GameId) || !string.IsNullOrEmpty(data?.TableId);
        gameObject.SetActive(hasMatchContext);
        if (!string.IsNullOrEmpty(data?.GameId) && data.GameId != _boardGameId)
        {
            _boardGameId = data.GameId;
            ClearOutcomes(_topCardSlots);
            ClearOutcomes(_bottomCardSlots);
        }

        UpdateMatchCards(data);
        UpdateEliminatedCards(data);
        bool bothPresent = data != null && data.BottomPresent && data.TopPresent;

        _redSide?.SetRateActive(bothPresent);
        _blueSide?.SetRateActive(bothPresent);

        // fmv now has a live equivalent (BottomFMV/TopFMV, derived from Bottom/TopCards'
        // InsuredValue — see BattleMatchData's own doc comment), so this stays in sync as
        // cards get eliminated wave over wave. avatarUrl prefers BattleMatchData's own
        // BottomAvatarUrl/TopAvatarUrl (GamePlayerSlot.Avatar, a real per-player URL) and
        // only falls back to GameManager.UserProfile.Avatar for Bottom (always "my" side per
        // BattleMatchData's own convention) when the server didn't send one.
        string myAvatar = GameManager.HasInstance ? GameManager.Instance.UserProfile?.Avatar : null;
        string bottomAvatar = data != null && !string.IsNullOrEmpty(data.BottomAvatarUrl)
            ? data.BottomAvatarUrl
            : (data != null && data.BottomIsMine ? myAvatar : null);
        _redSide?.SetData(data?.BottomDisplayName, data?.BottomFMV, bottomAvatar, data?.BottomPresent ?? false);
        _blueSide?.SetData(data?.TopDisplayName, data?.TopFMV, data?.TopAvatarUrl, data?.TopPresent ?? false, isHouse: data?.Mode == "PVE");
        UpdateWinChance(data);
    }

    private static void ClearOutcomes(CardTileBattle[] slots)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (slot != null) slot.ClearOutcome();
        }
    }

    /// <summary>Refreshes both boards' fixed card slots straight off BattleMatchData.Bottom/TopCards (GamePlayerSlot.Cards) — a "state" push's live source of truth for the match, so this supersedes InitFromTable's pre-match LobbyTableData art once game:state starts pushing. Leaves a side's slots untouched (not cleared) when its Cards is null, since a missing Players entry mid-match shouldn't blank an already-shown board.</summary>
    private void UpdateMatchCards(BattleMatchData data)
    {
        if (data == null) return;

        if (data.BottomCards != null) SetCardSlots(_bottomCardSlots, ResolveCards(data.BottomCards));
        if (data.TopCards != null) SetCardSlots(_topCardSlots, ResolveCards(data.TopCards));
    }

    /// <summary>Maps GamePlayerSlot.Cards (PvpTableCard: cardMint/name/imageUrl/files/metadataUrl/category/collectionAddress/insuredValue) into CardTileData — same fields LobbyTableData.FromPvpTableState's own ResolveCards reads off the equivalent pre-match PvpPlayerSlot.Cards shape. BackImageUrl derivation (Files[1]) mirrors CardDataCache.MapBagCards' own convention.</summary>
    private static List<CardTileData> ResolveCards(List<PvpTableCard> cards)
    {
        return cards
            .Where(card => card != null)
            .Select(card => new CardTileData
            {
                TokenId = card.CardMint,
                Name = card.Name,
                ImageUrl = card.ImageUrl,
                BackImageUrl = card.Files?.Count > 1 ? card.Files[1] : null,
                CollectionAddress = card.CollectionAddress,
                MetadataUrl = card.MetadataUrl,
                CardDetailData = new CardDetailData { InsuredValue = card.InsuredValue, Category = card.Category },
            })
            .ToList();
    }

    /// <summary>Marks the fixed slot showing EliminatedCard.Mint as Dead — the "elimination" push's single newest eliminated card. See MarkDead for how owner maps to a board.</summary>
    private void UpdateEliminatedCard(BattleMatchData data)
    {
        var eliminated = data?.EliminatedCard;
        if (eliminated == null) return;
        MarkDead(data, eliminated.Owner, eliminated.Mint);
    }

    /// <summary>Marks every fixed slot in EliminatedCards as Dead — a "state" push's cumulative list of every card eliminated so far, so re-applying it (e.g. on resync) is idempotent regardless of which individual "elimination" pushes were actually seen.</summary>
    private void UpdateEliminatedCards(BattleMatchData data)
    {
        if (data?.EliminatedCards == null) return;

        foreach (var card in data.EliminatedCards)
        {
            if (card != null) MarkDead(data, card.Owner, card.Mint);
        }
    }

    /// <summary>
    /// Marks every card this match's data says is eliminated as Dead — the cumulative
    /// EliminatedCards, the single newest EliminatedCard, and every Waves entry's
    /// EliminatedCardMint — except exceptMint. Idempotent (ShowDead on an already-Dead slot changes
    /// nothing), so it can run on every elimination. This is what makes a superseded elimination
    /// self-heal: a newer "elimination" push cancels the running effect before its
    /// ApplyEliminationResult ever fires, and neither caller re-marks that card later ("elimination"
    /// pushes skip RefreshFromSnapshot's slot pass; EliminatedCards only refreshes on "state"), so
    /// without this the card stayed alive on the board — and, on the winner's side, got marked
    /// Survived at the result. exceptMint is the elimination currently being animated: the shared
    /// data already carries it, and marking it here would flip it Dead before its own projectile lands.
    /// </summary>
    private void MarkEliminatedCardsDead(BattleMatchData data, string exceptMint)
    {
        if (data == null) return;

        if (data.EliminatedCards != null)
        {
            foreach (var card in data.EliminatedCards)
            {
                if (card != null && card.Mint != exceptMint) MarkDead(data, card.Owner, card.Mint);
            }
        }

        if (data.EliminatedCard != null && data.EliminatedCard.Mint != exceptMint)
            MarkDead(data, data.EliminatedCard.Owner, data.EliminatedCard.Mint);

        if (data.Waves != null)
        {
            // A wave entry carries only the mint — FindCardSlot's by-mint fallback finds the side.
            foreach (var wave in data.Waves)
            {
                string mint = wave?.EliminatedCardMint;
                if (!string.IsNullOrEmpty(mint) && mint != exceptMint) MarkDead(data, null, mint);
            }
        }
    }

    /// <summary>Finds the fixed slot showing mint on whichever of _bottomCardSlots/_topCardSlots owner ("p1"/"p2") maps to via BottomIsP2 and marks it Dead — InitFromTable already populated both boards with the match's real card mints up front (game:state's own per-card shape isn't confirmed yet, so this is the only per-card identification available live). No-ops on a missing data/mint.</summary>
    private void MarkDead(BattleMatchData data, string owner, string mint)
    {
        FindCardSlot(data, owner, mint)?.ShowDead();
    }

    /// <summary>Resolves owner/mint (as carried by GameEliminatedCard) to the fixed board slot actually holding that card — used by MarkDead. Searches the board owner ("p1"/"p2") maps to via BottomIsP2 first, then the other board, so a malformed/mismatched owner still finds the card by mint.</summary>
    private CardTileBattle FindCardSlot(BattleMatchData data, string owner, string mint)
    {
        if (data == null || string.IsNullOrEmpty(mint)) return null;

        bool ownerIsBottom = (owner == "p2") == data.BottomIsP2;
        return FindSlotByMint(ownerIsBottom ? _bottomCardSlots : _topCardSlots, mint)
            ?? FindSlotByMint(ownerIsBottom ? _topCardSlots : _bottomCardSlots, mint);
    }

    private static CardTileBattle FindSlotByMint(CardTileBattle[] slots, string mint)
    {
        if (slots == null) return null;

        foreach (var slot in slots)
        {
            if (slot != null && slot.TokenId == mint) return slot;
        }

        return null;
    }

    /// <summary>
    /// Applies a "result" push's outcome onto the board: shows the winner's Win banner
    /// (_topWin/_btmWin — mapped via Winner.WalletAddress matching Bottom/TopWalletDisplay, same
    /// wallet-compare LobbyTableData.IsMyWallet uses everywhere else) and marks every one of the
    /// winner's own fixed slots not already Dead as Survived (ShowSurvived) — Winner.WinningCards
    /// is the opposite of what it sounds like (the opponent's cards the winner captured, per
    /// PvpBattleUI.UpdateBattleResult's WinPopup usage), so it can't be used to identify the
    /// winner's own surviving slots; MarkSurvivors instead skips any slot already marked Dead
    /// (eliminated mid-match by an earlier "elimination"/"state" push) rather than overwriting
    /// it. The loser has no equivalent field; a loss means every one of their cards was already
    /// eliminated, already covered by MarkDead as each push arrived. No-ops the survivor pass
    /// entirely if data.Winner is null (e.g. a draw, if that's ever a real outcome). Called by
    /// GameSceneUI directly (not folded into RefreshFromSnapshot) since "result" isn't part of
    /// that method's init/non-init split — it carries neither Players.cards nor a single
    /// EliminatedCard/WinChance. Also fires the "game_result" mascot line off Winner through
    /// mascotChatUI — owned by GameSceneUI, passed in rather than held as a field here. mascotSpine
    /// (also GameSceneUI's) plays "end game" once "game_result" actually finishes showing (via
    /// MascotChatUI.WaitForMessageFinishedAsync, not a fixed delay guess) — punching its
    /// RectTransform to _mascotCenterTarget's world position and _mascotCenterScaleMultiplier× its own
    /// current scale first (TweenMascotRect). "end game" is a one-shot (PlayOnce, not PlayTransition
    /// into "idle wave") — once it finishes, the mascot is done for this match: SetActive(false), rect
    /// snapped back to wherever it started (so a later match's ShowResult doesn't reactivate it already
    /// sitting at this one's highlight position). Returns a UniTask (not UniTaskVoid) so
    /// PvpBattleUI/PveBattleUI's own ShowBattleResultAsync can await it directly, timing
    /// WinPopup/LosePopup off the whole presentation actually finishing instead of a separate fixed
    /// delay guess.
    /// </summary>
    public async UniTask ShowResult(BattleMatchData data, MascotChatUI mascotChatUI, SpineAnimationPlayer mascotSpine)
    {
        if (data == null) return;

        // The final elimination is usually still animating when the result arrives (PvE even
        // calls this in the same frame as that elimination's effect). Let it land first — bounded,
        // since an interrupted Spine transition may never report back — then stop it and mark every
        // eliminated card Dead, so MarkSurvivors can't count the last casualty as a survivor and
        // CollectDeadSpinesToMascot picks up its Dead spine instead of leaving it on the board.
        if (_eliminationEffectDone != null) await WaitBounded(_eliminationEffectDone.Task, "final elimination effect");
        if (this == null) return; // scene unloaded (e.g. the player left) during that wait
        _eliminationEffectCts?.Cancel();
        MarkEliminatedCardsDead(data, exceptMint: null);

        bool bottomWon = LobbyTableData.IsMyWallet(data.Winner?.WalletAddress, data.BottomWalletDisplay);
        bool topWon = LobbyTableData.IsMyWallet(data.Winner?.WalletAddress, data.TopWalletDisplay);
        if (_btmWin != null) _btmWin.SetActive(bottomWon);
        if (_topWin != null) _topWin.SetActive(topWon);

        CardTileBattle[] winnerSlots = bottomWon ? _bottomCardSlots : topWon ? _topCardSlots : null;
        MarkSurvivors(winnerSlots);
        HideAttackEffect();

        if (mascotChatUI == null || data.Winner == null) return;

        // GameResultWinner carries no username of its own — resolve via whichever side
        // actually won (already known above) so this prefers BottomDisplayName/
        // TopDisplayName the same way every other name in this class now does, falling back
        // to a shortened wallet only if neither side matched (shouldn't happen once bottomWon
        // /topWon is true, but a spectator client with a stale Bottom/Top split is possible).
        string winnerName = bottomWon ? data.BottomDisplayName
            : topWon ? data.TopDisplayName
            : StringFormat.ShortenWallet(data.Winner.WalletAddress);

        bool showedGameResult = mascotChatUI.ShowMessage("game_result", new Dictionary<string, string>
        {
            ["player_name"] = winnerName,
        });

        if (showedGameResult) await WaitBounded(mascotChatUI.WaitForMessageFinishedAsync(), "game_result chat line");

        if (mascotSpine == null) return;

        RectTransform mascotRect = mascotSpine.transform as RectTransform;
        Vector3 originalWorldPosition = default;
        Vector3 originalScale = default;
        bool hasMascotRect = mascotRect != null && _mascotCenterTarget != null;
        if (hasMascotRect)
        {
            originalWorldPosition = mascotRect.position;
            originalScale = mascotRect.localScale;
            Vector3 targetPosition = _mascotCenterTarget.position + (Vector3)_mascotCenterOffset;
            await WaitBounded(TweenMascotRect(mascotRect, targetPosition, originalScale * _mascotCenterScaleMultiplier), "mascot end-game highlight tween");
            CollectDeadSpinesToMascot(targetPosition, mascotRect);
        }

        var tcs = new UniTaskCompletionSource();
        mascotSpine.PlayOnce("end game", onComplete: () => tcs.TrySetResult());
        await WaitBounded(tcs.Task, "\"end game\" Spine animation");

        // Mascot is done for this match once "end game" finishes — no "idle wave" follow-up, it
        // just disappears (SetActive(false)) instead. Snaps the rect back to wherever it started
        // (not tweened — it's about to be invisible anyway) so a later match's ShowResult doesn't
        // reactivate it already sitting at this one's centered/bigger highlight position.
        mascotSpine.gameObject.SetActive(false);
        if (hasMascotRect)
        {
            mascotRect.position = originalWorldPosition;
            mascotRect.localScale = originalScale;
        }
    }

    /// <summary>
    /// Sends every currently-Dead slot's Dead (Spine) (both boards) flying to worldPosition +
    /// _deadSpineCollectOffset (worldPosition is the same point mascotSpine just tweened to) over
    /// _deadSpineCollectDuration — called once the mascot's own move-to-center tween finishes, so the
    /// eliminated cards visibly collect toward the mascot right as it takes its end-game highlight
    /// spot, instead of both moves fighting for the player's attention at once. No-ops per slot for
    /// anything still alive (CardTileBattle.SetDeadSpineMoveTo's own IsDead guard) or without a Dead
    /// (Spine) assigned. Each slot's Dead (Spine) GameObject deactivates once it lands (onComplete)
    /// rather than sitting visibly on top of the mascot forever — this is the match's last use of it,
    /// so nothing re-shows it this match (CardTileBattle.ClearOutcome restores it for the next one).
    /// Each is reparented next to mascotRect (just behind it, under the same parent) for the flight,
    /// so a slot's own masks/draw order can't clip it or hide it behind the mascot's layer.
    /// </summary>
    private void CollectDeadSpinesToMascot(Vector3 worldPosition, RectTransform mascotRect)
    {
        Vector3 destination = worldPosition + (Vector3)_deadSpineCollectOffset;
        CollectDeadSpinesToMascot(_topCardSlots, destination, mascotRect);
        CollectDeadSpinesToMascot(_bottomCardSlots, destination, mascotRect);
    }

    private void CollectDeadSpinesToMascot(CardTileBattle[] slots, Vector3 worldPosition, RectTransform mascotRect)
    {
        if (slots == null) return;
        Transform flyParent = mascotRect != null ? mascotRect.parent : null;
        foreach (var slot in slots)
        {
            if (slot == null) continue;
            // Re-read the mascot's index per slot: each reparent inserts at it, pushing the mascot
            // one further down, so every Dead (Spine) stays behind the mascot.
            int siblingIndex = flyParent != null ? mascotRect.GetSiblingIndex() : -1;
            slot.SetDeadSpineMoveTo(worldPosition, _deadSpineCollectDuration, _deadSpineCollectEase,
                onComplete: () => slot.HideDeadSpine(), flyParent: flyParent, siblingIndex: siblingIndex);
        }
    }

    /// <summary>
    /// Tweens rect's world position/localScale to worldPosition/scale over _mascotCenterTweenDuration —
    /// used by ShowResult to punch mascotSpine's RectTransform to _mascotCenterTarget and bigger while
    /// "end game" plays, then back to wherever it started. World position (DOMove), not anchored
    /// position (DOAnchorPos), deliberately — mascotSpine doesn't share BattleMainUI's parent or a
    /// centered pivot, so an anchored-space (0,0) wouldn't land at the same place _mascotCenterTarget
    /// visually marks; world position sidesteps both. Kills any still-running previous call on this
    /// same field first (e.g. a "result" push retriggering ShowResult before the previous one's tween
    /// finished) rather than letting two tweens fight over the same RectTransform.
    /// </summary>
    private UniTask TweenMascotRect(RectTransform rect, Vector3 worldPosition, Vector3 scale)
    {
        _mascotHighlightTween?.Kill();
        _mascotHighlightTween = DOTween.Sequence()
            .Append(rect.DOMove(worldPosition, _mascotCenterTweenDuration).SetEase(Ease.OutQuad))
            .Join(rect.DOScale(scale, _mascotCenterTweenDuration).SetEase(Ease.OutQuad));

        return UniTask.WaitUntil(() => _mascotHighlightTween == null || !_mascotHighlightTween.IsActive());
    }

    /// <summary>
    /// Awaits task, but gives up after MascotWaitTimeoutSeconds and logs a warning instead of hanging
    /// forever — see that constant's own doc comment for why task can legitimately never complete on
    /// its own. what names which wait timed out, for the log. Swallows task's own exception the same
    /// way a timeout is swallowed here (both are "couldn't finish, move on"), consistent with this
    /// class's callers (ShowResult/PlayEliminationEffectAsync) never expecting an exception out of a
    /// mascot presentation step. Cancellation is the one exception: it rethrows rather than being
    /// swallowed like a timeout/fault, since a caller passing a cancellable task (e.g.
    /// PlayEliminationEffectAsync's own restart guard) relies on that to abort the rest of its
    /// method, exactly as an unguarded await would have.
    /// </summary>
    private static async UniTask WaitBounded(UniTask task, string what)
    {
        int winner = await UniTask.WhenAny(task, UniTask.Delay(TimeSpan.FromSeconds(MascotWaitTimeoutSeconds), DelayType.Realtime));
        if (winner != 0)
        {
            GameLog.LogWarning($"[BattleMainUI] Timed out after {MascotWaitTimeoutSeconds}s waiting for {what} — continuing without it.");
            return;
        }

        try
        {
            await task; // already finished — this only re-observes success/exception, not a second wait
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            GameLog.LogWarning($"[BattleMainUI] {what} failed, continuing: {e.Message}");
        }
    }

    /// <summary>
    /// Announces the wave via "wave_result", plays this wave's elimination effect, then shows a
    /// mascot line once it's done: "last_card" when the elimination just now left one side down
    /// to a single card, "card_out" for a plain elimination (both sides still have more than one
    /// card) — but never "card_out" when this elimination brought a side down to zero, since that
    /// means the match just ended and the "result" push's own "game_result" line owns that moment
    /// instead (per the sheet: card_out is only for while the game "hasn't entered the ended
    /// state yet"). Called by GameSceneUI on every "elimination" push. mascotChatUI/mascotSpine are
    /// owned by GameSceneUI, passed in rather than held as fields here.
    ///
    /// Cancels any still-running previous call before starting — data is the same mutable
    /// _battleMatchData instance GameSceneUI keeps merging every push into, so a still-sleeping
    /// earlier call would otherwise wake up and read whatever the next "elimination" push (or
    /// later) had already merged in by then, instead of the wave it was actually called for. The
    /// server telling the client its own pacing via GameStateEvent.AnimationTiming (currently
    /// unused here) is exactly why a second push arriving before this finishes isn't a
    /// hypothetical — "wave_result"'s own on-screen time (via
    /// MascotChatUI.WaitForMessageFinishedAsync) paces the wait for it below instead of a fixed
    /// delay guess.
    ///
    /// effectAttack is the burst-effect Spine player flanking the mascot (also owned/passed in by
    /// GameSceneUI, same as mascotChatUI/mascotSpine) — disabled by default in the scene,
    /// SetActive(true) after _effectStartDelay (via EnableAttackEffectsDelayedAsync) so its own
    /// _playOnEnable kicks its clip off from frame 0 in step with whatever windup frame
    /// _effectStartDelay is tuned to, rather than the instant "attack" starts, then SetActive(false)
    /// once "attack" hands off to "idle wave" so the next elimination's enable retriggers it instead
    /// of finding it already mid-loop. If "attack" finishes before _effectStartDelay elapses, the
    /// pending enable is cancelled rather than left to fire after the hide. It's also hidden up front
    /// here (a superseded elimination never reaches its own hide), in OnDisable and in ShowResult.
    ///
    /// ApplyEliminationResult (the fixed slot flipping to Dead/the rate bar updating/last_card/
    /// card_out) is timed off whichever visual actually lands last: if a projectile is configured and
    /// there's a card to target, it fires once the projectile has arrived at _projectileFinalPosition
    /// AND finished its _projectileHoldDuration tail there (via FireProjectileDelayedAsync's onArrived)
    /// — not off "attack" itself finishing, since the projectile's own travel/hold time is what the
    /// player is actually watching land on the card.
    /// Falls back to firing it off mascotSpine's "attack"-&gt;"idle wave" transition completing instead
    /// when there's no projectile to wait for (unassigned _projectile/_projectileFinalPosition, or no
    /// EliminatedCard on this push), so the result still applies even with no projectile configured.
    /// </summary>
    public async UniTaskVoid PlayEliminationEffectAsync(BattleMatchData data, MascotChatUI mascotChatUI, SpineAnimationPlayer mascotSpine, SpineAnimationPlayer effectAttack = null)
    {
        // Whatever an effect this push supersedes (or any missed push) never got to apply, apply
        // now — everything but this push's own card, which this run animates (see
        // MarkEliminatedCardsDead).
        MarkEliminatedCardsDead(data, exceptMint: data?.EliminatedCard?.Mint);

        _eliminationEffectCts?.Cancel();
        _eliminationEffectCts = new CancellationTokenSource();
        var token = _eliminationEffectCts.Token;
        _eliminationEffectDone?.TrySetResult();
        _eliminationEffectDone = new UniTaskCompletionSource();

        // A previous elimination superseded mid-attack never reaches its own hide below, and the
        // effect has to start inactive for its _playOnEnable to retrigger from frame 0.
        HideAttackEffect();
        _effectAttack = effectAttack;

        if (SoundManager.HasInstance) SoundManager.Instance.PlaySFX(SoundKey.mascot_attack);

        bool showedWaveResult = mascotChatUI != null && data != null && mascotChatUI.ShowMessage("wave_result", new Dictionary<string, string>
        {
            ["wave_number"] = data.Wave.ToString(),
        });

        if (showedWaveResult) await WaitBounded(mascotChatUI.WaitForMessageFinishedAsync(token), "wave_result chat line");

        if (mascotSpine == null)
        {
            ApplyEliminationResult(data, mascotChatUI, token);
            return;
        }

        bool willFireProjectile = data?.EliminatedCard != null && _projectileFinalPosition != null;

        // The effect's lifetime ends with "attack" even if _effectStartDelay hasn't elapsed yet —
        // cancelling effectCts there stops a late enable from leaving it on after the hide.
        var effectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        EnableAttackEffectsDelayedAsync(effectAttack, effectCts.Token).Forget();

        mascotSpine.PlayTransition("attack", "idle wave", true,
            onTransitionComplete: () =>
            {
                effectCts.Cancel();
                effectCts.Dispose();
                if (effectAttack != null) effectAttack.gameObject.SetActive(false);
                if (!willFireProjectile) ApplyEliminationResult(data, mascotChatUI, token);
            });

        if (willFireProjectile)
        {
            Vector3 startPosition = mascotSpine.transform.position + (Vector3)_projectileStartOffset;
            FireProjectileDelayedAsync(startPosition, _projectileFinalPosition.position, token,
                onArrived: () => ApplyEliminationResult(data, mascotChatUI, token)).Forget();
        }
    }

    /// <summary>
    /// Waits _projectileStartDelay (if any) after "attack" has already started playing, then calls
    /// FireProjectile — kept as a separate fire-and-forget step (not awaited by PlayEliminationEffectAsync
    /// itself) so a nonzero delay doesn't push back onArrived/the rest of the elimination flow, which is
    /// now timed off the projectile's own arrival rather than the Spine transition. Cancels the same way
    /// everything else in PlayEliminationEffectAsync does off token — a newer "elimination" push arriving
    /// mid-delay (or mid-flight) must stop this stale launch (and its onArrived) from firing at a target
    /// the fresher push already moved past, same reasoning as ApplyEliminationResult's own token check.
    /// </summary>
    private async UniTaskVoid FireProjectileDelayedAsync(Vector3 fromWorldPosition, Vector3 toWorldPosition, CancellationToken token, Action onArrived = null)
    {
        if (_projectileStartDelay > 0f)
        {
            await UniTask.Delay(TimeSpan.FromSeconds(_projectileStartDelay), cancellationToken: token);
        }

        if (token.IsCancellationRequested) return;
        FireProjectile(fromWorldPosition, toWorldPosition, onArrived);
    }

    /// <summary>
    /// Waits _effectStartDelay (if any) — its own knob, separate from _projectileStartDelay, since
    /// the burst effect and the projectile don't necessarily want to pop on the same windup frame
    /// — then enables effectAttack. Cancels the same way FireProjectileDelayedAsync does off token —
    /// a newer "elimination" push superseding this one mid-delay must stop this stale enable from
    /// firing at all, same reasoning as everywhere else in PlayEliminationEffectAsync gated on token.
    /// </summary>
    private async UniTaskVoid EnableAttackEffectsDelayedAsync(SpineAnimationPlayer effectAttack, CancellationToken token)
    {
        if (_effectStartDelay > 0f)
        {
            await UniTask.Delay(TimeSpan.FromSeconds(_effectStartDelay), cancellationToken: token);
        }

        if (token.IsCancellationRequested) return;
        if (effectAttack != null) effectAttack.gameObject.SetActive(true);
    }

    /// <summary>
    /// Moves _projectile (whatever visual it is — this only touches its Transform) from fromWorldPosition
    /// to toWorldPosition, and scales it from _projectileStartScale to _projectileFinalScale, both over
    /// _projectileTravelDuration, then keeps it active at toWorldPosition for _projectileHoldDuration
    /// more before deactivating it — fired (after _projectileStartDelay, via FireProjectileDelayedAsync)
    /// alongside PlayEliminationEffectAsync's "attack" transition, targeting _projectileFinalPosition
    /// rather than wherever this wave's EliminatedCard actually sits on the board.
    /// onArrived fires after the move completes AND the trailing _projectileHoldDuration elapses (right
    /// as the projectile deactivates) — PlayEliminationEffectAsync uses it to time ApplyEliminationResult
    /// off the projectile actually finishing its hold on the card, not merely arriving. Fires immediately,
    /// synchronously, if _projectile isn't assigned — there's no visual to wait on, but the elimination
    /// result still has to apply. Kills any still-running previous
    /// move/scale/deactivate tween first (e.g. a "result" push arriving mid-flight cancels
    /// _eliminationEffectCts but doesn't touch these tweens on its own), same idiom as
    /// _mascotHighlightTween/TweenMascotRect.
    /// </summary>
    private void FireProjectile(Vector3 fromWorldPosition, Vector3 toWorldPosition, Action onArrived = null)
    {
        if (_projectile == null)
        {
            onArrived?.Invoke();
            return;
        }

        _projectileTween?.Kill();
        _projectileScaleTween?.Kill();
        _projectileDeactivateTween?.Kill();
        _projectile.position = fromWorldPosition;
        _projectile.localScale = _projectileStartScale;
        _projectile.gameObject.SetActive(true);
        _projectileTween = _projectile.DOMove(toWorldPosition, _projectileTravelDuration)
            .SetEase(Ease.InQuad)
            .OnComplete(() =>
            {
                _projectileDeactivateTween = DOVirtual.DelayedCall(_projectileHoldDuration, () =>
                {
                    _projectile.gameObject.SetActive(false);
                    onArrived?.Invoke();
                });
            });
        _projectileScaleTween = _projectile.DOScale(_projectileFinalScale, _projectileTravelDuration)
            .SetEase(Ease.InQuad);
    }

    /// <summary>
    /// The rest of PlayEliminationEffectAsync, run once whichever visual PlayEliminationEffectAsync
    /// is actually waiting on has landed — the projectile arriving at _projectileFinalPosition (via
    /// FireProjectile's onArrived) when one was fired for this elimination, or "attack" finishing its
    /// transition to "idle wave" (via PlayTransition's onTransitionComplete) as the fallback when no
    /// projectile was — instead of the instant PlayEliminationEffectAsync was first called. Keeps the
    /// fixed slot flipping to Dead/the rate bar updating/last_card/card_out in step with whichever of
    /// those two the player is actually watching land, not with when it merely started. Guarded by
    /// token since this fires from a callback outside the cancelable await chain above — a newer
    /// "elimination" push cancelling _eliminationEffectCts and restarting this method (see class doc
    /// comment) must stop this stale run from applying data a fresher push already superseded, same
    /// as the token already does for the "attack"/projectile calls above it.
    /// </summary>
    private void ApplyEliminationResult(BattleMatchData data, MascotChatUI mascotChatUI, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        // Not cancelled, so this is the current effect — it has landed (see ShowResult's wait).
        _eliminationEffectDone?.TrySetResult();

        if (data != null)
        {
            UpdateEliminatedCard(data);
            UpdateWinChance(data);
        }

        if (mascotChatUI == null || data == null) return;

        if (data.TryGetLastCardInfo(out var lastCardPlayerName, out var lastCardName))
        {
            mascotChatUI.ShowMessage("last_card", new Dictionary<string, string>
            {
                ["player_name"] = lastCardPlayerName,
                ["card_name"] = lastCardName,
            });
        }
        else if (data.EliminatedCard != null)
        {
            // var (bottomRemaining, topRemaining) = data.GetRemainingCardCounts();
            // bool matchEnded = bottomRemaining == 0 || topRemaining == 0;
            // if (matchEnded) return;

            mascotChatUI.ShowMessage("card_out", new Dictionary<string, string>
            {
                ["player_name"] = data.EliminatedCardOwnerDisplayName(),
                ["card_name"] = data.EliminatedCard.Name,
            });
        }
    }

    /// <summary>Marks every populated slot in slots not already Dead as Survived — see ShowResult. By the time a "result" push arrives, every mid-match casualty has already been flipped to Dead via MarkDead/UpdateEliminatedCards, so anything still standing on the winner's own board is by definition a survivor.</summary>
    private static void MarkSurvivors(CardTileBattle[] slots)
    {
        if (slots == null) return;

        foreach (var slot in slots)
        {
            if (slot != null && !string.IsNullOrEmpty(slot.TokenId) && !slot.IsDead)
                slot.ShowSurvived();
        }
    }

    /// <summary>Applies an "elimination" push's winChance (e.g. {"p1": 57, "p2": 43}) to both sides' rate text/image, mapping raw p1/p2 onto Bottom/Top via BottomIsP2. No-ops if data/WinChance is missing.</summary>
    private void UpdateWinChance(BattleMatchData data)
    {
        var winChance = data?.WinChance;
        if (winChance == null) return;

        int? bottomPercent = data.BottomIsP2 ? winChance.P2 : winChance.P1;
        int? topPercent = data.BottomIsP2 ? winChance.P1 : winChance.P2;

        _redSide?.SetRateValue(bottomPercent);
        _blueSide?.SetRateValue(topPercent);
        UpdateVsIconPosition(bottomPercent);
    }

    /// <summary>
    /// Slides VsIcon horizontally to the boundary between RedRate's (bottom) and BlueRate's (top)
    /// fills — RedRate fills from the left, BlueRate from the right (see prefab), so that
    /// boundary sits at -halfWidth + width*bottomPercent/100, i.e. dead center (0) at 50/50 and
    /// toward Blue's side as Red's share grows. width alone is _redSide's own RateImage rect
    /// width (550 in the prefab) — using it directly as the travel span moves VsIcon's *center*
    /// that full distance, so at the 0%/100% extremes VsIcon's own body (150 wide, scaled 0.8 ==
    /// 120 rendered) oversteps past RedRate/BlueRate's edges instead of staying within them.
    /// Subtracting VsIcon's own rendered width (anchoredPosition lives in the parent's space, so
    /// the icon's own localScale — unlike its parent chain's, already 1 here — has to be applied
    /// manually) from width keeps its edges inside the bar at every percentage. No-ops without a
    /// bottomPercent or a usable RateImage width.
    /// </summary>
    private void UpdateVsIconPosition(int? bottomPercent)
    {
        if (!bottomPercent.HasValue || _vsIcon == null) return;

        float width = _redSide?.RateImageWidth ?? 0f;
        if (width <= 0f) return;

        float iconWidth = _vsIcon.rectTransform.rect.width * _vsIcon.rectTransform.localScale.x;
        float travelWidth = Mathf.Max(width - iconWidth, 0f);

        var pos = _vsIcon.rectTransform.anchoredPosition;
        pos.x = travelWidth * (bottomPercent.Value - 50) / 100f;
        _vsIcon.rectTransform.anchoredPosition = pos;
    }
}
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor-only dev utility — builds GameStateEvent objects directly in code (no hand-written JSON,
/// no JsonConvert round-trip) for a full 4v4 PvP match: state -> countdown -> 3 elimination waves ->
/// result, every push 7 real seconds apart matching the server's own animationTiming.
/// nextWaveDelayMs (7000ms). Dispatches through MatchManager.HandleGameState via reflection
/// (private on that class — no test hook added to production code), exercising the exact same
/// GameStateEvent -> BattleMatchData -> BattleMainUI/GameSceneUI/PvpBattleUI path a real socket
/// push would. Play Mode only, and only useful once GameScene is the active/playing scene (see
/// GameScene.Start()); MatchManager.Initialize() not having a live NetworkManager doesn't matter
/// here since HandleGameState itself never touches the socket.
///
/// "Mine" (the bottom side) is decided by PvpBattleUI.HandleGameStateEvent/BattleMatchData.
/// FromGameStateSnapshot matching each player's walletAddress against GameManager.Instance.
/// UserProfile.WalletAddress — NOT a fixed p1/p2 mapping. So p1 here is assigned the real
/// logged-in test session's wallet/userId (read at dispatch time) so it renders at the bottom;
/// if no profile is loaded it falls back to a fake wallet (and only works via BattleMatchData's
/// no-match spectator fallback, which also defaults bottom to p1). p2 is always a synthetic fake
/// opponent. Elimination order is scripted so p1 (mine) is the sole survivor and wins.
/// </summary>
public static class FakeGameStateMenu
{
    private const string GameId = "a5a64883-0e97-4de2-bd48-97f72d244668";
    private const string MatchId = "e602e56e-81c9-4837-9608-433959348bd4";

    private const string FakeOpponentWallet = "11111111111111111111111111111111";
    private const string FakeOpponentUserId = "afaf0dc3-7831-41b7-a856-b6ad96ad38a9";
    private const string FakeOpponentUsername = "Fake Opponent";
    private const string FakeMyWalletFallback = "FkRadBC9h9ZvVMiK3ULeMHZV9bWusFjEdGXYLdSsJQCQ";
    private const string FakeMyUserIdFallback = "7c3c4892-ca5e-4a38-a78f-965959a5a168";

    private class FakeCard
    {
        public string Mint;
        public string Name;
        public string InsuredValue;
        public string OwnerUserId;
        public string Side;
        public int Position;
        public string ImageUrl;
    }

    /// <summary>
    /// file:// URIs for every non-.meta file under Assets/Editor/TestImage, built once and reused —
    /// ImageCache.GetOrDownload loads via UnityWebRequestTexture.GetTexture, which supports file://
    /// URLs natively, so these load exactly like a real download would with no ImageCache changes.
    /// Editor-only folder, so this whole flow only ever matters in Play Mode inside the Editor.
    /// </summary>
    private static List<string> _testImageUrls;

    /// <summary>Picks one random test image's file:// URI, so each FakeCard gets its own image assigned once at creation (not re-rolled per push/conversion) — empty if Assets/Editor/TestImage doesn't exist or has no files.</summary>
    private static string RandomTestImageUrl()
    {
        if (_testImageUrls == null)
        {
            _testImageUrls = new List<string>();
            string folder = Path.Combine(Application.dataPath, "Editor", "TestImage");
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder))
                {
                    if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    _testImageUrls.Add(new Uri(file).AbsoluteUri);
                }
            }
        }

        return _testImageUrls.Count > 0 ? _testImageUrls[UnityEngine.Random.Range(0, _testImageUrls.Count)] : "";
    }

    /// <summary>Dispatches the state -> countdown -> elimination x3 -> result pushes in order, 7 real seconds apart between countdown->elimination and elimination->elimination/result — matching the server's own animationTiming.nextWaveDelayMs (7000ms) exactly — so the whole 4v4 flow can be watched play out at real pacing, ending with "my" side as the sole surviving card and winner.</summary>
    [MenuItem("AGameTools/Debug/Simulate Full Match Sequence (7s apart)")]
    private static void SimulateFullMatchSequence()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning(
                "[FakeGameStateMenu] Enter Play Mode first — MatchManager only means something at runtime.");
            return;
        }

        RunFullMatchSequence().Forget();
    }

    /// <summary>Waves already played before a resumed match's first push — see SimulateResumedMatchSequence.</summary>
    private const int ResumeAlreadyEliminatedCount = 2;

    /// <summary>Beat between a resumed match's catch-up "state" push and its first live wave — a reconnecting client lands somewhere inside the server's 7s wave gap, not right at its start, and this leaves the resynced board (2 slots already Dead) visible for a moment before the next elimination plays.</summary>
    private const float ResumeFirstWaveDelaySeconds = 2f;

    /// <summary>Same 4v4 match, elimination order, 7s pacing and result as SimulateFullMatchSequence, but picked up mid-game as if the client had hung/reconnected: no "starting" state or countdown — the first push is an "eliminating" "state" resync whose EliminatedCards already carries the first ResumeAlreadyEliminatedCount waves' cards (p2's card 4, then my card 4), then the remaining waves play out live from there.</summary>
    [MenuItem("AGameTools/Debug/Simulate Resumed Match Sequence (2 eliminated, 7s apart)")]
    private static void SimulateResumedMatchSequence()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning(
                "[FakeGameStateMenu] Enter Play Mode first — MatchManager only means something at runtime.");
            return;
        }

        RunFullMatchSequence(ResumeAlreadyEliminatedCount).Forget();
    }

    /// <summary>resumeAfterWaves = 0 plays the whole match from its "starting" state + countdown; &gt; 0 skips both and instead opens with a mid-game "state" resync that already has the first resumeAfterWaves waves eliminated.</summary>
    private static async UniTaskVoid RunFullMatchSequence(int resumeAfterWaves = 0)
    {
        if (!GameManager.HasInstance)
        {
            Debug.LogWarning("[FakeGameStateMenu] No GameManager instance — is BootstrapScene's persistent-singleton set up in this session?");
            return;
        }

        // PvpBattleUI re-reads GameManager.Instance.UserProfile.WalletAddress live on every push
        // (not something this fixture can hand it directly), so if no real/test login has run this
        // session that field is "" and every wallet match — bottom-vs-top AND WinPopup/LosePopup-vs-
        // spectator alike — would fail no matter what wallet we put in our own JSON. Inject a fake
        // profile directly (same reflection-based test-double approach Dispatch() already uses for
        // HandleGameState) only when none is loaded yet, so this menu works standalone in GameScene
        // without going through the real Login flow first; a real logged-in profile is left alone
        // and used as "mine" instead.
        string myWallet = GameManager.Instance.UserProfile?.WalletAddress;
        string myUserId = GameManager.Instance.UserProfile?.Id;
        string myUsername = GameManager.Instance.UserProfile?.Username;
        if (string.IsNullOrEmpty(myWallet))
        {
            myWallet = FakeMyWalletFallback;
            myUserId = FakeMyUserIdFallback;
            myUsername = "You";

            var userProfileField = typeof(GameManager).GetField("_userProfile", BindingFlags.NonPublic | BindingFlags.Instance);
            userProfileField.SetValue(GameManager.Instance, new UserProfile { Id = myUserId, WalletAddress = myWallet, Username = myUsername });
            Debug.LogWarning("[FakeGameStateMenu] No logged-in UserProfile.WalletAddress found — injected a fake UserProfile into GameManager so PvpBattleUI's live wallet checks treat \"my\" side as the bottom/winner instead of falling into the spectator branch.");
        }

        var myCards = new List<FakeCard>
        {
            new FakeCard { Mint = "E936hjjp5oJgeNSiUXHc2TjwPA154eQviCC7ri9cQtLz", Name = "Fake P1 Card 1", InsuredValue = "78.000000", OwnerUserId = myUserId, Side = "p1", Position = 0, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP1Mint22222222222222222222222222222222", Name = "Fake P1 Card 2", InsuredValue = "50.000000", OwnerUserId = myUserId, Side = "p1", Position = 1, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP1Mint33333333333333333333333333333333", Name = "Fake P1 Card 3", InsuredValue = "50.000000", OwnerUserId = myUserId, Side = "p1", Position = 2, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP1Mint44444444444444444444444444444444", Name = "Fake P1 Card 4", InsuredValue = "50.000000", OwnerUserId = myUserId, Side = "p1", Position = 3, ImageUrl = RandomTestImageUrl() },
        };
        var opponentCards = new List<FakeCard>
        {
            new FakeCard { Mint = "8Bck7ocbo2pfvFksk23ErcEsAi6J9JNjYCqwHsMR4U3J", Name = "Fake P2 Card 1", InsuredValue = "78.000000", OwnerUserId = FakeOpponentUserId, Side = "p2", Position = 0, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP2Mint22222222222222222222222222222222", Name = "Fake P2 Card 2", InsuredValue = "50.000000", OwnerUserId = FakeOpponentUserId, Side = "p2", Position = 1, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP2Mint33333333333333333333333333333333", Name = "Fake P2 Card 3", InsuredValue = "50.000000", OwnerUserId = FakeOpponentUserId, Side = "p2", Position = 2, ImageUrl = RandomTestImageUrl() },
            new FakeCard { Mint = "FakeP2Mint44444444444444444444444444444444", Name = "Fake P2 Card 4", InsuredValue = "50.000000", OwnerUserId = FakeOpponentUserId, Side = "p2", Position = 3, ImageUrl = RandomTestImageUrl() },
        };
        var allCards = myCards.Concat(opponentCards).ToList();

        List<GamePlayerSlot> BuildPlayers() => new List<GamePlayerSlot>
        {
            new GamePlayerSlot { WalletAddress = myWallet, Side = "p1", Username = myUsername, Cards = myCards.Select(ToTableCard).ToList() },
            new GamePlayerSlot { WalletAddress = FakeOpponentWallet, Side = "p2", Username = FakeOpponentUsername, Cards = opponentCards.Select(ToTableCard).ToList() },
        };

        // Eliminates the opponent's 3 fakes and my 2 fakes, leaving p2's real card and my real
        // card; the final wave takes p2's last card so my position-0 card is the sole survivor.
        var eliminationOrder = new List<FakeCard>
        {
            opponentCards[3], myCards[3], opponentCards[2], myCards[2], opponentCards[1], myCards[1], opponentCards[0],
        };

        var alive = new List<FakeCard>(allCards);
        var eliminatedSoFar = new List<FakeCard>();
        resumeAfterWaves = Mathf.Clamp(resumeAfterWaves, 0, eliminationOrder.Count - 1);

        if (resumeAfterWaves == 0)
        {
            Dispatch(new GameStateEvent
            {
                Type = "state",
                GameId = GameId,
                TableId = GameId,
                Mode = "PVP",
                Status = "starting",
                MatchId = MatchId,
                HashedServerSeed = "b9156a1f134bb89d68a4ea101383b86c56db65efabc37b6ebf3256843fd70bcc",
                Nonce = "0",
                Wave = 0,
                Players = BuildPlayers(),
                EliminatedCards = new List<GameEliminatedCard>(),
                RemainingCards = allCards.Select(ToJToken).ToList(),
                // WinChance is documented as an "elimination"-only field on the wire, but
                // BattleMainUI.RefreshFromSnapshot's init=true ("state") path already calls
                // UpdateWinChance too — leaving this unset just means the rate bar stays blank
                // until the first elimination arrives 7s later. Seed it here with the even 50/50
                // an equal 4v4 starting hand actually is, so the bar shows something from the very
                // first push instead of appearing to pop in out of nowhere on wave 1.
                WinChance = new PvpWinChance { P1 = WinChancePercent(allCards, "p1"), P2 = WinChancePercent(allCards, "p2") },
            });
            await UniTask.Delay(TimeSpan.FromSeconds(0.01));

            Dispatch(new GameStateEvent
            {
                Type = "countdown",
                GameId = GameId,
                Phase = "game_start",
                SecondsRemaining = 5,
                Wave = 1,
                StartsAt = DateTime.UtcNow.ToString("o"),
            });
            await UniTask.Delay(TimeSpan.FromSeconds(5));
        }
        else
        {
            foreach (var c in eliminationOrder.Take(resumeAfterWaves))
            {
                alive.Remove(c);
                eliminatedSoFar.Add(c);
            }

            // What a reconnecting client's first push looks like mid-match: a full "state" resync,
            // already "eliminating", whose cumulative EliminatedCards marks the earlier waves' slots
            // Dead in one shot (BattleMainUI.UpdateEliminatedCards) with no elimination effect for
            // them. WinChance seeded for the same reason as the fresh-start push above.
            Dispatch(new GameStateEvent
            {
                Type = "state",
                GameId = GameId,
                TableId = GameId,
                Mode = "PVP",
                Status = "eliminating",
                MatchId = MatchId,
                HashedServerSeed = "b9156a1f134bb89d68a4ea101383b86c56db65efabc37b6ebf3256843fd70bcc",
                Nonce = "0",
                Wave = resumeAfterWaves,
                Players = BuildPlayers(),
                EliminatedCards = eliminatedSoFar.Select(c => ToEliminatedCard(c, "eliminated")).ToList(),
                RemainingCards = alive.Select(ToJToken).ToList(),
                WinChance = new PvpWinChance { P1 = WinChancePercent(alive, "p1"), P2 = WinChancePercent(alive, "p2") },
            });
            Debug.Log($"[FakeGameStateMenu] Resumed mid-match after {resumeAfterWaves} waves.");
            await UniTask.Delay(TimeSpan.FromSeconds(ResumeFirstWaveDelaySeconds));
        }

        for (int i = resumeAfterWaves; i < eliminationOrder.Count; i++)
        {
            var eliminated = eliminationOrder[i];

            // BattleMatchData.EliminatedCards (the cumulative list TryGetLastCardInfo/
            // GetRemainingCardCounts use to detect "one card left"/"match just ended") is only
            // ever refreshed from a "state"-type push, never accumulated across "elimination"
            // pushes (see BattleMatchData.MergeFrom) — the real server evidently keeps this in
            // sync with its own periodic state resyncs. Resync BEFORE removing/recording this
            // wave's own card below, so EliminatedCards only covers waves 1..i — not i+1 yet —
            // the same "lag exactly one card behind mid-wave" window EliminatedMints' own doc
            // comment describes. Dispatched first (not after) so the state push's bulk,
            // immediate UpdateEliminatedCards never marks THIS wave's card Dead ahead of the
            // "elimination" push's own effect-timed UpdateEliminatedCard call
            // (PlayEliminationEffectAsync flips it in step with the last_card/card_out mascot
            // line — a resync that already included this wave's card would front-run that and
            // spoil the reveal once that TODO effect delay is implemented).
            Dispatch(new GameStateEvent
            {
                Type = "state",
                GameId = GameId,
                TableId = GameId,
                Mode = "PVP",
                Status = "eliminating",
                MatchId = MatchId,
                HashedServerSeed = "b9156a1f134bb89d68a4ea101383b86c56db65efabc37b6ebf3256843fd70bcc",
                Nonce = "0",
                Wave = i,
                Players = BuildPlayers(),
                EliminatedCards = eliminatedSoFar.Select(c => ToEliminatedCard(c, "eliminated")).ToList(),
                RemainingCards = alive.Select(ToJToken).ToList(),
            });

            alive.Remove(eliminated);
            eliminatedSoFar.Add(eliminated);

            Dispatch(new GameStateEvent
            {
                Type = "elimination",
                GameId = GameId,
                Wave = i + 1,
                EliminatedCard = ToEliminatedCard(eliminated, "eliminated"),
                RemainingCards = alive.Select(ToJToken).ToList(),
                WinChance = new PvpWinChance { P1 = WinChancePercent(alive, "p1"), P2 = WinChancePercent(alive, "p2") },
                Weights = new List<GameCardWeight>(),
                AnimationTiming = new GameAnimationTiming { DurationMs = 7000, NextWaveDelayMs = 7000, NextWaveAt = DateTime.UtcNow.AddSeconds(7).ToString("o"), Easing = "ease-out" },
            });
            await UniTask.Delay(TimeSpan.FromSeconds(7));
        }

        var survivor = alive.Single();
        Debug.Log($"[FakeGameStateMenu] Sole survivor after {eliminationOrder.Count} waves: {survivor.Mint} ({survivor.Side}).");

        // WinningCards is the opponent's captured hand, not the winner's own surviving card — see
        // BattleMainUI.ShowResult's own doc comment ("the opposite of what it sounds like").
        Dispatch(new GameStateEvent
        {
            Type = "result",
            GameId = GameId,
            MatchId = MatchId,
            Winner = new GameResultWinner
            {
                WalletAddress = myWallet,
                WinningCards = opponentCards.Select(c => ToEliminatedCard(c, "eliminated")).ToList(),
                TotalPoolValue = "456",
                NetWinnings = "433.200000",
                RakeEstimate = "22.800000",
                WinnerUserId = myUserId,
            },
            Loser = new GameResultLoser { WalletAddress = FakeOpponentWallet },
            ServerSeed = "848708fe3432d453aa2ac3dbed039da5524037b28a87c005964f33cd687adb1f",
            FinalSeed = "d530ad636ce5ec3acb29d1a11e310a807417cf01c488201aff4c74680bc7f151",
            EliminationLog = eliminationOrder.Select((c, i) => (JToken)JObject.FromObject(new { wave = i + 1, cardMint = c.Mint, owner = c.Side })).ToList(),
            P1PlayerSeed = "eb096c66eb5ba840bdf8922545f84c4cd576a3be27a12d7d2f38343f24fe38ca",
            P2PlayerSeed = "fa8b8c7b00ebbb3cbbebbb596879ab916017c1443faedd74bc1aa789a459d548",
        });
    }

    private static PvpTableCard ToTableCard(FakeCard c) => new PvpTableCard
    {
        CardMint = c.Mint,
        Name = c.Name,
        ImageUrl = c.ImageUrl,
        InsuredValue = c.InsuredValue,
        Alive = true,
    };

    private static GameEliminatedCard ToEliminatedCard(FakeCard c, string status) => new GameEliminatedCard
    {
        Mint = c.Mint,
        Name = c.Name,
        ImageUrl = c.ImageUrl,
        InsuredValue = c.InsuredValue,
        OwnerUserId = c.OwnerUserId,
        Status = status,
        Position = c.Position,
        Owner = c.Side,
    };

    private static JToken ToJToken(FakeCard c) => JObject.FromObject(new
    {
        cardMint = c.Mint,
        name = c.Name,
        imageUrl = c.ImageUrl,
        insuredValue = c.InsuredValue,
        ownerUserId = c.OwnerUserId,
        status = "alive",
        position = c.Position,
        side = c.Side,
    });

    private static int WinChancePercent(List<FakeCard> alive, string side)
    {
        if (alive.Count == 0) return 0;
        return Mathf.RoundToInt(100f * alive.Count(c => c.Side == side) / alive.Count);
    }

    private static void Dispatch(GameStateEvent evt)
    {
        var handleGameState = typeof(MatchManager).GetMethod("HandleGameState", BindingFlags.NonPublic | BindingFlags.Instance);
        handleGameState.Invoke(MatchManager.Instance, new object[] { evt });

        Debug.Log($"[FakeGameStateMenu] Dispatched fake game:state \"{evt.Type}\" push through MatchManager.");
    }
}

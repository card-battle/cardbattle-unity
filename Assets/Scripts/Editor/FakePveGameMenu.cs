using System;
using System.Reflection;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor-only dev utility — mirrors FakeGameStateMenu's own shape for the PvE equivalent, but
/// every JSON constant below is FABRICATED to match Docs/PostmanDoc/Endpoint-Design.xlsx's "PvE
/// Flow" sheet (the source-of-truth spec), not a captured real server response
/// (unlike FakeGameStateMenu's own PvP sequence — no real pve:game session has been captured
/// yet). Mint/seed/gameId values are made up placeholders, not real Solana addresses.
///
/// Dispatches pushes through PveMatchManager.HandlePveGame via reflection (private on that
/// class — no test hook added to production code), exercising the exact same PveGameEvent ->
/// PveBattleMatchData -> BattleMainUI/PopupFairness path a real socket push would. Play Mode
/// only. EnsureBattleStarted() finds the scene's PveBattleUI (see GameScene.unity's own
/// PveBattleUI GameObject) and calls StartMatch itself if it isn't already active, so this works
/// even without going through the real QuickPlay wizard flow first — same "skip the real flow
/// for local UI iteration" role FakeGameStateMenu's own CreateFakeMatch fallback plays for PvP.
/// PveMatchManager.Initialize() not having a live NetworkManager doesn't matter here since
/// HandlePveGame itself never touches the socket, only PveBattleUI's own subscription to it.
///
/// StateJson's own userCards/houseCards carry fake Name values (PR #90 added this field — see
/// PveGameHandCard's doc comment) so ResolveMintToTableCard's wire-preferred branch has something
/// to show even though these mints are otherwise fake and will never resolve via
/// VaultManager.Cards/CardDataCache.AllCards; ImageUrl is left empty (the documented fail-soft
/// value for a catalog miss) rather than fabricated, so cards render with a name but blank image.
/// Good enough to exercise the wave/result/voided pipeline and BattleMainUI's own rendering
/// plumbing, not a full visual test.
/// </summary>
public static class FakePveGameMenu
{
    private const string FakeGameId = "f4ke0000-1111-2222-3333-444455556666";
    private const string FakeGameAddress = "FakeQuickPlayGameAddr1111111111111111111111";

    private const string UserMint1 = "FakeUserMint1111111111111111111111111111111";
    private const string UserMint2 = "FakeUserMint2222222222222222222222222222222";
    private const string HouseMint1 = "FakeHouseMint111111111111111111111111111111";
    private const string HouseMint2 = "FakeHouseMint222222222222222222222222222222";

    private const string StateJson = @"{
  ""type"": ""state"",
  ""gameId"": """ + FakeGameId + @""",
  ""onchainGameAddress"": """ + FakeGameAddress + @""",
  ""gameNumber"": ""128"",
  ""status"": ""IN_PROGRESS"",
  ""phase"": ""IN_PROGRESS"",
  ""currentWave"": 0,
  ""totalWaves"": 3,
  ""userCards"": [
    {""mint"": """ + UserMint1 + @""", ""name"": ""Fake User Card 1"", ""imageUrl"": """", ""fmv"": ""50.000000"", ""alive"": true},
    {""mint"": """ + UserMint2 + @""", ""name"": ""Fake User Card 2"", ""imageUrl"": """", ""fmv"": ""30.000000"", ""alive"": true}
  ],
  ""houseCards"": [
    {""mint"": """ + HouseMint1 + @""", ""name"": ""Fake House Card 1"", ""imageUrl"": """", ""fmv"": ""40.000000"", ""alive"": true},
    {""mint"": """ + HouseMint2 + @""", ""name"": ""Fake House Card 2"", ""imageUrl"": """", ""fmv"": ""35.000000"", ""alive"": true}
  ],
  ""eliminatedCards"": [],
  ""waves"": [],
  ""serverSeedHash"": ""fakeServerSeedHash0000000000000000000000000000000000000000000000"",
  ""nonce"": ""1"",
  ""eosBlockNumber"": ""412345678"",
  ""eosBlockHash"": ""fakeEosBlockHash00000000000000000000000000000000000000000000000"",
  ""winChance"": {""user"": 53, ""house"": 47},
  ""nextWaveAt"": null,
  ""winner"": null,
  ""result"": null
}";

    private const string CountdownJson = @"{
  ""type"": ""countdown"",
  ""gameId"": """ + FakeGameId + @""",
  ""wave"": 0,
  ""secondsRemaining"": 10,
  ""startsAt"": ""2026-08-25T07:00:10.000Z"",
  ""animationTiming"": {""durationMs"": 10000, ""nextWaveDelayMs"": 0, ""nextWaveAt"": ""2026-08-25T07:00:10.000Z""}
}";

    // No draw/totalWeight at the push's own top level — PR #90 moved that per-wave fairness
    // detail into "state"'s own eliminatedCards[]/waves[] instead (see PveGameEvent.Draw's own
    // doc comment), so this fixture matches the current spec by omitting them here too.
    private const string EliminationJson1 = @"{
  ""type"": ""elimination"",
  ""gameId"": """ + FakeGameId + @""",
  ""wave"": 1,
  ""eliminatedCard"": {""mint"": """ + HouseMint2 + @""", ""side"": ""house""},
  ""remainingCards"": [
    {""mint"": """ + UserMint1 + @""", ""side"": ""user""},
    {""mint"": """ + UserMint2 + @""", ""side"": ""user""},
    {""mint"": """ + HouseMint1 + @""", ""side"": ""house""}
  ],
  ""weights"": [],
  ""winChance"": {""user"": 65, ""house"": 35},
  ""animationTiming"": {""durationMs"": 7000, ""nextWaveDelayMs"": 7000, ""nextWaveAt"": ""2026-08-25T07:00:17.000Z""}
}";

    private const string EliminationJson2 = @"{
  ""type"": ""elimination"",
  ""gameId"": """ + FakeGameId + @""",
  ""wave"": 2,
  ""eliminatedCard"": {""mint"": """ + HouseMint1 + @""", ""side"": ""house""},
  ""remainingCards"": [
    {""mint"": """ + UserMint1 + @""", ""side"": ""user""},
    {""mint"": """ + UserMint2 + @""", ""side"": ""user""}
  ],
  ""weights"": [],
  ""winChance"": {""user"": 100, ""house"": 0},
  ""animationTiming"": {""durationMs"": 7000, ""nextWaveDelayMs"": 7000, ""nextWaveAt"": ""2026-08-25T07:00:24.000Z""}
}";

    private const string ResultJson = @"{
  ""type"": ""result"",
  ""gameId"": """ + FakeGameId + @""",
  ""eventId"": ""fake-result-event-0001"",
  ""winner"": ""USER"",
  ""userCards"": [""" + UserMint1 + @""", """ + UserMint2 + @"""],
  ""houseCards"": [""" + HouseMint1 + @""", """ + HouseMint2 + @"""],
  ""serverSeed"": ""fakeServerSeed00000000000000000000000000000000000000000000000000"",
  ""finalSeed"": ""fakeFinalSeed000000000000000000000000000000000000000000000000000"",
  ""eliminationLog"": [
    {""wave"": 1, ""cardMint"": """ + HouseMint2 + @"""},
    {""wave"": 2, ""cardMint"": """ + HouseMint1 + @"""}
  ],
  ""claimable"": true,
  ""potMints"": [""" + HouseMint1 + @""", """ + HouseMint2 + @"""],
  ""rakeUsdc"": ""3.250000"",
  ""totalFmv"": ""155.000000""
}";

    private const string VoidedJson = @"{
  ""type"": ""voided"",
  ""gameId"": """ + FakeGameId + @"""
}";

    /// <summary>Dispatches state -> countdown -> elimination x2 -> result, 2s apart (real timing is 10s countdown / 7s per wave — shortened here for faster iteration, same "watch it play out" spirit as FakeGameStateMenu's own sequence).</summary>
    [MenuItem("AGameTools/Debug/Simulate Full PvE Match Sequence (5s apart)")]
    private static void SimulateFullMatchSequence()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("[FakePveGameMenu] Enter Play Mode first — PveMatchManager only means something at runtime.");
            return;
        }

        RunFullMatchSequence().Forget();
    }

    /// <summary>Dispatches state -> voided, so the "operator cancelled the game" path can be watched without waiting through a full elimination sequence.</summary>
    [MenuItem("AGameTools/Debug/Simulate PvE Match Voided")]
    private static void SimulateVoided()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("[FakePveGameMenu] Enter Play Mode first — PveMatchManager only means something at runtime.");
            return;
        }

        RunVoidedSequence().Forget();
    }

    private static async UniTaskVoid RunFullMatchSequence()
    {
        EnsureBattleStarted();

        Dispatch(StateJson);
        await UniTask.Delay(TimeSpan.FromSeconds(0.1));

        Dispatch(CountdownJson);
        await UniTask.Delay(TimeSpan.FromSeconds(5));

        Dispatch(EliminationJson1);
        await UniTask.Delay(TimeSpan.FromSeconds(5));

        Dispatch(EliminationJson2);
        await UniTask.Delay(TimeSpan.FromSeconds(5));

        Dispatch(ResultJson);
    }

    private static async UniTaskVoid RunVoidedSequence()
    {
        EnsureBattleStarted();

        Dispatch(StateJson);
        await UniTask.Delay(TimeSpan.FromSeconds(1));

        Dispatch(VoidedJson);
    }

    /// <summary>Finds the loaded scene's PveBattleUI (see GameScene.unity) and starts it if it isn't already active — lets this menu exercise the pipeline without going through the real QuickPlay wizard/GameManager.SetPendingPveMatch handoff first. StartMatch already subscribes to PveMatchManager.OnPveGameEvent before calling Initialize(gameId), so that subscription is safe regardless — but Initialize() itself can throw (NetworkManager.On throws if NetworkManager's own socket was never constructed, e.g. no ServerConfig assigned when testing GameScene directly without the real Login boot flow) and an uncaught exception here would otherwise abort this whole UniTaskVoid sequence before a single Dispatch() call runs. Caught and logged rather than left to propagate, since the fake dispatch below never touches the real socket anyway.</summary>
    private static void EnsureBattleStarted()
    {
        var battleUI = UnityEngine.Object.FindAnyObjectByType<PveBattleUI>(FindObjectsInactive.Include);
        if (battleUI == null)
        {
            Debug.LogWarning("[FakePveGameMenu] No PveBattleUI found in the loaded scene — is GameScene the active scene?");
            return;
        }

        if (battleUI.gameObject.activeSelf) return;

        try
        {
            battleUI.StartMatch(FakeGameId, null);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[FakePveGameMenu] StartMatch threw (likely no real NetworkManager/ServerConfig in this test session) — continuing anyway, since PveBattleUI's own OnPveGameEvent subscription already happened before the failing call: {e}");
        }
    }

    private static void Dispatch(string json)
    {
        var evt = JsonConvert.DeserializeObject<PveGameEvent>(json);

        var handlePveGame = typeof(PveMatchManager).GetMethod("HandlePveGame", BindingFlags.NonPublic | BindingFlags.Instance);
        handlePveGame.Invoke(PveMatchManager.Instance, new object[] { evt });

        Debug.Log($"[FakePveGameMenu] Dispatched fake pve:game \"{evt.Type}\" push through PveMatchManager.");
    }
}

using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor-only dev utility — mirrors FakeSystemMessageMenu/FakeGameStateMenu/FakeClaimStateMenu's
/// "dispatch straight through the real UI, bypass the network" approach. Deserializes a
/// pvp:p2-joined payload (see Docs/PostmanDoc/Endpoint-Design.xlsx's "Supporting Events" sheet,
/// row "PvP P2 joined") and invokes BadgeJoinGameUI.HandleP2Joined via reflection (private on
/// that class — no test hook added to production code), exercising the exact same
/// PvpP2JoinedEvent -> ShowEvent -> LoadGame handoff a real socket push would. Play Mode only,
/// and only useful once HomeScene is loaded (BadgeJoinGameUI present in the hierarchy, even
/// while its Bar is inactive).
/// </summary>
public static class FakeBadgeJoinGameMenu
{
    private const string P2JoinedJson = @"{
  ""tableId"": ""ca10a043-fed9-4194-b09b-df268c80e21e"",
  ""totalFmv"": ""300.000000"",
  ""joiner"": {
    ""userId"": ""7c3c4892-ca5e-4a38-a78f-965959a5a168"",
    ""walletAddress"": ""7xKXtg2CW87d97TXJSDpbD5jBkheTqA83TZRuJosgAsU"",
    ""displayName"": ""Alice"",
    ""avatar"": null
  }
}";

    private const string P2JoinedNoNameJson = @"{
  ""tableId"": ""ca10a043-fed9-4194-b09b-df268c80e21e"",
  ""totalFmv"": ""156.000000"",
  ""joiner"": {
    ""userId"": ""afaf0dc3-7831-41b7-a856-b6ad96ad38a9"",
    ""walletAddress"": ""11111111111111111111111111111111"",
    ""displayName"": null,
    ""avatar"": null
  }
}";

    [MenuItem("AGameTools/Debug/Simulate PvP P2 Joined")]
    private static void SimulateP2Joined() => Dispatch(P2JoinedJson);

    [MenuItem("AGameTools/Debug/Simulate PvP P2 Joined (no display name)")]
    private static void SimulateP2JoinedNoName() => Dispatch(P2JoinedNoNameJson);

    private static void Dispatch(string json)
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("[FakeBadgeJoinGameMenu] Enter Play Mode first — BadgeJoinGameUI only means something at runtime.");
            return;
        }

        var ui = Object.FindFirstObjectByType<BadgeJoinGameUI>(FindObjectsInactive.Include);
        if (ui == null)
        {
            Debug.LogError("[FakeBadgeJoinGameMenu] No BadgeJoinGameUI found in the loaded scene — open HomeScene first.");
            return;
        }

        var evt = JsonConvert.DeserializeObject<PvpP2JoinedEvent>(json);
        var handle = typeof(BadgeJoinGameUI).GetMethod("HandleP2Joined", BindingFlags.NonPublic | BindingFlags.Instance);
        handle.Invoke(ui, new object[] { evt });

        Debug.Log($"[FakeBadgeJoinGameMenu] Dispatched fake pvp:p2-joined push through BadgeJoinGameUI (table {evt.TableId}).");
    }
}

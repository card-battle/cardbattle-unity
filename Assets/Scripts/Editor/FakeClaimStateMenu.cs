using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor-only dev utility — mirrors FakeGameStateMenu's own "dispatch straight through the real
/// UI, bypass the network" approach, but unlike that class's verbatim captured payloads, the JSON
/// below is invented: a real GET /pvp/claimable response would essentially never pack every
/// PvpClaimStateCard.Status onto one match (CLAIM shown twice — claimable=true and the
/// already-claimed claimable=false case — plus IN_TABLE/LOST_IN_MATCH/RETURNED/FEE_OFFSET/
/// WITHDRAWN, on both PotCards and OwnStakeCards; see Docs/PostmanDoc/Endpoint-Design.xlsx's
/// "Claim API (REST)" sheet enum table). Calls ClaimDetailViewUI.Show(...) directly, so no
/// login/RestService.GetAllClaimable/HomeScene fetch is needed — just Play Mode with HomeScene
/// loaded (ClaimPopup's ViewDetail node present in the hierarchy, even while inactive).
/// </summary>
public static class FakeClaimStateMenu
{
    private const string ClaimableJson = @"[
  {
    ""matchId"": ""2def834e-189b-4aa7-b2d6-1cb606ea95f6"",
    ""tableId"": ""ca10a043-fed9-4194-b09b-df268c80e21e"",
    ""matchNumberId"": ""19"",
    ""status"": ""CLAIMABLE"",
    ""totalPotCards"": 6,
    ""cardsClaimed"": 0,
    ""potCards"": [
      {
        ""mint"": ""CLAIM11111111111111111111111111111111111"",
        ""name"": ""2020 #007 Blastoise V PSA 8 Champion Path Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/150.png"",
        ""insuredValue"": ""23.000000"",
        ""claimed"": false,
        ""inBag"": false,
        ""claimable"": true,
        ""status"": ""CLAIM"",
        ""relatedMatchNumberId"": null
      },
      {
        ""mint"": ""CLAIM22222222222222222222222222222222222"",
        ""name"": ""2020 #188 Umbreon VMAX PSA 10 Evolving Skies Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/448.png"",
        ""insuredValue"": ""2.000000"",
        ""claimed"": true,
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""CLAIM"",
        ""relatedMatchNumberId"": null
      },
      {
        ""mint"": ""INTABLE1111111111111111111111111111111111"",
        ""name"": ""2019 #025 Pikachu VMAX PSA 10 Cosmic Eclipse Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/25.png"",
        ""insuredValue"": ""1.000000"",
        ""claimed"": false,
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""IN_TABLE"",
        ""relatedMatchNumberId"": ""20""
      },
      {
        ""mint"": ""LOSTINMATCH111111111111111111111111111111"",
        ""name"": ""2022 #025 Umbreon VMAX PSA 9 Evolving Skies Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/25.png"",
        ""insuredValue"": ""78.000000"",
        ""claimed"": false,
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""LOST_IN_MATCH"",
        ""relatedMatchNumberId"": ""18""
      },
      {
        ""mint"": ""RETURNED1111111111111111111111111111111111"",
        ""name"": ""2020 #007 Charizard V PSA 9 Champion Path Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/6.png"",
        ""insuredValue"": ""45.000000"",
        ""claimed"": true,
        ""inBag"": true,
        ""claimable"": false,
        ""status"": ""RETURNED"",
        ""relatedMatchNumberId"": null
      },
      {
        ""mint"": ""FEEOFFSET111111111111111111111111111111111"",
        ""name"": ""2021 #045 Mewtwo VSTAR PSA 9 Fusion Strike Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/150.png"",
        ""insuredValue"": ""5.500000"",
        ""claimed"": true,
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""FEE_OFFSET"",
        ""relatedMatchNumberId"": ""17""
      },
      {
        ""mint"": ""WITHDRAWN11111111111111111111111111111111"",
        ""name"": ""2018 #058 Zapdos PSA 9 Team Up Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/145.png"",
        ""insuredValue"": ""0.750000"",
        ""claimed"": false,
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""WITHDRAWN"",
        ""relatedMatchNumberId"": null
      }
    ],
    ""ownStakeCards"": [
      {
        ""mint"": ""STAKECLAIM11111111111111111111111111111111"",
        ""name"": ""2020 #188 Umbreon VMAX PSA 10 Evolving Skies Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/448.png"",
        ""inBag"": false,
        ""claimable"": true,
        ""status"": ""CLAIM"",
        ""relatedMatchNumberId"": null,
        ""insuredValue"": ""2.000000""
      },
      {
        ""mint"": ""STAKEINTABLE1111111111111111111111111111111"",
        ""name"": ""2019 #025 Pikachu VMAX PSA 10 Cosmic Eclipse Pokemon"",
        ""imageUrl"": ""https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/25.png"",
        ""inBag"": false,
        ""claimable"": false,
        ""status"": ""IN_TABLE"",
        ""relatedMatchNumberId"": ""21"",
        ""insuredValue"": ""1.000000""
      }
    ],
    ""winnerIsHost"": false,
    ""feeMicroUsdc"": ""6350000"",
    ""rateBps"": 500,
    ""rakePaid"": false,
    ""claimDeadline"": ""2026-08-25T08:42:56.000Z"",
    ""requiresStopTableForStake"": false
  }
]";

    [MenuItem("AGameTools/Debug/Simulate Claim Detail (all card statuses)")]
    private static void SimulateClaimDetail()
    {
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning(
                "[FakeClaimStateMenu] Enter Play Mode first — ClaimDetailViewUI only means something at runtime.");
            return;
        }

        var claims = JsonConvert.DeserializeObject<List<PvpClaimState>>(ClaimableJson);
        if (claims == null || claims.Count == 0)
        {
            Debug.LogError("[FakeClaimStateMenu] Fake JSON produced no claims.");
            return;
        }

        var view = Object.FindFirstObjectByType<ClaimDetailViewUI>(FindObjectsInactive.Include);
        if (view == null)
        {
            Debug.LogError(
                "[FakeClaimStateMenu] No ClaimDetailViewUI found in the loaded scene — open HomeScene (with ClaimPopup in its hierarchy) first.");
            return;
        }

        view.Show(claims[0]);
        Debug.Log("[FakeClaimStateMenu] Opened ClaimDetailViewUI with a fake PvpClaimState covering every card status.");
    }
}

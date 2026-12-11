using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Verify (Settlement) group (SocketEvents.VerifyGame/VerifyError) —
/// Status=To-Do per the Gameplay Overview sheet's Event Index. This file used to also model
/// claim:state/claim:error (subscribe/assign_fee over socket) and cite a dedicated "Claim
/// Verify" sheet as its source; that sheet no longer exists in Docs/PostmanDoc/
/// Endpoint-Design.xlsx at all (9 sheets remain, none named that), and claim:state/
/// claim:error were already Superseded before it disappeared: that design was never
/// implemented, and Phase 5 claiming shipped as REST-only instead (see RestModels.cs's
/// PvpClaimState/PvpPrepareClaimResponse + RestService.cs) — the chain-confirm push now
/// arrives on game:state {type:"claim_progress"} (PvpMatchSocketModels.cs's GameStateEvent),
/// not a claim:state event. verify:game/verify:error themselves survive only as a Status=To-Do
/// row in the Gameplay Overview sheet's Event Index — there's no per-event detail sheet left
/// to confirm the shape below against, so treat it as frozen/unverifiable rather than current.
/// </summary>

public class VerifyGameRequest
{
    [JsonProperty("action")] public string Action = "subscribe";
    [JsonProperty("gameId")] public string GameId;
}

public class VerifyGameState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state"

    [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
    public VerifyGameData Data;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class VerifyGameData
{
    [JsonProperty("gameId", NullValueHandling = NullValueHandling.Ignore)]
    public string GameId;

    [JsonProperty("hashedServerSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string HashedServerSeed;

    [JsonProperty("serverSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string ServerSeed; // only populated once the game has finished (reveal)

    [JsonProperty("playerSeeds", NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, string> PlayerSeeds; // {"p1": "...", "p2": "..."}

    [JsonProperty("botSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string BotSeed; // Quick Play only — sheet marks the key itself as optional ("botSeed?")

    [JsonProperty("nonce")] public long Nonce;

    [JsonProperty("finalSeed", NullValueHandling = NullValueHandling.Ignore)]
    public string FinalSeed;

    [JsonProperty("perWaveHmac", NullValueHandling = NullValueHandling.Ignore)]
    public List<VerifyWaveHmac> PerWaveHmac;

    [JsonProperty("weights", NullValueHandling = NullValueHandling.Ignore)]
    public List<JToken> Weights; // shape not detailed beyond "[...]" in the example

    [JsonProperty("eliminatedOrder", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> EliminatedOrder; // card mints, in elimination order

    [JsonProperty("winningCard", NullValueHandling = NullValueHandling.Ignore)]
    public JToken WinningCard; // {"mint":..., "name":...} per example — too few fields shown to justify a dedicated class

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class VerifyWaveHmac
{
    [JsonProperty("wave")] public int Wave;

    [JsonProperty("hmac", NullValueHandling = NullValueHandling.Ignore)]
    public string Hmac;
}

/// <summary>verify:error. Known codes per the sheet: GAME_NOT_FINISHED, GAME_NOT_FOUND (sheet says "etc." — not necessarily exhaustive).</summary>
public class VerifyErrorPayload
{
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

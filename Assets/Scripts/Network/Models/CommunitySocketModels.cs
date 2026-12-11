using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Community / Live Feed group (SocketEvents.LiveWin/Notification/SystemMessage).
/// Source: Docs/PostmanDoc/Endpoint-Design.xlsx, "Supporting Events" sheet.
/// </summary>

/// <summary>
/// live:win's response envelope — the same event name carries subscribe's snapshot
/// ("state"), unsubscribe's ack ("unsubscribed"), and errors ("error"), per the sheet, so
/// all three shapes live on one class and only the fields matching Type are populated.
/// </summary>
public class LiveWinState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "unsubscribed" | "error"

    [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
    public List<LiveWinEntry> Data; // when type == "state"

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message; // when type == "error"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>Mock data server-side as of the sheet (5 most recent wins).</summary>
public class LiveWinEntry
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id;
    
    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId; // uuid

    [JsonProperty("displayName", NullValueHandling = NullValueHandling.Ignore)]
    public string DisplayName;

    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("amount", NullValueHandling = NullValueHandling.Ignore)]
    public string Amount;

    [JsonProperty("gameType", NullValueHandling = NullValueHandling.Ignore)]
    public string GameType; // "pvp" observed

    [JsonProperty("timestamp")] public long Timestamp; // epoch ms

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class NotificationEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "notification"

    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id;

    [JsonProperty("scope", NullValueHandling = NullValueHandling.Ignore)]
    public string Scope; // "user" in the sheet's example

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string Category; // "game_result" | "claim_ready" | "system" per sheet description

    [JsonProperty("title", NullValueHandling = NullValueHandling.Ignore)]
    public string Title;

    [JsonProperty("body", NullValueHandling = NullValueHandling.Ignore)]
    public string Body;

    [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Data; // shape varies by category, not enumerated in the sheet

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>
/// system:message's response envelope — one event name carries the one-shot "current message"
/// reply ("state", Data nullable when none is set), the global broadcast fired to every
/// connected client when an admin posts a new one ("new"), and request errors ("error", to the
/// requesting socket only), per the sheet — same multiplexed-by-Type convention as LiveWinState.
/// No room, no JWT required for either direction.
/// </summary>
public class SystemMessageEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "new" | "error"

    [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
    public SystemMessage Data; // when type == "state" (nullable) or "new"

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message; // when type == "error"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class SystemMessage
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id; // uuid

    [JsonProperty("content", NullValueHandling = NullValueHandling.Ignore)]
    public string Content;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt; // ISO-8601

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

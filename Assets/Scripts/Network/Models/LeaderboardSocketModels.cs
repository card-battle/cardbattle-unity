using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Leaderboard group (SocketEvents.LeaderboardWeekly /
/// LeaderboardWeeklyUpdated). Source: Docs/PostmanDoc/socket-events.xlsx, "Supporting Events"
/// sheet. Weekly leaderboard — top 100 by score plus the viewer's own rank; mock-seeded
/// server-side (20 entries) when empty.
/// </summary>

/// <summary>
/// leaderboard:weekly's response envelope — the same event name carries subscribe's snapshot
/// ("state"), unsubscribe's ack ("unsubscribed"), and errors ("error"), per the sheet, so all
/// three shapes live on one class and only the fields matching Type are populated. The
/// leaderboard:weekly-updated push carries this same "state" shape.
/// </summary>
public class LeaderboardState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "unsubscribed" | "error"

    [JsonProperty("window", NullValueHandling = NullValueHandling.Ignore)]
    public LeaderboardWindow Window; // when type == "state"

    [JsonProperty("top", NullValueHandling = NullValueHandling.Ignore)]
    public List<LeaderboardEntry> Top; // when type == "state" — top 100

    [JsonProperty("me", NullValueHandling = NullValueHandling.Ignore)]
    public LeaderboardViewerRank Me; // when type == "state"; null for anonymous viewers

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message; // when type == "error"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>The weekly window the ranking covers (ISO datetimes).</summary>
public class LeaderboardWindow
{
    [JsonProperty("weekStart", NullValueHandling = NullValueHandling.Ignore)]
    public string WeekStart; // ISO, e.g. "2025-07-21T00:00:00.000Z"

    [JsonProperty("weekEnd", NullValueHandling = NullValueHandling.Ignore)]
    public string WeekEnd; // ISO

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>One leaderboard row.</summary>
public class LeaderboardEntry
{
    [JsonProperty("rank")] public int Rank; // 1-based

    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId; // uuid

    [JsonProperty("displayName", NullValueHandling = NullValueHandling.Ignore)]
    public string DisplayName;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar; // URL, may be null

    [JsonProperty("score", NullValueHandling = NullValueHandling.Ignore)]
    public string Score; // decimal string, e.g. "1500.000000"

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

/// <summary>The viewer's own placement (null for anonymous viewers per the sheet).</summary>
public class LeaderboardViewerRank
{
    [JsonProperty("rank")] public int Rank;

    [JsonProperty("score", NullValueHandling = NullValueHandling.Ignore)]
    public string Score; // decimal string

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

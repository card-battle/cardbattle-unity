using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Chat group (SocketEvents.GlobalChat) — all Status=To-Do server-side as of
/// the sheet. Source: Docs/PostmanDoc/socket-events.xlsx, "Supporting Events" sheet.
/// </summary>

public class GlobalChatSendRequest
{
    [JsonProperty("action")] public string Action = "send";
    [JsonProperty("content")] public string Content;
}

/// <summary>
/// global.chat carries three distinct shapes per the sheet, discriminated by Type: a
/// subscribe reply (type="state", Data is a JSON array of ChatMessage — the recent
/// backlog), a send broadcast (type="message", Data is a single ChatMessage), or an error
/// (type is the error code itself, e.g. "rate_limited" — the sheet's description also
/// mentions MESSAGE_TOO_LONG/UNAUTHORIZED codes and a retryAfterMs hint, neither shown in
/// its example JSON, so they're left to Extra rather than guessed at). All three arrive on
/// the same event name, so callers must branch on Type before touching Data.
/// </summary>
public class GlobalChatEvent
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "message" | error code (e.g. "rate_limited")

    [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Data;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class ChatMessage
{
    [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)]
    public string Id;

    [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
    public string UserId;

    [JsonProperty("walletAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string WalletAddress;

    [JsonProperty("username", NullValueHandling = NullValueHandling.Ignore)]
    public string Username;

    [JsonProperty("avatar", NullValueHandling = NullValueHandling.Ignore)]
    public string Avatar;

    [JsonProperty("content", NullValueHandling = NullValueHandling.Ignore)]
    public string Content;

    [JsonProperty("createdAt", NullValueHandling = NullValueHandling.Ignore)]
    public string CreatedAt;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;

    /// <summary>Username, falling back to a truncated wallet address, then "Anon" — the single
    /// source of truth so ChatPopup's rows and ChatBar's preview never show different names for
    /// the same sender.</summary>
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrEmpty(Username)) return Username;
            if (string.IsNullOrEmpty(WalletAddress)) return "Anon";
            return WalletAddress.Length <= 8
                ? WalletAddress
                : $"{WalletAddress.Substring(0, 4)}…{WalletAddress.Substring(WalletAddress.Length - 4)}";
        }
    }
}

using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// DTOs for the Account & Inventory group (SocketEvents.PortfolioList/PortfolioSync/MeCard)
/// — "what cards does this account have." Source: Docs/PostmanDoc/socket-events.xlsx,
/// "Supporting Events" sheet.
/// </summary>

// ---------------- portfolio:list / portfolio:sync (Implemented) ----------------

public class PortfolioListState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "cached" (portfolio:list) | "update" (portfolio:sync)

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<PortfolioCard> Cards;

    [JsonProperty("syncedAt", NullValueHandling = NullValueHandling.Ignore)]
    public string SyncedAt;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class PortfolioCard
{
    [JsonProperty("mint", NullValueHandling = NullValueHandling.Ignore)]
    public string Mint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("image", NullValueHandling = NullValueHandling.Ignore)]
    public string Image;

    [JsonProperty("insuredValue")] public double InsuredValue;

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonProperty("collectionName", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionName;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

// ---------------- me:card (To-Do) ----------------

public class MeCardRequest
{
    [JsonProperty("action")] public string Action = "subscribe"; // "subscribe" | "unsubscribe"
}

/// <summary>
/// me:card's combined state/error response — both arrive on the same event name (see the sheet),
/// so this carries every field either shape can send, discriminated by Type ("state" | "error"),
/// same "one class, one Type-branching listener" shape as BagDepositResponse/PveGameEvent/etc.
/// rather than two independent On() registrations both firing on every push regardless of Type.
/// "state": Available card picker for create/join/Quick Play, drawing from Bag Available
/// (status == available) only. Pushes again on any Available delta (deposit confirm, withdraw,
/// unlock, claim credit). Replaces the old pvp:inventory event. Note the card's mint key here is
/// "cardMint" — different from portfolio:list's "mint" and bag:state's "mint". Don't assume these
/// three card shapes are interchangeable even though they represent similar data.
/// </summary>
public class MeCardState
{
    [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
    public string Type; // "state" | "error"

    [JsonProperty("cards", NullValueHandling = NullValueHandling.Ignore)]
    public List<MeCardCard> Cards; // "state" only

    // type == "error"
    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string Code;

    [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
    public string Message;

    [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
    public JToken Details;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

public class MeCardCard
{
    [JsonProperty("cardMint", NullValueHandling = NullValueHandling.Ignore)]
    public string CardMint;

    [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
    public string Name;

    [JsonProperty("imageUrl", NullValueHandling = NullValueHandling.Ignore)]
    public string ImageUrl;

    [JsonProperty("insuredValue", NullValueHandling = NullValueHandling.Ignore)]
    public JToken InsuredValue; // type not pinned down further in the example

    [JsonProperty("collectionAddress", NullValueHandling = NullValueHandling.Ignore)]
    public string CollectionAddress;

    [JsonExtensionData] public Dictionary<string, JToken> Extra;
}

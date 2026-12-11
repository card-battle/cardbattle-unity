using System.Collections.Generic;

/// <summary>
/// Player-facing, localized copy for the error codes the backend sends on pvp:error / game:error
/// (PvpErrorPayload) and every pve:* handler's pve:error (PveErrorPayload), plus the "error"
/// responses that carry the same codes (pvp:create-table, pvp:join-table, pve:create). The
/// server's own message/details text is English-only and written for developers, so it isn't
/// shown — callers log it and show this instead. Codes are the ones those payloads' doc comments
/// list from the sheet; related codes share one message. Unknown codes (and the deliberately
/// generic ones — VALIDATION_ERROR, INTERNAL_ERROR, REQUEST_CONFLICT) return null so each caller
/// keeps its own fallback: the generic Message/GENERIC_SERVER_FAILED, or a flow-specific line
/// such as QUICK_PLAY_START_FAILED.
/// </summary>
public static class ServerErrorMessages
{
    private readonly struct Copy
    {
        public readonly string Key;
        public readonly string English;

        public Copy(string key, string english)
        {
            Key = key;
            English = english;
        }
    }

    private static readonly Copy CardLocked = new("ERR_CARD_LOCKED", "This card is locked by another player.");
    private static readonly Copy CardLimit = new("ERR_CARD_LIMIT", "Selection limit reached.");
    private static readonly Copy CardUnavailable = new("ERR_CARD_UNAVAILABLE", "This card is no longer available.");
    private static readonly Copy CardValue = new("ERR_CARD_VALUE", "This card's value can't be used right now.");
    private static readonly Copy PricingUnavailable = new("ERR_PRICING_UNAVAILABLE", "Card pricing is temporarily unavailable. Please try again shortly.");
    private static readonly Copy RequestExpired = new("ERR_REQUEST_EXPIRED", "This request expired. Please try again.");
    private static readonly Copy ActiveQuickPlay = new("ERR_ACTIVE_QUICK_PLAY", "You already have a Quick Play game in progress.");
    private static readonly Copy GameNotFound = new("ERR_GAME_NOT_FOUND", "This game is no longer available.");
    private static readonly Copy TableNotFound = new("ERR_TABLE_NOT_FOUND", "This table no longer exists.");
    private static readonly Copy TableUnavailable = new("ERR_TABLE_UNAVAILABLE", "This table can't be joined right now.");
    private static readonly Copy SeatRequired = new("ERR_SEAT_REQUIRED", "Your seat reservation expired — please try joining again.");
    private static readonly Copy StakeOutOfRange = new("ERR_STAKE_OUT_OF_RANGE", "Your staked value is outside this table's allowed range.");
    private static readonly Copy AccountMismatch = new("ERR_ACCOUNT_MISMATCH", "This wallet doesn't match your account. Please reconnect your wallet.");
    private static readonly Copy OnchainSync = new("ERR_ONCHAIN_SYNC", "The game is still syncing with the blockchain. Please try again shortly.");

    private static readonly Dictionary<string, Copy> ByCode = new()
    {
        // pve:*
        { "CARD_LOCKED_BY_OTHER", CardLocked },
        { "HOUSE_CARD_LOCKED", CardLocked },
        { "MAX_CARDS_EXCEEDED", CardLimit },
        { "CARD_NOT_AVAILABLE", CardUnavailable },
        { "USER_CARD_UNAVAILABLE", CardUnavailable },
        { "MISSING_INSURED_VALUE", CardValue },
        { "ACTIVE_QUICK_PLAY_EXISTS", ActiveQuickPlay },
        { "GAME_NOT_FOUND", GameNotFound },

        // pvp:* / game:*
        { "BAG_CARD_NOT_AVAILABLE", CardUnavailable },
        { "FMV_UNAVAILABLE", PricingUnavailable },
        { "FMV_INVALID", CardValue },
        { "FMV_OUT_OF_RANGE", CardValue },
        { "TABLE_NOT_FOUND", TableNotFound },
        { "TABLE_NOT_JOINABLE", TableUnavailable },
        { "TABLE_TAKEN", TableUnavailable },
        { "INVALID_JOIN", TableUnavailable },
        { "SEAT_REQUIRED", SeatRequired },
        { "VALUE_RANGE_VIOLATION", StakeOutOfRange },
        { "VALUE_FLOOR_VIOLATION", StakeOutOfRange },
        { "PLAYER_ACCOUNT_MISMATCH", AccountMismatch },
        { "ONCHAIN_STATE_MISMATCH", OnchainSync },
        { "ONCHAIN_ACTION_REQUIRED", OnchainSync },
        { "PREPARATION_PAYLOAD_MISMATCH", RequestExpired },

        // both
        { "ORACLE_UNAVAILABLE", PricingUnavailable },
        { "PREPARATION_EXPIRED", RequestExpired },
        { "PREPARATION_NOT_FOUND", RequestExpired },
        { "PREPARATION_STATE_CONFLICT", RequestExpired },
    };

    /// <summary>The localized message for code, or null if there's no specific copy for it (see
    /// the class doc comment) — callers then fall back to their own line.</summary>
    public static string For(string code)
    {
        if (string.IsNullOrEmpty(code) || !ByCode.TryGetValue(code, out var copy)) return null;
        return LanguageManager.Localized(LanguageManager.StringTableId.Message, copy.Key, copy.English);
    }

    /// <summary>For(code), or Message/GENERIC_SERVER_FAILED when there's no specific copy.</summary>
    public static string ForOrGeneric(string code) =>
        For(code) ?? LanguageManager.Localized(LanguageManager.StringTableId.Message, "GENERIC_SERVER_FAILED",
            "Something went wrong. Please try again.");
}

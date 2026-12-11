using System.Text.RegularExpressions;

/// <summary>
/// Anchor custom-error messages for the_collector program, copied literally (in declaration
/// order) from programs/the_collector/src/common/errors.rs's #[error_code] enum in the
/// the-collector-smart-contract repo, since Anchor numbers custom errors sequentially starting
/// at 6000 — the Nth variant (0-indexed) is error code 6000+N. Kept as plain strings rather than
/// a C# enum + separate message table so a re-sync is a single ordered list to diff against the
/// Rust file, mirroring CollectorDiscriminators' "copied literally" convention. If errors.rs gains,
/// removes, or reorders variants, this list must be updated in the same order or every code below
/// the change silently decodes to the wrong message.
/// </summary>
public static class CollectorErrorCodes
{
    private const int AnchorCustomErrorBase = 6000;

    private static readonly string[] Messages =
    {
        "At least 1 card is required per side", // 6000 TooFewCards
        "A side may stake at most 8 cards", // 6001 TooManyCards
        "Card is not from an allowed collection", // 6002 CardNotFromAllowedCollection
        "Card collection is not verified in metadata", // 6003 CardCollectionNotVerified
        "Card is not available", // 6004 CardNotAvailable
        "Card is locked in a live game and cannot be withdrawn", // 6005 CardLocked
        "Signer is not the authority for this card's owner", // 6006 WrongCardOwner
        "Same card was selected twice", // 6007 DuplicateMint
        "Insured value must be greater than zero", // 6008 InsuredValueZero
        "Insured value exceeds the maximum allowed", // 6009 InsuredValueExceedsMax
        "Oracle valuation has expired — please try again", // 6010 OracleFmvExpired
        "Oracle valuation is bound to a different game/table", // 6011 OracleFmvGameMismatch
        "Missing required oracle signature", // 6012 MissingOracleSignature
        "Oracle signature is invalid", // 6013 InvalidOracleSignature
        "Card's value is outside the table's allowed range", // 6014 ValueRangeViolation
        "Card's value is below the table's minimum", // 6015 ValueFloorViolation
        "Table is not open", // 6016 TableNotOpen
        "Table already has a live game", // 6017 TableHasLiveGame
        "Signer is not the table host", // 6018 NotHost
        "Signer is not the joiner", // 6019 NotJoiner
        "Signer is not the game winner", // 6020 NotWinner
        "Action is not valid in the current game state", // 6021 InvalidGameState
        "Game round has not been committed yet", // 6022 EosBlockNotCommitted
        "Game round has already been committed", // 6023 EosBlockAlreadyCommitted
        "Game result has already been recorded", // 6024 EosHashAlreadyStored
        "Game result is missing", // 6025 EosHashMissing
        "Game result is already present", // 6026 EosHashPresent
        "Settle deadline has not elapsed yet", // 6027 SettleDeadlineNotElapsed
        "Claim deadline has not elapsed yet", // 6028 ClaimDeadlineNotElapsed
        "Server seed does not match the committed hash", // 6029 InvalidServerSeed
        "Recomputed winner does not match the submitted winner", // 6030 WinnerMismatch
        "Recomputed elimination log does not match the submitted value", // 6031 EliminationLogMismatch
        "Signer is not the game's oracle authority", // 6032 RotatedOracleMismatch
        "Rake has already been paid for this game", // 6033 RakeAlreadyPaid
        "Card has already been claimed", // 6034 CardAlreadyClaimed
        "Offset card value exceeds the fee owed", // 6035 OffsetExceedsFee
        "Offset plus USDC does not cover the fee owed", // 6036 FeeNotCovered
        "Selected cards are not the minimal set needed to cover the rake", // 6037 NonMinimalCoverSet
        "Not all cards have been finalized; game cannot be closed", // 6038 NotAllCardsFinalized
        "Table cannot be closed while games are still open", // 6039 TableNotClosable
        "Game is still active and cannot be closed", // 6040 GameStillActive
        "Withdrawal would drop the gas station below its minimum balance", // 6041 InsufficientGasStationBalance
        "Arithmetic overflow", // 6042 ArithmeticOverflow
        "Pubkey argument must not be the zero address", // 6043 ZeroPubkeyArgument
        "At least one field must be provided to update", // 6044 NoFieldsToUpdate
        "Rake percentage exceeds the maximum of 10%", // 6045 RakeBpsExceedsMax
        "Timeout value is out of the allowed range", // 6046 TimeoutOutOfRange
        "Allowed-collections list is full", // 6047 CollectionCapacityReached
        "Collection is already in the allowed list", // 6048 CollectionAlreadyPresent
        "Collection not found in the allowed list", // 6049 CollectionNotFound
        "Invalid remaining accounts for this batch", // 6050 InvalidRemainingAccountsLength
        "Amount must be greater than zero", // 6051 ZeroAmount
        "Card account address does not match expectations", // 6052 InvalidCardAta
        "Master edition address does not match expectations", // 6053 InvalidMasterEdition
        "Token record address does not match expectations", // 6054 InvalidTokenRecord
        "Metadata account is not owned by the Token Metadata program", // 6055 InvalidMetadataOwner
        "Metadata account address does not match expectations", // 6056 InvalidMetadataAddress
        "Metadata account could not be read", // 6057 InvalidMetadataData
        "Bag card record does not match the expected address for this mint", // 6058 InvalidBagCardAddress
        "Card is already in the bag", // 6059 BagCardAlreadyExists
        "Token account is not a valid USDC account", // 6060 InvalidUsdcMint
        "Table account is required to finalize this game", // 6061 MissingTableAccount
        "Provided table does not match this game's table", // 6062 TableGameMismatch
        "Signer is not the authorized operator", // 6063 UnauthorizedOperator
        "Signer is not authorized to withdraw this card", // 6064 WrongWithdrawAuthority
        "Destination wallet does not match the expected owner", // 6065 DestinationMismatch
        "Value range exceeds the maximum allowed", // 6066 ValueRangeExceedsMax
        "Value range exceeds the configured maximum", // 6067 ValueRangeExceedsConfigCeiling
        "Server seed hash matches the previous game on this table", // 6068 ServerSeedHashReused
    };

    private static readonly Regex CustomErrorPattern = new(@"custom program error:\s*0x([0-9a-fA-F]+)", RegexOptions.Compiled);

    /// <summary>
    /// Pulls a "custom program error: 0x____" code out of a raw RPC/simulation failure reason
    /// (e.g. ContractManager's ChainSubmitResult.ErrorMessage) and resolves it to a friendly
    /// message via the table above. Returns null — not the raw string — when the reason doesn't
    /// contain a recognized the_collector error code, so callers can fall back to their own
    /// generic wording instead of silently showing a wrong/unrelated message.
    /// </summary>
    public static string TryDescribe(string rawReason)
    {
        if (string.IsNullOrEmpty(rawReason)) return null;

        var match = CustomErrorPattern.Match(rawReason);
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var code))
            return null;

        var index = code - AnchorCustomErrorBase;
        if (index < 0 || index >= Messages.Length) return null;

        return Messages[index];
    }
}

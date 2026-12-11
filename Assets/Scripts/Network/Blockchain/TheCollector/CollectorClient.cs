using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using AGame.Core;
using Solana.Unity.Programs;
using Solana.Unity.Rpc.Core.Http;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Rpc.Types;
using Solana.Unity.SDK;

/// <summary>
/// Sends a the_collector instruction batch through the connected wallet (Web3.Wallet),
/// optionally prepending the mandatory ComputeBudget prefix — mirror of
/// scripts/_common.ts::sendIxs, plus the SetComputeUnitPrice that script has no reason to send
/// (see ComputeUnitPriceMicroLamports). Both SetComputeUnitLimit and RequestHeapFrame(256KB) are
/// required on every transaction or the program's bump allocator aborts / a multi-card
/// batch blows the default 200k CU limit — but only when the caller's own instructions don't
/// already include them. A bag:deposit/bag:withdraw "prepared" response's transactions come
/// pre-built by the backend with their own ComputeBudget pair already in place (see
/// ChainInstructionBridge) — prepending a second copy on top produces a byte-identical
/// duplicate instruction Solana's runtime rejects outright ("Transaction contains a duplicate
/// instruction that is not allowed"), so the server-descriptor flows pass prependComputeBudget:
/// false (ContractManager.SubmitClaimGameAsync, keyed on response.ComputeBudget). Only this
/// client's own instruction builders (TheCollector/Instructions/*.cs), which never bundle compute
/// budget themselves, need the default true.
/// </summary>
public static class CollectorClient
{
    private const uint HeapFrameBytes = 256 * 1024;
    private const uint ComputeUnitLimit = 1_400_000;

    /// <summary>
    /// Priority fee, in micro-lamports per compute unit. Not in scripts/_common.ts::sendIxs and
    /// not needed on-chain — it is here for the wallet's benefit. Phantom only skips its own
    /// priority-fee lookup when the transaction already carries a priority fee instruction
    /// (docs.phantom.com/developer-powertools/solana-priority-fees), and SetComputeUnitLimit
    /// alone does not satisfy that check on the Android app: it still calls its internal
    /// getBudget endpoint, which 429s and retries for 40-90s before the approval screen even
    /// renders. SetComputeUnitPrice is the instruction that actually *is* a priority fee, so
    /// sending one explicitly leaves Phantom nothing to look up. Cost is per requested unit,
    /// not per consumed unit: 1,000 x 1,400,000 CU = 1,400 lamports (~0.0000014 SOL) a tx.
    /// </summary>
    internal const ulong ComputeUnitPriceMicroLamports = 1_000;

    public static async Task<RequestResult<string>> SendAsync(
        List<TransactionInstruction> instructions,
        bool skipPreflight = false,
        Commitment commitment = Commitment.Confirmed,
        bool prependComputeBudget = true)
    {
        List<TransactionInstruction> allInstructions;
        if (prependComputeBudget)
        {
            allInstructions = new List<TransactionInstruction>
            {
                ComputeBudgetProgram.SetComputeUnitLimit(ComputeUnitLimit),
                ComputeBudgetProgram.SetComputeUnitPrice(ComputeUnitPriceMicroLamports),
                CollectorComputeBudget.RequestHeapFrame(HeapFrameBytes),
            };
            allInstructions.AddRange(instructions);
        }
        else
        {
            allInstructions = instructions;
        }

        var blockHash = await GetBlockHashAsync(commitment);
        if (blockHash == null)
            return Failed("Could not fetch a recent blockhash; not signing.");

        var transaction = new Transaction
        {
            RecentBlockHash = blockHash.Blockhash,
            FeePayer = Web3.Account.PublicKey,
            Instructions = allInstructions,
            Signatures = new List<SignaturePubKeyPair>(),
        };

        return await SignThenSendAsync(
            transaction, blockHash.LastValidBlockHeight, skipPreflight, commitment, "SignAndSendTransaction");
    }

    /// <summary>
    /// Same as <see cref="SendAsync"/>, but builds a v0 (versioned) transaction via
    /// <see cref="CollectorVersionedTransaction"/> — needed once any instruction has an account
    /// resolved through an Address Lookup Table (ALT registry, backend issue #101), since a
    /// legacy transaction has no way to reference one. Every ALT referenced by any instruction in
    /// <paramref name="instructions"/> is automatically merged/deduped by
    /// <see cref="CollectorVersionedTransaction.CompileMessage"/> — callers don't need to collect
    /// that list themselves. Goes through the same <see cref="SignThenSendAsync"/> as the legacy
    /// path: <c>Web3.Wallet.SignTransaction</c> takes a <c>Transaction</c>-typed parameter, and
    /// <see cref="CollectorVersionedTransaction"/> IS one (see that class's own doc comment for
    /// why no vendored-SDK changes were needed for this to sign/send correctly on every wallet
    /// path).
    /// </summary>
    public static async Task<RequestResult<string>> SendVersionedAsync(
        List<CollectorInstruction> instructions,
        bool skipPreflight = false,
        Commitment commitment = Commitment.Confirmed,
        bool prependComputeBudget = true)
    {
        List<CollectorInstruction> allInstructions;
        if (prependComputeBudget)
        {
            allInstructions = new List<CollectorInstruction>
            {
                CollectorInstruction.FromPlain(ComputeBudgetProgram.SetComputeUnitLimit(ComputeUnitLimit)),
                CollectorInstruction.FromPlain(ComputeBudgetProgram.SetComputeUnitPrice(ComputeUnitPriceMicroLamports)),
                CollectorInstruction.FromPlain(CollectorComputeBudget.RequestHeapFrame(HeapFrameBytes)),
            };
            allInstructions.AddRange(instructions);
        }
        else
        {
            allInstructions = instructions;
        }

        var blockHash = await GetBlockHashAsync(commitment);
        if (blockHash == null)
            return Failed("Could not fetch a recent blockhash; not signing.");

        var transaction = new CollectorVersionedTransaction
        {
            RecentBlockHash = blockHash.Blockhash,
            FeePayer = Web3.Account.PublicKey,
            Signatures = new List<SignaturePubKeyPair>(),
            CollectorInstructions = allInstructions,
        };

        return await SignThenSendAsync(
            transaction, blockHash.LastValidBlockHeight, skipPreflight, commitment, "SignAndSendTransaction (v0)");
    }

    /// <summary>
    /// Signs through the wallet, then submits — deliberately doing in two steps what
    /// <c>WalletBase.SignAndSendTransaction</c> does in one. That method is virtual but no adapter
    /// in the SDK overrides it, so this is the same <c>SignTransaction</c> + <c>SendTransactionAsync</c>
    /// pair it would have run; the point of splitting them is the gap in between.
    ///
    /// A blockhash lives ~60-90s, and every wallet path here is sign-only (Phantom's deep link calls
    /// its <c>signTransaction</c> endpoint, MWA likewise — this client is what broadcasts), so the
    /// blockhash taken above has to survive the whole approval trip. It often doesn't: Phantom's
    /// Android app stalls 40-90s on its own priority-fee lookup before rendering the approval screen
    /// (see ComputeUnitPriceMicroLamports), and PhantomDeepLink allows a 120s trip where MWA
    /// deliberately caps at 90s for exactly this reason (LocalAssociationScenario.ApprovalTimeoutMilliseconds).
    /// Submitting a dead-blockhash transaction anyway is the worst outcome available: the RPC accepts
    /// it, this returns success, and the card sits in Finalizing forever waiting on a bag:state
    /// confirm that can never arrive, because nothing here re-checks whether it landed. Comparing the
    /// current block height against the blockhash's own LastValidBlockHeight turns that silent
    /// never-lands into an honest failure the caller can surface and the user can retry.
    /// </summary>
    private static async Task<RequestResult<string>> SignThenSendAsync(
        Transaction transaction,
        ulong lastValidBlockHeight,
        bool skipPreflight,
        Commitment commitment,
        string label)
    {
        // Diagnostic timing for the "connect popup before sign popup on Seeker/Phantom"
        // investigation — a near-instant (~250ms) call means the wallet's reauthorize was
        // silent (the "connect" screen was just a session-open flash); several seconds means
        // the wallet actually blocked on a real approval tap before ever reaching sign. Remove
        // once the MWA reauthorize behavior on Seeker's Phantom build is understood.
        GameLog.Log($"[CollectorClient] {label}: requesting wallet approval...");
        var sw = Stopwatch.StartNew();
        var signed = await Web3.Wallet.SignTransaction(transaction);
        sw.Stop();
        GameLog.Log($"[CollectorClient] {label}: wallet round-trip took {sw.ElapsedMilliseconds}ms");

        var rpc = Web3.Rpc;
        if (rpc == null)
            return Failed("Lost the connection to the network while signing. Please try again.");

        // Fails open: a height query that itself failed says nothing about the blockhash, and
        // refusing to submit on that would turn an RPC hiccup into a lost transaction.
        var height = await rpc.GetBlockHeightAsync(commitment);
        if (height.WasSuccessful && height.Result > lastValidBlockHeight)
        {
            GameLog.LogWarning(
                $"[CollectorClient] {label}: blockhash expired during the {sw.ElapsedMilliseconds}ms wallet trip " +
                $"(block height {height.Result} > lastValidBlockHeight {lastValidBlockHeight}); not submitting.");
            return Failed("The wallet took too long to sign and the transaction expired. Please try again.");
        }

        var result = await rpc.SendTransactionAsync(
            Convert.ToBase64String(signed.Serialize()), skipPreflight, commitment);
        GameLog.Log($"[CollectorClient] {label}: submitted " +
                    $"(WasSuccessful={result.WasSuccessful}, Reason={result.Reason})");
        return result;
    }

    /// <summary>
    /// Fetches the blockhash together with the LastValidBlockHeight <see cref="SignThenSendAsync"/>
    /// needs — <c>Web3.Wallet.GetBlockHash</c> returns only the hash string and throws that height
    /// away. Returns null (rather than a null hash that would only fail later at serialize time)
    /// when the RPC call itself fails.
    /// </summary>
    private static async Task<LatestBlockHash> GetBlockHashAsync(Commitment commitment)
    {
        var rpc = Web3.Rpc;
        if (rpc == null)
        {
            GameLog.LogError("[CollectorClient] No active RPC client; cannot fetch a blockhash.");
            return null;
        }

        var response = await rpc.GetLatestBlockHashAsync(commitment);
        if (response.WasSuccessful && response.Result?.Value?.Blockhash != null)
            return response.Result.Value;

        GameLog.LogError($"[CollectorClient] GetLatestBlockHash failed: {response.Reason}");
        return null;
    }

    private static RequestResult<string> Failed(string reason) => new() { Reason = reason };
}

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// Converts a server-supplied ChainInstructionDescriptor (SocketSharedModels.cs) into a
/// Solana.Unity instruction the wallet can sign. Shared shape across Bag's deposit/withdraw
/// transactions, PvP's create-table/join-table ed25519 pre-instruction, and (since the ALT
/// registry, issue #101) PvP/PvE claim and pvp:cancel-table's server-built instructions (see
/// ChainInstructionDescriptor's own doc comment) — this bridge belongs alongside it rather than
/// under TheCollector/, since that folder is deliberately backend-agnostic (see its README) and
/// this class exists specifically to consume a backend response.
///
/// The "accounts" item shape is NOT pinned down in Docs/PostmanDoc/Endpoint-Design.xlsx —
/// ChainInstructionDescriptor's doc comment says only "[]" or "[...]" has been seen in any
/// example so far. ToAccountMeta assumes the conventional { pubkey, isSigner, isWritable }
/// shape @solana/web3.js/Anchor TS clients emit (the same stack the-collector-smart-contract's
/// scripts/lib/*.ts is built on), since there's nothing more concrete to go on yet. If a real
/// response uses different keys, this throws with the offending JSON rather than silently
/// building a wrong (and possibly fund-losing) instruction — treat that exception as a signal
/// to fix this mapping against a live example, not a bug in the caller.
///
/// Since the ALT registry, an "accounts" entry is a discriminated union: the conventional plain
/// shape above, OR { lookup: { address, altAddress, altIndex, isWritable } } for an account the
/// server resolved through an Address Lookup Table — see the handoff doc's §1.1.
///
/// ToCollectorInstruction deliberately builds every account PLAIN, including a "lookup" entry's —
/// it uses that shape's own "address" field (the real pubkey the server intended) and ignores
/// "altIndex". A live devnet check found a server-declared altIndex drifting from a table's real
/// content (off by exactly the size of another table's shared prefix); trusting it verbatim
/// would silently substitute a *different real account* at that slot — for a card PDA that once
/// produced Anchor's generic AccountOwnedByWrongProgram, but for a release_stake BagCard it
/// produced the_collector's own WrongCardOwner (6006), because the wrong slot still held someone
/// else's legitimate card. CollectAltAddresses below only surfaces which tables a caller should
/// fetch and resolve for real (see ContractManager.ResolveLookupLocationsAsync and
/// CollectorInstruction.WithLookups) — the same live-fetch-and-match treatment already used for
/// client-built create_table/join_game/quick_play, extended here to server-built claim/cancel
/// descriptors so no flow anywhere trusts a declared index.
/// </summary>
public static class ChainInstructionBridge
{
    public static TransactionInstruction ToTransactionInstruction(ChainInstructionDescriptor descriptor) =>
        ToCollectorInstruction(descriptor).ToPlainTransactionInstruction();

    public static CollectorInstruction ToCollectorInstruction(ChainInstructionDescriptor descriptor)
    {
        if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));

        var accounts = new List<CollectorAccountRef>();
        if (descriptor.Accounts != null)
        {
            foreach (var token in descriptor.Accounts)
                accounts.Add(ToAccountRef(token));
        }

        return new CollectorInstruction(
            new PublicKey(descriptor.ProgramAddress),
            accounts,
            Convert.FromBase64String(descriptor.DataBase64));
    }

    /// <summary>
    /// Every distinct ALT address any of <paramref name="descriptors"/>' accounts reference —
    /// from each descriptor's own "addressLookupTables" list first (that's exactly what it's
    /// for), falling back to scanning each account's "lookup.altAddress" directly in case a
    /// descriptor omits the convenience field despite carrying lookup entries.
    /// </summary>
    public static List<string> CollectAltAddresses(IEnumerable<ChainInstructionDescriptor> descriptors)
    {
        var altAddresses = new List<string>();
        void Add(string altAddress)
        {
            if (!string.IsNullOrEmpty(altAddress) && !altAddresses.Contains(altAddress))
                altAddresses.Add(altAddress);
        }

        foreach (var descriptor in descriptors)
        {
            if (descriptor.AddressLookupTables != null)
                foreach (var altAddress in descriptor.AddressLookupTables)
                    Add(altAddress);

            if (descriptor.Accounts != null)
                foreach (var token in descriptor.Accounts)
                    Add((string)token["lookup"]?["altAddress"]);
        }

        return altAddresses;
    }

    private static CollectorAccountRef ToAccountRef(JToken token)
    {
        var lookupToken = token["lookup"];
        if (lookupToken != null)
        {
            var lookupAddressToken = lookupToken["address"];
            if (lookupAddressToken == null)
            {
                throw new FormatException(
                    $"ChainInstructionDescriptor lookup account entry has no address field: {token}");
            }

            var lookupIsWritable = (bool?)lookupToken["isWritable"] ?? false;
            return CollectorAccountRef.Plain(new PublicKey((string)lookupAddressToken), lookupIsWritable, isSigner: false);
        }

        var pubkeyToken = token["pubkey"] ?? token["address"] ?? token["publicKey"];
        if (pubkeyToken == null)
        {
            throw new FormatException(
                $"ChainInstructionDescriptor account entry has no recognized pubkey field: {token}");
        }

        var isSigner = (bool?)(token["isSigner"] ?? token["signer"]) ?? false;
        var isWritable = (bool?)(token["isWritable"] ?? token["writable"]) ?? false;
        var pubkey = new PublicKey((string)pubkeyToken);

        return CollectorAccountRef.Plain(pubkey, isWritable, isSigner);
    }
}

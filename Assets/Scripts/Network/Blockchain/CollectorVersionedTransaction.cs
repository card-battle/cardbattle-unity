using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Solana.Unity.Rpc;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Rpc.Types;
using Solana.Unity.Wallet;
using Solana.Unity.Wallet.Utilities;

/// <summary>
/// A single account reference within a <see cref="CollectorInstruction"/> — either a plain
/// account (full pubkey written into the message) or one resolved through an Address Lookup
/// Table (only its table + index is written; the pubkey itself never appears in the message).
/// A parallel type to <see cref="AccountMeta"/> rather than a subclass of it, because
/// <c>AccountMeta</c>'s constructor and property setters are internal to
/// <c>Solana.Unity.Rpc.dll</c> and invisible to this assembly.
/// </summary>
public readonly struct CollectorAccountRef
{
    public PublicKey PublicKey { get; }
    public bool IsWritable { get; }
    public bool IsSigner { get; }

    /// <summary>Null for a plain account; the ALT's address for a lookup account.</summary>
    public string LookupTableAddress { get; }

    /// <summary>Only meaningful when <see cref="LookupTableAddress"/> is set — the account's position within that ALT.</summary>
    public byte LookupIndex { get; }

    public bool IsLookup => LookupTableAddress != null;

    private CollectorAccountRef(PublicKey publicKey, bool isWritable, bool isSigner, string lookupTableAddress, byte lookupIndex)
    {
        PublicKey = publicKey;
        IsWritable = isWritable;
        IsSigner = isSigner;
        LookupTableAddress = lookupTableAddress;
        LookupIndex = lookupIndex;
    }

    public static CollectorAccountRef Plain(PublicKey publicKey, bool isWritable, bool isSigner = false) =>
        new(publicKey, isWritable, isSigner, null, 0);

    /// <summary>
    /// A signer can never be resolved via a lookup table — the wire format has no signer flag for
    /// a lookup entry, and a signature can only be verified against a pubkey present in the
    /// message's static account list. Always constructed as a non-signer.
    /// </summary>
    public static CollectorAccountRef Lookup(PublicKey publicKey, bool isWritable, string lookupTableAddress, byte lookupIndex)
    {
        if (lookupTableAddress == null) throw new ArgumentNullException(nameof(lookupTableAddress));
        return new CollectorAccountRef(publicKey, isWritable, false, lookupTableAddress, lookupIndex);
    }
}

/// <summary>
/// A transaction instruction whose accounts may reference an Address Lookup Table — the
/// lookup-aware equivalent of <see cref="TransactionInstruction"/>, which can only carry plain
/// <see cref="AccountMeta"/>s.
/// </summary>
public sealed class CollectorInstruction
{
    public PublicKey ProgramId { get; }
    public IReadOnlyList<CollectorAccountRef> Accounts { get; }
    public byte[] Data { get; }

    public CollectorInstruction(PublicKey programId, IReadOnlyList<CollectorAccountRef> accounts, byte[] data)
    {
        ProgramId = programId;
        Accounts = accounts;
        Data = data;
    }

    public bool HasLookups => Accounts.Any(a => a.IsLookup);

    /// <summary>Wraps an existing plain instruction (compute budget, ed25519 pre-instruction, ...) for inclusion in a v0 transaction.</summary>
    public static CollectorInstruction FromPlain(TransactionInstruction instruction)
    {
        var accounts = instruction.Keys
            .Select(k => CollectorAccountRef.Plain(new PublicKey(k.PublicKey), k.IsWritable, k.IsSigner))
            .ToList();
        return new CollectorInstruction(new PublicKey(instruction.ProgramId), accounts, instruction.Data);
    }

    /// <summary>
    /// Wraps an existing plain <see cref="TransactionInstruction"/> — e.g. one of the byte-exact
    /// TheCollector/Instructions/*.cs ports, which deliberately know nothing about ALT/backend
    /// types — substituting a lookup account wherever its pubkey (base58) is a key in
    /// <paramref name="lookupLocations"/>. Every non-matching account stays plain, including
    /// signers (a lookup entry is never a signer regardless of what's in the map — see
    /// <see cref="CollectorAccountRef.Lookup"/>). The substituted account's writability always
    /// comes from the ORIGINAL instruction, never from <paramref name="lookupLocations"/> — a
    /// location only names where an account lives in a table, not how this particular
    /// instruction uses it, and two instructions can use the same account with different
    /// writability. Keeping this substitution here, rather than teaching the instruction
    /// builders about ALTs directly, keeps TheCollector/ a pure port of
    /// the-collector-smart-contract's TS client (see its README) that collector-port-sync can
    /// keep re-syncing without merge friction against ALT-specific logic.
    /// </summary>
    public static CollectorInstruction FromPlainWithLookups(
        TransactionInstruction instruction, IReadOnlyDictionary<string, AltLocation> lookupLocations) =>
        FromPlain(instruction).WithLookups(lookupLocations);

    /// <summary>
    /// Returns a copy with a lookup substituted wherever an existing PLAIN account's pubkey is a
    /// key in <paramref name="lookupLocations"/> — same substitution rule as
    /// <see cref="FromPlainWithLookups"/> (never touches signers, never touches an account that's
    /// already a lookup), just applied to an instruction this class already built rather than a
    /// fresh <see cref="TransactionInstruction"/>. Used to apply ALT resolution as a separate pass
    /// after <see cref="ChainInstructionBridge.ToCollectorInstruction"/> builds a server
    /// descriptor's instruction all-plain (see that method's own doc comment for why).
    /// </summary>
    public CollectorInstruction WithLookups(IReadOnlyDictionary<string, AltLocation> lookupLocations)
    {
        if (lookupLocations == null || lookupLocations.Count == 0) return this;

        var accounts = Accounts.Select(a =>
        {
            if (!a.IsSigner && !a.IsLookup && lookupLocations.TryGetValue(a.PublicKey.Key, out var location))
                return CollectorAccountRef.Lookup(a.PublicKey, a.IsWritable, location.AltAddress, location.AltIndex);
            return a;
        }).ToList();
        return new CollectorInstruction(ProgramId, accounts, Data);
    }

    /// <summary>Converts back to a legacy-compatible <see cref="TransactionInstruction"/>. Only valid when <see cref="HasLookups"/> is false.</summary>
    public TransactionInstruction ToPlainTransactionInstruction()
    {
        if (HasLookups)
            throw new InvalidOperationException("Cannot flatten a lookup-table instruction into a legacy TransactionInstruction.");

        return new TransactionInstruction
        {
            ProgramId = ProgramId,
            Keys = Accounts
                .Select(a => a.IsWritable ? AccountMeta.Writable(a.PublicKey, a.IsSigner) : AccountMeta.ReadOnly(a.PublicKey, a.IsSigner))
                .ToList(),
            Data = Data,
        };
    }
}

/// <summary>
/// Builds a Solana v0 (versioned) transaction that can reference Address Lookup Tables, so a
/// card PDA can be written as a 1-2 byte table index instead of its full 32-byte pubkey (see
/// <c>Docs/PostmanDoc/socket-events.xlsx</c> / the ALT registry handoff for why: join_game at
/// n_cards=8 built as a legacy transaction is 1272 bytes, over Solana's 1232-byte packet limit).
///
/// This is a full replacement for <see cref="VersionedTransaction.CompileMessage"/>, not just an
/// extension of it. The base <c>Solana.Unity.Rpc.dll</c> DOES implement the v0 wire format
/// correctly (version-prefix byte, address-table-lookups section — see
/// <see cref="AddressTableLookupUtils.SerializeAddressTableLookups"/>, reused below as-is), but
/// its message BUILDER (<c>MessageBuilder.AddInstruction</c>) unconditionally adds every
/// instruction's accounts into the static account-keys list — there is no code path in the
/// vendored SDK that excludes a lookup-resolved account from the static list on a from-scratch
/// compile, which is the entire point of using an ALT. Its DESERIALIZE path
/// (<see cref="VersionedTransaction.Populate"/>) is correct and is left untouched — this class
/// only replaces the encode direction.
///
/// No changes to the vendored <c>Packages/com.solana.unity_sdk</c> package were needed: every
/// wallet-signing path in this repo (<c>InGameWallet</c>, <c>SolanaMobileWalletAdapter</c>,
/// <c>PhantomDeepLink</c>) calls <c>Transaction.Sign()</c> / <c>.Serialize()</c>, both of which
/// dispatch through the virtual <c>CompileMessage()</c> — so a <see cref="CollectorVersionedTransaction"/>
/// signs and sends correctly through every existing wallet path purely via polymorphism.
/// </summary>
public sealed class CollectorVersionedTransaction : VersionedTransaction
{
    public List<CollectorInstruction> CollectorInstructions { get; set; } = new();

    public override byte[] CompileMessage()
    {
        if (RecentBlockHash == null) throw new Exception("recent block hash is required");
        if (FeePayer == null) throw new Exception("fee payer is required");
        if (CollectorInstructions == null || CollectorInstructions.Count == 0)
            throw new Exception("no instructions provided in the transaction");

        // 1. Distinct ALT addresses referenced, ordered by first appearance — this fixes the
        // order they're written into the message's address-table-lookups section.
        var altOrder = new List<string>();
        foreach (var ix in CollectorInstructions)
            foreach (var acc in ix.Accounts)
                if (acc.IsLookup && !altOrder.Contains(acc.LookupTableAddress))
                    altOrder.Add(acc.LookupTableAddress);

        // 2. Per ALT, bucket every referenced altIndex into ascending writable / readonly index
        // lists. Solana resolves a v0 message's lookup accounts in exactly this order: all
        // writable indices (per table, in table order), then all readonly indices.
        //
        // Writability per (table, index) is the OR across every instruction that references
        // it — mirroring AddPlain's OR-writability for plain accounts below — not decided
        // independently per instruction: CollectorInstruction.WithLookups' own doc comment
        // explicitly allows the same lookup account to be marked writable by one instruction and
        // read-only by another within the same transaction, but a v0 message resolves a given
        // lookup index into exactly one physical slot, so it must land in exactly one of
        // Writable/Readonly. Bucketing independently per instruction (the previous approach)
        // could add the same index to BOTH lists, corrupting the wire format and leaving
        // lookupOffset below with only one (whichever was computed last) of two needed slots for
        // that index — so the OR is computed first, over every instruction, before bucketing.
        var writableIndexes = new Dictionary<string, HashSet<byte>>();
        var allIndexes = new Dictionary<string, HashSet<byte>>();
        foreach (var altAddress in altOrder)
        {
            writableIndexes[altAddress] = new HashSet<byte>();
            allIndexes[altAddress] = new HashSet<byte>();
        }

        foreach (var ix in CollectorInstructions)
        {
            foreach (var acc in ix.Accounts)
            {
                if (!acc.IsLookup) continue;
                allIndexes[acc.LookupTableAddress].Add(acc.LookupIndex);
                if (acc.IsWritable) writableIndexes[acc.LookupTableAddress].Add(acc.LookupIndex);
            }
        }

        var writableByTable = new Dictionary<string, List<byte>>();
        var readonlyByTable = new Dictionary<string, List<byte>>();
        foreach (var altAddress in altOrder)
        {
            writableByTable[altAddress] = writableIndexes[altAddress].OrderBy(i => i).ToList();
            readonlyByTable[altAddress] = allIndexes[altAddress]
                .Except(writableIndexes[altAddress]).OrderBy(i => i).ToList();
        }

        // 3. The position a lookup account resolves to, relative to the end of the static keys
        // list: all writable-lookup accounts first (table order, then index order), then all
        // readonly-lookup accounts, same order.
        var lookupOffset = new Dictionary<(string table, byte index), int>();
        int lookupCursor = 0;
        foreach (var altAddress in altOrder)
            foreach (var idx in writableByTable[altAddress])
                lookupOffset[(altAddress, idx)] = lookupCursor++;
        foreach (var altAddress in altOrder)
            foreach (var idx in readonlyByTable[altAddress])
                lookupOffset[(altAddress, idx)] = lookupCursor++;

        // 4. Static account-keys list: every plain account (+ program ids) across all
        // instructions, deduped and ordered exactly like the DLL's own (internal)
        // AccountKeysList.AccountList — signers first, then writable, then pubkey compare —
        // with the fee payer forced to writable+signer and moved to index 0, mirroring
        // MessageBuilder.GetAccountKeys().
        var accountsByKey = new Dictionary<string, AccountMeta>();
        void AddPlain(PublicKey pk, bool isWritable, bool isSigner)
        {
            if (accountsByKey.TryGetValue(pk.Key, out var existing))
            {
                isWritable = existing.IsWritable || isWritable;
                isSigner = existing.IsSigner || isSigner;
            }
            accountsByKey[pk.Key] = isWritable ? AccountMeta.Writable(pk, isSigner) : AccountMeta.ReadOnly(pk, isSigner);
        }

        AddPlain(FeePayer, true, true);
        foreach (var ix in CollectorInstructions)
        {
            AddPlain(ix.ProgramId, false, false);
            foreach (var acc in ix.Accounts)
                if (!acc.IsLookup)
                    AddPlain(acc.PublicKey, acc.IsWritable, acc.IsSigner);
        }

        accountsByKey.Remove(FeePayer.Key);
        var rest = accountsByKey.Values.ToList();
        rest.Sort((x, y) =>
        {
            if (x.IsSigner != y.IsSigner) return x.IsSigner ? -1 : 1;
            if (x.IsWritable != y.IsWritable) return x.IsWritable ? -1 : 1;
            return x.PublicKey.CompareTo(y.PublicKey);
        });

        var keysList = new List<AccountMeta> { AccountMeta.Writable(FeePayer, true) };
        keysList.AddRange(rest);

        int FindStaticIndex(PublicKey pk)
        {
            for (int i = 0; i < keysList.Count; i++)
                if (keysList[i].PublicKey == pk.Key) return i;
            throw new Exception($"Account `{pk.Key}` was not found among the compiled static account list. Should be impossible.");
        }

        // 5. Compile each instruction's key indices — static index for plain accounts,
        // staticCount + lookupOffset for lookup accounts.
        var compiledProgramIdIndex = new byte[CollectorInstructions.Count];
        var compiledKeyIndices = new byte[CollectorInstructions.Count][];
        for (int i = 0; i < CollectorInstructions.Count; i++)
        {
            var ix = CollectorInstructions[i];
            compiledProgramIdIndex[i] = (byte)FindStaticIndex(ix.ProgramId);

            var keyIndices = new byte[ix.Accounts.Count];
            for (int j = 0; j < ix.Accounts.Count; j++)
            {
                var acc = ix.Accounts[j];
                keyIndices[j] = acc.IsLookup
                    ? (byte)(keysList.Count + lookupOffset[(acc.LookupTableAddress, acc.LookupIndex)])
                    : (byte)FindStaticIndex(acc.PublicKey);
            }
            compiledKeyIndices[i] = keyIndices;
        }

        // 6. Message header, computed from the static list only — lookup accounts never
        // contribute to signer/writable counts (they can't be signers at all, see
        // CollectorAccountRef.Lookup).
        byte requiredSignatures = 0, readOnlySigned = 0, readOnlyUnsigned = 0;
        foreach (var meta in keysList)
        {
            if (meta.IsSigner)
            {
                requiredSignatures++;
                if (!meta.IsWritable) readOnlySigned++;
            }
            else if (!meta.IsWritable)
            {
                readOnlyUnsigned++;
            }
        }

        using var buffer = new MemoryStream();
        buffer.WriteByte(0x80); // version-prefix byte: high bit set, low 7 bits = version 0.
        buffer.WriteByte(requiredSignatures);
        buffer.WriteByte(readOnlySigned);
        buffer.WriteByte(readOnlyUnsigned);

        WriteCompactArrayLength(buffer, keysList.Count);
        foreach (var meta in keysList)
            buffer.Write(meta.PublicKeyBytes, 0, meta.PublicKeyBytes.Length);

        var blockhashBytes = Encoders.Base58.DecodeData(RecentBlockHash);
        buffer.Write(blockhashBytes, 0, blockhashBytes.Length);

        WriteCompactArrayLength(buffer, CollectorInstructions.Count);
        for (int i = 0; i < CollectorInstructions.Count; i++)
        {
            buffer.WriteByte(compiledProgramIdIndex[i]);
            WriteCompactArrayLength(buffer, compiledKeyIndices[i].Length);
            buffer.Write(compiledKeyIndices[i], 0, compiledKeyIndices[i].Length);
            WriteCompactArrayLength(buffer, CollectorInstructions[i].Data.Length);
            buffer.Write(CollectorInstructions[i].Data, 0, CollectorInstructions[i].Data.Length);
        }

        AddressTableLookups = altOrder.Select(addr => new MessageAddressTableLookup
        {
            AccountKey = new PublicKey(addr),
            WritableIndexes = writableByTable[addr].ToArray(),
            ReadonlyIndexes = readonlyByTable[addr].ToArray(),
        }).ToList();

        var addressTableLookupBytes = AddressTableLookupUtils.SerializeAddressTableLookups(AddressTableLookups);
        buffer.Write(addressTableLookupBytes, 0, addressTableLookupBytes.Length);

        return buffer.ToArray();
    }

    /// <summary>Solana's "compact-u16" / shortvec length encoding — reimplemented locally because
    /// the DLL's own <c>ShortVectorEncoding</c> is internal to <c>Solana.Unity.Rpc.dll</c>.</summary>
    private static void WriteCompactArrayLength(Stream buffer, int length)
    {
        int remaining = length;
        for (; ; )
        {
            int elem = remaining & 0x7f;
            remaining >>= 7;
            if (remaining == 0)
            {
                buffer.WriteByte((byte)elem);
                break;
            }
            buffer.WriteByte((byte)(elem | 0x80));
        }
    }
}

/// <summary>Where an account lives within an Address Lookup Table — a table address plus its index within that table.</summary>
public readonly struct AltLocation
{
    public string AltAddress { get; }
    public byte AltIndex { get; }

    public AltLocation(string altAddress, byte altIndex)
    {
        AltAddress = altAddress;
        AltIndex = altIndex;
    }
}

/// <summary>
/// Resolves which accounts referenced by a client-built transaction (create_table, join_game,
/// quick_play) are covered by an Address Lookup Table, by fetching each table's real on-chain
/// content and matching on pubkey — mirroring the-collector-smart-contract's
/// scripts/game/*-prepared.ts (commit 770b3be) and its own explicit design note: "cardLookups.
/// altIndex is metadata for a v0 address-lookup table only; it is never used as an instruction
/// account index. solana-kit selects the correct ALT entry from the PDA address when compiling
/// the transaction." A backend-declared altIndex was found to drift from a table's real content
/// (off by exactly the 8-account global-ALT prefix, on a live devnet check) — hardcoding or
/// trusting any index is exactly the failure mode this class avoids by re-deriving it fresh,
/// every time, from the table's actual bytes.
/// </summary>
public static class CollectorAddressLookupTable
{
    private const int HeaderSize = 56; // LOOKUP_TABLE_META_SIZE — see Solana's AddressLookupTableAccount layout.

    /// <summary>
    /// Resolves every plain account referenced anywhere in <paramref name="altAddresses"/>'s
    /// tables (fetched from chain, in the given priority order — first table an account appears
    /// in wins, matching solana-kit's behavior when the same account is present in more than one
    /// table, e.g. the global-fixed accounts also showing up inside a per-card table). Returns an
    /// empty map (never null) if <paramref name="altAddresses"/> is empty.
    /// </summary>
    public static async Task<Dictionary<string, AltLocation>> ResolveLocationsAsync(
        IRpcClient rpc, IEnumerable<string> altAddresses)
    {
        var lookupLocations = new Dictionary<string, AltLocation>();
        foreach (var altAddress in altAddresses.Distinct())
        {
            var addresses = await FetchAddressesAsync(rpc, altAddress);
            for (var i = 0; i < addresses.Count && i <= byte.MaxValue; i++)
            {
                if (!lookupLocations.ContainsKey(addresses[i].Key))
                    lookupLocations[addresses[i].Key] = new AltLocation(altAddress, (byte)i);
            }
        }
        return lookupLocations;
    }

    /// <summary>Fetches and decodes one Address Lookup Table account's address list, in on-chain order.</summary>
    public static async Task<List<PublicKey>> FetchAddressesAsync(IRpcClient rpc, string altAddress)
    {
        var result = await rpc.GetAccountInfoAsync(altAddress, Commitment.Confirmed, BinaryEncoding.Base64);
        if (!result.WasSuccessful || result.Result?.Value == null)
            throw new Exception($"Failed to fetch Address Lookup Table {altAddress}: {result.Reason}");

        var data = Convert.FromBase64String(result.Result.Value.Data[0]);
        var addresses = new List<PublicKey>((data.Length - HeaderSize) / PublicKey.PublicKeyLength);
        for (var offset = HeaderSize; offset + PublicKey.PublicKeyLength <= data.Length; offset += PublicKey.PublicKeyLength)
            addresses.Add(new PublicKey(new ReadOnlySpan<byte>(data, offset, PublicKey.PublicKeyLength)));
        return addresses;
    }
}

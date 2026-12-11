using System;
using System.Collections.Generic;
using Solana.Unity.Wallet;

/// <summary>
/// Little-endian Borsh instruction-arg serialization, byte-exact port of the <c>Borsh</c>
/// writer class in scripts/lib/anchor.ts (the-collector-smart-contract repo).
/// </summary>
public class CollectorBorshWriter
{
    private readonly List<byte> _buf = new();

    public CollectorBorshWriter U8(byte n) { _buf.Add(n); return this; }
    public CollectorBorshWriter U16(ushort n) { _buf.AddRange(CollectorLe.U16(n)); return this; }
    public CollectorBorshWriter U32(uint n) { _buf.AddRange(CollectorLe.U32(n)); return this; }
    public CollectorBorshWriter U64(ulong n) { _buf.AddRange(CollectorLe.U64(n)); return this; }
    public CollectorBorshWriter I64(long n) { _buf.AddRange(CollectorLe.I64(n)); return this; }
    public CollectorBorshWriter Bool(bool v) => U8((byte)(v ? 1 : 0));

    public CollectorBorshWriter Fixed(byte[] bytes, int len)
    {
        if (bytes.Length != len)
            throw new ArgumentException($"expected {len} bytes, got {bytes.Length}");
        _buf.AddRange(bytes);
        return this;
    }

    public CollectorBorshWriter Pubkey(PublicKey key) => Fixed(key.KeyBytes, 32);

    // Option<T>: 0x00 = None, 0x01 ‖ T = Some.
    public CollectorBorshWriter OptionU16(ushort? n) => n.HasValue ? U8(1).U16(n.Value) : U8(0);
    public CollectorBorshWriter OptionU64(ulong? n) => n.HasValue ? U8(1).U64(n.Value) : U8(0);
    public CollectorBorshWriter OptionI64(long? n) => n.HasValue ? U8(1).I64(n.Value) : U8(0);
    public CollectorBorshWriter OptionPubkey(PublicKey key) => key != null ? U8(1).Pubkey(key) : U8(0);

    // Vec<T>: u32 length prefix ‖ elements.
    public CollectorBorshWriter VecPubkey(IReadOnlyList<PublicKey> items)
    {
        U32((uint)items.Count);
        foreach (var it in items) Pubkey(it);
        return this;
    }

    public CollectorBorshWriter VecU64(IReadOnlyList<ulong> items)
    {
        U32((uint)items.Count);
        foreach (var it in items) U64(it);
        return this;
    }

    public byte[] Build() => _buf.ToArray();
}

using System;
using System.Collections.Generic;
using Solana.Unity.Wallet;

/// <summary>
/// Little-endian account-data reader, byte-exact port of the offset-based readers in
/// scripts/lib/decode.ts / scripts/lib/game.ts (the-collector-smart-contract repo).
/// </summary>
public class CollectorBorshReader
{
    private readonly byte[] _data;
    private int _offset;

    public CollectorBorshReader(byte[] data, int offset = 0)
    {
        _data = data;
        _offset = offset;
    }

    public int Offset => _offset;

    public byte ReadU8() => _data[_offset++];

    public ushort ReadU16()
    {
        var v = CollectorLe.ReadU16(_data, _offset);
        _offset += 2;
        return v;
    }

    public uint ReadU32()
    {
        var v = CollectorLe.ReadU32(_data, _offset);
        _offset += 4;
        return v;
    }

    public ulong ReadU64()
    {
        var v = CollectorLe.ReadU64(_data, _offset);
        _offset += 8;
        return v;
    }

    public long ReadI64()
    {
        var v = CollectorLe.ReadI64(_data, _offset);
        _offset += 8;
        return v;
    }

    public PublicKey ReadPubkey()
    {
        var bytes = new byte[32];
        Array.Copy(_data, _offset, bytes, 0, 32);
        _offset += 32;
        return new PublicKey(bytes);
    }

    public List<PublicKey> ReadVecPubkey()
    {
        var len = ReadU32();
        var list = new List<PublicKey>((int)len);
        for (var i = 0; i < len; i++) list.Add(ReadPubkey());
        return list;
    }

    public void Skip(int bytes) => _offset += bytes;
}

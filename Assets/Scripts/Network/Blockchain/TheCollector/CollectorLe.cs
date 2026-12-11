/// <summary>
/// Little-endian byte packing/unpacking shared by <see cref="CollectorBorshWriter"/>,
/// <see cref="CollectorBorshReader"/>, PDA seed bytes, and the hand-built Ed25519 /
/// ComputeBudget native instructions. All the_collector wire formats are little-endian
/// throughout.
/// </summary>
public static class CollectorLe
{
    public static byte[] U16(ushort n) => new byte[] { (byte)n, (byte)(n >> 8) };

    public static byte[] U32(uint n) => new byte[]
    {
        (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24),
    };

    public static byte[] U64(ulong n)
    {
        var b = new byte[8];
        for (var i = 0; i < 8; i++) b[i] = (byte)(n >> (8 * i));
        return b;
    }

    public static byte[] I64(long n) => U64(unchecked((ulong)n));

    public static ushort ReadU16(byte[] data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    public static uint ReadU32(byte[] data, int offset)
    {
        uint v = 0;
        for (var i = 0; i < 4; i++) v |= (uint)data[offset + i] << (8 * i);
        return v;
    }

    public static ulong ReadU64(byte[] data, int offset)
    {
        ulong v = 0;
        for (var i = 0; i < 8; i++) v |= (ulong)data[offset + i] << (8 * i);
        return v;
    }

    public static long ReadI64(byte[] data, int offset) => unchecked((long)ReadU64(data, offset));
}

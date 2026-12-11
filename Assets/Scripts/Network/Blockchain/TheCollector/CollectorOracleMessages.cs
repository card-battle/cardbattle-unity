using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Solana.Unity.Wallet;

/// <summary>
/// Ed25519 oracle message builders, byte-exact port of the TAG constants + msg*() /
/// hashCardFmvs() functions in scripts/lib/oracle.ts (the-collector-smart-contract repo).
/// Pure byte builders only — the oracle's private key never lives on this client, so these
/// exist to let client and backend agree on exactly what bytes get signed, not to sign
/// anything here (see CollectorEd25519Program for turning a backend-supplied signature into
/// the pre-instruction).
/// </summary>
public static class CollectorOracleMessages
{
    private static readonly byte[] TagPlayerSeed = Encoding.UTF8.GetBytes("collector:player-seed:v1");
    private static readonly byte[] TagFmvCreate = Encoding.UTF8.GetBytes("collector:fmv-create:v1");
    private static readonly byte[] TagFmvJoin = Encoding.UTF8.GetBytes("collector:fmv-join:v2");
    private static readonly byte[] TagFmvQuickplay = Encoding.UTF8.GetBytes("collector:fmv-quickplay:v2");
    private static readonly byte[] TagEosHash = Encoding.UTF8.GetBytes("collector:eos-hash:v1");
    private static readonly byte[] TagEosCommit = Encoding.UTF8.GetBytes("collector:eos-commit:v1");

    private static byte[] Concat(params byte[][] parts)
    {
        var len = 0;
        foreach (var p in parts) len += p.Length;
        var result = new byte[len];
        var offset = 0;
        foreach (var p in parts)
        {
            p.CopyTo(result, offset);
            offset += p.Length;
        }
        return result;
    }

    /// <summary>sha256(mint[0] ‖ fmv[0]_le_u64 ‖ mint[1] ‖ fmv[1]_le_u64 ‖ …).</summary>
    public static byte[] HashCardFmvs(IReadOnlyList<PublicKey> mints, IReadOnlyList<ulong> fmvs)
    {
        var parts = new List<byte[]>(mints.Count * 2);
        for (var i = 0; i < mints.Count; i++)
        {
            parts.Add(mints[i].KeyBytes);
            parts.Add(CollectorLe.U64(fmvs[i]));
        }
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Concat(parts.ToArray()));
    }

    public static byte[] PlayerSeed(PublicKey user, byte[] playerSeed, long expiry) =>
        Concat(TagPlayerSeed, user.KeyBytes, playerSeed, CollectorLe.I64(expiry));

    public static byte[] FmvCreate(PublicKey table, PublicKey host, ulong tableNonce, byte n, byte[] cardHash, long expiry) =>
        Concat(TagFmvCreate, table.KeyBytes, host.KeyBytes, CollectorLe.U64(tableNonce), new[] { n }, cardHash, CollectorLe.I64(expiry));

    public static byte[] FmvJoin(PublicKey table, PublicKey game, PublicKey joiner, byte n, byte[] cardHash, byte[] serverSeedHash, long expiry) =>
        Concat(TagFmvJoin, table.KeyBytes, game.KeyBytes, joiner.KeyBytes, new[] { n }, cardHash, serverSeedHash, CollectorLe.I64(expiry));

    public static byte[] EosHash(PublicKey game, ulong eosBlockNumber, byte[] eosBlockHash) =>
        Concat(TagEosHash, game.KeyBytes, CollectorLe.U64(eosBlockNumber), eosBlockHash);

    public static byte[] EosCommit(PublicKey game, ulong eosBlockNumber, long expiry) =>
        Concat(TagEosCommit, game.KeyBytes, CollectorLe.U64(eosBlockNumber), CollectorLe.I64(expiry));

    /// <summary>quick_play (PvE): FMV_QUICKPLAY_TAG ‖ game ‖ user ‖ sha256(user cards) ‖ sha256(house cards) ‖ server_seed_hash(32) ‖ LE_i64(expiry).</summary>
    public static byte[] FmvQuickplay(PublicKey game, PublicKey user, byte[] userCardHash, byte[] houseCardHash, byte[] serverSeedHash, long expiry) =>
        Concat(TagFmvQuickplay, game.KeyBytes, user.KeyBytes, userCardHash, houseCardHash, serverSeedHash, CollectorLe.I64(expiry));
}

using System;
using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// Native Ed25519SigVerify instruction builder, byte-exact port of ed25519Ix() in
/// scripts/lib/oracle.ts (the-collector-smart-contract repo). The oracle's private key
/// never lives on this client — callers obtain (signature, oraclePublicKey) from a backend
/// oracle-signing service (live in production; see ContractManager, which decodes it out of a
/// backend "prepared" response via ChainInstructionBridge) and pass them
/// in. The program's verify_oracle_signature (common/oracle.rs) requires this instruction
/// IMMEDIATELY BEFORE the consuming instruction, with exactly one signature.
/// </summary>
public static class CollectorEd25519Program
{
    public static readonly PublicKey ProgramId = new("Ed25519SigVerify111111111111111111111111111");

    // Layout: header(2) ‖ SignatureOffsets(14) ‖ signature(64) ‖ pubkey(32) ‖ message(n).
    // All three instruction-index fields are 0xFFFF (signature/pubkey/message all live in
    // this same instruction, not a separate one).
    public static TransactionInstruction BuildVerifyIx(byte[] signature, byte[] oraclePublicKey, byte[] message)
    {
        if (signature.Length != 64)
            throw new ArgumentException($"signature must be 64 bytes, got {signature.Length}");
        if (oraclePublicKey.Length != 32)
            throw new ArgumentException($"pubkey must be 32 bytes, got {oraclePublicKey.Length}");

        const int sigOffset = 16;
        const int pkOffset = sigOffset + 64; // 80
        const int msgOffset = pkOffset + 32; // 112

        var data = new byte[msgOffset + message.Length];
        data[0] = 1; // num_signatures
        data[1] = 0; // padding
        CollectorLe.U16(sigOffset).CopyTo(data, 2);
        CollectorLe.U16(0xFFFF).CopyTo(data, 4); // signature lives in this ix
        CollectorLe.U16(pkOffset).CopyTo(data, 6);
        CollectorLe.U16(0xFFFF).CopyTo(data, 8); // pubkey lives in this ix
        CollectorLe.U16(msgOffset).CopyTo(data, 10);
        CollectorLe.U16((ushort)message.Length).CopyTo(data, 12);
        CollectorLe.U16(0xFFFF).CopyTo(data, 14); // message lives in this ix
        Array.Copy(signature, 0, data, sigOffset, 64);
        Array.Copy(oraclePublicKey, 0, data, pkOffset, 32);
        Array.Copy(message, 0, data, msgOffset, message.Length);

        return new TransactionInstruction
        {
            ProgramId = ProgramId,
            Keys = new List<AccountMeta>(),
            Data = data,
        };
    }
}

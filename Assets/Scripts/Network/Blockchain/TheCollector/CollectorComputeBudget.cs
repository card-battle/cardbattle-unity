using System.Collections.Generic;
using Solana.Unity.Rpc.Models;
using Solana.Unity.Wallet;

/// <summary>
/// Native ComputeBudget instruction not exposed by Solana.Unity.SDK's ComputeBudgetProgram
/// (which only provides SetComputeUnitLimit — reused as-is from Solana.Unity.Programs).
/// Byte-exact port of buildRequestHeapFrameInstruction in scripts/_common.ts. Required on
/// every the_collector transaction: the program's #[global_allocator] is a 256KB bump
/// allocator, and the default 32KB heap overflows after a few pNFT TransferV1 CPIs.
/// </summary>
public static class CollectorComputeBudget
{
    public static readonly PublicKey ProgramId = new("ComputeBudget111111111111111111111111111111");

    public static TransactionInstruction RequestHeapFrame(uint bytes)
    {
        var data = new byte[5];
        data[0] = 0x01; // RequestHeapFrame discriminator
        CollectorLe.U32(bytes).CopyTo(data, 1);
        return new TransactionInstruction
        {
            ProgramId = ProgramId,
            Keys = new List<AccountMeta>(),
            Data = data,
        };
    }
}

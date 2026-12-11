using System;
using AGame.ContentPipeline;
using Solana.Unity.Wallet;
using UnityEngine;

/// <summary>
/// Facade combining the_collector's Program ID and USDC mint from two existing configs
/// rather than owning duplicate copies:
/// - ProgramId comes from ServerConfig, via a "<see cref="ProgramIdKey"/>" entry resolved
///   per backend environment — same pattern as ServerConfig's existing "SwisChainId" entry
///   (see WalletConnect.cs), since in this project's deployment topology backend
///   environment and Solana cluster are 1:1 (Local/Development -> devnet, Production -> mainnet).
/// - UsdcMint comes from WalletProviderConfig, which already owns per-cluster USDC mint
///   values for HeliusService/SolanaNft.
///
/// Create an instance via Assets > Create > The Collector > Collector Program Config, then
/// assign both referenced assets in its Inspector (ServerConfig.asset / WalletProviderConfig.asset).
/// </summary>
[CreateAssetMenu(fileName = "CollectorProgramConfig", menuName = "The Collector/Collector Program Config")]
public class CollectorProgramConfig : ScriptableObject
{
    /// <summary>ServerConfig entry key holding the_collector's Program ID per backend environment.</summary>
    public const string ProgramIdKey = "CollectorProgramId";

    [Tooltip("Provides the Program ID via a \"" + ProgramIdKey + "\" entry, resolved per backend environment.")]
    [SerializeField] private ServerConfig _serverConfig;

    [Tooltip("Provides UsdcMint, resolved per Solana cluster.")]
    [SerializeField] private WalletProviderConfig _walletProviderConfig;

    // Guarded rather than a bare `new PublicKey(...)`: Production's own CollectorProgramId
    // entry is documented blank (see Assets/Configs/README.md — the contract isn't deployed to
    // mainnet yet), and nothing upstream of this gates ContractManager's contract-touching calls
    // by environment, so a blank entry would otherwise throw an opaque PublicKey-constructor
    // exception instead of a message that actually explains what's missing.
    public PublicKey ProgramId
    {
        get
        {
            var programId = _serverConfig.Get(ProgramIdKey);
            if (string.IsNullOrEmpty(programId))
                throw new InvalidOperationException(
                    $"[CollectorProgramConfig] No \"{ProgramIdKey}\" entry for the current environment " +
                    $"({_serverConfig.ActiveEnvironment}) — the_collector isn't deployed there yet.");
            return new PublicKey(programId);
        }
    }

    public PublicKey UsdcMint => new(_walletProviderConfig.UsdcMint);
}

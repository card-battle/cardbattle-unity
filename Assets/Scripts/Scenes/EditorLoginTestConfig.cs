#if UNITY_EDITOR
using UnityEngine;

/// <summary>
/// Editor-only test credentials LoginScene uses to bypass wallet connect (see
/// LoginScene's "EDITOR ONLY shortcut" doc comment) — lets devs iterate on
/// post-login scenes without a real wallet build. Shared across the team (not
/// gitignored), so keep a placeholder/dev-only JWT here, never a real player's
/// credentials. The user profile itself isn't configured here — LoginScene fetches
/// it for real via GameManager.FetchAndCacheProfile() (GET /users/me) using this
/// token, same as the real wallet-connect path.
///
/// TestWalletSecret is a separate, optional bypass for the *Solana* signer (Web3.Wallet/
/// Web3.Account), which AccessToken alone does nothing for — LoginScene's editor branch never
/// touches Web3, so without this, anything needing to sign a transaction (e.g.
/// CollectorClient.SendAsync) has no wallet in Standalone Editor Play Mode (LoginWalletAdapter
/// throws NotImplementedException there). Same caveat as AccessToken applies with extra force:
/// this field is a real private key once filled in, not a short-lived token — devnet test
/// wallets only, never a mainnet-funded secret, since this asset is committed to the repo.
///
/// Create an instance via Assets > Create > The Collector > Editor Login Test Config, and
/// assign it on GameManager's persistent GameObject in BootstrapScene (see
/// GameManager._editorLoginTestConfig) — not per-scene, since GameManager is the one
/// persistent singleton LoginScene reads it through. Only compiled in the Editor — mirrors
/// GameManager's own #if UNITY_EDITOR field, so this type (and any asset referencing it)
/// doesn't exist in player builds.
/// </summary>
[CreateAssetMenu(fileName = "EditorLoginTestConfig", menuName = "The Collector/Editor Login Test Config")]
public class EditorLoginTestConfig : ScriptableObject
{
    [Tooltip("Paste a test JWT here to bypass wallet connect in the Editor.")]
    [SerializeField] private string _accessToken;

    [Tooltip("View only field for editor wallet address.")] 
    [SerializeField] private string _walletAddress;

    [Tooltip(
        "Optional: a devnet test wallet's secret (12/24-word mnemonic, \"[1,2,...]\" byte " +
        "array, or base58 private key) to also auto-log Web3.Instance into an InGameWallet on " +
        "Editor bypass, so CollectorClient.SendAsync has a real signer. Devnet only — never a " +
        "mainnet-funded secret, this asset is committed to the repo.")]
    [SerializeField] private string _testWalletSecret;

    public string AccessToken => _accessToken;
    public string WalletAddress => _walletAddress;
    public string TestWalletSecret => _testWalletSecret;
}
#endif

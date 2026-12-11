using System;

/// <summary>
/// Client-side view of the authenticated user, decoupled from the REST DTOs
/// (AuthUser and UserProfileResponse, in Network/Models/RestModels.cs). Only ever
/// populated by GameManager.FetchAndCacheProfile() (GET /users/me, called once the
/// NetworkManager socket connection is up — see LoginScene.StartProfileStep), not from
/// /auth/verify's response — WalletConnect.OnAuthenticated only carries the access token.
/// </summary>
[Serializable]
public class UserProfile
{
    public string Id;
    public string WalletAddress;
    public string Username;
    public string Avatar;
    public string CreatedAt;
    public string DisplayName;
    public UserStats Stats;

    /// <summary>Client-only convenience field — which wallet app (e.g. "Phantom") this session
    /// connected through, per WalletConnect.KnownWalletNames. Never sourced from the REST DTO
    /// (the server has no notion of it); set locally so a returning-user "Continue as X" UI or
    /// similar can read it without threading a separate value around. Empty when the wallet
    /// package was already cached at the MWA layer, so no pick (and thus no name) fired
    /// for this particular connect.</summary>
    public string WalletName;

    /// <summary>Server already shortens the wallet address into Username (e.g. "7xK...AsU" — see /users/me's schema); shorten WalletAddress ourselves only if that's missing.</summary>
    public string ShortWalletAddress
    {
        get
        {
            if (!string.IsNullOrEmpty(Username)) return Username;
            return StringFormat.ShortenWallet(WalletAddress);
        }
    }
}

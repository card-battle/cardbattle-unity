using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine.Networking;

/// <summary>
/// Plain REST calls via RestHelper.PostJson/GetJson — WalletConnect's SIWS sign-in
/// flow (POST /auth/nonce, POST /auth/verify), GameManager's profile fetch
/// (GET /users/me), the Phase 5 Claim API (GET /pvp/claims, GET /pvp/claimable,
/// GET /pvp/tables/{tableId}/claims, GET /pvp/matches/{matchId}/claim, POST
/// /pvp/matches/{matchId}/claims, POST /pvp/matches/{matchId}/claims/cancel), its PvE Quick
/// Play counterpart (GET /pve/claimable, GET /pve/games/{gameAddress}/claim, POST
/// /pve/games/{gameAddress}/claims, POST /pve/games/{gameAddress}/claims/cancel), and the
/// read-only History API (GET /pve/history, GET /pve/history/{gameAddress}/verify,
/// GET /pvp/history, GET /pvp/history/{matchId}). No wallet-adapter or scene dependency,
/// unlike the rest of WalletConnect, so FetchNonce is directly testable in the Editor's
/// default Standalone Play Mode target (see WalletConnectTest.cs). Request/response DTOs
/// live in Network/Models/RestModels.cs. Split out of WalletConnect.cs, which now
/// just builds requests and calls into this for the HTTP leg. Add new REST
/// endpoints here as they come online.
/// </summary>
public static class RestService
{
    /// <summary>POST /auth/nonce { walletAddress, chainId? } → nonce.</summary>
    public static async UniTask<string> FetchNonce(string baseUrl, string walletAddress, string chainId)
    {
        var request = new NonceRequest
        {
            WalletAddress = walletAddress,
            ChainId = string.IsNullOrEmpty(chainId) ? null : chainId,
        };
        var response = await RestHelper.PostJson<NonceResponse>(Url(baseUrl, "auth/nonce"), request);
        return response.Nonce;
    }

    /// <summary>
    /// POST /auth/verify { input: SignInPayload, output } → { accessToken, user }.
    /// Caller (WalletConnect) builds the request — base64→base58 re-encoding of the
    /// wallet's signature is a wallet/SDK concern, not an HTTP one.
    /// </summary>
    public static async UniTask<AuthResponse> VerifySignIn(string baseUrl, SiwsVerifyRequest verifyRequest)
    {
        return await RestHelper.PostJson<AuthResponse>(Url(baseUrl, "auth/verify"), verifyRequest);
    }

    /// <summary>GET /users/me (Authorization: Bearer accessToken) → the caller's own profile, including display name and stats.</summary>
    public static UniTask<UserProfileResponse> GetProfile(string baseUrl, string accessToken)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<UserProfileResponse>(Url(baseUrl, "users/me"), headers);
    }

    /// <summary>GET /users/{id} (Authorization: Bearer accessToken) → another user's profile, same shape as GET /users/me.</summary>
    public static UniTask<UserProfileResponse> GetProfileOther(string baseUrl, string accessToken, string userId)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<UserProfileResponse>(Url(baseUrl, $"users/{userId}"), headers);
    }

    /// <summary>
    /// PATCH /users/me (Authorization: Bearer accessToken, multipart/form-data) → updated profile,
    /// same shape as GET /users/me. Partial update: only the non-null arguments are sent as form
    /// fields, so passing just username (no avatarBytes) updates the name alone. avatarBytes/
    /// avatarFileName must both be set together to include the "avatar" binary section.
    /// </summary>
    public static UniTask<UserProfileResponse> UpdateProfile(string baseUrl, string accessToken,
        string username = null, byte[] avatarBytes = null, string avatarFileName = null)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };

        var form = new List<IMultipartFormSection>();
        if (username != null) form.Add(new MultipartFormDataSection("username", username));
        if (avatarBytes != null)
            form.Add(new MultipartFormFileSection("avatar", avatarBytes, avatarFileName, AvatarContentType(avatarFileName)));

        return RestHelper.PatchMultipart<UserProfileResponse>(Url(baseUrl, "users/me"), form, headers);
    }

    /// <summary>Picks the avatar section's Content-Type from its file extension — callers aren't
    /// guaranteed to always hand back the same image format (PopupProfile.ChangeAvatarAsync
    /// currently always uploads a cropped PNG, but that's this method's caller's choice, not a
    /// guarantee this method should assume), so this can't be a fixed constant.</summary>
    private static string AvatarContentType(string fileName)
    {
        var lower = fileName?.ToLowerInvariant() ?? "";
        return lower.EndsWith(".jpg") || lower.EndsWith(".jpeg") ? "image/jpeg" : "image/png";
    }

    /// <summary>GET /config (no auth) → server-wide fee/limit constants and the collection allowlist.</summary>
    public static UniTask<ConfigResponse> GetConfig(string baseUrl)
    {
        return RestHelper.GetJson<ConfigResponse>(Url(baseUrl, "config"));
    }

    // ================ Claim API (Phase 5, Implemented) ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Claim API (REST)" sheet. See RestModels.cs's
    // PvpClaimState-family DTOs doc comment for the shared error-code list — branch on
    // ApiException.ResponseCode/ResponseBody rather than a dedicated error type.

    /// <summary>GET /pvp/claims?cursor=&limit= (Bearer) → caller's own claim history, cursor-paginated (server clamps limit to 1..100).</summary>
    public static UniTask<PvpClaimHistoryResponse> GetClaimHistory(string baseUrl, string accessToken, string cursor = null, int? limit = null)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        var query = new List<string>();
        if (!string.IsNullOrEmpty(cursor)) query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        if (limit.HasValue) query.Add($"limit={limit.Value}");
        string qs = query.Count > 0 ? "?" + string.Join("&", query) : "";
        return RestHelper.GetJson<PvpClaimHistoryResponse>(Url(baseUrl, $"pvp/claims{qs}"), headers);
    }

    /// <summary>GET /pvp/claimable (Bearer) → every match the caller has won across every table, batch-fetched on-chain in 2 RPC calls total. The "what can I claim right now" dashboard view.</summary>
    public static UniTask<List<PvpClaimState>> GetAllClaimable(string baseUrl, string accessToken)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<List<PvpClaimState>>(Url(baseUrl, "pvp/claimable"), headers);
    }

    /// <summary>GET /pvp/tables/{tableId}/claims (Bearer) → DB-only claim summaries for the caller's matches on one table. An unknown/foreign tableId returns [] rather than 404.</summary>
    public static UniTask<List<PvpTableClaimSummary>> GetTableClaims(string baseUrl, string accessToken, string tableId)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<List<PvpTableClaimSummary>>(Url(baseUrl, $"pvp/tables/{tableId}/claims"), headers);
    }

    /// <summary>GET /pvp/matches/{matchId}/claim (Bearer) → read-only claim status for one match, read live on-chain (not batched, so it's the freshest check right before submitting a claim). 404 MATCH_NOT_FOUND, 403 NOT_WINNER, 503 RPC_UNAVAILABLE.</summary>
    public static UniTask<PvpClaimState> GetClaimState(string baseUrl, string accessToken, string matchId)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<PvpClaimState>(Url(baseUrl, $"pvp/matches/{matchId}/claim"), headers);
    }

    /// <summary>
    /// POST /pvp/matches/{matchId}/claims (Bearer) → builds an unsigned claim_game instruction
    /// for the caller to sign + broadcast themselves (server never submits). Idempotent per
    /// request.IdempotencyKey within the pending window. Rate limit 5 req/30s/user.
    /// </summary>
    public static UniTask<PvpPrepareClaimResponse> PrepareClaim(string baseUrl, string accessToken, string matchId, PvpPrepareClaimRequest request)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.PostJson<PvpPrepareClaimResponse>(Url(baseUrl, $"pvp/matches/{matchId}/claims"), request, headers);
    }

    /// <summary>
    /// POST /pvp/matches/{matchId}/claims/cancel (Bearer, no body) → abandons a stale unsigned
    /// PENDING claim so a caller can prepare a new one (different offsetMints/mints, or the
    /// wallet rejected/timed out) without waiting for claimDeadline. Rate limit 5 req/30s/user.
    /// </summary>
    public static UniTask<PvpCancelClaimResponse> CancelClaim(string baseUrl, string accessToken, string matchId)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.PostJson<PvpCancelClaimResponse>(Url(baseUrl, $"pvp/matches/{matchId}/claims/cancel"), new { }, headers);
    }

    // ================ Claim API (PvE Quick Play, New — PR #90 bug #47) ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "Claim API (REST)" sheet, "Claim API (REST) — PvE
    // Quick Play" section. All four PvE claim endpoints are wired up here now — GET
    // /pve/games/{gameAddress}/claim and POST /pve/games/{gameAddress}/claims (prepare) existed
    // on the server before PR #90, GET /pve/claimable and POST .../claims/cancel are new in it.
    // PveClaimState (see RestModels.cs) is the shape both GET /pve/claimable's items and GET
    // /pve/games/{gameAddress}/claim return.

    /// <summary>GET /pve/claimable (Bearer) → every settled Quick Play game the caller won and hasn't fully claimed yet, batch-fetched on-chain in one RPC call. Same "what can I claim right now" dashboard shape as PVP's GetAllClaimable; COMPLETED games are excluded, ordered settledAt ascending (oldest first).</summary>
    public static UniTask<List<PveClaimState>> GetPveAllClaimable(string baseUrl, string accessToken)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<List<PveClaimState>>(Url(baseUrl, "pve/claimable"), headers);
    }

    /// <summary>GET /pve/games/{gameAddress}/claim (Bearer) → read-only claim plan for one Quick Play game, read live on-chain (freshest check right before submitting a claim) — mirrors PVP's GetClaimState. 404 when the game doesn't exist or isn't the caller's, 403 NOT_WINNER, 503 RPC_UNAVAILABLE.</summary>
    public static UniTask<PveClaimState> GetPveClaimState(string baseUrl, string accessToken, string gameAddress)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<PveClaimState>(Url(baseUrl, $"pve/games/{gameAddress}/claim"), headers);
    }

    /// <summary>
    /// POST /pve/games/{gameAddress}/claims (Bearer) → builds an unsigned claim_game instruction
    /// for the caller to sign + broadcast themselves (server never submits), mirroring PVP's
    /// PrepareClaim. Idempotent per request.IdempotencyKey within the pending window. Rate limit
    /// 5 req/30s/user. 422 MINT_NOT_RELEASABLE/OFFSET_NOT_ALLOWED, 409 CLAIM_ALREADY_PROGRESSED/
    /// CLAIM_IDEMPOTENCY_CONFLICT, 403 NOT_WINNER, 503 RPC_UNAVAILABLE.
    /// </summary>
    public static UniTask<PvePrepareClaimResponse> PreparePveClaim(string baseUrl, string accessToken, string gameAddress, PvePrepareClaimRequest request)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.PostJson<PvePrepareClaimResponse>(Url(baseUrl, $"pve/games/{gameAddress}/claims"), request, headers);
    }

    /// <summary>
    /// POST /pve/games/{gameAddress}/claims/cancel (Bearer, no body) → abandons a stale unsigned
    /// PENDING claim plan so the caller can prepare a new one, mirroring PVP's CancelClaim. Never
    /// rolls back on-chain state (cardsClaimed/rake already paid are untouched) and can't cancel a
    /// transaction already sent to Solana — only the server-side unsigned plan. 409 CLAIM_NOT_PENDING
    /// when there's no PENDING claim. Rate limit 5 req/30s/user.
    /// </summary>
    public static UniTask<PveCancelClaimResponse> CancelPveClaim(string baseUrl, string accessToken, string gameAddress)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.PostJson<PveCancelClaimResponse>(Url(baseUrl, $"pve/games/{gameAddress}/claims/cancel"), new { }, headers);
    }

    // ================ History API (PvE & PvP, read-only) ================
    // Docs/PostmanDoc/Endpoint-Design.xlsx, "History API (REST)" sheet.

    /// <summary>GET /pve/history?cursor=&limit= (Bearer) → caller's own Quick Play game history, cursor-paginated (server clamps limit to 1..100, default 20).</summary>
    public static UniTask<PveHistoryResponse> GetPveHistory(string baseUrl, string accessToken, string cursor = null, int? limit = null)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        var query = new List<string>();
        if (!string.IsNullOrEmpty(cursor)) query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        if (limit.HasValue) query.Add($"limit={limit.Value}");
        string qs = query.Count > 0 ? "?" + string.Join("&", query) : "";
        return RestHelper.GetJson<PveHistoryResponse>(Url(baseUrl, $"pve/history{qs}"), headers);
    }

    /// <summary>GET /pve/history/{gameAddress}/verify (Bearer) → provably-fair recompute/compare for one finished Quick Play game. 404 if the game doesn't exist, isn't owned by the caller, or isn't FINISHED.</summary>
    public static UniTask<PveHistoryVerifyResponse> GetPveHistoryVerify(string baseUrl, string accessToken, string gameAddress)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<PveHistoryVerifyResponse>(Url(baseUrl, $"pve/history/{gameAddress}/verify"), headers);
    }

    /// <summary>GET /pvp/history?cursor=&limit= (Bearer) → "my matches" list (caller as either p1 or p2), cursor-paginated (server clamps limit to 1..100, default 20).</summary>
    public static UniTask<PvpHistoryResponse> GetPvpHistory(string baseUrl, string accessToken, string cursor = null, int? limit = null)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        var query = new List<string>();
        if (!string.IsNullOrEmpty(cursor)) query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        if (limit.HasValue) query.Add($"limit={limit.Value}");
        string qs = query.Count > 0 ? "?" + string.Join("&", query) : "";
        return RestHelper.GetJson<PvpHistoryResponse>(Url(baseUrl, $"pvp/history{qs}"), headers);
    }

    /// <summary>GET /pvp/history/{matchId} (Bearer) → full match detail for a replay/fairness screen. 404 if not found or the caller is neither p1 nor p2 (no participant probing).</summary>
    public static UniTask<PvpHistoryDetail> GetPvpHistoryDetail(string baseUrl, string accessToken, string matchId)
    {
        var headers = new Dictionary<string, string> { { "Authorization", $"Bearer {accessToken}" } };
        return RestHelper.GetJson<PvpHistoryDetail>(Url(baseUrl, $"pvp/history/{matchId}"), headers);
    }

    private static string Url(string baseUrl, string path) => $"{baseUrl.TrimEnd('/')}/{path}";
}

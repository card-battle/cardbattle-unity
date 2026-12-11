# Assets/Configs

ScriptableObject config assets read by the persistent managers/scenes. Most follow the same pattern: `Assets > Create > The Collector > ...` in the Editor menu, then drag the resulting `.asset` onto the consuming component's Inspector field. None of these need code changes to reconfigure — flip fields/dropdowns in the Inspector instead.

## ServerConfig.asset

- Script: `AGame.ContentPipeline.ServerConfig` (from the `com.agame.content-pipeline` package, not under `Assets/Scripts/`)
- Consumed by: `GameManager._environmentConfig`, exposed as `GameManager.Instance.EnvironmentConfig` — `NetworkManager` and `WalletConnect` both read the asset through that single reference instead of each holding their own field, so there's only one place to (mis)assign it.
- Single source of truth for which backend the client talks to (Socket.IO connection + REST `/auth/nonce`, `/auth/verify`) plus a handful of other per-environment values. Generic key/value shape (`Entries`, each a `Key` + `Local`/`Development`/`Production` triple) rather than fixed fields — look one up in code with `ServerConfig.Get("<Key>")`, which resolves to the value for whichever `Environment` the asset's dropdown is set to.
- `WalletConnectTest` (manual QA harness) doesn't hold its own reference — it reads through whichever `WalletConnect` component you drag into it, so nothing extra to configure there.

| Key | Local | Development | Production |
|---|---|---|---|
| `ServerUrl` | `http://localhost:3001` | `https://b05-dev-api.thecollector.fun/` | *(blank — no real prod endpoint exists yet)* |
| `SwisChainId` (CAIP-2, for SIWS) | `solana:devnet` | `solana:devnet` | `solana:mainnet` |
| `CollectorProgramId` | (the_collector's on-chain Program ID) | same as Local | *(blank)* |
| `AvatarUrl` | `https://srdevelop.s3.ap-southeast-1.amazonaws.com/` | same as Local | same as Local |
| `Deeplink` | `https://b05-dev.thecollector.fun/join/` | same as Local | `https://thecollector.fun/join/` |
| `CollectorCrypt` | `https://collectorcrypt.com` | same as Local | same as Local |
| `PhantomAppMetaDataUrl` | `https://b05-dev.thecollector.fun/` | same as Local | `https://thecollector.fun/` |

The `Environment` dropdown on the asset picks which column is active for every reader. Flip it there to switch environments.

`AvatarUrl` is the per-environment prefix `AvatarLoader.Apply` (via `NetworkManager.AvatarUrl`) prepends to `UserProfile.Avatar` (a relative path from `GET /users/me`) before handing the full URL to `ImageCache`. `Deeplink` is the base `GameManager.InviteDeeplinkBaseUrl` prepends to a table id (see `LobbyTableUI.HandleInviteClicked` / `DeepLinkManager`'s parser, which must stay in sync with that format). `CollectorCrypt` is the marketplace URL `TableCardViewUI` opens out to. `PhantomAppMetaDataUrl` is read by `WalletConnect.cs` for the Phantom-deeplink connect flow's app metadata.

## WalletProviderConfig.asset

- Script: `Assets/Scripts/Network/Services/WalletProviderConfig.cs`
- Consumed by: `HeliusService._config`, `SolanaNft._config`, and `WalletAssetService._config` (all persistent, used from `HomeScene`/`MyCardPopup`) — one asset shared by all three, not one config per class.
- Edit it via **Window > AGameTools > WalletProviderConfig** instead of hunting it down in the Project window (`WalletProviderConfigWindow.cs`, embeds the normal Inspector, offers a Create button if the asset is ever missing).
- Single source of truth for both wallet-data backends: Helius's DAS API (`HeliusService`) and the raw Solana SDK RPC client (`SolanaNft`, deliberately Helius-free — see its class doc comment). Replaces the old `HeliusConfig.asset`/`HeliusConfig.cs`, which is gone.
- `Cluster` is `Solana.Unity.SDK.RpcCluster` (the SDK's own enum, not a custom one) — `SolanaNft` syncs `Web3.Instance.rpcCluster`/`customRpc` from it once, in `Awake()`, so the SDK's own Inspector defaults can't silently drift out of sync with Helius's cluster.

| Field | Notes |
|---|---|
| Provider | `Helius` / `SolanaSdk` dropdown — which backend `WalletAssetService.Active` resolves to |
| Cluster | `MainNet` / `DevNet` / `TestNet` / `LocalNet` dropdown — picks every per-cluster field below, for **both** backends |
| Devnet/Mainnet Api Key | Helius API key per cluster (from the Helius dashboard) — used for `HeliusService`'s DAS/RPC calls |
| Devnet/Mainnet Custom Rpc | Optional non-Helius RPC endpoint per cluster for `SolanaNft`'s `Web3.Rpc` (e.g. a rate-limit-friendly provider like QuickNode). Blank means the SDK's own default public endpoint for that cluster. Deliberately never set to Helius's URL — that would make `SolanaNft` stop being a genuine Helius-free comparison. |
| Scope | `AllAssets` (everything the wallet holds) or `FilteredByCollection` — honored by both `HeliusService.GetAssetsByOwner` (via `searchAssets`) and `SolanaNft.FetchNftsViaSdk` (via on-chain Metaplex `collectionLink`) |
| Devnet/Mainnet Collection Addresses | Mint/group addresses to filter by per cluster — only used when Scope = `FilteredByCollection`. Helius runs one `searchAssets` sweep per address (its grouping filter only accepts one collection per call) and merges the results. Manually entered for now; expected to eventually come from the backend instead. |
| Devnet/Mainnet Usdc Mint | USDC SPL token mint address per cluster — used by both backends' `GetUsdcBalance` |
| Price Trait Type | Off-chain attribute name read as a card's price (`"Insured Value"` for Collector Crypt cards) — used by both backends |

## GameConfig.asset

- Script: `Assets/Scripts/Core/Managers/GameConfig.cs`
- Consumed by: `GameManager._gameConfig` only — `ChatPopup` and `GameSceneUI` don't hold their own reference, they read the values through `GameManager.Instance.*` instead (so this is the one place the asset needs to be assigned, unlike `WalletProviderConfig`'s "every holder gets its own field" pattern).
- Not a per-environment config like `ServerConfig` — single flat value per field, no Local/Dev/Production split.

| Field | Notes |
|---|---|
| Keyboard Avoid Smooth Time | `ChatPopup`'s sheet slide speed (canvas units/sec) when the on-screen keyboard opens/closes — read via `GameManager.Instance.KeyboardAvoidSmoothTime` |
| Wallet Cache Time Seconds | `CardDataCache`'s app-resume threshold — only refetches wallet assets if the app was backgrounded at least this long — read via `GameManager.Instance.WalletCacheTimeSeconds` |
| Sol Transfer | SOL reserved for network fees on a transfer (not lamports) — checked against `SolBalance` before letting a deposit/withdraw go through in `CardDetailUI`/`BagViewUI`/`ProcessPocketViewUI` — read via `GameManager.Instance.SolTransfer` |

## Editor/EditorLoginTestConfig.asset

- Script: `Assets/Scripts/Scenes/EditorLoginTestConfig.cs` — entirely wrapped in `#if UNITY_EDITOR`, so this type doesn't exist in Player builds at all.
- Consumed by: `LoginScene._editorLoginTestConfig` (also `#if UNITY_EDITOR`-only)
- **Must live under a folder literally named `Editor`** (i.e. `Assets/Configs/Editor/`, not `Assets/Configs/`) — Unity unconditionally strips any asset under an `Editor`-named folder from every Player build, regardless of references. That's what keeps this out of shipped builds even though the code-level `#if UNITY_EDITOR` guard would already prevent anything from referencing it there.
- Lets devs skip the real wallet-adapter flow in Play Mode — `Web3.Instance.LoginWalletAdapter()` throws `NotImplementedException` in the Editor (only real Android/iOS/WebGL builds implement it; see `WalletConnect.cs`'s class doc comment) — by pasting in a pre-obtained JWT instead.

| Field | Notes |
|---|---|
| Access Token | A JWT that's actually valid against whichever backend `ServerConfig` currently points at — NetworkManager's handshake will reject a token from the wrong environment. |

There's no separate profile field here anymore — `LoginScene` fetches the real profile via `GameManager.FetchAndCacheProfile()` (`GET /users/me`, using this same Access Token) right after connecting, same as the real wallet-connect path.

This asset **is shared across the team and committed to the repo** (not gitignored) — only ever put dev/test values in it, never a real player's token or wallet.

## Related, but not an asset in this folder: the Web3 component

`WalletConnect` (real, non-Editor login) requires a configured `Web3` component (from `com.solana.unity_sdk`) to already exist in the scene — its **Rpc Settings** and **Wallets Options** (including Mobile Wallet Adapter identity: app name/icon/uri) are set directly on that component in the Inspector, not via a shared `ScriptableObject` asset like the ones above. `WalletConnect` does not create one itself, since the SDK can't guess real identity values.

It already exists in `LoginScene`: it lives on the **`BlockChain`** GameObject, alongside `WalletConnect`, `HeliusService`, and `MainThreadDispatcher`. If you need to check/adjust Rpc Settings or Wallets Options, that's the GameObject to select. (`WalletConnect.cs`'s own class doc comment claims none exists anywhere in the project — that's stale; go by the scene, not that comment.)

## Setting up a new machine

1. The `.asset` files above should already exist and be checked into the repo — no need to re-create them via `Assets > Create` unless one is genuinely missing.
2. Confirm `ServerConfig.asset` is assigned to `GameManager._environmentConfig` in `Bootstrap.unity`.
3. Confirm `GameConfig.asset` is assigned to `GameManager._gameConfig` in `Bootstrap.unity` — `ChatPopup`/`GameSceneUI` need nothing of their own, they read it through `GameManager.Instance`.
4. Confirm `WalletProviderConfig.asset` is assigned to `HeliusService._config`, `SolanaNft._config`, and `WalletAssetService._config` (same asset instance for all three).
5. (Editor only, for skipping wallet connect during dev) Confirm `Editor/EditorLoginTestConfig.asset` is assigned to `LoginScene._editorLoginTestConfig`, and that its `Access Token` is valid for whichever environment `ServerConfig.Environment` is currently set to.
6. Pick the active backend via `ServerConfig.Environment` (`Local` / `Development` / `Production`) — this single dropdown drives both the socket connection and REST auth calls project-wide.

## What's committed vs. not

All `.asset` files in this folder are committed to the repo (no `.gitignore` entry for `Assets/Configs`). Keep that in mind before pasting in anything that shouldn't be visible to everyone with repo access — e.g. don't put a real production secret in a field only meant for local testing.

# The Collector

A Unity mobile card game. The client is a thin state/UI/network layer — game rules, matchmaking, and the source of truth for player state all live on a backend server; this repo is the frontend that renders that state and talks to the server over **Socket.IO**.

Players stake real NFT cards (Collector Crypt graded cards, each carrying a USDC-denominated insured value) into a match. **PvP** pits two players' staked cards against each other in a wave-based elimination sequence — each round a weighted random roll (weighted by each card's value) knocks out one card until only one side is left standing; the winner claims the whole pot, their own cards plus the loser's. **PvE (Quick Play)** runs the same elimination engine against "the House" (a bot opponent drawn from a House card vault) instead of a second player, with winnings settling straight into the player's Bag instead of a manual claim step. Every match exposes a provably-fair verification popup (hashed/revealed server seed, nonce, per-round roll data) so the elimination order can be independently checked.

- **Engine**: Unity `6000.3.17f1`, Universal Render Pipeline
- **Company / Product**: Card Battle
- **Platform target**: Android, iOS, WebGL

## What's here

- A bootstrap → login → home → lobby → game flow backed by a persistent Socket.IO connection to the game server.
- Wallet-based auth (Sign-In-With-Solana via the Solana Unity SDK / Mobile Wallet Adapter) as the login method, verified against the backend.
- NFT/card portfolio display for the connected wallet, via either the Helius DAS API (`HeliusService`) or the raw Solana SDK RPC path (`SolanaNft`) — selectable through `WalletProviderConfig`.
- PvP and PvE (Quick Play) card battles, both driven by the same server-side wave-elimination engine, plus a Fairness popup for verifying any match's outcome.
- On-chain card staking (deposit/withdraw into the game's escrow) and pot claiming, signed through the connected wallet — see [Blockchain](#blockchain) below.
- HybridCLR C# hot-update support, loaded at startup before the first gameplay scene.
- Runs on Android, iOS, and WebGL from the same codebase.

## Getting started

There's no CLI build/test tooling — this is a pure Unity Editor project.

1. Install Unity **6000.3.17f1** (must match `ProjectSettings/ProjectVersion.txt`).
2. Open this folder in Unity Hub / the Unity Editor.
3. Open `Assets/Scenes/Bootstrap.unity` (the entry scene) and hit Play, or use **File > Build Settings** to build.
4. Configs (backend environment, wallet-provider/Helius keys, editor login shortcut) are ScriptableObject assets under `Assets/Configs/` — see [`Assets/Configs/README.md`](Assets/Configs/README.md) for what each one does and how to point the client at Local/Dev/Production.

> **Note:** the real wallet login (`Web3.Instance.LoginWalletAdapter()`) throws `NotImplementedException` on Standalone, including the Editor's default Play Mode target. To exercise real login, switch the Editor build target to Android or run on a device; to skip it during dev, use `Assets/Configs/EditorLoginTestConfig.asset` (paste a JWT valid for the selected environment).

`Assembly-CSharp.csproj`/`.sln` at the repo root are Editor-generated (Rider/VS) — don't hand-edit them.

## Architecture

### Scene flow

`Bootstrap → LoginScene → HomeScene → LobbyScene → GameScene` (this is the build order; `Bootstrap` is build index 0). The four gameplay scenes mirror `GameManager.GameState` (`Login/Home/Lobby/Game`). Each scene has a matching controller script under `Assets/Scripts/Scenes/`, extending `BaseScene` (which preloads a scene's Addressable dependencies by label before switching).

`BootstrapScene` loads the HybridCLR hot-update assemblies (failure is non-fatal — the game continues without them), then hands off to `LoginScene`.

### Persistent managers (`Assets/Scripts/Core/Managers/`)

Singletons using `AGame.Core`'s `SingletonMono<T>` (survive scene loads via `DontDestroyOnLoad`); placed as GameObjects in the Bootstrap scene:

- **`GameManager`** — top-level game state (`GameState` enum) and cached session data (access token, `UserProfile`, wallet card data). No game rules — those are server-side.
- **`NetworkManager`** — the Socket.IO client to the backend (see below).
- **`UIManager`** — the app's one alert/confirm popup and loading overlay, request-queued.
- **`HeliusService`** / **`SolanaNft`** — two `IWalletAssetService` implementations (Helius DAS API vs raw Solana SDK RPC). **`WalletAssetService.Active`** resolves which is live from `WalletProviderConfig`.

### Networking

`NetworkManager` wraps `com.magithar.socketio-unity` (WebSocket transport only, on every platform including WebGL — the backend rejects the library's default polling handshake). It's protocol-agnostic: `Emit`/`On` for raw JSON plus typed `Emit<T>`/`On<T>` (Newtonsoft), with `RegisterSubscription` for subscriptions that must be re-sent after every reconnect. Per-feature routing is layered on top, one trio per event group: `SocketEvents.cs` (event-name constants) + `Network/Client/*SocketClient.cs` (typed wrappers) + `Network/Models/*SocketModels.cs` (DTOs). The wire contract's source of truth is `Docs/PostmanDoc/Endpoint-Design.xlsx`. REST calls (auth, profile) live in `Network/Services/RestService.cs`.

### Blockchain

Wallet connect/sign-in is live (`Network/Blockchain/WalletConnect.cs`, backed by `com.solana.unity_sdk`'s `Web3` component) and gates login via a Sign-In-With-Solana ceremony (`POST /auth/nonce` → sign → `POST /auth/verify` → JWT). It uses a manual SIWS fallback rather than the SDK's combined MWA call — see the `SignIn()` doc comment for why. Card portfolio reads go through `HeliusService`/`SolanaNft`. `Network/Blockchain/TheCollector/` is a byte-exact C# port of the `the_collector` Anchor program's TS client (9 of its 26 instructions — the ones a player's own wallet can sign), used through `Web3.Wallet` directly. `Core/Managers/ContractManager.cs` orchestrates it (backend-issued oracle signatures, real instruction building, sending) and is wired into deposit/withdraw, create/join/quick-play, cancel, and claim flows across `LobbyScene`/`HomeScene` UI — see that folder's own `README.md` for the full picture.

## Status

- `com.unity.test-framework` backs a local-only EditMode NUnit suite under `Assets/Scripts/Tests/` (gitignored, not committed) covering the `TheCollector` on-chain instruction port; run via **Window > General > Test Runner > EditMode**. No other automated tests yet.
- One `.asmdef` file: `Assets/HotUpdate/HotUpdate.asmdef` marks the hot-updatable assembly. Everything else compiles into the default `Assembly-CSharp` assembly.
- Core framework types (`SingletonMono`, `GameLog`, `AddressableManager`, `HybridCLRLoader`) come from two embedded packages (`com.agame.core`, `com.agame.content-pipeline`) under `Packages/`, so their source isn't under `Assets/`.

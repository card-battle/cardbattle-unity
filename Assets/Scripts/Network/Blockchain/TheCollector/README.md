# Assets/Scripts/Network/Blockchain/TheCollector

> **Ported from `the-collector-smart-contract` @ `770b3be` (2026-09-04).** When that repo
> updates, run the `collector-port-sync` skill (`.claude/skills/collector-port-sync/`) to pull
> in the changes and bump this line — don't hand-edit around it silently.
>
> `770b3be` needed no changes to this folder's files — it only touched `scripts/_common.ts` and
> the `scripts/game/*-prepared.ts` dev scripts (ALT-registry transaction compilation, outside
> this folder's byte-exact-port scope; ported into `Assets/Scripts/Network/Blockchain/
> CollectorVersionedTransaction.cs` and `ContractManager.cs` instead — see
> `CollectorAddressLookupTable`'s doc comment). Bumped anyway so the next sync doesn't re-review
> the same diff.

C# port of `the-collector-smart-contract`'s TS client library (`scripts/lib/*.ts`) — the
instruction encoders, PDA derivation, and account decoders needed to build and send
transactions against the `the_collector` Anchor program from this Unity client. Every file
here is a byte-exact port of a specific TS source file in that repo (each doc comment names
its source); if the on-chain program changes, port the corresponding TS change here too — see
`Assets/Scripts/Tests/Editor/TheCollector/` for the regression suite that should catch a
mismatched change (there's still no automated cross-language parity test like
`tests/p0-elimination-parity.test.ts` on the Rust/TS sides — this is a C#-only regression
suite, not a byte-for-byte diff against the live TS/Rust source).

Nothing here talks to a backend. Nothing here signs with the oracle key. This is purely the
"build a `TransactionInstruction`" layer — sending happens through `CollectorClient`, and
obtaining an oracle signature is the backend's job: `Assets/Scripts/Core/Managers/ContractManager.cs`
(a `SingletonMono`, wired into real scene UI — `CreateTableViewUI`, `JoinTableViewUI`,
`QuickTableGroup2UI`, `ProcessPocketViewUI`/`TransferProgressContentUI`/`SellProgressContentUI`,
`ClaimPopup`/`ClaimDetailViewUI`, `LobbySceneUI`) is the actual orchestrator: it takes a backend
"prepared" response (create_table/join_game/quick_play/bag:deposit), decodes the oracle's Ed25519
pre-instruction out of it via `Assets/Scripts/Network/Blockchain/ChainInstructionBridge.cs`, builds
the real instruction locally from this folder's `Instructions/*.cs`, and sends both through
`CollectorClient`. `stop_table`/`release_stake` (bundled as one atomic "cancel_table") and
`claim_game` go further: the server builds and returns the *entire* instruction already-formed
(`ChainInstructionDescriptor`), and `ContractManager` only decodes + signs + sends it — no
`Instructions/*.cs` builder is involved for those two paths. Real devnet transactions are live
through this flow (see e.g. commit `9334923`'s "last 300 devnet transactions confirmed 299/300").

## Scope: 9 of the program's 26 instructions

Only the instructions a **player's own wallet** can sign are ported. Everything requiring
`house_authority` / `system_operator` / the oracle's own signature (admin ops, House
inventory, `commit_eos_block`, `submit_eos_hash`, `settle_game`, `void_game`,
`force_complete_game`, `close_game`, `close_table`) is out of scope — this client will never
hold those keys.

| Instruction | File | Oracle pre-ix required? |
|---|---|---|
| `create_account` | `Instructions/CollectorAccountInstructions.cs` | Yes (`PlayerSeed`) |
| `deposit_cards` / `withdraw_cards` | `Instructions/CollectorBagInstructions.cs` | No |
| `create_table` | `Instructions/CollectorTableInstructions.cs` | Yes (`FmvCreate`) |
| `stop_table` / `release_stake` | `Instructions/CollectorTableInstructions.cs` | No |
| `join_game` | `Instructions/CollectorGameInstructions.cs` | Yes (`FmvJoin`) |
| `quick_play` | `Instructions/CollectorGameInstructions.cs` | Yes (`FmvQuickplay`) |
| `claim_game` | `Instructions/CollectorGameInstructions.cs` | No |

## Files

**`CollectorLe.cs`** — little-endian byte pack/unpack (`u16`/`u32`/`u64`/`i64`, read + write).
Shared primitive underneath the Borsh (de)serializers, PDA seed bytes, and the hand-built
native instructions below. Everything in this protocol is little-endian.

**`CollectorBorshWriter.cs` / `CollectorBorshReader.cs`** — instruction-arg serialization and
account-data deserialization, ported from anchor.ts's `Borsh` class and decode.ts/game.ts's
offset readers respectively. Covers fixed-width ints, `bool`, fixed-length byte arrays,
`Pubkey`, and borsh `Option<T>`/`Vec<T>`.

**`CollectorDiscriminators.cs`** — the 8-byte Anchor instruction discriminators, copied
literally from anchor.ts's `DISC` table rather than recomputed at runtime (zero hash-domain
risk). Also has `Data(discriminator, args)`, the `disc ‖ args` concatenation every instruction
builder uses.

**`CollectorPda.cs`** — every PDA this client needs: the `the_collector` program's own
(`Config`, `GasStation`, `EscrowAuth`, House/System markers, `Account`, `BagCard`, `Table`,
`Game` for both PvP and PvE/Quick Play) plus the Metaplex pNFT PDAs (`Metadata`,
`MasterEdition`, `TokenRecord`) and the ATA helper. The Metaplex/SPL program IDs
(`TokenMetadataProgram`, `AuthRulesProgram`, `TokenProgram`, `AtaProgram`) are hardcoded
constants here, not per-cluster config — they're canonical across devnet/mainnet, unlike the
program ID and USDC mint (see `CollectorProgramConfig`).

**`CollectorEd25519Program.cs`** — builds the native `Ed25519SigVerify` pre-instruction the
oracle-gated instructions require immediately before them. Does **not** sign anything — the
oracle's private key never lives on this client. Callers pass in a `(signature, oraclePublicKey)`
pair obtained from the backend's oracle-signing, which is live in production now (see "Current
status" below) — `ContractManager` is the caller that supplies it, decoded out of a backend
response via `ChainInstructionBridge`.

**`CollectorComputeBudget.cs`** — the one native `ComputeBudget` instruction the SDK doesn't
already provide (`RequestHeapFrame`). `SetComputeUnitLimit` is reused as-is from the SDK's own
`Solana.Unity.Programs.ComputeBudgetProgram`.

**`CollectorOracleMessages.cs`** — the exact byte layout of every oracle-signed message
(`PlayerSeed`, `FmvCreate`, `FmvJoin`, `FmvQuickplay`, `EosHash`, `EosCommit`) plus
`HashCardFmvs`. Pure functions, no signing — exists so client and backend agree on what bytes
get signed.

**`CollectorClient.cs`** — `SendAsync(instructions)`: prepends `SetComputeUnitLimit` +
`SetComputeUnitPrice` (an explicit priority fee — Phantom Android otherwise stalls 40-90s on its
own fee lookup before showing the approval screen) + `RequestHeapFrame(256KB)` (mirrors
`scripts/_common.ts::sendIxs`, plus the priority fee that script has no reason to send — every
transaction to this program needs the first and third or the bump-allocator heap overflows / a
multi-card batch blows the default CU limit; skippable per-call via `prependComputeBudget: false`
when a backend-"prepared" response already bundled its own), sets fee payer from `Web3.Account`,
fetches a blockhash, and signs+sends via a split `SignTransaction` + `SendTransactionAsync` (not
the SDK's combined call) so the blockhash's `LastValidBlockHeight` can be checked against the
current block height after a slow wallet approval, turning an expired-blockhash transaction into
an honest failure instead of one that silently never confirms. `SendVersionedAsync(instructions)`
is the same shape but takes `CollectorInstruction`s and builds a v0 transaction via
`CollectorVersionedTransaction` (see below) — required once any instruction has an
Address-Lookup-Table-resolved account. Whatever wallet is connected (mobile wallet adapter,
in-game wallet, etc.) handles the actual signing either way.

**`CollectorVersionedTransaction.cs`** (in `Network/Blockchain/`, not this folder — it's shared
with `ChainInstructionBridge`, which is backend-facing and deliberately kept out of this
byte-exact-port folder) — `CollectorAccountRef`/`CollectorInstruction`, a plain-or-ALT-lookup
account/instruction pair parallel to the SDK's own `AccountMeta`/`TransactionInstruction` (needed
since those types' constructors are internal to `Solana.Unity.Rpc.dll`); `CollectorAddressLookupTable`
resolves a server-declared ALT address's *real* on-chain content and matches accounts by pubkey
rather than trusting a server-declared index (a live devnet check found one drifting from a
table's actual content); and the v0 message compiler `SendVersionedAsync` calls into. Ported
alongside the 770b3be sync for the-collector-smart-contract's Address Lookup Table registry
(backend issue #101) — see that class's own doc comment for why no vendored-SDK changes were
needed.

**`CollectorErrorCodes.cs`** — the Anchor custom-error messages for `the_collector`, copied
literally (in declaration order) from `errors.rs`'s `#[error_code]` enum, since Anchor numbers
them sequentially starting at 6000 (the Nth variant is 6000+N). `TryDescribe(reason)` turns a
raw RPC rejection reason into the matching friendly message, used by `ContractManager` to surface
plain-language failures instead of a raw Anchor error string.

**`Instructions/`** — one file per instruction family (`CollectorAccountInstructions`,
`CollectorBagInstructions`, `CollectorTableInstructions`, `CollectorGameInstructions`),
matching account order/writability/signer flags to the on-chain `#[derive(Accounts)]` structs
exactly. `CollectorBagInstructions` (the pNFT 8-slot-per-card `remaining_accounts` layout for
deposit/withdraw) is the highest bug-risk file here — double-check against `bag.ts`/`pnft.ts`
directly before changing it.

**`Decode/CollectorAccountDecoders.cs`** — reads `Config`, `Table` (status, dynamic
`game_counter`/`open_games` offsets — shifted by whether `current_game` is `Some`/`None`),
`Game` (state, shifted by PvP vs PvE), `PlayerAccount` (`quick_play_counter`), and `BagCard`
(lifecycle, logical owner). Needed because `join_game` must read `Table.game_counter` and
`quick_play` must read `PlayerAccount.quick_play_counter` on-chain **before** the Game PDA can
be derived (`CollectorPda.Game` / `CollectorPda.QuickGame`) — this isn't optional bookkeeping,
it's a prerequisite step for those two instructions.

## Testing

`Assets/Scripts/Tests/Editor/TheCollector/` mirrors this folder's structure one-for-one
(`Instructions/`, `Decode/` subfolders included) with an EditMode NUnit test file per
production file. Run via **Window > General > Test Runner > EditMode**. No `.asmdef` anywhere
in that tree — it lives under an `Editor`-named folder (stripped from Player builds) with no
custom assembly definition, so it compiles into the implicit `Assembly-CSharp-Editor`
assembly, which gets automatic default-assembly visibility into `Assembly-CSharp` (where
everything under `TheCollector/` actually lives, since *that* also has no `.asmdef`). This
matches the project's existing no-asmdef convention (see `Assets/Scripts/Editor/` for
precedent) rather than introducing the project's first non-HotUpdate asmdef. **If this project
ever adopts asmdefs for `Assets/Scripts/`, these tests will need to move into a matching test
asmdef with an explicit `com.unity.test-framework` reference** — not automatic today.

Coverage is close to everything pure/deterministic here: `CollectorLe`/`CollectorBorshWriter`/
`CollectorBorshReader` (known byte sequences + round-trips), `CollectorDiscriminators` (literal
byte arrays re-hardcoded independently in the test file, so an accidental edit to the
production constant shows up as a failure), `CollectorPda` (5 fixture addresses — Config and
GasStation are independently verified against **real, live devnet accounts** via RPC
`getAccountInfo`, not just self-consistency; see the test file header comment), `CollectorEd25519Program`/
`CollectorComputeBudget` (exact byte-offset layout of the hand-built native instructions),
`CollectorOracleMessages` (3 of 6 message builders spot-checked, plus `HashCardFmvs`), all 9
instruction builders (account order/count/writable/signer flags, discriminator-prefixed data —
`CollectorBagInstructionsTests` gets the most scrutiny, matching that file's own highest-bug-risk
warning), and `CollectorAccountDecoders` (including both branches of the `Table`/`Game`
`Option<Pubkey>`-tag dynamic-offset-shift logic via hand-built fixture buffers — the trickiest
part of the whole port).

**Not covered**: `CollectorClient.cs` (needs a live `Web3` singleton — network/wallet state, not
unit-testable) and `CollectorProgramConfig.cs` (no dedicated file; its only logic is exercised
indirectly through the reflection-based `CollectorProgramConfigTestFactory` every Instructions
test file uses to avoid coupling to the real Inspector-wired `.asset` files).

## Current status (superseded from the original port)

The three items below were true at the initial port; none still are. This folder itself still
takes a signature as a plain parameter everywhere (`CollectorEd25519Program.BuildVerifyIx` and the
4 oracle-gated instruction builders) and never talks to a backend — that scope boundary hasn't
moved — but the *rest of the client* now closes the loop around it:

- **Backend oracle signatures are live.** `pvp:create-table`/`pvp:join-table`/`pve:create`'s
  "prepared" socket responses and `bag:deposit`'s response carry the oracle's Ed25519 signature
  over the relevant message; `ContractManager` decodes it via `ChainInstructionBridge` and prepends
  it immediately before the real instruction, exactly as the on-chain program requires.
- **Scene/UI wiring is live.** See the intro section above for the full `ContractManager` call
  chain and which scene UI components drive it — this is no longer an unwired library.
- **Devnet transactions are live and landing.** Real create_table/join_game/quick_play/
  deposit/withdraw/claim/cancel transactions are being sent and confirmed against devnet (see
  e.g. commit `9334923`'s "last 300 devnet transactions confirmed 299/300, zero failures").

## Config

`CollectorPda`'s methods all take a `programId` (or `config: CollectorProgramConfig`)
explicitly rather than reading a global — get one from a `CollectorProgramConfig` asset
(`Assets/Scripts/Network/Services/CollectorProgramConfig.cs`, create via **Assets > Create >
The Collector > Collector Program Config**).

`CollectorProgramConfig` doesn't own its two values directly — it's a thin facade over two
*existing* configs, to avoid a third copy of cluster-dependent addresses drifting out of sync:

- **`ProgramId`** comes from a referenced `ServerConfig` asset (`_serverConfig`), via a
  `"CollectorProgramId"` entry (`CollectorProgramConfig.ProgramIdKey`) resolved per backend
  environment (Local/Development/Production) — the same pattern `ServerConfig` already uses
  for its `"SwisChainId"` entry (see `WalletConnect.cs`), since backend environment and Solana
  cluster are 1:1 in this project's deployment topology.
- **`UsdcMint`** comes from a referenced `WalletProviderConfig` asset (`_walletProviderConfig`),
  reusing its existing per-cluster `UsdcMint` property (already used by `HeliusService`/`SolanaNft`)
  instead of a second copy.

Both references must be assigned in `CollectorProgramConfig.asset`'s Inspector (already wired
to `Assets/Configs/ServerConfig.asset` / `Assets/Configs/WalletProviderConfig.asset`). Program
ID for mainnet resolves to an empty string (the contract isn't deployed there yet); USDC mint
resolves correctly on both clusters since Circle's mainnet USDC address is fixed and known
regardless of contract deploy status.

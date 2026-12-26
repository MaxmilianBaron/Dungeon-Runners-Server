# Verification

From the repository root, use stable Rust (edition 2024) and .NET 11.

```text
cargo build --manifest-path tools/Cargo.toml --release --locked
tools/target/release/dr-tools test
tools/target/release/dr-tools benchmark
```

With a custom Cargo target directory, use its release binary instead. Commands below use `dr-tools` on PATH.

## Windows package

Stop the local server and close Build.exe. Run `dr-tools package` from the repository root to publish and replace both Windows x64 single-file executables.

## Arithmetic and protocol proofs

Set `TLA2TOOLS_JAR` to the TLA+ 1.8.0 JAR. Use Java 21 and Dafny 4.11.0 on PATH or set `DAFNY` to its executable.

- `dr-tools verify` checks the arithmetic, generated C# and all four protocol models.
- After editing `HealthWire.dfy`, run `dr-tools generate`, review `HealthWire.cs` and rerun `dr-tools verify`.

Dafny verifies fixed-point multiplication, percentage stages, weapon and spell bounds, damage rolls, rounding fractional damage up to whole points and HP accounting. C# supplies the authored inputs and random draws.

| TLC model | Scope |
|---|---|
| HealthSync | One pending hit, one respawn and delayed clock samples |
| MovementSync | Two rooms, three target sessions, four ticks, cancellation and repeated activation |
| CombatSync | Three pending impacts, two heals, interruption, duplicate delivery and one respawn |
| FollowClientSync | Four interruptions, session wrap from 255 to 0, stun recovery and delayed input |

The models check bounded event ordering. Live tests cover actual scheduling, transport and client prediction.

## Trace comparison

`dr-tools healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID` compares one continuous room visit. Set `DR_TRACE_HEALTH=1` on the server. Client rows start with `tick rngIndex hpWire`. The client labels each result with the next tick. HP uses 256 units per point.

Gaps on the server (`Missing`), client (`MissingClient`) or both (`MissingBoth`), conflicting readings and HP or RNG differences fail the check. Each category counts once per tick.

## Regression and performance

`test` runs Rust tests and both C# regression suites. `benchmark` reports fixed-seed map medians and allocations. Compare only matching fingerprints. Windows x64 builds with Rust also compare terrain heights, masks, navigation graphs and blocked edges against C# in alternating order. AVX2 enables native mask merging. Use separate output directories for managed-only and native builds.

Run `dr-tools worlds` with a native Windows build to compare every catalog zone on four fixed seeds. The audit checks placements, layout random draws, navigation nodes, edges and gate states. It also checks stored grids independently of generated floors. A cache hit can skip graph construction. Each row lists the kernels used (height = 1, graph = 2, blockers = 4), elapsed time, thread allocations and the shared fingerprint. Repeat the run before comparing timings.

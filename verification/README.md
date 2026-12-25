# Verification

From the repository root, use stable Rust (edition 2024) and .NET 11.

```text
cargo build --manifest-path tools/Cargo.toml --release --locked
tools/target/release/dr-tools test
tools/target/release/dr-tools benchmark
```

With a custom Cargo target directory, use its release binary instead. Commands below use `dr-tools` on PATH.

## HP proofs

Set `TLA2TOOLS_JAR` to the TLA+ 1.8.0 JAR. Use Java 21 and Dafny 4.11.0 on PATH or set `DAFNY` to its executable.

- `dr-tools verify` checks the arithmetic, generated C# and protocol model.
- After editing `HealthWire.dfy`, run `dr-tools generate`, review `HealthWire.cs` and rerun `dr-tools verify`.

Dafny proves fixed-point rules including damage accounting and packet bounds. TLC checks one target, one pending hit, one respawn and delayed clock samples with the bounds in `HealthSync.cfg`. Test transport, scheduling and combat in game.

## Trace comparison

`dr-tools healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID` compares one continuous room visit. Set `DR_TRACE_HEALTH=1` on the server. Client rows start with `tick rngIndex hpWire`. The client labels each result with the next tick. HP uses 256 units per point.

Gaps on the server (`Missing`), client (`MissingClient`) or both (`MissingBoth`), conflicting readings and HP or RNG differences fail the check. Each category counts once per tick.

## Regression and performance

`test` runs Rust tests and both C# regression suites. `benchmark` reports fixed-seed map medians and allocations. Compare only matching fingerprints. Windows x64 builds with Rust also compare terrain heights and masks against C# in alternating order. AVX2 enables native mask merging. Use separate output directories for managed-only and native builds.

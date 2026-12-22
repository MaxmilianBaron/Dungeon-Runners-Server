# Verification

Run from the repository root with .NET 11.

## HP rules and synchronization

Dafny 4.11.0 checks HP arithmetic. TLC 1.8.0 (Java 21) checks a bounded model of one target and one pending hit. Live combat still requires in-game tests.

```powershell
./verification/Verify.ps1 -TlcJar /path/to/tla2tools.jar
```

After editing `HealthWire.dfy`, run with `-Update`, review `HealthWire.cs`, then rerun without `-Update`.

For per-tick comparison, start the server with `DR_TRACE_HEALTH=1`. Run `go run ./verification/healthtrace/main.go SERVER_LOG CLIENT_LOG ENTITY_ID` against client rows starting with `tick rngIndex hpWire`. Use one continuous room visit. Ticks use the client clock. `Missing`, `MissingClient` and `MissingBoth` count gaps on the server, client or both. Any gap, conflict or mismatch fails verification. Differences count once per tick, including conflicting readings.

## Regression and benchmarks

```powershell
dotnet run -c Release --project tests/ServerRegression
dotnet run -c Release --project tests/ServerRegression -- --catalog DungeonRunnersServer
dotnet run -c Release --project tests/ServerRegression -- --benchmark-dungeons DungeonRunnersServer
```

On Windows x64, add `-p:UseRustTerrain=true` before `--` to benchmark Rust and C# terrain sampling together. Compare full map timings only when fingerprints match.

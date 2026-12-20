# Health verification

The server builds the checked-in C# health rules with the .NET SDK.
The proof tools run separately from the simulation.

## Verify the executable rules

Use Dafny 4.11.0, Java 21 and the TLA+ tools 1.8.0 JAR. From the repository root run

```powershell
./verification/Verify.ps1 -Dafny dafny -TlcJar /path/to/tla2tools.jar
```

Edit `HealthWire.dfy` when changing the integer rules. Pass `-Update` to regenerate
`HealthWire.cs` and review the diff. Run the command again without that switch
to detect any drift. The script selects the native methods from the translated
class and adjusts the namespace qualifier. It rejects unexpected translation
layouts and dependencies on the Dafny runtime.

Dafny checks the contracts over the declared native integer domains. HP values
are unsigned fixed-point integers with 256 units per HP. Intermediate
multiplication and addition use wider types. The simulation counter does not
wrap. A room or respawn can explicitly anchor its clock again.

## Check the protocol model

The same command runs TLC on `HealthSync.tla`. The finite model explores
damage, a pending owner prediction, a second hit, healing, reordered clock
samples, completion, death and one respawn. Bounds are in `HealthSync.cfg`.
The observer sees current HP. A living owner's replica may use earlier HP
until its local hit becomes visible. A stale sample cannot rewind regeneration.
Every effective change to monster HP invalidates earlier hit predictions.
The model tracks revision equality separately from HP equality so a hit and
an equal heal cannot accidentally restore an earlier prediction.

The model abstracts a single target, one pending hit and a small HP domain.
The handwritten scheduler, client prediction, modifier timing, random draws
and network transport require regression and live tests. The executable
checks include `HealthSyncTests` and `ReorderedHealthSamples`.

## Regression and performance

```powershell
dotnet run -c Release --project tests/ServerRegression
dotnet run -c Release --project tests/ServerRegression -- --catalog DungeonRunnersServer
dotnet run -c Release --project tests/ServerRegression -- --benchmark-dungeons DungeonRunnersServer
```

The catalog fixture copies authored data into a temporary directory.
The benchmark warms each fixed-seed layout once and reports medians of five
snapshot builds with current-thread allocation counts. Compare the node
fingerprints across builds before interpreting timing changes. Times exclude
catalog initialization and fingerprint computation.

## Terrain sampling

The Windows x64 build uses the Rust 2024 compiler in the current user's
`.cargo/bin` when available. Set `-p:UseRustTerrain=true` to require Rust
and optionally set `-p:TerrainCompiler=<path>` to select the compiler.
The single-file publish includes the resulting native library. The managed
sampler handles other platforms, unavailable libraries and non-grid shapes.

To compare both implementations, use separate output directories and run
the same regression and map workloads from each directory.

```powershell
dotnet build tests/ServerRegression -c Release -p:UseRustTerrain=false -o Temp/managed
dotnet build tests/ServerRegression -c Release -p:UseRustTerrain=true -o Temp/native
foreach ($variant in 'managed','native') {
    dotnet "Temp/$variant/ServerRegression.dll"
    dotnet "Temp/$variant/ServerRegression.dll" --benchmark-dungeons DungeonRunnersServer
}
```

`TerrainTests.HeightParity` checks both samplers against point queries,
including rotated surfaces, overlapping heights, negative coordinates,
missing samples and blocked cells. The test checks that the native library
was actually used when it is present in the test directory.

With the native library present, the dungeon benchmark also compares the
two terrain samplers in one process. It reuses each map's collision data,
samples the populated grid nodes, and compares every height and validity
bit outside the timed interval. After warm-up, 32 runs per sampler in
alternating order report the median and range, including the native call.
These timings exclude layout generation and graph construction.

# Verification

From the repository root, build the Rust 2024 CLI with `cargo build --manifest-path tools/Cargo.toml --release --locked`. Use `tools/target/release/dr-tools` or the release binary under your Cargo target directory. `--version` prints the target and a source fingerprint.

| Command | Scope |
|---|---|
| `doctor` | Check .NET 11, Rust, Java 21, Dafny 4.11.0 and required files |
| `test` | Rust tests and both C# suites on the default backend |
| `matrix` | Rust tests plus isolated managed and native Windows x64 suites |
| `architecture` | Project reference cycles and namespace imports in protected folders |
| `catalog [ZONES.json]` | Check zone entries, team starts and respawn points against packaged data |
| `generate-entries` | Rebuild the zone resource after a catalog change |
| `quests [QUESTS.json]` | Inspect inherited objectives, offer sources, level limits and missing references |
| `benchmark-saves` | Compare SQLite writes on synthetic quest histories in memory |
| `coverage` | Build all catalog units and validate skill plans. Accepts an existing catalog dump |
| `verify` | Prove arithmetic, check generated code and run the bounded protocol models |
| `check` | Check tools, architecture, catalogs, both backends, proofs and world parity |
| `clean` | Run the SDK cleaner for the two matrix builds |
| `package` | Publish and replace both Windows executables. Stop them first |

The test fixture reads both authored databases from `Database/data.zip` and creates its own temporary runtime. Preparation counts do not measure skill execution.

## Arithmetic and protocols

Set `TLA2TOOLS_JAR` to the 1.8.0 JAR and put Dafny on PATH or set `DAFNY`. After editing `HealthWire.dfy` or `CombatAdmission.dfy`, run `dr-tools generate`, review the generated C# and run `dr-tools verify`. The rules cover damage, HP, timing, action decoding and packet fields.

| Model | Bounds and focus |
|---|---|
| HealthSync | One pending hit, one respawn, delayed clock samples |
| MovementSync | Two rooms, three target sessions, four ticks |
| CombatSync | Three pending impacts, two heals, interruption and respawn |
| FollowClientSync | Four interruptions, byte wrap and delayed input |
| ProjectileSync | Two target epochs, one projectile per epoch, repeated impacts |
| SkillSpawn | Three summons, one viewer, one room change, ordered delivery before the first random draw |
| EffectLifecycle | Six ticks, one refresh and a two-tick period |
| MonsterAggro | One target, death, poison, two scan steps and respawn |
| DungeonInstance | Two epochs, three entrant levels and delayed map completion |
| ChestOwnership | Two openers and one reward |
| QuestProgress | Two objectives, duplicate credit and turn-in |
| InventoryTransaction | Two items, two sale channels and retries |
| PartyReplication | Three ticks, a disconnected peer and one rejoin |
| RoomLeases | Two members, four party rooms, one solo room and two retention steps |
| MatchRevive | Two viewers, four spawn choices, repeated requests and a zone change |
| PeerAction | Two rooms, two viewers, queued stops and interrupted actions |
| PeerHealth | Two queued commands, three simulation steps and HP at packet delivery |

These bounded models describe protocol expectations. Validate their assumptions against executable regressions and recordings.

## Traces

Set `DR_TRACE_HEALTH=1` and a unique positive integer `DR_TRACE_RUN` before starting an isolated local server. The server labels each result with the executed tick. The client labels it with the next tick. HP uses 256 units per point.

- `dr-tools healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID` compares one continuous owner visit. Client rows are `tick rngIndex hpWire [x y]`. The RNG index wraps at 624. Coordinates are compared when present at both endpoints.
- `dr-tools replay VISIT.json` replays recorded observations in tick order. It reads tagged server logs ending in `.log` or normalized JSONL. It checks every requested step, reports the earliest gap and difference, and requires a later observation after a requested trigger.
- `dr-tools report RESULT...` aggregates trace outputs. Any unresolved status returns failure.
- `dr-tools profile SERVER_LOG` summarizes elapsed simulation tick times recorded with `DR_PROFILE_TICKS=1`. Measure trace overhead separately.

A manifest binds the endpoints independently of their values. Use distinct files, fixed observation windows and one visit per manifest.

```json
{"run":"7","connection":3,"instance":"arena","epoch":2,"server":"host.log","client":"client.jsonl","tracks":[{"entity":9,"first":100,"last":103,"fields":["hp","x","y"],"trigger":"damage"}]}
```

Normalized JSONL rows have one post-update observation per entity and tick.

```json
{"run":"7","connection":3,"instance":"arena","epoch":2,"entity":9,"tick":101,"values":{"hp":256,"x":10,"y":12},"events":["damage"]}
```

Optional `supplements` lists independent normalized JSONL recordings of the same visit. Additional observations must match the run, connection, instance, epoch, entity and tick. Conflicting readings remain ambiguous. Unobserved steps stay missing.

For a compact client capture, add `"owner":9` to the manifest. Each row has `tick rngIndex hpWire x y` followed by optional `entity,hpWire,x,y` groups. Bind the identity at acquisition. Damage and death triggers require consecutive observations. Preserve raw files. Missing fields, conflicts and gaps are incomplete, observed differences fail, and an absent trigger or continuation is untested. Only a complete match succeeds. Replaying a trace does not execute the game.

## Maps and performance

`dr-tools worlds` compares generated maps, static zones and cached grids on four fixed seeds. Enable `DR_WORLD_BOUNDARIES=1` for additional minimum and maximum levels on the first seed. `DR_WORLD_ZONE` selects a catalog zone and `DR_WORLD_SEEDS` accepts comma-separated hexadecimal seeds. `dr-tools fuzz ZONE SEED_HEX` tests 16 reproducible seeds and boundary levels.

`dr-tools benchmark` alternates warmed backends. Compare fingerprints, layout draws, node counts and allocations before timings. Cached maps may skip graph construction. Kernel bits are heights (1), graph (2) and blockers (4). The connected-region benchmark includes packing, native calls and writing results. Allocation counts cover the managed calling thread.

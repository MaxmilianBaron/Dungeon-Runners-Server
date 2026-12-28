mod audit;
mod content;
mod healthtrace;
mod package;
mod persistence;
mod replay;
mod runtime;
#[cfg(test)]
#[path = "../../DungeonRunnersServer/Native/terrain.rs"]
mod terrain;
mod verify;

use std::{
    env,
    path::Path,
    process::{Command, ExitCode},
};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

fn run(command: &mut Command) -> Result<()> {
    let status = command.status().map_err(|e| format!("{command:?}: {e}"))?;
    if !status.success() {
        return Err(format!("{command:?} failed ({status})").into());
    }
    Ok(())
}

fn execute() -> Result<()> {
    let args: Vec<_> = env::args().skip(1).collect();
    if let [cmd, dest] = args.as_slice()
        && cmd == "quests"
    {
        return content::quests::audit(Some(dest));
    }
    if let [cmd, dest] = args.as_slice()
        && cmd == "catalog"
    {
        return content::catalog(false, Some(dest));
    }
    if let [cmd, server, client, id] = args.as_slice()
        && cmd == "healthtrace"
    {
        return healthtrace::check(server, client, id);
    }
    if let [cmd, manifest] = args.as_slice()
        && cmd == "replay"
    {
        return replay::run(manifest);
    }
    match args.as_slice() {
        [cmd, path] if cmd == "profile" => return audit::profile(path),
        [cmd, path] if cmd == "coverage" => return audit::coverage(Some(path)),
        [cmd, paths @ ..] if cmd == "report" && !paths.is_empty() => return audit::report(paths),
        [cmd, zone, seed] if cmd == "fuzz" => {
            let mut state = u32::from_str_radix(seed.trim_start_matches("0x"), 16)?;
            if state == 0 {
                return Err("Seed must be nonzero".into());
            }
            let seeds = (0..16)
                .map(|_| {
                    let v = state;
                    state ^= state << 13;
                    state ^= state >> 17;
                    state ^= state << 5;
                    format!("{v:08X}")
                })
                .collect::<Vec<_>>()
                .join(",");
            return run(runtime::regression_command(
                &["--audit-worlds", "DungeonRunnersServer"],
                Some(true),
            )
            .env("DR_WORLD_SEEDS", seeds)
            .env("DR_WORLD_ZONE", zone)
            .env("DR_WORLD_BOUNDARIES", "1"));
        }
        _ => {}
    }
    let [cmd] = args.as_slice() else {
        return Err(USAGE.into());
    };
    if cmd == "--version" {
        println!(
            "dr-tools {} {} {}",
            env!("CARGO_PKG_VERSION"),
            env!("DR_TARGET"),
            env!("DR_SOURCE")
        );
        return Ok(());
    }
    if cmd == "--help" {
        println!("{USAGE}");
        return Ok(());
    }
    if !Path::new("verification/HealthWire.dfy").is_file() {
        return Err("Run from the repository root".into());
    }
    match cmd.as_str() {
        "generate" | "verify" => verify::proofs(cmd == "generate"),
        "catalog" | "generate-entries" => content::catalog(cmd == "generate-entries", None),
        "quests" => content::quests::audit(None),
        "benchmark-saves" => persistence::benchmark(),
        "architecture" => audit::architecture(),
        "coverage" => audit::coverage(None),
        "doctor" => runtime::doctor(),
        "test" => runtime::test(false),
        "matrix" => runtime::test(true),
        "clean" => runtime::clean(),
        "check" => {
            runtime::doctor()?;
            audit::architecture()?;
            content::catalog(false, None)?;
            content::quests::audit(None)?;
            runtime::test(true)?;
            audit::coverage(None)?;
            verify::proofs(false)?;
            run(runtime::regression_command(
                &["--audit-worlds", "DungeonRunnersServer"],
                Some(true),
            )
            .env_remove("DR_WORLD_ZONE")
            .env_remove("DR_WORLD_SEEDS")
            .env("DR_WORLD_BOUNDARIES", "1"))
        }
        "package" => package::publish(),
        "worlds" => runtime::regression(&["--audit-worlds", "DungeonRunnersServer"], None),
        "benchmark" => runtime::regression(&["--benchmark-dungeons", "DungeonRunnersServer"], None),
        _ => Err(USAGE.into()),
    }
}
const USAGE: &str = "dr-tools doctor | check | matrix | clean | verify | generate | test | package | benchmark | worlds | architecture | catalog [ZONES.json] | generate-entries | quests [QUESTS.json] | benchmark-saves | coverage [CATALOG] | fuzz ZONE SEED_HEX | profile SERVER_LOG | report RESULTS... | replay VISIT.json | healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID";

fn main() -> ExitCode {
    match execute() {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("{e}");
            ExitCode::FAILURE
        }
    }
}

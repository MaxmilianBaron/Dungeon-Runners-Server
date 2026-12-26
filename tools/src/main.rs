mod healthtrace;
mod package;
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
    if let [cmd, server, client, id] = args.as_slice()
        && cmd == "healthtrace"
    {
        return healthtrace::check(server, client, id);
    }
    let [cmd] = args.as_slice() else {
        return Err(USAGE.into());
    };
    if cmd == "--help" {
        println!("{USAGE}");
        return Ok(());
    }
    if !Path::new("verification/HealthWire.dfy").is_file() {
        return Err("Run from the repository root".into());
    }
    match cmd.as_str() {
        "generate" | "verify" => verify::proofs(cmd == "generate"),
        "test" => {
            run(Command::new("cargo").args([
                "test",
                "--release",
                "--locked",
                "--manifest-path",
                "tools/Cargo.toml",
            ]))?;
            regression(&[])?;
            regression(&["--catalog", "DungeonRunnersServer"])
        }
        "package" => package::publish(),
        "worlds" => regression(&["--audit-worlds", "DungeonRunnersServer"]),
        "benchmark" => regression(&["--benchmark-dungeons", "DungeonRunnersServer"]),
        _ => Err(USAGE.into()),
    }
}
const USAGE: &str = "dr-tools verify | generate | test | package | benchmark | worlds | healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID";

fn regression(args: &[&str]) -> Result<()> {
    run(Command::new("dotnet")
        .args([
            "run",
            "-c",
            "Release",
            "--project",
            "tests/ServerRegression",
            "--",
        ])
        .args(args))
}

fn main() -> ExitCode {
    match execute() {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("{e}");
            ExitCode::FAILURE
        }
    }
}

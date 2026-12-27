use crate::{Result, run};
use std::{
    env,
    path::{Path, PathBuf},
    process::Command,
};

pub fn exe(name: &str) -> PathBuf {
    let direct = match name {
        "dotnet" => env::var_os("DOTNET_ROOT").map(PathBuf::from),
        "cargo" | "rustc" => env::var_os("CARGO_HOME")
            .map(PathBuf::from)
            .map(|p| p.join("bin")),
        "dafny" => {
            return env::var_os("DAFNY")
                .unwrap_or_else(|| "dafny".into())
                .into();
        }
        "java" => env::var_os("JAVA_HOME")
            .map(PathBuf::from)
            .map(|p| p.join("bin")),
        _ => None,
    };
    let local = match name {
        "dotnet" => {
            env::var_os("LOCALAPPDATA").map(|p| PathBuf::from(p).join("Microsoft/Dotnet-11-x64"))
        }
        "cargo" | "rustc" => {
            env::var_os("USERPROFILE").map(|p| PathBuf::from(p).join(".cargo/bin"))
        }
        _ => None,
    };
    let leaf = format!("{name}{}", env::consts::EXE_SUFFIX);
    direct
        .into_iter()
        .chain(local)
        .map(|dir| dir.join(&leaf))
        .find(|p| p.is_file())
        .unwrap_or(name.into())
}

pub fn cargo() -> Command {
    let mut cmd = Command::new(exe("cargo"));
    cmd.env("RUSTC", exe("rustc"));
    cmd
}

fn probe(name: &str, flag: &str) -> Result<String> {
    let bin = exe(name);
    let output = Command::new(&bin)
        .arg(flag)
        .output()
        .map_err(|e| format!("{name}: {e}"))?;
    let message = String::from_utf8_lossy(if output.stdout.is_empty() {
        &output.stderr
    } else {
        &output.stdout
    });
    if !output.status.success() {
        return Err(format!("{}: {message}", bin.display()).into());
    }
    Ok(message.lines().next().unwrap_or_default().trim().to_owned())
}

pub fn doctor() -> Result<()> {
    let mut failed = false;
    for name in ["dotnet", "cargo", "rustc", "java", "dafny"] {
        let v = probe(name, "--version").unwrap_or_else(|e| e.to_string());
        let valid = match name {
            "dotnet" => v.starts_with("11."),
            "dafny" => v.split('+').next() == Some("4.11.0"),
            "java" => {
                v.split_whitespace()
                    .nth(1)
                    .and_then(|n| n.split('.').next())
                    == Some("21")
            }
            _ => {
                v.starts_with(&format!("{name} "))
                    && v.split_whitespace()
                        .nth(1)
                        .and_then(|n| n.split('.').nth(1))
                        .and_then(|n| n.parse::<u32>().ok())
                        .is_some_and(|n| n >= 88)
            }
        };
        println!(
            "{} {} {v}",
            if valid { "OK" } else { "ERROR" },
            exe(name).display()
        );
        failed |= !valid;
    }
    let jar = env::var_os("TLA2TOOLS_JAR").map(PathBuf::from);
    for (name, file) in [
        ("TLA2TOOLS_JAR", jar.as_deref()),
        (
            "catalog",
            Some(Path::new("DungeonRunnersServer/Database/data.zip")),
        ),
    ] {
        let ok = file.is_some_and(|p| p.is_file());
        println!("{} {name}", if ok { "OK" } else { "ERROR" });
        failed |= !ok;
    }
    if failed {
        return Err("Missing or incompatible prerequisite".into());
    }
    Ok(())
}

pub fn regression_command(args: &[&str], native: Option<bool>) -> Command {
    let mut cmd = Command::new(exe("dotnet"));
    cmd.args([
        "run",
        "-c",
        "Release",
        "--project",
        "tests/ServerRegression",
    ]);
    if let Some(flag) = native {
        let variant = if flag { "native" } else { "managed" };
        cmd.arg(format!("-p:UseRustTerrain={flag}"))
            .arg(format!("-p:TerrainCompiler={}", exe("rustc").display()))
            .args(["--artifacts-path", &format!("Temp/check/{variant}")])
            .env("DR_EXPECT_NATIVE", flag.to_string());
    }
    cmd.arg("--").args(args);
    cmd
}

pub fn regression(args: &[&str], native: Option<bool>) -> Result<()> {
    run(&mut regression_command(args, native))
}

pub fn test(matrix: bool) -> Result<()> {
    run(cargo().args([
        "test",
        "--release",
        "--locked",
        "--manifest-path",
        "tools/Cargo.toml",
    ]))?;
    let modes: &[Option<bool>] = if matrix {
        &[Some(false), Some(true)]
    } else {
        &[None]
    };
    for mode in modes {
        regression(&[], *mode)?;
        regression(&["--catalog", "DungeonRunnersServer"], *mode)?;
    }
    Ok(())
}

pub fn clean() -> Result<()> {
    let root = Path::new("Temp/check");
    if !root.exists() {
        return Ok(());
    }
    if root.canonicalize()? != env::current_dir()?.canonicalize()?.join(root) {
        return Err("Refusing redirected artifact directory".into());
    }
    for variant in ["managed", "native"] {
        let dir = root.join(variant);
        if dir.is_dir() {
            if dir.canonicalize()? != root.canonicalize()?.join(variant) {
                return Err("Redirected output".into());
            }
            run(Command::new(exe("dotnet"))
                .args([
                    "clean",
                    "tests/ServerRegression",
                    "-c",
                    "Release",
                    "--artifacts-path",
                ])
                .arg(&dir))?;
        }
    }
    Ok(())
}

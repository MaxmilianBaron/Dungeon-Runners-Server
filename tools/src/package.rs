use crate::{Result, run};
use std::{fs, path::Path, process::Command};

pub fn publish() -> Result<()> {
    let build = Path::new("Temp/distribution-build");
    let projects = [
        ("BuildTools/launcher.csproj", "Build"),
        ("DungeonRunnersServer.csproj", "Server"),
    ];
    for (project, name) in projects {
        run(Command::new(crate::runtime::exe("dotnet"))
            .arg("publish")
            .arg(Path::new("DungeonRunnersServer").join(project))
            .args([
                "-c",
                "Release",
                "-r",
                "win-x64",
                "--self-contained",
                "true",
                "-p:UseSharedCompilation=false",
                "-p:PublishSingleFile=true",
            ])
            .arg(format!("-p:AssemblyName={name}"))
            .arg("--artifacts-path")
            .arg(build.join("artifacts"))
            .arg("-o")
            .arg(build.join(name)))?;
    }
    // Replace neither binary until both projects have published successfully.
    for (_, name) in projects.into_iter().rev() {
        let file = format!("{name}.exe");
        let stage = build.join(&file);
        fs::copy(build.join(name).join(&file), &stage)?;
        fs::rename(&stage, Path::new("DungeonRunnersServer").join(&file)).map_err(|e| {
            format!("Cannot replace {file}. Stop the local executable before packaging. {e}")
        })?;
    }
    Ok(())
}

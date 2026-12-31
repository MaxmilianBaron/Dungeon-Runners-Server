use crate::{Result, run};
use std::{env, fs, path::PathBuf, process::Command};

const TARGET: &str = "DungeonRunnersServer/Source/Server/Gameplay/Combat/HealthWire.cs";

fn extract(source: &str, name: &str, required: &str) -> Result<String> {
    let class = format!("  public partial class {name} {{\n    public {name}() {{\n    }}\n");
    let (_, tail) = source
        .split_once(&class)
        .ok_or("unexpected Dafny class layout")?;
    let (body, rest) = tail
        .split_once("\n  }\n")
        .ok_or("unterminated generated class")?;
    let methods = body
        .replace("VerifiedHealth.HealthWire.", "HealthWire.")
        .replace("VerifiedRoom.AdmissionWire.", "AdmissionWire.")
        .replace(
            "VerifiedRoom.LEWriter ",
            "DungeonRunners.Utilities.LEWriter ",
        );
    if rest.contains(&class)
        || ["Dafny.", "BigInteger", "VerifiedHealth.", "VerifiedRoom."]
            .iter()
            .any(|k| methods.contains(k))
        || !methods.contains(required)
    {
        return Err(format!("invalid standalone translation for {name}").into());
    }
    Ok(format!("internal static class {name}\n{{\n{methods}\n}}\n"))
}

fn kernel(source: &str) -> Result<String> {
    let source = source.replace("\r\n", "\n");
    let health = extract(&source, "HealthWire", "public static uint PacketHP(")?;
    let room = extract(
        &source,
        "AdmissionWire",
        "public static void Weapon(DungeonRunners.Utilities.LEWriter ",
    )?;
    Ok(format!(
        "// Generated from verification/HealthWire.dfy and CombatAdmission.dfy by dr-tools generate.\nnamespace DungeonRunners.Combat;\n\n{health}\n{room}"
    ))
}

fn verify_in(dir: &std::path::Path, update: bool) -> Result<()> {
    let dafny = crate::runtime::exe("dafny");
    let jar = std::path::absolute(env::var_os("TLA2TOOLS_JAR").ok_or("Set TLA2TOOLS_JAR")?)?;
    let version = Command::new(&dafny).arg("--version").output()?;
    if !version.status.success()
        || std::str::from_utf8(&version.stdout)?
            .trim()
            .split('+')
            .next()
            != Some("4.11.0")
    {
        return Err("Use Dafny 4.11.0".into());
    }
    let file = dir.join("Verified.cs");
    run(Command::new(dafny)
        .args([
            "translate",
            "cs",
            "verification/HealthWire.dfy",
            "verification/CombatAdmission.dfy",
            "-o",
        ])
        .arg(&file))?;
    let code = kernel(&fs::read_to_string(file)?)?;
    if !update && fs::read_to_string(TARGET)?.replace("\r\n", "\n") != code {
        return Err("HealthWire.cs differs. Review the proof and run dr-tools generate".into());
    }
    for model in [
        "HealthSync",
        "MovementSync",
        "CombatSync",
        "FollowClientSync",
        "ProjectileSync",
        "SkillSpawn",
        "EffectLifecycle",
        "MonsterAggro",
        "DungeonInstance",
        "RoomLeases",
        "MatchRevive",
        "ChestOwnership",
        "QuestProgress",
        "InventoryTransaction",
        "PartyReplication",
        "PeerAction",
        "PeerHealth",
    ] {
        println!("Checking {model}");
        for ext in ["tla", "cfg"] {
            let name = format!("{model}.{ext}");
            fs::copy(PathBuf::from("verification").join(&name), dir.join(&name))?;
        }
        run(Command::new(crate::runtime::exe("java"))
            .current_dir(dir)
            .args(["-XX:+UseParallelGC", "-Xmx512m", "-cp"])
            .arg(&jar)
            .args(["tlc2.TLC", "-workers", "1", "-cleanup", "-config"])
            .arg(format!("{model}.cfg"))
            .arg(model))?;
    }
    if update {
        let staged = dir.join("HealthWire.cs");
        fs::write(&staged, code)?;
        fs::rename(staged, TARGET)?;
    }
    Ok(())
}

pub fn proofs(update: bool) -> Result<()> {
    fs::create_dir_all("Temp")?;
    let dir = PathBuf::from(format!("Temp/proof-{}", std::process::id()));
    fs::create_dir(&dir)?;
    let result = verify_in(&dir, update);
    let cleanup = fs::remove_dir_all(&dir);
    result?;
    Ok(cleanup?)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reject_translation_drift() {
        let sample = "  public partial class HealthWire {
    public HealthWire() {
    }
    public static uint PacketHP() { return VerifiedHealth.HealthWire.X(); }
  }
  public partial class AdmissionWire {
    public AdmissionWire() {
    }
    public static void Weapon(VerifiedRoom.LEWriter w) { }
  }
";
        let code = kernel(sample).unwrap();
        assert!(code.contains("return HealthWire.X();"));
        assert_eq!(code, kernel(&sample.replace('\n', "\r\n")).unwrap());
        assert!(code.contains("Weapon(DungeonRunners.Utilities.LEWriter w)"));
        assert!(kernel(&sample.replace("VerifiedRoom.LEWriter", "VerifiedRoom.Other")).is_err());
        assert!(kernel(&sample.replace("AdmissionWire", "Other")).is_err());
        for bad in [
            "Dafny.X",
            "BigInteger",
            "VerifiedHealth.Other",
            "VerifiedRoom.Helper",
        ] {
            assert!(kernel(&sample.replace("VerifiedHealth.HealthWire.X", bad)).is_err());
        }
        assert!(kernel(&sample.replace("PacketHP", "Other")).is_err());
        assert!(kernel(&sample.repeat(2)).is_err());
        assert!(kernel("no module").is_err());
    }
}

use crate::{Result, runtime};
use serde::Serialize;
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::{self, File},
    io::{BufRead, BufReader},
    path::{Path, PathBuf},
};

fn rows(input: impl BufRead, mut consume: impl FnMut(&str) -> Result<()>) -> Result<()> {
    for line in input.split(b'\n') {
        let line = line?;
        if let Ok(text) = std::str::from_utf8(&line) {
            consume(text.trim())?
        }
    }
    Ok(())
}
#[derive(Default, Serialize)]
struct Catalog {
    definitions: usize,
    npcs: usize,
    units: usize,
    skills: usize,
    prepared: usize,
    blocked: usize,
    rejected: usize,
    #[serde(skip)]
    vergrim: BTreeSet<String>,
}
fn catalog(input: impl BufRead) -> Result<Catalog> {
    let mut found = BTreeSet::new();
    let mut paths = BTreeSet::new();
    let mut stats = Catalog::default();
    for line in input.lines() {
        let line = line?;
        if !line.starts_with('{') {
            continue;
        }
        let row: Value = serde_json::from_str(&line)?;
        let path = row["path"].as_str().ok_or("Missing monster path")?;
        if !found.insert(path.to_string()) {
            return Err(format!("Duplicate unit {path}").into());
        }
        if row.get("error").is_some() {
            return Err(format!("Unit {path}: {}", row["error"]).into());
        }
        if row["npc"] == true {
            stats.npcs += 1;
        } else {
            stats.units += 1;
        }
        stats.blocked += row["BlockedProcModifierPaths"]
            .as_array()
            .map_or(0, Vec::len);
        for skill in row["skills"].as_array().ok_or("Missing skill list")? {
            let key = skill["Path"].as_str().ok_or("Missing skill path")?;
            paths.insert(key.to_string());
            if skill["plan"] == "prepared" {
                stats.prepared += 1;
                if path.eq_ignore_ascii_case("world.dungeon03.mob.boss") {
                    stats.vergrim.insert(key.to_ascii_lowercase());
                }
            } else {
                eprintln!("{path} {key} {}", skill["plan"]);
                stats.rejected += 1;
            }
        }
    }
    stats.definitions = found.len();
    stats.skills = paths.len();
    Ok(stats)
}

fn check_encounters(output: &[u8]) -> Result<()> {
    let text = std::str::from_utf8(output)?;
    // Generic and explicit Ratlings share the first rank. A dungeon override keeps its own rank.
    let spawns: Vec<_> = text.lines().filter(|s| s.starts_with("SPAWN ")).collect();
    let first = "SPAWN world.dungeon00.mob.melee03.rank1 30 1340 50 0";
    let second = "SPAWN world.dungeon00.mob.melee03.rank2 30 1340 75 0";
    if spawns != [first, first, second] {
        return Err(format!("Ratling spawn attributes mismatch: {spawns:?}").into());
    }
    // A closer ally must not take the second player's place or receive a later bounce.
    let chain = text.lines().find(|line| line.starts_with("CHAIN "));
    if chain != Some("CHAIN 999,1000") {
        return Err(format!("Forked Lightning target order mismatch: {chain:?}").into());
    }
    // Animation 315 has seven frames and fires on frame two of each repeat.
    let burst = text.lines().find(|line| line.starts_with("BURST "));
    if burst != Some("BURST 3 120 102,109,116") {
        return Err(format!("Divine Devastator burst timing mismatch: {burst:?}").into());
    }
    // The returned hit consumes resistance and reaction draws before the player's reaction.
    for expected in ["REFLECT 0 16526 142336 390", "REFLECT 29 16526 137544 392"] {
        if !text.lines().any(|line| line == expected) {
            let actual: Vec<_> = text.lines().filter(|s| s.starts_with("REFLECT ")).collect();
            return Err(format!("Expected {expected}, got {actual:?}").into());
        }
    }
    // Room seed, relative tick, fixed-point position and room draw count.
    // One route turns at a wall. The other must wait for the first waypoint.
    let samples: BTreeSet<_> = text.lines().filter(|s| s.starts_with("WANDER ")).collect();
    for expected in [
        "WANDER FA6A9B8D 105 -175832 41219 131",
        "WANDER FA6A9B8D 106 -176470 41176 131",
        "WANDER FA6A9B8D 107 -176640 40696 131",
        "WANDER FA6A9B8D 128 -190038 40003 131",
        "WANDER 47BFC10D 144 -182015 26368 157",
        "WANDER 47BFC10D 145 -182015 26368 157",
        "WANDER 47BFC10D 146 -181382 26303 157",
        "WANDER 47BFC10D 149 -179607 25606 157",
    ] {
        if !samples.contains(expected) {
            return Err(format!("Seer Brood path mismatch, expected {expected}").into());
        }
    }
    Ok(())
}

pub fn coverage(file: Option<&str>) -> Result<()> {
    let stats = if let Some(path) = file {
        catalog(BufReader::new(File::open(path)?))?
    } else {
        let output =
            runtime::regression_command(&["--encounter-coverage", "DungeonRunnersServer"], None)
                .output()?;
        if !output.status.success() {
            return Err(String::from_utf8_lossy(&output.stderr).to_string().into());
        }
        check_encounters(&output.stdout)?;
        // The placed encounter overrides the creature template with a volley,
        // a summoning skill and two distinct guard buffs.
        let stats = catalog(output.stdout.as_slice())?;
        for slot in [
            "creaturebolt",
            "creatureskill1",
            "creatureskill3",
            "creatureskill4",
        ] {
            let key = format!("world.dungeon03.mob.boss.manipulators.{slot}");
            if !stats.vergrim.contains(&key) {
                return Err(format!("Missing prepared skill: {key}").into());
            }
        }
        stats
    };
    println!("{}", serde_json::to_string(&stats)?);
    if stats.units == 0 || stats.prepared == 0 || stats.rejected + stats.blocked > 0 {
        return Err("Incomplete catalog".into());
    }
    Ok(())
}

pub fn profile(path: &str) -> Result<()> {
    let mut times = vec![];
    rows(BufReader::new(File::open(path)?), |line| {
        if let Some(tail) = line.strip_prefix("[SIM-TIME] ") {
            let t = tail
                .split_ascii_whitespace()
                .find_map(|s| s.strip_prefix("elapsed100ns="))
                .ok_or("Missing duration")?;
            times.push(t.parse::<u64>()?);
        }
        Ok(())
    })?;
    if times.is_empty() {
        return Err("No tick timings. Enable DR_PROFILE_TICKS=1".into());
    }
    times.sort_unstable();
    let n = times.len();
    let percentile = |p: usize| times[(n * p).div_ceil(100) - 1] as f64 / 10000.0;
    let median = (times[(n - 1) / 2] as f64 + times[n / 2] as f64) / 20000.0;
    println!(
        "ticks={n} median_ms={median:.4} p95_ms={:.4} p99_ms={:.4} max_ms={:.4} over_33ms={}",
        percentile(95),
        percentile(99),
        percentile(100),
        times.iter().filter(|&&t| t > 330000).count()
    );
    Ok(())
}

pub fn report(files: &[String]) -> Result<()> {
    let mut results: BTreeMap<String, usize> = BTreeMap::new();
    for path in files {
        let mut count = 0;
        rows(BufReader::new(File::open(path)?), |line| {
            let status = if line.starts_with('{') && line.contains("status=") {
                line.split_ascii_whitespace()
                    .find_map(|s| s.strip_prefix("status="))
                    .map(String::from)
            } else if line.starts_with('{') {
                let row: Value = serde_json::from_str(line)?;
                row["status"].as_str().map(String::from)
            } else {
                None
            };
            if let Some(s) = status {
                *results.entry(s).or_default() += 1;
                count += 1;
            }
            Ok(())
        })?;
        if count == 0 {
            return Err(format!("No trace results in {path}").into());
        }
    }
    println!("{}", serde_json::to_string(&results)?);
    if results.keys().any(|k| k != "PASS") {
        return Err("Unresolved traces".into());
    }
    Ok(())
}

fn visit(dir: &Path, extension: &str, found: &mut Vec<PathBuf>) -> Result<()> {
    for item in fs::read_dir(dir)? {
        let item = item?;
        let path = item.path();
        if item.file_type()?.is_dir()
            && !matches!(
                item.file_name().to_str(),
                Some("obj" | "bin" | "Temp" | "target" | ".git")
            )
        {
            visit(&path, extension, found)?;
        } else if item.file_type()?.is_file() && path.extension().is_some_and(|x| x == extension) {
            found.push(path);
        }
    }
    Ok(())
}
fn check_graph(edges: &BTreeMap<PathBuf, Vec<PathBuf>>) -> Result<()> {
    let mut done = BTreeSet::new();
    while done.len() < edges.len() {
        let before = done.len();
        for (project, deps) in edges {
            if deps.iter().all(|d| done.contains(d)) {
                done.insert(project.clone());
            }
        }
        if done.len() == before {
            return Err(format!(
                "Cycle or unresolved dependency: {:?}",
                edges
                    .keys()
                    .filter(|k| !done.contains(*k))
                    .collect::<Vec<_>>()
            )
            .into());
        }
    }
    Ok(())
}
pub fn architecture() -> Result<()> {
    let mut projects = Vec::new();
    let mut graph = BTreeMap::new();
    for root in ["DungeonRunnersServer", "tests"] {
        visit(Path::new(root), "csproj", &mut projects)?;
    }
    for path in projects {
        let xml = fs::read_to_string(&path)?;
        let mut deps = vec![];
        for item in xml.split("<ProjectReference ").skip(1) {
            let name = item
                .split_once("Include=\"")
                .and_then(|(_, s)| s.split_once('"'))
                .ok_or("Unsupported project reference")?
                .0;
            let dependency = path
                .parent()
                .unwrap()
                .join(name.replace('\\', "/"))
                .canonicalize()?;
            if path.starts_with("DungeonRunnersServer")
                && !dependency.starts_with(Path::new("DungeonRunnersServer").canonicalize()?)
            {
                return Err("Production project depends on external test code".into());
            }
            deps.push(dependency);
        }
        graph.insert(path.canonicalize()?, deps);
    }
    check_graph(&graph)?;
    let mut files = vec![];
    for dir in [
        "Core/Determinism",
        "Gameplay/World/Navigation",
        "Gameplay/World/Encounters",
    ] {
        visit(
            &Path::new("DungeonRunnersServer/Source/Server").join(dir),
            "cs",
            &mut files,
        )?;
    }
    for path in &files {
        for line in fs::read_to_string(path)?.lines() {
            if ["DungeonRunners.Networking", "DungeonRunners.Database"]
                .iter()
                .any(|ns| line.trim_start().starts_with(&format!("using {ns}")))
            {
                return Err(format!("{}: forbidden dependency {line}", path.display()).into());
            }
        }
    }
    println!(
        "Architecture: {} projects, {} protected source files",
        graph.len(),
        files.len()
    );
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejects_cycles() {
        assert!(
            check_graph(&BTreeMap::from([
                ("a".into(), vec!["b".into()]),
                ("b".into(), vec!["a".into()])
            ]))
            .is_err()
        );
    }
    #[test]
    fn rejects_failed_construction_and_counts_effects() {
        assert!(catalog(br#"{"path":"sample","error":"missing"}"#.as_slice()).is_err());
        let stats=catalog(br#"{"path":"x","skills":[{"Path":"a","plan":"prepared"},{"Path":"a","plan":"rejected"}]}"#.as_slice()).unwrap();
        assert_eq!((stats.skills, stats.prepared, stats.rejected), (1, 1, 1));
    }
}

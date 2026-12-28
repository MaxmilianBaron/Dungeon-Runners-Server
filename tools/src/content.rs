//! Inspect the packaged game catalog without opening any live account database.
//! Output files are reproducible inputs for the host, never edits to client assets.
mod entries;
mod pvp;
pub(crate) mod quests;
mod waypoints;
use crate::Result;
use rusqlite::{Connection, OpenFlags};
use std::fs::{self, File};
use std::io::{self, Read, Write};
use std::path::Path;

const ENTRY_FILE: &str = "DungeonRunnersServer/Resources/ZoneEntries.resx";
const ARCHIVE: &str = "DungeonRunnersServer/Database/data.zip";
const MAX_AUTHORED: u64 = 768 * 1024 * 1024;

fn with_catalog<T>(f: impl FnOnce(&Connection) -> Result<T>) -> Result<T> {
    let mut archive = zip::ZipArchive::new(File::open(ARCHIVE)?)?;
    let payload = archive.by_name("authored.db")?;
    let expected = payload.size();
    if !(1..=MAX_AUTHORED).contains(&expected) {
        return Err("unexpected catalog size".into());
    }
    let scratch = Path::new("Temp");
    fs::create_dir_all(scratch)?;
    let dir = tempfile::Builder::new()
        .prefix("catalog-")
        .tempdir_in(scratch)?;
    let path = dir.path().join("authored.db");
    {
        let mut dest = io::BufWriter::new(File::create_new(&path)?);
        if io::copy(&mut payload.take(expected + 1), &mut dest)? != expected {
            return Err("invalid authored payload length".into());
        }
        dest.flush()?;
    }
    let db = Connection::open_with_flags(
        &path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )?;
    db.pragma_update(None, "trusted_schema", false)?;
    db.pragma_update(None, "query_only", true)?;
    let result = f(&db)?;
    drop(db);
    dir.close()?;
    Ok(result)
}

pub fn catalog(generate: bool, report: Option<&str>) -> Result<()> {
    let (entries, anchors, matches, points) = with_catalog(|db| {
        Ok((
            entries::read(db)?,
            entries::tile_starts(db)?,
            pvp::compile(db)?,
            waypoints::compile(db)?,
        ))
    })?;
    let generated = entries::resource(&entries, &anchors, &matches, &points)?;
    let path = Path::new(ENTRY_FILE);
    let unchanged = fs::read_to_string(path).is_ok_and(|s| s.replace("\r\n", "\n") == generated);
    if generate && !unchanged {
        fs::create_dir_all(path.parent().unwrap())?;
        let mut file = tempfile::NamedTempFile::new_in(path.parent().unwrap())?;
        file.write_all(generated.as_bytes())?;
        file.flush()?;
        file.persist(path)?;
    }
    let mut counts = std::collections::BTreeMap::new();
    for row in &entries {
        *counts.entry(row.source).or_insert(0_u32) += 1;
    }
    println!(
        "Zones {} {} team tiles {}",
        entries.len(),
        serde_json::to_string(&counts)?,
        anchors.len()
    );
    if let Some(report) = report {
        let mut out = io::BufWriter::new(File::create_new(report)?);
        serde_json::to_writer(&mut out, &entries)?;
        out.flush()?;
    }
    if !generate && !unchanged {
        return Err(format!("{ENTRY_FILE} is stale, run dr-tools generate-entries").into());
    }
    Ok(())
}

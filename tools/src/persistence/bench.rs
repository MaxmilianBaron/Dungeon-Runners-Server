//! SQLite-only microbenchmark. Include collection encoding, statement preparation,
//! parameter binding and the write transaction. No existing game file is opened.
use super::{COLLECTIONS, COMPLETED, Result};
use rusqlite::{Connection, named_params, params};
use std::time::Instant;

pub(super) fn fixture() -> Result<Connection> {
    let db = Connection::open_in_memory()?;
    db.execute_batch(
        "PRAGMA foreign_keys=ON;

      CREATE TABLE characters(id INTEGER PRIMARY KEY);
      INSERT INTO characters VALUES(1),(2);",
    )?;
    let ddl = include_str!(
        "../../../DungeonRunnersServer/Source/Server/Infrastructure/Persistence/GameDatabase.cs"
    );
    for c in COLLECTIONS {
        let start = ddl
            .find(&format!("CREATE TABLE IF NOT EXISTS {} (", c.table))
            .ok_or("schema fixture is out of sync")?;
        let (body, _) = ddl[start..].split_once("\");").ok_or("schema terminator")?;
        db.execute_batch(body)?;
    }
    db.execute_batch(
        "CREATE UNIQUE INDEX ux_character_inventory_container_order
        ON character_inventory(character_id,container_id,item_order)",
    )?;
    Ok(db)
}

pub(super) fn apply(db: &Connection, plan: &[String; 3], id: i64, json: &str) -> Result<()> {
    if db.query_row(&plan[0], named_params! {"@cid":id,"@rows":json}, |row| {
        row.get::<_, bool>(0)
    })? {
        return Ok(());
    }
    for s in &plan[1..] {
        db.execute(s, named_params! {"@cid":id,"@rows":json})?;
    }
    Ok(())
}

#[derive(Clone, Copy)]
enum Writer {
    Original,
    Reused,
    Incremental,
}

fn save(
    db: &mut Connection,
    plan: &[String; 3],
    input: &[(String, i64)],
    writer: Writer,
) -> Result<u64> {
    let start = db.total_changes();
    let tx = db.transaction()?;
    if let Writer::Incremental = writer {
        apply(&tx, plan, 1, &serde_json::to_string(input)?)?;
    } else {
        tx.execute("DELETE FROM completed_quests WHERE character_id=?1", [1])?;
        const INSERT: &str =
            "INSERT OR IGNORE INTO completed_quests (character_id,quest_id,completed_at)
                          VALUES (?1,?2,datetime(?3,'unixepoch'))";
        if let Writer::Reused = writer {
            let mut s = tx.prepare(INSERT)?;
            for (name, t) in input {
                s.execute(params![1, name, t])?;
            }
        } else {
            for (name, t) in input {
                tx.execute(INSERT, params![1, name, t])?;
            }
        }
    }
    tx.commit()?;
    Ok(db.total_changes() - start)
}

fn verify(db: &Connection, expected: &[(String, i64)]) -> Result<()> {
    let mut stmt=db.prepare("SELECT quest_id,unixepoch(completed_at) FROM completed_quests WHERE character_id=1 ORDER BY id")?;
    let seen = stmt
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<rusqlite::Result<Vec<(String, i64)>>>()?;
    if seen != expected {
        return Err("stored history differs".into());
    }
    Ok(())
}

pub(super) fn run() -> Result<()> {
    const SAMPLES: usize = 101;
    let plan = COMPLETED.plan();
    println!(
        "SQLite {} in-memory, completed quests, encode + transaction, microseconds",
        rusqlite::version()
    );
    for count in [10, 100, 700] {
        let mut input = (0..count)
            .map(|i| {
                (
                    format!("demo.chapter01.objective_{i:04}"),
                    1_700_000_000 + i,
                )
            })
            .collect::<Vec<_>>();
        let mut dbs = [fixture()?, fixture()?, fixture()?];
        for edit in [false, true] {
            let mut elapsed: [Vec<u128>; 3] = std::array::from_fn(|_| Vec::with_capacity(SAMPLES));
            let mut writes = [0; 3];
            for i in 0..SAMPLES + 5 {
                if edit {
                    input.last_mut().unwrap().1 += 1;
                }
                for j in 0..3 {
                    let k = if i % 2 == 0 { j } else { 2 - j };
                    let kind = [Writer::Original, Writer::Reused, Writer::Incremental][k];
                    let start = Instant::now();
                    let n = save(&mut dbs[k], &plan, &input, kind)?;
                    let micros = start.elapsed().as_micros();
                    verify(&dbs[k], &input)?;
                    if i >= 5 {
                        elapsed[k].push(micros);
                        writes[k] += n;
                    }
                }
            }
            for (k, v) in elapsed.iter_mut().enumerate() {
                v.sort_unstable();
                let method = ["reprepare", "reuse", "batch"][k];
                println!(
                    "count={count} last_changed={edit} method={method} samples={SAMPLES} median={} p95={} p99={} max={} rows_per_save={}",
                    v[50],
                    v[95],
                    v[99],
                    v[100],
                    writes[k] / SAMPLES as u64
                );
            }
        }
    }
    Ok(())
}

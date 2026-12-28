use super::bench::{apply, fixture};
use super::*;
use rusqlite::Connection;
use serde_json::{Value, json};

#[test]
fn active_objectives_keep_other_statuses_and_progress_isolated() -> Result<()> {
    let db = fixture()?;
    db.execute(
        "INSERT INTO character_quests(character_id,quest_id,status) VALUES(1,'old','abandoned')",
        [],
    )?;
    let active = json!([["one", "vendor", "t0"], ["two", "giver", "t2"]]);
    let first = json!([
        "one",
        "objective",
        "kill",
        "pup",
        "Find 'A' or \"B\"",
        12,
        3
    ]);
    let second = json!(["two", "objective", "goto", "map", "Enter", 1, 0]);
    put(&db, ACTIVE, 1, active.clone())?;
    put(&db, OBJECTIVES, 1, json!([first, second]))?;
    let before = ids(&db, ACTIVE, 1)?;
    let objectives = ids(&db, OBJECTIVES, 1)?;
    put(&db, ACTIVE, 1, active)?;
    let mut changed = second.clone();
    changed[6] = json!(1);
    put(&db, OBJECTIVES, 1, json!([first, changed]))?;
    assert_eq!(ids(&db, ACTIVE, 1)?, before);
    assert_eq!(ids(&db, OBJECTIVES, 1)?[0], objectives[0]);
    assert_eq!(
        db.query_row(
            "SELECT current FROM quest_objectives WHERE character_id=1 AND quest_id='two'",
            [],
            |r| r.get::<_, i64>(0)
        )?,
        1
    );
    put(&db, ACTIVE, 1, json!([]))?;
    put(&db, OBJECTIVES, 1, json!([]))?;
    assert_eq!(first_names(&db, ACTIVE, 1)?, ["old"]);
    assert!(ids(&db, OBJECTIVES, 1)?.is_empty());
    Ok(())
}

fn put(db: &Connection, c: Collection, id: i64, rows: Value) -> Result<()> {
    apply(db, &c.plan(), id, &serde_json::to_string(&rows)?)
}
fn ids(db: &Connection, c: Collection, id: i64) -> Result<Vec<i64>> {
    let mut s = db.prepare(&format!(
        "SELECT id FROM {} WHERE character_id=?1 ORDER BY id",
        c.table
    ))?;
    Ok(s.query_map([id], |r| r.get(0))?
        .collect::<rusqlite::Result<_>>()?)
}
fn first_names(db: &Connection, c: Collection, id: i64) -> Result<Vec<String>> {
    let mut s = db.prepare(&format!(
        "SELECT {} FROM {} WHERE character_id=?1 ORDER BY id",
        c.columns()[0],
        c.table
    ))?;
    Ok(s.query_map([id], |r| r.get(0))?
        .collect::<rusqlite::Result<_>>()?)
}

#[test]
fn unchanged_collections_do_not_rewrite_rows_or_share_ids() -> Result<()> {
    let db = fixture()?;
    for (c, row) in [
        (
            INVENTORY,
            json!([
                "demo.\"žluť\"",
                -1,
                2,
                4,
                125,
                2,
                42,
                12,
                0,
                "a'b",
                1,
                0,
                1,
                1,
                0,
                3,
                "[\"a'\\\"b\"]"
            ]),
        ),
        (
            EQUIPMENT,
            json!(["ring2", "item.a", 1, -1, "", 1, 0, 1, 0, 1, 65535, "[]"]),
        ),
        (SKILLS, json!(["demo.skill", 2, 101])),
        (CHECKPOINTS, json!(["demo.check"])),
        (COMPLETED, json!(["demo.quest", 1700000000])),
    ] {
        let rows = json!([row]);
        put(&db, c, 1, rows.clone())?;
        put(&db, c, 2, rows.clone())?;
        let first = ids(&db, c, 1)?;
        let second = ids(&db, c, 2)?;
        assert_eq!(first.len(), 1);
        assert_ne!(first, second);
        let before = db.total_changes();
        put(&db, c, 1, rows)?;
        assert_eq!(db.total_changes(), before, "{}", c.table);
        assert_eq!(ids(&db, c, 1)?, first);
        put(&db, c, 1, json!([]))?;
        assert!(ids(&db, c, 1)?.is_empty());
        assert_eq!(ids(&db, c, 2)?, second);
    }
    let item:(String,String,i64,i64)=db.query_row("SELECT gc_class, generated_item_modifiers, soul_bound_countdown,container_id FROM character_inventory WHERE character_id=2",[],|row|Ok((row.get(0)?,row.get(1)?,row.get(2)?,row.get(3)?)))?;
    assert_eq!(
        item,
        ("demo.\"žluť\"".into(), "[\"a'\\\"b\"]".into(), 3, 12)
    );
    assert_eq!(
        db.query_row("PRAGMA integrity_check", [], |r| r.get::<_, String>(0))?,
        "ok"
    );
    assert_eq!(
        db.query_row("SELECT count(*) FROM pragma_foreign_key_check", [], |r| r
            .get::<_, i64>(
            0
        ))?,
        0
    );
    Ok(())
}

#[test]
fn order_and_completion_times_survive_append_reorder_and_deletion() -> Result<()> {
    let db = fixture()?;
    put(
        &db,
        COMPLETED,
        1,
        json!([["one", 0], ["two", 25], ["one", 60]]),
    )?;
    let ids0 = ids(&db, COMPLETED, 1)?;
    assert_eq!(ids0.len(), 2);
    let at = |q: &str| {
        db.query_row(
            "SELECT unixepoch(completed_at) FROM completed_quests WHERE quest_id=?1",
            [q],
            |row| row.get::<_, i64>(0),
        )
    };
    assert_eq!(at("one")?, 0);
    put(
        &db,
        COMPLETED,
        1,
        json!([["one", 0], ["two", 25], ["three", 34]]),
    )?;
    assert_eq!(&ids(&db, COMPLETED, 1)?[..2], ids0.as_slice());
    put(
        &db,
        COMPLETED,
        1,
        json!([["one", 0], ["three", 34], ["two", 27]]),
    )?;
    assert_eq!(ids(&db, COMPLETED, 1)?[0], ids0[0]);
    assert_eq!(at("two")?, 27);
    assert_eq!(first_names(&db, COMPLETED, 1)?, ["one", "three", "two"]);
    put(&db, COMPLETED, 1, json!([["one", 0]]))?;
    assert_eq!(ids(&db, COMPLETED, 1)?, [ids0[0]]);
    put(
        &db,
        CHECKPOINTS,
        1,
        json!([["start"], ["exit"], ["start"], ["next"]]),
    )?;
    assert_eq!(first_names(&db, CHECKPOINTS, 1)?, ["start", "exit", "next"]);
    Ok(())
}

#[test]
fn invalid_slot_and_duplicate_skill_roll_back_the_outer_transaction() -> Result<()> {
    let mut db = fixture()?;
    put(&db, SKILLS, 1, json!([["original", 1, 100]]))?;
    let item = json!(["demo", 1, 1, 2, 3, 4, 5, 11, 0, "", 1, 0, 0, 0, 0, 0, "[]"]);
    for (c, rows) in [
        (SKILLS, json!([["dup", 1, 101], ["dup", 3, 103]])),
        (INVENTORY, json!([item, item])),
        (INVENTORY, json!([[null, 1, 1, 1]])),
    ] {
        let tx = db.transaction()?;
        put(&tx, SKILLS, 1, json!([["changed", 2, 102]]))?;
        assert!(put(&tx, c, 1, rows).is_err());
        tx.rollback()?;
        assert_eq!(first_names(&db, SKILLS, 1)?, ["original"]);
        assert!(ids(&db, INVENTORY, 1)?.is_empty());
    }
    Ok(())
}

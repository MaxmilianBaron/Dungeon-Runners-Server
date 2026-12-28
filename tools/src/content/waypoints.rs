//! Pre-encode the static part of the team respawn records. The simulation
//! allocates entity IDs at admission. Record order is the authored placement
//! order since a random waypoint is selected by index, including duplicates.
use crate::Result;
use rusqlite::Connection;
use std::collections::BTreeMap;
use std::fmt::Write;

fn fixed(text: &str) -> Result<i32> {
    text.trim()
        .parse::<i32>()?
        .checked_mul(256)
        .ok_or_else(|| "waypoint outside fixed-point range".into())
}

fn encode(name: &str, position: &str, heading: &str) -> Result<String> {
    if !matches!(
        name,
        "red_team_respawn" | "blue_team_respawn" | "ffa_respawn"
    ) {
        return Err(format!("unknown team respawn {name:?}").into());
    }
    let mut fields = position.split(',');
    let mut bytes = Vec::with_capacity(23 + name.len());
    bytes.extend_from_slice(&6u32.to_le_bytes());
    for _ in 0..3 {
        bytes.extend_from_slice(
            &fixed(fields.next().ok_or("short waypoint vector")?)?.to_le_bytes(),
        );
    }
    if fields.next().is_some() {
        return Err("long waypoint vector".into());
    }
    bytes.extend_from_slice(&fixed(heading)?.to_le_bytes());
    bytes.push(0);
    bytes.extend_from_slice(name.as_bytes());
    bytes.extend_from_slice(&[0, 0]);
    let mut hex = String::with_capacity(bytes.len() * 2);
    for b in bytes {
        write!(hex, "{b:02X}")?;
    }
    Ok(hex)
}

pub(super) fn compile(db: &Connection) -> Result<BTreeMap<String, Vec<String>>> {
    let mut stmt = db.prepare(
        "SELECT substr(d.canonical_path,7), lower(t.value),
                max(CASE WHEN lower(p.name)='position' THEN p.value END),
                coalesce(max(CASE WHEN lower(p.name)='heading' THEN p.value END), '0')
         FROM authored_documents d JOIN gc_nodes n ON d.entry_id=n.entry_id
         JOIN authored_documents w ON w.canonical_path=n.extends_path COLLATE NOCASE
         JOIN gc_nodes r ON r.entry_id=w.entry_id AND r.node_ordinal=0
         JOIN gc_properties t ON t.node_id=r.node_id AND lower(t.name)='name'
         LEFT JOIN gc_properties p ON p.node_id=n.node_id
         WHERE d.type_code=15 AND lower(d.canonical_path) LIKE 'world.%'
           AND lower(n.extends_path) GLOB 'world.pvp.data.wp_*_respawn'
           AND lower(w.root_extends)='waypoint'
         GROUP BY d.entry_id,n.node_ordinal
         ORDER BY d.canonical_path,n.node_ordinal",
    )?;
    let mut zones = BTreeMap::<String, Vec<String>>::new();
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let zone: String = row.get(0)?;
        if zone.is_empty()
            || !zone
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_-!".contains(&b))
        {
            return Err("unexpected waypoint zone".into());
        }
        let name: String = row.get(1)?;
        let position: String = row.get(2)?;
        let heading: String = row.get(3)?;
        zones
            .entry(zone)
            .or_default()
            .push(encode(&name, &position, &heading)?);
    }
    Ok(zones)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn wire_respects_axis_sign_terminals_and_flag() {
        assert_eq!(
            encode("ffa_respawn", "-460, 100,10", "-90").unwrap(),
            "060000000034FEFF00640000000A000000A6FFFF006666615F7265737061776E0000"
        );
        for bad in ["-3,0", "0,0,1,1", "3,2,2147483647", "0.1,2,1"] {
            assert!(encode("blue_team_respawn", bad, "180").is_err());
        }
        assert!(encode("ffa_respawn\0", "1,2,3", "90").is_err());
    }
}

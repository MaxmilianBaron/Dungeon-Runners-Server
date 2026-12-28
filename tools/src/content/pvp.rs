//! Match rotation is ordered by the match descriptor. Zones also declare
//! their match type. A legacy name is recoverable only when unambiguous.
use crate::Result;
use rusqlite::Connection;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};

type Fields = BTreeMap<String, String>;

/// A fresh controller starts its own countdown only if its current state is
/// unset. A restored controller must resume the current state directly. A
/// queued transition alone would be overwritten on the first update.
pub(super) fn controllers() -> [(&'static str, String); 3] {
    [
        ("Setup", None),
        ("Combat", Some(0x17u16)),
        ("Ended", Some(0x16)),
    ]
    .map(|(phase, state)| {
        let mut prefix = vec![0u8; 5];
        if let Some(current) = state {
            prefix.push(0x04);
            prefix.extend_from_slice(&current.to_le_bytes());
        } else {
            prefix.push(0);
        }
        (phase, prefix.iter().map(|b| format!("{b:02X}")).collect())
    })
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Rules {
    min_group_count: u32,
    max_group_count: u32,
    setup_time_sec: u32,
    combat_time_sec: u32,
    reward_time_sec: u32,
    starting_rating_tolerance: u32,
    rating_tolerance_increment: f64,
    zones: Vec<String>,
    free_for_all: bool,
    allow_respawn: bool,
    keep_score: bool,
}

fn rotation(declared: &str, candidates: &[String]) -> Result<Vec<String>> {
    let mut names = BTreeSet::new();
    let mut result = Vec::new();
    for token in declared.split(',').map(str::trim) {
        let known = candidates
            .iter()
            .find(|zone| zone.eq_ignore_ascii_case(token));
        let zone = match (known, candidates) {
            (Some(zone), _) => zone,
            (None, [only]) if !token.is_empty() && !declared.contains(',') => only,
            _ => return Err(format!("invalid or ambiguous arena {token:?}").into()),
        };
        if !names.insert(zone.to_ascii_lowercase()) {
            return Err(format!("duplicate arena {zone}").into());
        }
        result.push(zone.clone());
    }
    Ok(result)
}

fn parse(fields: &Fields, candidates: &[String]) -> Result<Rules> {
    let number = |name: &str| fields.get(name).map_or(Ok(0u32), |s| s.parse());
    let flag = |name: &str| -> Result<bool> {
        match fields.get(name).map(|s| s.to_ascii_lowercase()).as_deref() {
            None | Some("false") | Some("0") => Ok(false),
            Some("true") | Some("1") => Ok(true),
            _ => Err(format!("invalid match flag {name}").into()),
        }
    };
    let rules = Rules {
        min_group_count: number("mingroupcount")?,
        max_group_count: number("maxgroupcount")?,
        setup_time_sec: number("setuptime")?,
        combat_time_sec: number("combattime")?,
        reward_time_sec: number("rewardtime")?,
        starting_rating_tolerance: number("startingratingtolerance")?,
        rating_tolerance_increment: fields
            .get("ratingtoleranceincrement")
            .map_or(Ok(1.0), |value| value.parse())?,
        zones: rotation(
            fields.get("zone").ok_or("match missing rotation")?,
            candidates,
        )?,
        free_for_all: flag("freeforall")?,
        allow_respawn: flag("allowrespawn")?,
        keep_score: flag("keepscore")?,
    };
    if rules.min_group_count == 0
        || rules.min_group_count > rules.max_group_count
        || rules.max_group_count > 2
        || !rules.rating_tolerance_increment.is_finite()
        || rules.rating_tolerance_increment < 1.0
        || rules.starting_rating_tolerance > i32::MAX as u32
        || [
            rules.setup_time_sec,
            rules.combat_time_sec,
            rules.reward_time_sec,
        ]
        .iter()
        .any(|&v| v > i32::MAX as u32 / 30)
    {
        return Err("unsupported match bounds".into());
    }
    Ok(rules)
}

pub(super) fn compile(db: &Connection) -> Result<String> {
    let mut fields = BTreeMap::<String, Fields>::new();
    let mut zones = BTreeMap::<String, Vec<String>>::new();
    let mut stmt = db.prepare(
        "SELECT d.canonical_path, d.type_code, lower(p.name), p.value
         FROM authored_documents d JOIN gc_nodes n ON n.entry_id=d.entry_id AND n.node_ordinal=0
         JOIN gc_properties p ON n.node_id=p.node_id
         WHERE d.root_extends='PVPMatch' OR (d.type_code=16 AND lower(p.name)='pvpmatchtype')
         ORDER BY d.canonical_path, p.name",
    )?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let path: String = row.get(0)?;
        let key: String = row.get(2)?;
        let value: String = row.get(3)?;
        if row.get::<_, i64>(1)? == 16 {
            let zone = path.strip_prefix("zone.").ok_or("malformed arena zone")?;
            zones
                .entry(value.to_ascii_lowercase())
                .or_default()
                .push(zone.into());
        } else if fields.entry(path).or_default().insert(key, value).is_some() {
            return Err("duplicate match field".into());
        }
    }
    let mut rules = BTreeMap::new();
    for (name, f) in fields {
        let arenas = zones
            .remove(&name.to_ascii_lowercase())
            .ok_or("match has no arenas")?;
        let key = name
            .strip_prefix("pvp.")
            .ok_or("unexpected match namespace")?;
        rules.insert(key.to_owned(), parse(&f, &arenas)?);
    }
    if !zones.is_empty() || rules.is_empty() {
        return Err("missing arena descriptors".into());
    }
    Ok(serde_json::to_string(&rules)?)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reconnect_never_reenters_countdown() {
        let [(setup, a), (combat, b), (ended, c)] = controllers();
        assert_eq!((setup, a.as_str()), ("Setup", "000000000000"));
        assert_eq!((combat, b.as_str()), ("Combat", "0000000000041700"));
        assert_eq!((ended, c.as_str()), ("Ended", "0000000000041600"));
    }
    #[test]
    fn choose_only_unambiguous_legacy_names() {
        let maps = [
            "One".to_owned(),
            "Two".to_owned(),
            "Experimental".to_owned(),
        ];
        assert_eq!(rotation("TWO, one", &maps).unwrap(), ["Two", "One"]);
        assert_eq!(rotation("Former", &maps[0..1]).unwrap(), ["One"]);
        for name in ["Former", "One,Former", "", "One,", "One,one"] {
            assert!(rotation(name, &maps).is_err());
        }
        assert!(rotation("Former,Other", &maps[0..1]).is_err());
    }
    #[test]
    fn invalid_match_configuration_is_rejected() {
        let maps = ["Practice".to_owned()];
        let mut f: Fields = [
            ("zone", "Former"),
            ("mingroupcount", "1"),
            ("maxgroupcount", "1"),
            ("freeforall", "true"),
        ]
        .into_iter()
        .map(|(k, v)| (k.to_owned(), v.to_owned()))
        .collect();
        let r = parse(&f, &maps).unwrap();
        assert!(r.free_for_all && !r.keep_score && r.combat_time_sec == 0 && r.zones == maps);
        for (k, v) in [
            ("combattime", "-1"),
            ("setuptime", "4000000000"),
            ("ratingtoleranceincrement", "NaN"),
            ("maxgroupcount", "0"),
            ("keepScore", "yes"),
        ] {
            let key = k.to_ascii_lowercase();
            let original = f.insert(key.clone(), v.into());
            assert!(parse(&f, &maps).is_err());
            f.remove(&key);
            if let Some(old) = original {
                f.insert(key, old);
            }
        }
    }
}

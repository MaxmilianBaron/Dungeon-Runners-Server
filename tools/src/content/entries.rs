//! Compile local entrance names from the authored world. A requested portal,
//! a checkpoint and a persisted character location take precedence at runtime.
use crate::Result;
use rusqlite::Connection;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write;

#[derive(Default, Debug, Serialize)]
pub(super) struct Entry {
    zone: String,
    label: String,
    pub source: &'static str,
    entry: Option<String>,
    requested: String,
    waypoints: BTreeSet<String>,
    generated: bool,
    town: bool,
    pvp: bool,
    min: Option<u32>,
    max: Option<u32>,
    world: String,
}

impl Entry {
    // A map preview is not match admission. It must not choose a respawn
    // or a reward destination or override a real team's assigned point.
    fn preview(&self) -> Option<&'static str> {
        if self.source != "team" || self.requested != "start" {
            return None;
        }
        match (
            self.waypoints.contains("ffa_start"),
            self.waypoints.contains("red_team_start"),
            self.waypoints.contains("blue_team_start"),
        ) {
            (true, false, false) => Some("ffa_start"),
            (false, true, true) => Some("blue_team_start"),
            _ => None,
        }
    }

    fn select(&mut self) {
        if self.generated {
            self.source = "layout";
            return;
        }
        if self.waypoints.contains(&self.requested) {
            self.source = "named";
            self.entry = Some(self.requested.clone());
            return;
        }
        // Never displace a specific respawn or assign a team for PvP admission.
        if self.requested != "start" || self.pvp {
            self.source = if self.pvp { "team" } else { "unresolved" };
            return;
        }
        let prefix = self
            .zone
            .split('_')
            .next()
            .unwrap_or("")
            .to_ascii_lowercase();
        let regional = format!("{prefix}_spawn");
        // Named rewards, internal teleport destinations and quest targets are
        // not defaults even if they precede the entrance in placement order.
        let candidates = [
            "boss_spawn",
            "bonus_stage_spawn",
            &regional,
            "waypoint",
            "respawn",
        ];
        if let Some(name) = candidates.into_iter().find(|&n| self.waypoints.contains(n)) {
            self.source = "entrance";
            self.entry = Some(name.to_string());
        } else {
            self.source = "unresolved";
        }
    }
}

pub(super) fn read(db: &Connection) -> Result<Vec<Entry>> {
    let mut zones = BTreeMap::new();
    let mut query=db.prepare(
        "SELECT substr(d.canonical_path,6),n.node_id,substr(w.canonical_path,7),w.root_extends,
            coalesce(max(CASE WHEN lower(p.name)='label' THEN p.value END),''),
            coalesce(max(CASE WHEN lower(p.name)='respawnspawnpoint' THEN lower(p.value) END),'start'),
            max(CASE WHEN lower(p.name)='minlevel' THEN cast(p.value AS INT) END),
            max(CASE WHEN lower(p.name)='maxlevel' THEN cast(p.value AS INT) END),
            max(CASE WHEN lower(p.name)='istown' AND lower(p.value)='true' THEN 1 ELSE 0 END),
            max(CASE WHEN lower(p.name)='pvpmatchtype' THEN 1 ELSE 0 END),
            EXISTS(SELECT 1 FROM gc_properties a WHERE a.node_id=wr.node_id AND lower(a.name)='generated' AND lower(a.value)='true')
        FROM authored_documents d
        JOIN gc_nodes n ON n.entry_id=d.entry_id AND n.node_ordinal=0
        JOIN gc_properties p ON p.node_id=n.node_id
        LEFT JOIN authored_documents w ON w.canonical_path='world.'||substr(d.canonical_path,6)
        LEFT JOIN gc_nodes wr ON wr.entry_id=w.entry_id AND wr.node_ordinal=0
        WHERE d.type_code=16 GROUP BY d.entry_id")?;
    let rows = query.query_map([], |r| {
        Ok(Entry {
            zone: r.get(0)?,
            world: r.get(3)?,
            label: r.get(4)?,
            requested: r.get(5)?,
            min: r.get(6)?,
            max: r.get(7)?,
            town: r.get(8)?,
            pvp: r.get(9)?,
            generated: r.get(10)?,
            ..Entry::default()
        })
    })?;
    for row in rows {
        let entry = row?;
        let key = entry.zone.to_ascii_lowercase();
        if key.is_empty() || zones.insert(key, entry).is_some() {
            return Err("duplicate or empty zone identifier".into());
        }
    }
    let mut waypoints=db.prepare(
        "WITH RECURSIVE sources(zone,root,depth) AS (
           SELECT lower(substr(d.canonical_path,7)),n.node_id,0 FROM authored_documents d
           JOIN gc_nodes n ON n.entry_id=d.entry_id AND n.node_ordinal=0 WHERE d.type_code=15
           UNION ALL SELECT s.zone,r.resolved_node_id,s.depth+1 FROM sources s
           JOIN gc_extends_references r ON r.node_id=s.root
           WHERE s.depth<12 AND r.resolved_node_id IS NOT NULL),
         placements(zone,id) AS (
           SELECT s.zone,n.node_id FROM sources s JOIN gc_nodes r ON r.node_id=s.root
           JOIN gc_nodes e ON e.entry_id=r.entry_id AND e.parent_node_id=r.node_id AND lower(e.name)='entities'
           JOIN gc_nodes n ON n.entry_id=r.entry_id AND n.parent_node_id=e.node_id),
         bases(zone,placement,id,depth) AS (
            SELECT zone,id,id,0 FROM placements
            UNION ALL SELECT b.zone,b.placement,r.resolved_node_id,b.depth+1 FROM bases b
            JOIN gc_extends_references r ON r.node_id=b.id WHERE b.depth<12 AND r.resolved_node_id IS NOT NULL)
         SELECT b.zone,b.placement,coalesce(max(CASE WHEN b.depth=0 AND lower(p.name)='name' THEN lower(p.value) END),
                max(CASE WHEN b.depth=1 AND lower(p.name)='name' THEN lower(p.value) END),'waypoint')
         FROM bases b JOIN gc_nodes n ON n.node_id=b.id LEFT JOIN gc_properties p ON p.node_id=b.id AND lower(p.name)='name'
         GROUP BY b.zone,b.placement
         HAVING max(lower(n.extends_path)='waypoint' OR lower(n.extends_path) LIKE 'misc.waypoint%')=1")?;
    let rows = waypoints.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(2)?)))?;
    for row in rows {
        let (zone, name) = row?;
        if let Some(row) = zones.get_mut(&zone) {
            row.waypoints.insert(name);
        }
    }
    if zones.is_empty() {
        return Err("empty zone catalog".into());
    }
    for zone in zones.values_mut() {
        zone.select();
    }
    Ok(zones.into_values().collect())
}

// A team tile can have several respawns. Only its unique initial waypoint
// qualifies as a map anchor. Runtime match admission still selects a side.
fn tile_anchor(points: &BTreeSet<String>) -> Result<Option<&str>> {
    if points.contains("start") || points.contains("spawnpoint") {
        return Ok(None);
    }
    let mut starts = points
        .iter()
        .map(String::as_str)
        .filter(|s| matches!(*s, "blue_team_start" | "red_team_start" | "ffa_start"));
    let value = starts.next();
    if starts.next().is_some() {
        return Err("multiple team starts on a single tile".into());
    }
    Ok(value)
}

pub(super) fn tile_starts(db: &Connection) -> Result<BTreeMap<String, String>> {
    let mut q=db.prepare(
        "WITH RECURSIVE chain(tile,point,id,depth) AS (
            SELECT d.canonical_path,n.node_id,n.node_id,0 FROM authored_documents d
            JOIN gc_nodes e ON e.entry_id=d.entry_id AND e.name='Entities'
            JOIN gc_nodes n ON n.entry_id=d.entry_id AND n.parent_node_id=e.node_id
            WHERE d.type_code=14 AND EXISTS (
              SELECT 1 FROM gc_properties p WHERE p.node_id=n.node_id AND p.name='Position')
            UNION ALL SELECT t.tile,t.point,r.resolved_node_id,t.depth+1
            FROM chain t JOIN gc_extends_references r ON t.id=r.node_id
            WHERE r.resolved_node_id IS NOT NULL AND t.depth<16),
        waypoints AS (SELECT t.tile,t.point FROM chain t
            JOIN gc_nodes n ON t.id=n.node_id WHERE n.extends_path='Waypoint' COLLATE NOCASE)
        SELECT tile,label FROM (SELECT w.tile,lower(p.value) label,
            row_number() OVER (PARTITION BY w.tile,w.point ORDER BY t.depth,p.property_ordinal DESC) priority
            FROM waypoints w
            JOIN chain t ON t.point=w.point AND t.tile=w.tile
            JOIN gc_properties p ON t.id=p.node_id AND p.name='Name' COLLATE NOCASE
        ) WHERE priority=1 ORDER BY tile")?;
    let mut tiles = BTreeMap::<String, BTreeSet<String>>::new();
    for row in q.query_map([], |r| Ok((r.get(0)?, r.get(1)?)))? {
        let (tile, name) = row?;
        tiles.entry(tile).or_default().insert(name);
    }
    let mut starts = BTreeMap::new();
    for (name, points) in tiles {
        if let Some(point) = tile_anchor(&points)? {
            starts.insert(name, point.to_owned());
        }
    }
    Ok(starts)
}

pub(super) fn resource(
    entries: &[Entry],
    anchors: &BTreeMap<String, String>,
    matches: &str,
    points: &BTreeMap<String, Vec<String>>,
) -> Result<String> {
    let mut xml = String::from(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<root>\n  <!-- Generated from packaged zone and placement data by dr-tools generate-entries. -->\n  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>\n  <resheader name=\"version\"><value>2.0</value></resheader>\n  <resheader name=\"reader\"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader>\n  <resheader name=\"writer\"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader>\n",
    );
    let identifier = |s: &str| {
        !s.is_empty()
            && s.bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_-!".contains(&b))
    };
    for e in entries.iter().filter(|e| e.source == "entrance") {
        let name = e.entry.as_deref().ok_or("missing selected entry")?;
        if !identifier(&e.zone) || !identifier(name) || !e.waypoints.contains(name) {
            return Err("unexpected entry name".into());
        }
        writeln!(
            xml,
            "  <data name=\"{}\"><value>{name}</value></data>",
            e.zone
        )?;
    }
    for e in entries.iter().filter(|e| e.source == "team") {
        let point = e
            .preview()
            .ok_or("no unambiguous arena entrance for map preview")?;
        if !identifier(&e.zone) {
            return Err("invalid arena identifier".into());
        }
        writeln!(
            xml,
            "  <data name=\"preview.{}\"><value>{point}</value></data>",
            e.zone
        )?;
    }
    for (tile, name) in anchors {
        if !tile.strip_prefix("tile.").is_some_and(identifier) || !identifier(name) {
            return Err("invalid tile entry".into());
        }
        writeln!(xml, "  <data name=\"{tile}\"><value>{name}</value></data>")?;
    }
    let rules = matches
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;");
    writeln!(
        xml,
        "  <data name=\"pvp.rules\"><value>{rules}</value></data>"
    )?;
    for (phase, header) in super::pvp::controllers() {
        writeln!(
            xml,
            "  <data name=\"pvp.controller.{phase}\"><value>{header}</value></data>"
        )?;
    }
    for (zone, records) in points {
        let payload = serde_json::to_string(records)?;
        writeln!(
            xml,
            "  <data name=\"pvp.points.{zone}\"><value>{payload}</value></data>"
        )?;
    }
    xml.push_str("</root>\n");
    Ok(xml)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn preview_does_not_assign_a_team_or_override_a_spawn() {
        let mut entry = Entry {
            pvp: true,
            requested: "start".into(),
            ..Default::default()
        };
        for (marker, expected) in [
            ("red_team_respawn", None),
            ("red_team_start", None),
            ("blue_team_start", Some("blue_team_start")),
            ("ffa_start", None),
        ] {
            entry.waypoints.insert(marker.into());
            entry.select();
            assert_eq!(entry.preview(), expected);
            assert_eq!(entry.entry, None);
        }
        entry.waypoints = BTreeSet::from(["ffa_start".into()]);
        entry.select();
        assert_eq!(entry.preview(), Some("ffa_start"));
        entry.waypoints.insert("start".into());
        entry.select();
        assert_eq!(entry.preview(), None);
        assert_eq!(entry.entry.as_deref(), Some("start"));
    }

    fn room(name: &str, points: &[&str]) -> Entry {
        let mut r = Entry {
            zone: name.into(),
            requested: "start".into(),
            waypoints: points.iter().map(|n| n.to_string()).collect(),
            ..Entry::default()
        };
        r.select();
        r
    }
    #[test]
    fn sissirat_does_not_spawn_in_loot_room() {
        for p in [["boss_spawn", "loot_room"], ["loot_room", "boss_spawn"]] {
            let row = room("dungeon01_level08_boss", &p);
            assert_eq!(row.entry.as_deref(), Some("boss_spawn"));
            assert!(
                resource(&[row], &BTreeMap::new(), "{}", &BTreeMap::new())
                    .unwrap()
                    .contains(">boss_spawn<")
            );
        }
    }
    #[test]
    fn specific_destinations_are_never_defaults() {
        for p in [
            "loot_room",
            "ring",
            "lavaboss",
            "red_team_start",
            "teleport_waypoint",
        ] {
            assert!(room("test", &[p]).entry.is_none());
        }
        assert_eq!(
            room(
                "dungeon16_level00",
                &["waypoint", "dungeon16_spawn", "start5_shared"]
            )
            .entry
            .as_deref(),
            Some("dungeon16_spawn")
        );
        assert_eq!(room("trial", &["boss_spawn", "start"]).source, "named");
        let mut row = Entry {
            pvp: true,
            requested: "start".into(),
            waypoints: BTreeSet::from(["waypoint".to_string()]),
            ..Entry::default()
        };
        row.select();
        assert_eq!(row.source, "team");
        assert!(row.entry.is_none());
    }
    #[test]
    fn reject_invalid_keys() {
        assert!(
            resource(
                &[room("invalid<&", &["waypoint"])],
                &BTreeMap::new(),
                "{}",
                &BTreeMap::new()
            )
            .is_err()
        );
    }
    #[test]
    fn crypt_team_start_is_not_a_respawn_or_a_general_zone_override() {
        let mut points = BTreeSet::from(["red_team_respawn".into()]);
        assert_eq!(tile_anchor(&points).unwrap(), None);
        points.insert("red_team_start".into());
        assert_eq!(tile_anchor(&points).unwrap(), Some("red_team_start"));
        points.insert("blue_team_start".into());
        assert!(tile_anchor(&points).is_err());
        points.insert("start".into());
        assert_eq!(tile_anchor(&points).unwrap(), None);
    }
}

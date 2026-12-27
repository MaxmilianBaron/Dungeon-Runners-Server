//! Replay recorded post-update observations in simulation order. No matching by values.
use crate::Result;
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::File,
    io::{BufRead, BufReader},
    path::Path,
};

#[derive(Deserialize, Debug)]
#[serde(deny_unknown_fields)]
struct Visit {
    run: String,
    connection: u32,
    instance: String,
    epoch: u32,
    server: String,
    client: String,
    tracks: Vec<Track>,
    owner: Option<u32>,
    #[serde(default)]
    supplements: Vec<String>,
}
#[derive(Deserialize, Debug)]
#[serde(deny_unknown_fields)]
struct Track {
    entity: u32,
    first: u32,
    last: u32,
    fields: Vec<String>,
    trigger: Option<String>,
}
type Values = BTreeMap<String, i64>;
#[derive(Deserialize, Clone, Debug, Eq, PartialEq)]
#[serde(deny_unknown_fields)]
struct Frame {
    run: String,
    connection: u32,
    instance: String,
    epoch: u32,
    entity: u32,
    tick: u32,
    values: Values,
    #[serde(default)]
    events: Vec<String>,
}
#[derive(Default)]
struct Stream {
    frames: BTreeMap<(u32, u32), Frame>,
    ambiguous: BTreeSet<(u32, u32)>,
}
#[derive(Debug, Serialize, Default)]
struct Report {
    status: &'static str,
    compared: u64,
    missing_client: u64,
    missing_server: u64,
    missing_both: u64,
    missing_field: u64,
    conflicts: u64,
    differences: u64,
    by_field: BTreeMap<String, u64>,
    untested: Vec<u32>,
    first_gap: Option<(u32, u32)>,
    recovered: usize,
    first_difference: Option<Difference>,
}
#[derive(Debug, Serialize)]
struct Difference {
    tick: u32,
    entity: u32,
    field: String,
    server: i64,
    client: i64,
    prior: Option<Values>,
}
// Normalize the server endpoint to the next tick as labeled by the client.
// Identify the visit from recorded fields before inspecting any measurements.
fn from_log(line: &str) -> Result<Frame> {
    let mut keys = BTreeMap::new();
    for token in line.split_ascii_whitespace() {
        let (key, value) = token.split_once('=').ok_or("Malformed field")?;
        if keys.insert(key, value).is_some() {
            return Err("Duplicate field".into());
        }
    }
    let id = |name: &str| keys.get(name).copied().ok_or("Missing visit identity");
    let run = id("run")?.to_owned();
    if run == "0" {
        return Err("Set a nonzero DR_TRACE_RUN before recording".into());
    }
    let mut values = Values::new();
    for (&name, &value) in &keys {
        match name {
            "run" | "tick" | "entity" | "connection" | "instance" | "epoch" | "room" => continue,
            "xy" | "modes" => {
                let names: &[&str] = if name == "xy" {
                    &["x", "y"]
                } else {
                    &["targetMode", "ownerMode", "ackMode", "followMode"]
                };
                let mut parts = value.split(',');
                for key in names {
                    values.insert(
                        (*key).into(),
                        parts.next().ok_or("Incomplete vector")?.parse()?,
                    );
                }
                if parts.next().is_some() {
                    return Err("Trailing vector data".into());
                }
            }
            "rng" => {
                values.insert(name.into(), value.parse::<u32>()? as i64 % 624);
            }
            _ => {
                values.insert(name.into(), value.parse()?);
            }
        }
    }
    Ok(Frame {
        run,
        connection: id("connection")?.parse()?,
        instance: id("instance")?.to_owned(),
        epoch: id("epoch")?.parse()?,
        entity: id("entity")?.parse()?,
        tick: id("tick")?
            .parse::<u32>()?
            .checked_add(1)
            .ok_or("Tick overflow")?,
        values,
        events: vec![],
    })
}

impl Stream {
    // Supplements must already carry an independent visit identity. Never
    // manufacture samples, shift ticks or resolve disagreement by averaging.
    fn extend(&mut self, other: Self) -> usize {
        let before = self.frames.len();
        self.ambiguous.extend(other.ambiguous);
        for (key, frame) in other.frames {
            if let Some(first) = self.frames.get(&key) {
                if *first != frame {
                    self.ambiguous.insert(key);
                }
            } else {
                self.frames.insert(key, frame);
            }
        }
        self.frames.len() - before
    }
}
impl Visit {
    fn validate(&self) -> Result<()> {
        if self.run.is_empty() || self.instance.is_empty() || self.tracks.is_empty() {
            return Err("Missing visit identity or tracks".into());
        }
        let mut ids = BTreeSet::new();
        let mut total = 0u64;
        for t in &self.tracks {
            if t.entity == 0
                || !ids.insert(t.entity)
                || t.fields.is_empty()
                || t.fields.iter().any(String::is_empty)
                || t.trigger.as_ref().is_some_and(String::is_empty)
                || t.first > t.last
            {
                return Err("Invalid or duplicate track".into());
            }
            total += u64::from(t.last - t.first) + 1;
            if total > 10_000_000 {
                return Err("Split long captures into separate visits".into());
            }
        }
        Ok(())
    }
    fn read(&self, reader: impl BufRead, raw: bool) -> Result<Stream> {
        let mut stream = Stream::default();
        for (i, line) in reader.split(b'\n').enumerate() {
            let line = line?;
            let line = line.trim_ascii();
            if line.is_empty() {
                continue;
            }
            let frame: Frame = if raw {
                let Some(row) = line
                    .strip_prefix(b"[HEALTH-TICK] ")
                    .or_else(|| line.strip_prefix(b"[HEALTH-UNIT] "))
                else {
                    continue;
                };
                from_log(std::str::from_utf8(row)?)
                    .map_err(|e| format!("server row {}: {e}", i + 1))?
            } else {
                serde_json::from_slice(line).map_err(|e| format!("frame {}: {e}", i + 1))?
            };
            if frame.run != self.run
                || frame.connection != self.connection
                || frame.instance != self.instance
                || frame.epoch != self.epoch
            {
                continue;
            }
            if !self
                .tracks
                .iter()
                .any(|t| t.entity == frame.entity && (t.first..=t.last).contains(&frame.tick))
            {
                continue;
            }
            if ["hp", "mana", "rng"].iter().any(|&key| {
                frame
                    .values
                    .get(key)
                    .is_some_and(|v| u32::try_from(*v).is_err())
            }) {
                return Err("Out-of-range unsigned field".into());
            }
            let key = (frame.tick, frame.entity);
            if let Some(old) = stream.frames.get(&key) {
                if *old != frame {
                    stream.ambiguous.insert(key);
                }
            } else {
                stream.frames.insert(key, frame);
            }
        }
        Ok(stream)
    }
    // A compact capture has no embedded identity. Its manifest must be
    // assigned independently at capture time, never inferred from HP.
    fn samples(&self, reader: impl BufRead, owner: u32) -> Result<Stream> {
        if owner == 0 {
            return Err("Invalid capture owner".into());
        }
        let mut stream = Stream::default();
        for line in reader.lines() {
            let line = line?;
            let mut fields = line.split_ascii_whitespace();
            let Some(tick) = fields.next() else { continue };
            let tick = tick.parse::<u32>()?;
            let rng = fields.next().ok_or("Missing RNG")?.parse::<u32>()? % 624;
            let mut sample = |entity: u32,
                              hp: Option<&str>,
                              x: Option<&str>,
                              y: Option<&str>,
                              rng: Option<u32>|
             -> Result<()> {
                if !self
                    .tracks
                    .iter()
                    .any(|t| t.entity == entity && (t.first..=t.last).contains(&tick))
                {
                    return Ok(());
                }
                let mut values = Values::new();
                values.insert("hp".into(), hp.ok_or("Missing HP")?.parse::<u32>()? as i64);
                values.insert("x".into(), x.ok_or("Missing X")?.parse::<i32>()? as i64);
                values.insert("y".into(), y.ok_or("Missing Y")?.parse::<i32>()? as i64);
                if let Some(pos) = rng {
                    values.insert("rng".into(), pos.into());
                }
                let key = (tick, entity);
                let frame = Frame {
                    run: self.run.clone(),
                    connection: self.connection,
                    instance: self.instance.clone(),
                    epoch: self.epoch,
                    entity,
                    tick,
                    values,
                    events: vec![],
                };
                if let Some(old) = stream.frames.get(&key) {
                    if *old != frame {
                        stream.ambiguous.insert(key);
                    }
                } else {
                    stream.frames.insert(key, frame);
                }
                Ok(())
            };
            sample(
                owner,
                fields.next(),
                fields.next(),
                fields.next(),
                Some(rng),
            )?;
            for unit in fields {
                let mut columns = unit.split(',');
                let entity = columns.next().ok_or("Missing entity")?.parse::<u32>()?;
                if entity == owner {
                    return Err("Duplicate owner in unit list".into());
                }
                sample(entity, columns.next(), columns.next(), columns.next(), None)?;
            }
        }
        let mut last: BTreeMap<u32, (u32, i64)> = BTreeMap::new();
        for (&(tick, id), frame) in &mut stream.frames {
            let hp = frame.values["hp"];
            if let Some((previous, old)) = last.insert(id, (tick, hp))
                && previous + 1 == tick
                && hp < old
            {
                frame.events.push("damage".into());
                if hp == 0 {
                    frame.events.push("death".into());
                }
            }
        }
        Ok(stream)
    }
    fn compare(&self, server: &Stream, client: &Stream) -> Report {
        let mut r = Report::default();
        for t in &self.tracks {
            let mut fired = false;
            let mut continued = false;
            let mut prior = None;
            for tick in t.first..=t.last {
                let key = (tick, t.entity);
                let mut gap = true;
                match (server.frames.get(&key), client.frames.get(&key)) {
                    _ if server.ambiguous.contains(&key) || client.ambiguous.contains(&key) => {
                        r.conflicts += 1
                    }
                    (None, None) => r.missing_both += 1,
                    (Some(_), None) => r.missing_client += 1,
                    (None, Some(_)) => r.missing_server += 1,
                    (Some(a), Some(b)) => {
                        gap = false;
                        let mut mismatch = false;
                        for field in &t.fields {
                            match (a.values.get(field), b.values.get(field)) {
                                (Some(x), Some(y)) if x != y => {
                                    mismatch = true;
                                    *r.by_field.entry(field.clone()).or_default() += 1;
                                    if r.first_difference
                                        .as_ref()
                                        .is_none_or(|d| key < (d.tick, d.entity))
                                    {
                                        r.first_difference = Some(Difference {
                                            tick,
                                            entity: t.entity,
                                            field: field.clone(),
                                            server: *x,
                                            client: *y,
                                            prior: prior.clone(),
                                        });
                                    }
                                }
                                (Some(_), Some(_)) => {}
                                _ => gap = true,
                            }
                        }
                        if mismatch {
                            r.differences += 1;
                        }
                        if gap {
                            r.missing_field += 1;
                        } else {
                            r.compared += 1;
                            if fired {
                                continued = true;
                            }
                            if let Some(trigger) = &t.trigger
                                && b.events.contains(trigger)
                            {
                                fired = true;
                            }
                            prior = Some(b.values.clone());
                        }
                    }
                }
                if gap {
                    prior = None;
                    if r.first_gap.is_none_or(|first| key < first) {
                        r.first_gap = Some(key);
                    }
                }
            }
            if t.trigger.is_some() && !continued {
                r.untested.push(t.entity)
            }
        }
        r.status = if r.differences > 0 {
            "FAIL"
        } else if r.first_gap.is_some() {
            "INCOMPLETE"
        } else if !r.untested.is_empty() {
            "UNTESTED"
        } else {
            "PASS"
        };
        r
    }
}
pub fn run(path: &str) -> Result<()> {
    let path = Path::new(path);
    let visit: Visit = serde_json::from_reader(File::open(path)?)?;
    visit.validate()?;
    let read = |file: &str, raw| {
        visit.read(
            BufReader::new(File::open(path.parent().unwrap().join(file))?),
            raw,
        )
    };
    let server = path.parent().unwrap().join(&visit.server);
    let client = path.parent().unwrap().join(&visit.client);
    if server.canonicalize()? == client.canonicalize()? {
        return Err("Expected two independent recordings".into());
    }
    let mut recording = if let Some(owner) = visit.owner {
        visit.samples(BufReader::new(File::open(client)?), owner)?
    } else {
        read(&visit.client, false)?
    };
    let mut recovered = 0;
    for file in &visit.supplements {
        if path.parent().unwrap().join(file).canonicalize()? == server.canonicalize()? {
            return Err("The reference stream cannot supply missing observations".into());
        }
        recovered += recording.extend(read(file, false)?);
    }
    let mut report = visit.compare(
        &read(&visit.server, visit.server.ends_with(".log"))?,
        &recording,
    );
    report.recovered = recovered;
    println!("{}", serde_json::to_string(&report)?);
    if report.status != "PASS" {
        return Err(report.status.into());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn compact_capture_replays_damage_and_keeps_gaps() {
        let mut v = visit();
        v.tracks[0].fields = vec!["hp".into(), "x".into(), "y".into()];
        v.tracks[0].trigger = Some("damage".into());
        v.tracks[0].last = 3;
        let a = v
            .samples(
                b"1 5 1 0 0 9,7,2,3
2 5 1 0 0 9,5,2,3
3 5 1 0 0 9,4,2,3"
                    .as_slice(),
                1,
            )
            .unwrap();
        assert_eq!(v.compare(&a, &a).status, "PASS");
        assert_eq!(v.compare(&a, &Stream::default()).missing_client, 3);
    }
    #[test]
    fn logged_units_are_bound_to_their_visit() {
        let row = "tick=7 entity=2 rng=625 hp=20 xy=1,-2 run=3 connection=7 instance=d0 epoch=2";
        let f = from_log(row).unwrap();
        assert_eq!((f.tick, f.values["y"], f.values["rng"]), (8, -2, 1));
        assert!(from_log(&row.replace("epoch=2", "")).is_err());
        assert!(from_log(&row.replace("run=3", "run=0")).is_err());
    }
    fn visit() -> Visit {
        Visit {
            run: "a".into(),
            connection: 1,
            instance: "b".into(),
            epoch: 2,
            server: "".into(),
            client: "".into(),
            owner: None,
            supplements: Vec::new(),
            tracks: vec![Track {
                entity: 9,
                first: 1,
                last: 2,
                fields: vec!["hp".into(), "z".into()],
                trigger: Some("shot".into()),
            }],
        }
    }
    fn frame(t: u32, hp: u32) -> String {
        serde_json::json!({"run":"a","connection":1,"instance":"b","epoch":2,"entity":9,"tick":t,"values":{"hp":hp,"z":-3},"events":["shot"]}).to_string()+"\n"
    }
    #[test]
    fn first_difference_is_global_and_incomplete_never_passes() {
        let mut v = visit();
        v.tracks.push(Track {
            entity: 11,
            first: 1,
            last: 2,
            fields: vec!["hp".into()],
            trigger: None,
        });
        let a = frame(1, 7) + &frame(2, 7);
        let b = a.replace("\"entity\":9", "\"entity\":11");
        let s = v.read((a + &b).as_bytes(), false).unwrap();
        let other = (frame(1, 3) + &frame(2, 7)).replace("\"entity\":9", "\"entity\":11");
        let c = v
            .read((frame(1, 7) + &frame(2, 0) + &other).as_bytes(), false)
            .unwrap();
        let r = v.compare(&s, &c);
        assert_eq!(r.first_difference.unwrap().entity, 11);
        assert_eq!(r.by_field["hp"], 2);
    }
    #[test]
    fn supplemental_samples_require_scope_and_never_erase_conflicts() {
        let v = visit();
        let wanted = v
            .read((frame(1, 2) + &frame(2, 1)).as_bytes(), false)
            .unwrap();
        let mut partial = v.read(frame(1, 2).as_bytes(), false).unwrap();
        assert_eq!(v.compare(&wanted, &partial).status, "INCOMPLETE");
        let wrong = frame(2, 1).replace("\"epoch\":2", "\"epoch\":3");
        assert_eq!(partial.extend(v.read(wrong.as_bytes(), false).unwrap()), 0);
        assert_eq!(
            partial.extend(v.read(frame(2, 1).as_bytes(), false).unwrap()),
            1
        );
        assert_eq!(v.compare(&wanted, &partial).status, "PASS");
        assert_eq!(
            partial.extend(v.read(frame(2, 3).as_bytes(), false).unwrap()),
            0
        );
        assert_eq!(v.compare(&wanted, &partial).status, "INCOMPLETE");
    }
    #[test]
    fn scope_gaps_and_conflicts() {
        let v = visit();
        v.validate().unwrap();
        let full = frame(1, 2) + &frame(2, 1);
        let source = v.read(full.as_bytes(), false).unwrap();
        let check = |s: String| v.compare(&source, &v.read(s.as_bytes(), false).unwrap());
        assert_eq!(check(full.clone()).status, "PASS");
        assert_eq!(check(full.replace("shot", "other")).status, "UNTESTED");
        assert_eq!(check(frame(1, 2)).status, "INCOMPLETE");
        assert_eq!(
            check(full.replace("\"epoch\":2", "\"epoch\":1")).missing_client,
            2
        );
        assert_eq!(
            check(full.replace("\"connection\":1", "\"connection\":2")).compared,
            0
        );
        assert_eq!(check(full.clone() + &frame(1, 7)).conflicts, 1);
        assert_eq!(check(full.replace("\"z\"", "\"no_z\"")).missing_field, 2);
        let diff = check(frame(2, 0) + &frame(1, 2));
        assert_eq!(diff.status, "FAIL");
        assert_eq!(diff.first_difference.unwrap().tick, 2);
    }
}

use crate::Result;
use std::{
    collections::HashMap,
    fs::File,
    io::{BufRead, BufReader, Read},
};

#[derive(Default, Debug, PartialEq)]
struct Report {
    conflicts: u32,
    first_conflict: u32,
    compared: u32,
    missing: u32,
    rng: u32,
    hp: u32,
    missing_client: u32,
    first_rng: u32,
    first_hp: u32,
    first_server_gap: u32,
    first_client_gap: u32,
    server_hp: u32,
    client_hp: u32,
    both: u32,
    position: u32,
    first_position: u32,
    compared_xy: u32,
}

impl Report {
    fn complete(&self) -> bool {
        self.compared > 0
            && [
                self.conflicts,
                self.position,
                self.missing,
                self.missing_client,
                self.both,
                self.hp,
                self.rng,
            ]
            .iter()
            .all(|&n| n == 0)
    }
}

impl std::fmt::Display for Report {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            concat!(
                "{{ConflictingClientTicks:{} FirstConflict:{} Compared:{} Missing:{} RNGDifferences:{} ",
                "HPDifferences:{} MissingClient:{} FirstRNG:{} FirstHP:{} FirstMissingServer:{} ",
                "FirstMissingClient:{} ServerHP:{} ClientHP:{} MissingBoth:{} ComparedXY:{} XYDifferences:{} FirstXY:{}}}"
            ),
            self.conflicts,
            self.first_conflict,
            self.compared,
            self.missing,
            self.rng,
            self.hp,
            self.missing_client,
            self.first_rng,
            self.first_hp,
            self.first_server_gap,
            self.first_client_gap,
            self.server_hp,
            self.client_hp,
            self.both,
            self.compared_xy,
            self.position,
            self.first_position
        )
    }
}

fn number(bytes: &[u8]) -> Result<u32> {
    if !bytes.iter().all(u8::is_ascii_digit) {
        return Err("invalid unsigned integer".into());
    }
    Ok(std::str::from_utf8(bytes)?.parse()?)
}

fn fields<const N: usize>(line: &[u8], keys: [&[u8]; N]) -> Result<[u32; N]> {
    let mut words = line
        .split(|b| matches!(b, b' ' | b'\t'))
        .filter(|w| !w.is_empty());
    let mut out = [0; N];
    for (i, key) in keys.iter().enumerate() {
        let raw = words
            .next()
            .and_then(|w| w.strip_prefix(*key))
            .ok_or_else(|| format!("invalid field {}", i + 1))?;
        out[i] = number(raw)?;
    }
    Ok(out)
}

// Reuse the buffer even for unrelated combat log records. Ignore binary suffixes.
fn rows(
    mut input: impl BufRead,
    source: &str,
    mut visit: impl FnMut(&[u8]) -> Result<()>,
) -> Result<()> {
    let mut buf = Vec::new();
    for row in 1u64.. {
        buf.clear();
        const LIMIT: u64 = 4 << 20;
        let n = (&mut input).take(LIMIT).read_until(b'\n', &mut buf)?;
        if n == 0 {
            break;
        }
        if n as u64 == LIMIT && !buf.ends_with(b"\n") {
            return Err(format!("{source}:{row}: line too long").into());
        }
        let line = buf.strip_suffix(b"\n").unwrap_or(&buf);
        visit(line.strip_suffix(b"\r").unwrap_or(line))
            .map_err(|e| format!("{source}:{row}: {e}"))?;
    }
    Ok(())
}

#[derive(Clone, Copy, PartialEq)]
struct Sample {
    rng: u32,
    hp: u32,
    xy: Option<(i32, i32)>,
}
impl Sample {
    fn new(pos: u32, hp: u32, xy: Option<(i32, i32)>) -> Self {
        Self {
            rng: pos % 624,
            hp,
            xy,
        }
    }
}

#[derive(Default)]
struct Tick {
    id: u32,
    first: Option<Sample>,
    expected: Option<Sample>,
    conflict: bool,
    hp: bool,
    rng: bool,
    xy: bool,
    seen_xy: bool,
}

impl Tick {
    fn observe(&mut self, s: Sample, r: &mut Report) {
        if Some(s) != self.first && !self.conflict {
            self.conflict = true;
            if r.conflicts == 0 {
                r.first_conflict = self.id
            }
            r.conflicts += 1;
        }
        let Some(want) = self.expected else { return };
        if let (Some(a), Some(b)) = (s.xy, want.xy) {
            if !self.seen_xy {
                r.compared_xy += 1;
                self.seen_xy = true;
            }
            if a != b && !self.xy {
                if r.position == 0 {
                    r.first_position = self.id;
                }
                self.xy = true;
                r.position += 1;
            }
        }
        if !self.rng && s.rng != want.rng {
            self.rng = true;
            if r.rng == 0 {
                r.first_rng = self.id
            }
            r.rng += 1;
        }
        if !self.hp && s.hp != want.hp {
            self.hp = true;
            if r.hp == 0 {
                r.first_hp = self.id;
                r.server_hp = want.hp;
                r.client_hp = s.hp
            }
            r.hp += 1;
        }
    }
}

fn server_xy(line: &[u8]) -> Result<Option<(i32, i32)>> {
    let Some(coord) = line
        .split(u8::is_ascii_whitespace)
        .find_map(|s| s.strip_prefix(b"xy="))
    else {
        return Ok(None);
    };
    let (x, y) = std::str::from_utf8(coord)?
        .split_once(',')
        .ok_or("invalid xy")?;
    Ok(Some((x.parse()?, y.parse()?)))
}
fn client_xy(line: &[u8]) -> Result<Option<(i32, i32)>> {
    let mut parts = line
        .split(u8::is_ascii_whitespace)
        .filter(|s| !s.is_empty())
        .skip(3);
    match (parts.next(), parts.next()) {
        (None, None) => Ok(None),
        (Some(a), Some(b)) => Ok(Some((
            std::str::from_utf8(a)?.parse()?,
            std::str::from_utf8(b)?.parse()?,
        ))),
        _ => Err("incomplete client xy".into()),
    }
}
fn compare(server: impl BufRead, client: impl BufRead, entity: u32) -> Result<Report> {
    let mut index = HashMap::new();
    rows(server, "server", |line| {
        let Some(line) = line.strip_prefix(b"[HEALTH-TICK] ") else {
            return Ok(());
        };
        let [t, id, pos, hp] = fields(line, [b"tick=", b"entity=", b"rng=", b"hp="])?;
        if id == entity {
            // Client samples carry the next tick to execute.
            let next = t.checked_add(1).ok_or("server tick overflow")?;
            if index
                .insert(next, Sample::new(pos, hp, server_xy(line)?))
                .is_some()
            {
                return Err(format!("duplicate server tick {t}").into());
            }
        }
        Ok(())
    })?;
    let mut r = Report::default();
    let mut tick = Tick::default();
    let mut first = u32::MAX;
    rows(client, "client", |line| {
        if line.trim_ascii().is_empty() {
            return Ok(());
        }
        let [id, pos, hp] = fields(line, [b"", b"", b""])?;
        if id == 0 || id < tick.id {
            return Err(format!("invalid client tick {id}").into());
        }
        let s = Sample::new(pos, hp, client_xy(line)?);
        if id != tick.id {
            first = first.min(id);
            tick = Tick {
                id,
                first: Some(s),
                expected: index.remove(&id),
                ..Default::default()
            };
            if tick.expected.is_some() {
                r.compared += 1
            } else {
                if r.missing == 0 {
                    r.first_server_gap = id
                }
                r.missing += 1;
            }
        }
        tick.observe(s, &mut r);
        Ok(())
    })?;
    if r.compared == 0 {
        return Err("no overlapping samples".into());
    }
    let mut last = tick.id;
    r.missing_client = index.len().try_into()?;
    if let Some(&min) = index.keys().min() {
        r.first_client_gap = min;
        first = first.min(min);
        last = last.max(*index.keys().max().unwrap());
    }
    r.both = last - first + 1 - r.compared - r.missing - r.missing_client;
    Ok(r)
}

pub fn check(server: &str, client: &str, id: &str) -> Result<()> {
    let entity = number(id.as_bytes())?;
    if entity == 0 {
        return Err("invalid entity ID".into());
    }
    let open = |p: &str| File::open(p).map(BufReader::new);
    let r = compare(open(server)?, open(client)?, entity)?;
    let status = if r.hp != 0 || r.rng != 0 || r.position != 0 {
        "FAIL"
    } else if r.complete() {
        "PASS"
    } else {
        "INCOMPLETE"
    };
    println!("{r} status={status}");
    if !r.complete() {
        return Err("incomplete or divergent trace".into());
    }
    Ok(())
}

#[cfg(test)]
mod tests;

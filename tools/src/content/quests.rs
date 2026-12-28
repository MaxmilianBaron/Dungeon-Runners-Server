//! Resolve the quest graph from the same package used by the world compiler.
//! A definition, an offer and a completed quest are different observations.
use super::with_catalog;
use crate::Result;
use rusqlite::Connection;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet};
use std::fs::File;
use std::io::{BufWriter, Write};

type Properties = BTreeMap<String, String>;

#[derive(Default)]
struct Template {
    name: String,
    parent: String,
    description: Properties,
    objectives: BTreeMap<i64, Objective>,
}
#[derive(Clone, Default, Serialize)]
struct Objective {
    kind: String,
    properties: Properties,
}
#[derive(Serialize)]
struct Quest {
    path: String,
    chain: Vec<String>,
    label: String,
    level: [u32; 2],
    class: String,
    tokens: bool,
    obsolete: bool,
    repeatable: bool,
    prerequisites: Vec<String>,
    followup: String,
    npcs: Vec<String>,
    offers: Vec<String>,
    objectives: Vec<Objective>,
    issues: BTreeSet<String>,
}

fn read(db: &Connection) -> Result<BTreeMap<String, Template>> {
    let mut defs = BTreeMap::new();
    let mut stmt = db.prepare(
        "SELECT d.canonical_path,d.root_extends,n.node_ordinal,n.name,n.extends_path,p.name,p.value
         FROM authored_documents d JOIN gc_nodes n USING(entry_id)
         JOIN gc_properties p USING(node_id)
         WHERE (d.canonical_path LIKE 'quests.base.%' OR d.canonical_path LIKE 'world.%')
           AND (n.name='Description' COLLATE NOCASE OR n.extends_path LIKE '%Objective')
           AND n.parent_node_id IN (SELECT node_id FROM gc_nodes WHERE node_ordinal=0)
         ORDER BY d.entry_id,n.node_ordinal,p.property_ordinal",
    )?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let path: String = row.get(0)?;
        let key = path.to_ascii_lowercase();
        let entry = match defs.entry(key) {
            std::collections::btree_map::Entry::Occupied(e) => e.into_mut(),
            std::collections::btree_map::Entry::Vacant(e) => e.insert(Template {
                name: path,
                parent: row.get(1)?,
                ..Default::default()
            }),
        };
        let key = row.get::<_, String>(5)?.to_ascii_lowercase();
        let value: String = row.get(6)?;
        if row.get::<_, String>(3)?.eq_ignore_ascii_case("Description") {
            entry.description.insert(key, value);
        } else {
            let base: String = row.get(4)?;
            let kind = base.rsplit('.').next().unwrap_or("").to_ascii_lowercase();
            let kind = kind.strip_suffix("objective").unwrap_or(&kind);
            let obj = entry.objectives.entry(row.get(2)?).or_default();
            if obj.kind.is_empty() {
                obj.kind = kind.to_string();
            }
            obj.properties.insert(key, value);
        }
    }
    Ok(defs)
}
fn offers(db: &Connection) -> Result<BTreeMap<String, BTreeSet<String>>> {
    let mut refs = BTreeMap::<String, BTreeSet<String>>::new();
    let mut stmt = db.prepare(
        "SELECT d.canonical_path,p.value FROM gc_properties p JOIN gc_nodes n USING(node_id)
         JOIN authored_documents d USING(entry_id)
         WHERE p.name='Quest' COLLATE NOCASE AND n.extends_path='AvailableQuest' COLLATE NOCASE",
    )?;
    let mut rows = stmt.query([])?;
    while let Some(row) = rows.next()? {
        let path: String = row.get(0)?;
        refs.entry(row.get::<_, String>(1)?.to_ascii_lowercase())
            .or_default()
            .insert(path);
    }
    Ok(refs)
}
fn lineage<'a>(
    all: &'a BTreeMap<String, Template>,
    key: &str,
) -> Result<Option<Vec<&'a Template>>> {
    let mut seen = BTreeSet::new();
    let mut path = key.to_owned();
    let mut root = false;
    let mut chain = Vec::new();
    while let Some(template) = all.get(&path) {
        if !seen.insert(path.clone()) {
            return Err(format!("inheritance cycle at {path}").into());
        }
        chain.push(template);
        path = template.parent.to_ascii_lowercase();
        root |= path.contains("quests.base.quest");
    }
    Ok(root.then_some(chain))
}
fn concrete(chain: &[&Template], offers: Vec<String>) -> Result<Quest> {
    let leaf = chain[0];
    let mut desc = Properties::new();
    let mut objectives = Vec::new();
    for t in chain.iter().rev() {
        desc.extend(t.description.clone());
        objectives.extend(t.objectives.values().cloned());
    }
    let field = |key: &str| desc.get(key).cloned().unwrap_or_default();
    let int = |key: &str, fallback| -> Result<u32> {
        Ok(match desc.get(key) {
            Some(n) => n.parse()?,
            None => fallback,
        })
    };
    let numbered = |key: &str, count: usize| {
        (0..=count)
            .map(|i| {
                if i == 0 {
                    field(key)
                } else {
                    field(&format!("{key}{i}"))
                }
            })
            .filter(|s| !s.is_empty())
            .collect::<Vec<_>>()
    };
    let level = [int("minlevel", 1)?, int("maxlevel", 100)?];
    let mut issues = BTreeSet::new();
    if level[0] > level[1] || level[0] > 100 || level[1] < 1 {
        issues.insert("level-range".to_string());
    }
    for obj in &objectives {
        let keys = &obj.properties;
        let has_target = keys.iter().any(|(key, value)| {
            !value.is_empty()
                && match obj.kind.as_str() {
                    "item" => key == "itemtype",
                    "kill" => key.starts_with("monstertype"),
                    "goto" => key == "targetzonename" || key == "targetentityname",
                    "activate" => key.starts_with("entitytype") || key == "npc",
                    _ => false,
                }
        });
        if !has_target {
            issues.insert(format!("{}-target", obj.kind));
        }
    }
    Ok(Quest {
        path: leaf.name.clone(),
        chain: chain.iter().map(|t| t.parent.clone()).collect(),
        label: field("label"),
        level,
        class: field("requiredclass"),
        tokens: leaf.name.to_ascii_lowercase().contains(".quest.token."),
        obsolete: chain
            .iter()
            .any(|t| t.parent.eq_ignore_ascii_case("quests.base.QuestObsolete")),
        repeatable: field("repeatable").eq_ignore_ascii_case("true"),
        prerequisites: numbered("requiredquest", 2),
        followup: field("followupquest"),
        npcs: numbered("npc", 5),
        offers,
        objectives,
        issues,
    })
}
fn compile(db: &Connection) -> Result<Vec<Quest>> {
    let all = read(db)?;
    let mut sources = offers(db)?;
    let mut quests = Vec::new();
    for path in all
        .keys()
        .filter(|s| s.starts_with("world.") || s.starts_with("quests.base.helpernoobosaur."))
    {
        if let Some(chain) = lineage(&all, path)? {
            quests.push(concrete(
                &chain,
                sources
                    .remove(path)
                    .unwrap_or_default()
                    .into_iter()
                    .collect(),
            )?);
        }
    }
    if quests.is_empty() {
        return Err("empty quest graph".into());
    }
    let known = quests
        .iter()
        .map(|q| q.path.to_ascii_lowercase())
        .collect::<BTreeSet<_>>();
    for q in &mut quests {
        for name in q
            .prerequisites
            .iter()
            .chain(std::iter::once(&q.followup))
            .filter(|n| !n.is_empty())
        {
            if !known.contains(&name.to_ascii_lowercase()) {
                q.issues.insert(format!("reference:{name}"));
            }
        }
    }
    Ok(quests)
}
pub(crate) fn audit(report: Option<&str>) -> Result<()> {
    let quests = with_catalog(compile)?;
    let mut kinds = BTreeMap::new();
    for q in &quests {
        for o in &q.objectives {
            *kinds.entry(&o.kind).or_insert(0_u32) += 1;
        }
    }
    println!(
        "Quests {} token {} obsolete {} with offers {} with issues {} objectives {}",
        quests.len(),
        quests.iter().filter(|q| q.tokens).count(),
        quests.iter().filter(|q| q.obsolete).count(),
        quests.iter().filter(|q| !q.offers.is_empty()).count(),
        quests.iter().filter(|q| !q.issues.is_empty()).count(),
        serde_json::to_string(&kinds)?
    );
    if let Some(dest) = report {
        let mut writer = BufWriter::new(File::create_new(dest)?);
        serde_json::to_writer(&mut writer, &quests)?;
        writer.flush()?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn anonymous_vendor_inherits_objective_and_level_overrides() -> Result<()> {
        let db = Connection::open_in_memory()?;
        db.execute_batch("
        CREATE TABLE authored_documents(entry_id INTEGER PRIMARY KEY,canonical_path TEXT,root_extends TEXT);
        CREATE TABLE gc_nodes(node_id INTEGER PRIMARY KEY,entry_id INT,node_ordinal INT,parent_node_id INT,name TEXT,extends_path TEXT);
        CREATE TABLE gc_properties(node_id INT,property_ordinal INT,name TEXT,value TEXT);
        INSERT INTO authored_documents VALUES
          (1,'quests.base.token.armor','quests.base.Quest'),
          (2,'world.demo.quest.token.armor','QUESTS.BASE.TOKEN.ARMOR'),
          (3,'world.demo.npc.vendor','npc.Base');
        INSERT INTO gc_nodes VALUES
          (1,1,0,NULL,'armor',''),(2,1,1,1,'Description',''),(3,1,2,1,'*','quests.base.ItemObjective'),
          (4,2,0,NULL,'armor',''),(5,2,1,4,'Description',''),
          (6,3,0,NULL,'vendor',''),(7,3,1,6,'*','QuestGiver'),(8,3,2,7,'*','AvailableQuest');
        INSERT INTO gc_properties VALUES
          (2,1,'MinLevel','1'),(2,2,'Repeatable','TRUE'),(3,1,'ItemType','demo.coin'),
          (5,1,'MinLevel','15'),(5,2,'MaxLevel','30'),(8,1,'Quest','world.demo.quest.token.ARMOR');")?;
        let q = compile(&db)?;
        assert_eq!(q.len(), 1);
        assert!(q[0].tokens && q[0].repeatable && q[0].issues.is_empty());
        assert_eq!(q[0].level, [15, 30]);
        assert_eq!(q[0].offers, ["world.demo.npc.vendor"]);
        assert_eq!(q[0].objectives[0].properties["itemtype"], "demo.coin");
        Ok(())
    }

    #[test]
    fn rejects_inheritance_cycles_and_detects_invalid_bounds() -> Result<()> {
        let mut q = Template {
            name: "World.Demo".into(),
            parent: "WORLD.DEMO".into(),
            ..Default::default()
        };
        q.description.insert("minlevel".into(), "101".into());
        q.objectives.insert(
            2,
            Objective {
                kind: "kill".into(),
                ..Default::default()
            },
        );
        let issues = concrete(&[&q], vec![])?.issues;
        assert!(issues.contains("level-range") && issues.contains("kill-target"));
        let defs = BTreeMap::from([("world.demo".to_owned(), q)]);
        assert!(lineage(&defs, "world.demo").is_err());
        Ok(())
    }
}

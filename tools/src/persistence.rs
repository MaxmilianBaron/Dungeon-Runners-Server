//! Offline SQLite write comparison. No statements run on a live database.
//! For lists loaded by row id the first changed row and the tail must be rewritten
//! together. Keeping a later row and appending an earlier one would change order.
use crate::Result;

mod bench;
#[cfg(test)]
mod tests;

const ITEM: &str = "preset_scale_mod has_generated_item_state rolled_requires_membership generated_requires_membership soul_bound no_sell soul_bound_countdown generated_item_modifiers";

#[derive(Clone, Copy)]
struct Collection {
    table: &'static str,
    fields: &'static str,
    items: bool,
    ignore_duplicates: bool,
}

impl Collection {
    const fn new(table: &'static str, fields: &'static str) -> Self {
        Self {
            table,
            fields,
            items: false,
            ignore_duplicates: false,
        }
    }
    const fn item(mut self) -> Self {
        self.items = true;
        self
    }
    const fn unique_list(mut self) -> Self {
        self.ignore_duplicates = true;
        self
    }

    fn columns(self) -> Vec<&'static str> {
        self.fields
            .split_ascii_whitespace()
            .chain(ITEM.split_ascii_whitespace().filter(move |_| self.items))
            .collect()
    }
    fn plan(self) -> [String; 3] {
        let table = self.table;
        let columns = self.columns();
        let fields = columns.join(", ");
        let source = columns
            .iter()
            .enumerate()
            .map(|(i, name)| {
                let v = format!("json_extract(j.value, '$[{i}]')");
                if *name == "completed_at" {
                    format!("datetime({v}, 'unixepoch') AS {name}")
                } else {
                    format!("{v} AS {name}")
                }
            })
            .collect::<Vec<_>>()
            .join(", ");
        let view = fields.replace("completed_at", "unixepoch(completed_at)");
        let (filter, on_conflict) = match table {
            "character_quests" => ("character_id = @cid AND status = 'active'", " OR REPLACE"),
            _ if self.ignore_duplicates => ("character_id = @cid", " OR IGNORE"),
            _ => ("character_id = @cid", ""),
        };
        // Keep the prefix that the input and stored list have in common.
        let trim = format!(
            "DELETE FROM {table}
WHERE {filter} AND id >= (
  SELECT id FROM (
    SELECT id, previous, sum(length(previous)+1) OVER
      (ORDER BY id ROWS UNBOUNDED PRECEDING) AS position
    FROM (SELECT id, CAST(json_array({view}) AS BLOB) AS previous
          FROM {table} WHERE {filter})
  )
  WHERE previous IS NOT substr(CAST(@rows AS BLOB),position-length(previous)+1,length(previous))
  ORDER BY id LIMIT 1
)"
        );
        let append = format!(
            "INSERT{on_conflict} INTO {table} (character_id, {fields})
SELECT @cid, {source} FROM json_each(@rows) AS j
WHERE j.key >= (SELECT count(*) FROM {table} WHERE {filter})
ORDER BY j.key"
        );
        // Compare an ordered projection using the existing character index.
        // A non-canonical escape can only shorten the retained prefix. All
        // replacement values are extracted as typed columns from parameters.
        let matches = format!(
            "SELECT json_group_array(json_array({view})) = @rows
FROM (SELECT {fields} FROM {table} WHERE {filter} ORDER BY id)"
        );
        [matches, trim, append]
    }
}

const EQUIPMENT: Collection =
    Collection::new("character_equipment", "slot gc_class rarity stored_level").item();
const INVENTORY: Collection = Collection::new(
    "character_inventory",
    "gc_class slot_x slot_y count buy_price rarity stored_level container_id item_order",
)
.item();
const SKILLS: Collection = Collection::new("character_skills", "skill_gc_class level hotbar_slot");
const COMPLETED: Collection =
    Collection::new("completed_quests", "quest_id completed_at").unique_list();
const CHECKPOINTS: Collection =
    Collection::new("character_checkpoints", "checkpoint_id").unique_list();
const ACTIVE: Collection =
    Collection::new("character_quests", "quest_id quest_giver_id accepted_at");
const OBJECTIVES: Collection = Collection::new(
    "quest_objectives",
    "quest_id objective_name type target label required current",
);
const COLLECTIONS: [Collection; 7] = [
    EQUIPMENT,
    INVENTORY,
    SKILLS,
    ACTIVE,
    OBJECTIVES,
    COMPLETED,
    CHECKPOINTS,
];

pub fn benchmark() -> Result<()> {
    bench::run()
}

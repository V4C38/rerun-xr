//! Owning primitive populations, distinct from wire records and triangles.
//! A source archetype may split into INST and MESH; its count is repeated on
//! each part and must be maximized, while different archetypes add populations.
use anyhow::{Context as _, Result, ensure};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
type Counts = BTreeMap<String, [u64; 2]>;
fn pair(value: &Value) -> Result<[u64; 2]> {
    let values = value
        .as_array()
        .context("Primitive counts must be a pair")?;
    ensure!(values.len() == 2, "Primitive counts must be a pair");
    let source = values[0]
        .as_u64()
        .context("Invalid primitive source count")?;
    let delivered = values[1]
        .as_u64()
        .context("Invalid primitive delivered count")?;
    ensure!(
        delivered <= source,
        "Primitive delivered count exceeds source"
    );
    Ok([source, delivered])
}
fn total(owners: &Counts) -> Result<[u64; 2]> {
    let mut result = [0u64; 2];
    for counts in owners.values() {
        for i in 0..2 {
            result[i] = result[i]
                .checked_add(counts[i])
                .context("Primitive population count overflow")?;
        }
    }
    Ok(result)
}
fn read(params: &Value) -> Result<Counts> {
    let Some(counts) = params.get("primitive_counts") else {
        return Ok(Counts::new());
    };
    let counts = pair(counts)?;
    if let Some(owners) = params.get("primitive_counts_by_archetype") {
        let mut output = Counts::new();
        for (owner, value) in owners
            .as_object()
            .context("Invalid primitive population owners")?
        {
            ensure!(!owner.is_empty(), "Empty primitive population owner");
            output.insert(owner.clone(), pair(value)?);
        }
        ensure!(
            total(&output)? == counts,
            "Primitive population owner totals disagree"
        );
        return Ok(output);
    }
    let names = params["archetypes"]
        .as_array()
        .context("Primitive population lacks source archetype")?
        .iter()
        .map(|v| v.as_str().context("Invalid primitive source archetype"))
        .collect::<Result<BTreeSet<_>>>()?;
    ensure!(
        !names.is_empty(),
        "Primitive population lacks source archetype"
    );
    // New source parts carry one owner. A legacy grouped archetype list remains
    // one explicitly named population rather than guessing how it was divided.
    let owner = names.into_iter().collect::<Vec<_>>().join(" + ");
    Ok(BTreeMap::from([(owner, counts)]))
}
pub fn merge(target: &mut Value, source: &Value) -> Result<()> {
    let mut owners = read(target)?;
    let incoming = read(source)?;
    if owners.is_empty() && incoming.is_empty() {
        return Ok(());
    }
    for (owner, counts) in incoming {
        owners
            .entry(owner)
            .and_modify(|previous| {
                for i in 0..2 {
                    previous[i] = previous[i].max(counts[i]);
                }
            })
            .or_insert(counts);
    }
    let counts = total(&owners)?;
    target["primitive_counts"] = json!(counts);
    target["primitive_counts_by_archetype"] = json!(owners);
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    fn population(owner: &str, source: u64, delivered: u64) -> Value {
        json!({"archetypes":[owner],"primitive_counts":[source,delivered]})
    }
    #[test]
    fn distinct_archetypes_sum_while_same_population_split_parts_do_not_double_count() -> Result<()>
    {
        let mut target = population("Boxes3D", 10, 8);
        merge(&mut target, &population("Ellipsoids3D", 7, 5))?;
        assert_eq!(target["primitive_counts"], json!([17, 13]));
        merge(&mut target, &population("Boxes3D", 10, 8))?;
        assert_eq!(target["primitive_counts"], json!([17, 13]));
        merge(&mut target, &population("Capsules3D", 3, 2))?;
        merge(&mut target, &population("Capsules3D", 3, 2))?;
        assert_eq!(target["primitive_counts"], json!([20, 15]));
        assert_eq!(
            target["primitive_counts_by_archetype"]["Boxes3D"],
            json!([10, 8])
        );
        Ok(())
    }
    #[test]
    fn real_coalescer_preserves_population_owners_across_inst_and_mesh_parts() -> Result<()> {
        let part = |kind: &str, id: u64, owner: &str, source: u64, delivered: u64| json!({"entity_idx":3,"view_id":0,"kind":kind,"blob_ids":[id],"params":{"archetypes":[owner],"primitive_counts":[source,delivered]}});
        let result = crate::assembly::coalesce_entities(
            vec![
                part("instances", 1, "Boxes3D", 10, 8),
                part("instances", 2, "Ellipsoids3D", 7, 5),
                part("instances", 3, "Capsules3D", 3, 2),
                part("mesh", 4, "Capsules3D", 3, 2),
                part("mesh", 5, "Boxes3D", 10, 8),
            ],
            true,
        )?;
        assert_eq!(result.len(), 1);
        assert_eq!(result[0]["kind"], "mesh");
        assert_eq!(result[0]["params"]["primitive_counts"], json!([13, 10]));
        let instances = &result[0]["attachments"][0];
        assert_eq!(instances["kind"], "instances");
        assert_eq!(instances["params"]["primitive_counts"], json!([20, 15]));
        assert_eq!(
            instances["params"]["primitive_counts_by_archetype"]
                .as_object()
                .unwrap()
                .len(),
            3
        );
        Ok(())
    }
    #[test]
    fn malformed_and_overflow_counts_do_not_publish_partial_aggregates() -> Result<()> {
        let mut target = population("Boxes3D", u64::MAX, 1);
        let original = target.clone();
        assert!(merge(&mut target, &population("Capsules3D", 1, 1)).is_err());
        assert_eq!(target, original);
        for value in [json!([1]), json!([-1, 0]), json!([1, 2]), json!([1.5, 1])] {
            let bad = json!({"archetypes":["Capsules3D"],"primitive_counts":value});
            assert!(merge(&mut target, &bad).is_err());
            assert_eq!(target, original);
        }
        let mut empty = json!({});
        merge(&mut empty, &json!({}))?;
        assert_eq!(empty, json!({}));
        Ok(())
    }
}

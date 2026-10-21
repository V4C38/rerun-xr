//! Negotiated bounded transfer of large view/source catalogs. Runtime panel admission is
//! independent: retaining all view metadata never creates a renderer for every catalog row.
use anyhow::{Context, Result, ensure};
use serde_json::{Value, json};
const FRAME: usize = 4 * 1024 * 1024;
const TOTAL: usize = 16 * 1024 * 1024;
const ROWS: usize = 65536;
pub fn encode(value: Value, enabled: bool) -> Result<Vec<Value>> {
    encode_with_limit(value, enabled, FRAME)
}
fn encode_with_limit(mut value: Value, enabled: bool, frame_limit: usize) -> Result<Vec<Value>> {
    let bytes = serde_json::to_vec(&value)?;
    if bytes.len() < frame_limit {
        return Ok(vec![value]);
    }
    let target = value["type"].as_str().unwrap_or("");
    let field = match target {
        "blueprint" => "views",
        "recording" => "entities",
        _ => anyhow::bail!(
            "Outbound control exceeds4MiB; message is not a pageable source/view catalog"
        ),
    };
    ensure!(
        enabled,
        "Large source/view metadata requires negotiated metadata_chunks"
    );
    ensure!(
        bytes.len() <= TOTAL,
        "Source/view metadata exceeds16MiBadmission; reduce recording inventory"
    );
    let hash = format!("{:016x}", super::blob_id(*b"META", &bytes));
    let id = &hash[..16];
    let target = target.to_owned();
    drop(bytes);
    let rows = value
        .as_object_mut()
        .context("Invalid metadata object")?
        .remove(field)
        .context("Missing catalog rows")?;
    let rows = rows.as_array().context("Invalid catalog rows")?;
    ensure!(rows.len() <= ROWS, "Source/view metadata exceeds65536rows");
    let mut header = value;
    header["type"] = json!(target);
    let first = json!({"type":"metadata_begin","transfer_id":id,"target":target,"field":field,"count":rows.len(),"header":header});
    ensure!(
        serde_json::to_vec(&first)?.len() < frame_limit,
        "Catalog header exceeds control frame admission"
    );
    let mut frames = vec![first];
    let mut page = Vec::new();
    let mut page_bytes = 256usize;
    let mut offset = 0usize;
    for row in rows {
        let size = serde_json::to_vec(row)?.len() + 1;
        ensure!(
            size + 256 < frame_limit,
            "One catalog row exceeds control frame admission"
        );
        if !page.is_empty() && (page.len() >= 512 || page_bytes + size >= frame_limit) {
            let count = page.len();
            frames
                .push(json!({"type":"metadata_rows","transfer_id":id,"offset":offset,"rows":page}));
            offset += count;
            page = Vec::new();
            page_bytes = 256;
        }
        page_bytes += size;
        page.push(row.clone());
    }
    if !page.is_empty() {
        frames.push(json!({"type":"metadata_rows","transfer_id":id,"offset":offset,"rows":page}));
    }
    frames.push(json!({"type":"metadata_end","transfer_id":id}));
    ensure!(
        frames
            .iter()
            .all(|frame| serde_json::to_vec(frame).is_ok_and(|bytes| bytes.len() < frame_limit)),
        "Catalog page exceeds final control frame admission"
    );
    Ok(frames)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn large_catalog_splits_before_delivery_preserving_all_original_rows() -> Result<()> {
        let views=(0..1000).map(|id|json!({"view_id":id,"class":"TextDocument","name":format!("source/{id}/{}","x".repeat(80)),"space_origin":"/","visible":id<32})).collect::<Vec<_>>();
        let value = json!({"type":"blueprint","source":"auto","views":views,"containers":[]});
        let frames = encode_with_limit(value.clone(), true, 4096)?;
        assert!(frames.len() > 3);
        assert_eq!(frames[0]["count"], 1000);
        let mut rebuilt = frames[0]["header"].clone();
        let mut rows = Vec::new();
        for frame in &frames[1..frames.len() - 1] {
            assert_eq!(frame["offset"], rows.len());
            rows.extend(frame["rows"].as_array().unwrap().iter().cloned());
        }
        rebuilt["views"] = json!(rows);
        assert_eq!(rebuilt, value);
        assert!(encode_with_limit(value, false, 4096).is_err());
        Ok(())
    }
}

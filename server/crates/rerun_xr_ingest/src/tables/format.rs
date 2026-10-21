//! Zero-copy Arrow row slices are formatted into bounded UTF-8 previews. Bulk
//! dataframe batching always admits its first wide row, so we do not use it.
use anyhow::Result;
use re_chunk::external::arrow::{
    array::{Array, ArrayRef, FixedSizeListArray, LargeListArray, ListArray},
    util::display::{ArrayFormatter, FormatOptions},
};
use serde::{Deserialize, Serialize};
use std::fmt::Write as _;
const MAX_TEXT: usize = 512;
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Cell {
    pub text: String,
    pub null: bool,
    pub instances: u64,
    pub truncated: bool,
    pub derived_clear: bool,
    pub source_time: Option<i64>,
    pub source_row_id: Option<String>,
}
struct Limited {
    text: String,
    truncated: bool,
}
impl std::fmt::Write for Limited {
    fn write_str(&mut self, value: &str) -> std::fmt::Result {
        let remaining = MAX_TEXT.saturating_sub(self.text.len());
        if value.len() <= remaining {
            self.text.push_str(value);
            return Ok(());
        }
        let mut end = remaining.min(value.len());
        while !value.is_char_boundary(end) {
            end -= 1;
        }
        self.text.push_str(&value[..end]);
        self.truncated = true;
        Err(std::fmt::Error)
    }
}
pub(super) fn cell(array: &ArrayRef) -> Result<Cell> {
    let null = array.is_empty() || array.is_null(0);
    let instances = if null {
        0
    } else if let Some(a) = array.as_any().downcast_ref::<ListArray>() {
        a.value_length(0) as u64
    } else if let Some(a) = array.as_any().downcast_ref::<LargeListArray>() {
        a.value_length(0) as u64
    } else if let Some(a) = array.as_any().downcast_ref::<FixedSizeListArray>() {
        a.value_length() as u64
    } else {
        1
    };
    let mut out = Limited {
        text: String::new(),
        truncated: false,
    };
    if !null {
        let options = FormatOptions::new();
        match ArrayFormatter::try_new(array.as_ref(), &options) {
            Ok(formatter) => {
                if let Err(error) = formatter.value(0).write(&mut out)
                    && !out.truncated
                {
                    out.text.clear();
                    let _ = write!(out, "Display error: {error}");
                }
            }
            Err(error) => {
                let _ = write!(out, "Display error: {error}");
            }
        }
    }
    Ok(Cell {
        text: out.text,
        null,
        instances,
        truncated: out.truncated,
        derived_clear: false,
        source_time: None,
        source_row_id: None,
    })
}
#[cfg(test)]
mod tests {
    use super::*;
    use re_chunk::external::arrow::array::{Int64Array, LargeStringArray, StringArray};
    #[test]
    fn exact_i64_null_utf8_and_large_strings_have_bounded_previews() -> Result<()> {
        let exact: ArrayRef =
            std::sync::Arc::new(Int64Array::from(vec![Some(1_700_000_000_000_000_001)]));
        assert_eq!(cell(&exact)?.text, "1700000000000000001");
        let absent: ArrayRef = std::sync::Arc::new(Int64Array::from(vec![None]));
        assert!(cell(&absent)?.null);
        let text = "🦾机器人".repeat(100_000);
        let array: ArrayRef = std::sync::Arc::new(LargeStringArray::from(vec![text.as_str()]));
        let value = cell(&array)?;
        assert!(
            value.truncated
                && value.text.len() <= 512
                && value.text.is_char_boundary(value.text.len())
        );
        let empty: ArrayRef = std::sync::Arc::new(StringArray::from(vec![Some("")]));
        let value = cell(&empty)?;
        assert!(!value.null && !value.truncated);
        Ok(())
    }
}

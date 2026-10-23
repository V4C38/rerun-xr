//! Pin log-filter lowercase semantics to the preparer's Unicode implementation.
//! The player consumes sparse data instead of depending on its platform ICU version.
use anyhow::{Result, ensure};
use serde::{Deserialize, Serialize};

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TextCaseTable {
    pub schema: u32,
    pub unicode_version: [u8; 3],
    pub lowercase: Vec<(u32, String)>,
    pub uppercase: Vec<(u32, String)>,
    /// Inclusive scalar ranges:1=cased,2=case-ignorable; omitted scalars break context.
    pub context: Vec<(u32, u32, u8)>,
}
impl TextCaseTable {
    pub fn validate(&self) -> Result<()> {
        ensure!(
            self.schema == 1
                && self.lowercase.len() <= 8192
                && self.uppercase.len() <= 8192
                && self.context.len() <= 8192,
            "Invalid text case table admission"
        );
        for mappings in [&self.lowercase, &self.uppercase] {
            let mut previous = None;
            for (scalar, text) in mappings {
                ensure!(
                    char::from_u32(*scalar).is_some()
                        && previous.is_none_or(|value| value < *scalar)
                        && !text.is_empty()
                        && text.len() <= 12,
                    "Invalid Unicode case mapping"
                );
                previous = Some(*scalar);
            }
        }
        let mut previous = None;
        for (first, last, kind) in &self.context {
            ensure!(
                char::from_u32(*first).is_some()
                    && char::from_u32(*last).is_some()
                    && first <= last
                    && !(first <= &0xdfff && last >= &0xd800)
                    && previous.is_none_or(|value| value < *first)
                    && matches!(kind, 1 | 2),
                "Invalid Unicode case context"
            );
            previous = Some(*last);
        }
        Ok(())
    }
    pub fn build() -> Self {
        let version = char::UNICODE_VERSION;
        let mut table = Self {
            schema: 1,
            unicode_version: [version.0, version.1, version.2],
            lowercase: vec![],
            uppercase: vec![],
            context: vec![],
        };
        let mut probe = String::with_capacity(12);
        for value in 0..=0x10ffff {
            let Some(character) = char::from_u32(value) else {
                continue;
            };
            let lowered: String = character.to_lowercase().collect();
            if lowered != character.to_string() {
                table.lowercase.push((value, lowered));
            }
            let uppered: String = character.to_uppercase().collect();
            if uppered != character.to_string() {
                table.uppercase.push((value, uppered));
            }
            // Derive context from the same string operation used by native log filters.
            // This also includes Unicode Other_Cased/Case_Ignorable characters with no case mapping.
            probe.clear();
            probe.push_str("AΣ");
            probe.push(character);
            probe.push('.');
            let kind = if probe.to_lowercase().chars().nth(1) == Some('σ') {
                1
            } else {
                probe.pop();
                probe.push('A');
                if probe.to_lowercase().chars().nth(1) == Some('σ') {
                    2
                } else {
                    0
                }
            };
            if kind != 0 {
                if let Some(last) = table.context.last_mut()
                    && last.1 + 1 == value
                    && last.2 == kind
                {
                    last.1 = value;
                } else {
                    table.context.push((value, value, kind));
                }
            }
        }
        table
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn lower(table: &TextCaseTable, text: &str) -> String {
        let chars: Vec<_> = text.chars().collect();
        let kind = |c: char| {
            table
                .context
                .iter()
                .find(|&&(first, last, _)| first <= c as u32 && c as u32 <= last)
                .map_or(0, |row| row.2)
        };
        let mut result = String::new();
        let mut previous = false;
        for (i, &character) in chars.iter().enumerate() {
            if character == 'Σ'
                && previous
                && chars[i + 1..]
                    .iter()
                    .find(|&&c| kind(c) != 2)
                    .is_none_or(|&c| kind(c) != 1)
            {
                result.push('ς');
            } else if let Ok(index) = table
                .lowercase
                .binary_search_by_key(&(character as u32), |row| row.0)
            {
                result.push_str(&table.lowercase[index].1);
            } else {
                result.push(character);
            }
            match kind(character) {
                1 => previous = true,
                2 => {}
                _ => previous = false,
            }
        }
        result
    }
    #[test]
    fn portable_context_table_matches_native_lowercase_across_unicode() -> anyhow::Result<()> {
        let table = TextCaseTable::build();
        let mut cases: Vec<String> = [
            "AΣ",
            "Σ",
            "AΣA",
            "AΣ'",
            "AΣ'A",
            "AΣ\u{301}A",
            "İΣ Σς 中文 😀 SEARCHME",
            "ΟΣ ΟΣΑ ΟΣ'Α",
            "AΣ\u{345}",
            "\u{345}Σ",
            "\u{1d400}Σ",
            "AΣ\u{1f3fb}A",
            "Straße ẞ ﬀ",
        ]
        .into_iter()
        .map(str::to_owned)
        .collect();
        let mut seed = 17u64;
        for _ in 0..2000 {
            let mut text = "AΣ".to_owned();
            for _ in 0..8 {
                seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1);
                if let Some(c) = char::from_u32((seed >> 32) as u32 % 0x110000) {
                    text.push(c);
                }
            }
            text.push('Σ');
            cases.push(text);
        }
        for text in &cases {
            assert_eq!(lower(&table, text), text.to_lowercase(), "{text:?}");
        }
        table.validate()?;
        let bytes = serde_json::to_vec(&table)?;
        assert!(bytes.len() < 128 * 1024);
        if let Some(path) = std::env::var_os("RERUN_XR_TEXT_CASE_FIXTURE") {
            std::fs::write(
                path,
                serde_json::to_vec(
                    &serde_json::json!({"table":table,"cases":cases.iter().map(|text|serde_json::json!({"source":text,"lowercase":text.to_lowercase(),"uppercase":text.to_uppercase()})).collect::<Vec<_>>()}),
                )?,
            )?;
        }
        Ok(())
    }
}

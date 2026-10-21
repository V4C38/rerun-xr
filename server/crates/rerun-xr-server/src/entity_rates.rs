//! User intent is separate from class/adaptive caps. Reducing a class does not
//! erase an entity override, and raising it never delivers above either cap.
use anyhow::{Result, ensure};
use std::collections::BTreeMap;
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(crate) struct EntityRates {
    desired: BTreeMap<(String, String), u32>,
}
impl EntityRates {
    pub fn set(&mut self, path: &str, class: &str, hz: Option<u32>) -> Result<()> {
        ensure!(
            path.starts_with('/') && path.len() <= 4096,
            "Entity rate path must be absolute and bounded"
        );
        ensure!(
            [
                "points",
                "depth",
                "images",
                "meshes",
                "transforms",
                "video_transcoded",
                "splats",
                "volumes",
                "graphs",
                "geo"
            ]
            .contains(&class),
            "Unknown entity rate class"
        );
        let key = (path.to_owned(), class.to_owned());
        ensure!(
            hz.is_none() || self.desired.contains_key(&key) || self.desired.len() < 4096,
            "Entity override table exceeds4096 entries"
        );
        if let Some(hz) = hz {
            ensure!((1..=30).contains(&hz), "Entity rate must be1..30Hz");
            self.desired.insert(key, hz);
        } else {
            self.desired.remove(&key);
        }
        Ok(())
    }
    pub fn desired(&self, path: &str, class: &str) -> Option<u32> {
        self.desired
            .get(&(path.to_owned(), class.to_owned()))
            .copied()
    }
    pub fn effective(&self, path: &str, class: &str, class_cap: u32) -> u32 {
        self.desired(path, class)
            .unwrap_or(class_cap)
            .min(class_cap)
            .max(1)
    }
    pub fn all(&self) -> &BTreeMap<(String, String), u32> {
        &self.desired
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn adaptive_class_changes_preserve_manual_entity_intent() {
        let mut state = EntityRates::default();
        state.set("/points", "points", Some(17)).unwrap();
        assert_eq!(state.effective("/points", "points", 30), 17);
        assert_eq!(state.effective("/points", "points", 3), 3);
        assert_eq!(state.effective("/points", "points", 30), 17);
        state.set("/points", "points", None).unwrap();
        assert_eq!(state.effective("/points", "points", 30), 30);
    }
    #[test]
    fn rejected_override_keeps_previous_valid_state() {
        let mut state = EntityRates::default();
        state.set("/points", "points", Some(5)).unwrap();
        let valid = state.clone();
        assert!(state.set("/points", "points", Some(0)).is_err());
        assert_eq!(state, valid);
        assert!(state.set("points", "points", Some(10)).is_err());
        assert_eq!(state, valid);
        assert!(state.set("/points", "points", Some(31)).is_err());
        assert_eq!(state, valid);
    }
}

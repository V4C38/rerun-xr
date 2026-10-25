use super::{adaptation::Report, policy::Limit, pose::Poses, transport::Admission};
use anyhow::{Context, Result, ensure};
use serde_json::Value;
use std::{collections::BTreeMap, fmt, sync::Arc};
#[derive(Clone)]
pub struct State<A = ()> {
    pub working: Option<Arc<super::WorkingArena>>,
    pub request_id: Option<u64>,
    pub account: Option<A>,
    pub native_costs: BTreeMap<u32, u64>,
    pub native_windows: BTreeMap<String, NativeWindow>,
    pub negotiated: bool,
    pub limit: Option<Limit>,
    pub poses: Poses,
    pub desired_rates: BTreeMap<String, u32>,
    pub report: Option<Report>,
    pub admission: Option<Admission>,
    pub reductions: u32,
    pub paged_sampling: bool,
}
#[derive(Clone)]
pub struct NativeWindow {
    pub requested_pts: i64,
    pub from_pts: i64,
    pub until_pts: i64,
    pub bytes_per_second: u64,
    pub observed_at: std::time::Instant,
    pub sample_count: usize,
}
#[derive(Debug)]
pub struct AdmissionError(pub &'static str);
impl fmt::Display for AdmissionError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.0)
    }
}
impl std::error::Error for AdmissionError {}
pub fn sufficient(condition: bool, message: &'static str) -> Result<()> {
    if condition {
        Ok(())
    } else {
        Err(AdmissionError(message).into())
    }
}
impl<A: Clone> State<A> {
    /// Called on the candidate after ordinary rate validation, never on the committed client.
    pub fn budget(
        &mut self,
        budgets: Option<&Value>,
        rates: Option<&Value>,
        current: &BTreeMap<String, u32>,
    ) -> Result<()> {
        if let Some(cap) = budgets.and_then(|v| v.get("max_bitrate_mbps")) {
            ensure!(self.negotiated, "Network budget was not negotiated");
            self.limit = if cap.is_null() {
                None
            } else {
                Some(
                    Limit::mbps(
                        cap.as_f64()
                            .context("max_bitrate_mbps must be numeric or null")?,
                    )
                    .map_err(anyhow::Error::msg)?,
                )
            };
            self.report = None;
            self.reductions = 0;
        }
        if !self.negotiated {
            return Ok(());
        }
        if self.desired_rates.is_empty() {
            self.desired_rates = current.clone();
            if budgets.and_then(|v| v.get("max_bitrate_mbps")).is_none() {
                self.limit =
                    Some(Limit::mbps(super::policy::DEFAULT_MBPS).map_err(anyhow::Error::msg)?);
            }
        }
        if let Some(rates) = rates.and_then(Value::as_object) {
            for (name, value) in rates {
                if current.contains_key(name) {
                    self.desired_rates.insert(
                        name.clone(),
                        value
                            .as_u64()
                            .context("Class rate must be integral")?
                            .try_into()?,
                    );
                }
            }
        }
        Ok(())
    }
    pub fn reduce(rates: &mut BTreeMap<String, u32>, minimum: f64) -> bool {
        let floor = minimum.ceil().max(1.) as u32;
        let mut changed = false;
        for value in rates.values_mut() {
            let next = (*value / 2).max(floor).min(*value);
            changed |= next < *value;
            *value = next;
        }
        changed
    }
}
impl<A> Default for State<A> {
    fn default() -> Self {
        Self {
            working: None,
            request_id: None,
            account: None,
            native_costs: BTreeMap::new(),
            native_windows: BTreeMap::new(),
            negotiated: false,
            limit: None,
            poses: Poses::default(),
            desired_rates: BTreeMap::new(),
            report: None,
            admission: None,
            reductions: 0,
            paged_sampling: false,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn normal_negotiated_default_is_120_and_legacy_stays_unchanged() {
        let caps = BTreeMap::from([("points".into(), 10)]);
        let mut legacy: State = State::default();
        legacy.budget(None, None, &caps).unwrap();
        assert!(legacy.limit.is_none());
        let mut normal: State = State {
            negotiated: true,
            ..State::default()
        };
        normal.budget(None, None, &caps).unwrap();
        assert_eq!(normal.limit, Some(Limit(15_000_000)));
    }
    #[test]
    fn negotiated_null_cap_rollback_and_minimum_rates() {
        let mut s: State = State::default();
        let caps = BTreeMap::from([("points".into(), 10), ("meshes".into(), 2)]);
        assert!(
            s.budget(Some(&json!({"max_bitrate_mbps":8})), None, &caps)
                .is_err()
        );
        assert!(s.limit.is_none());
        s.negotiated = true;
        s.budget(Some(&json!({"max_bitrate_mbps":8})), None, &caps)
            .unwrap();
        assert_eq!(s.limit, Some(Limit(1_000_000)));
        let mut candidate = s.clone();
        assert!(
            candidate
                .budget(Some(&json!({"max_bitrate_mbps":0})), None, &caps)
                .is_err()
        );
        assert_eq!(s.limit, Some(Limit(1_000_000)));
        let mut effective = caps.clone();
        assert!(State::<()>::reduce(&mut effective, 1.));
        assert_eq!(effective["meshes"], 1);
        while State::<()>::reduce(&mut effective, 1.) {}
        assert_eq!(effective["points"], 1);
        assert_eq!(s.desired_rates, caps);
        s.budget(Some(&json!({"max_bitrate_mbps":null})), None, &effective)
            .unwrap();
        assert!(s.limit.is_none());
        assert_eq!(s.desired_rates, caps);
    }
}

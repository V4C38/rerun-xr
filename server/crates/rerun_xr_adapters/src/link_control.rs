//! Per-socket link controls use authoritative session cursors, never client-supplied source coordinates.
use crate::{
    links::{Authority, ClockIntent, Cursor, Playback, PlaybackMode, Update},
    sync::{Broker, Member},
};
use anyhow::{Result, ensure};
use serde::Deserialize;
use serde_json::{Value, json};
#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "snake_case", deny_unknown_fields)]
enum Request {
    Join {
        request_id: u64,
        group: String,
        authority: Mode,
        desktop: bool,
    },
    Leave {
        request_id: u64,
    },
}
#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum Mode {
    Clients,
    Desktop,
}
pub struct Controller {
    pub member: Member,
    source: Option<(String, String)>,
    request: u64,
}
impl Controller {
    pub fn new(broker: &Broker) -> Result<Self> {
        Ok(Self {
            member: broker.register()?,
            source: None,
            request: 0,
        })
    }
    pub fn source_changed(&mut self) {
        self.member.leave();
        self.source = None;
    }
    pub fn request(
        &mut self,
        frame: Value,
        cursor: Cursor,
        play: bool,
        desktop_available: bool,
    ) -> Result<Value> {
        self.request_clock(frame, cursor, Playback::from_play(play), desktop_available)
    }
    pub fn request_clock(
        &mut self,
        frame: Value,
        cursor: Cursor,
        playback: Playback,
        desktop_available: bool,
    ) -> Result<Value> {
        self.request_intent(
            frame,
            ClockIntent {
                cursor,
                playback,
                anchor: std::time::Instant::now(),
            },
            desktop_available,
        )
    }
    pub fn request_intent(
        &mut self,
        frame: Value,
        intent: ClockIntent,
        desktop_available: bool,
    ) -> Result<Value> {
        let cursor = &intent.cursor;
        ensure!(
            frame.get("type").and_then(Value::as_str) == Some("link_request"),
            "Invalid link control type"
        );
        let id = frame
            .get("request_id")
            .and_then(Value::as_u64)
            .ok_or_else(|| anyhow::anyhow!("Invalid link request ID"))?;
        ensure!(id > self.request, "Stale link request");
        self.request = id;
        let Value::Object(mut frame) = frame else {
            anyhow::bail!("Invalid link object")
        };
        ensure!(frame.len() <= 7, "Too many link fields");
        frame.remove("type");
        match serde_json::from_value::<Request>(Value::Object(frame))? {
            Request::Join {
                request_id,
                group,
                authority,
                desktop,
            } => {
                ensure!(!desktop || desktop_available, "Desktop viewer unavailable");
                let mode = match authority {
                    Mode::Clients => Authority::Clients,
                    Mode::Desktop => Authority::Desktop,
                };
                let source = (cursor.store_id.clone(), cursor.timeline.clone());
                let update = self.member.join_intent(group, intent, mode, desktop)?;
                self.source = Some(source);
                Ok(
                    json!({"type":"link_result","request_id":request_id,"ok":true,"linked":true,"update":encode(&update)}),
                )
            }
            Request::Leave { request_id } => {
                self.source_changed();
                Ok(json!({"type":"link_result","request_id":request_id,"ok":true,"linked":false}))
            }
        }
    }
    /// Called only for explicit local intent. Imported group updates must never feed back here.
    pub fn publish(&mut self, cursor: Cursor, play: bool) -> Result<Option<Update>> {
        self.publish_clock(cursor, Playback::from_play(play))
    }
    pub fn publish_clock(&mut self, cursor: Cursor, playback: Playback) -> Result<Option<Update>> {
        let anchor = self
            .member
            .updates
            .borrow()
            .as_ref()
            .map_or_else(std::time::Instant::now, |u| u.anchor);
        self.publish_intent(ClockIntent {
            cursor,
            playback,
            anchor,
        })
    }
    pub fn publish_intent(&mut self, intent: ClockIntent) -> Result<Option<Update>> {
        let cursor = &intent.cursor;
        let Some((store, timeline)) = &self.source else {
            return Ok(None);
        };
        if store != &cursor.store_id || timeline != &cursor.timeline {
            self.source_changed();
            return Ok(None);
        }
        self.member.publish_intent(intent)
    }
}
pub fn encode(update: &Update) -> Value {
    let playback = update.playback.map(|p| json!({
        "mode": match p.mode { PlaybackMode::Paused => "paused", PlaybackMode::Playing => "playing", PlaybackMode::FollowLive => "follow_live" },
        "speed": p.speed.rate(),
    }));
    json!({"group":update.group,"revision":update.revision,"store_id":update.cursor.store_id,"timeline":update.cursor.timeline,"time":update.cursor.time,"playback":playback})
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::links::PlaybackSpeed;
    fn cursor(time: i64) -> Cursor {
        Cursor {
            store_id: "Recording:original:uuid".into(),
            timeline: "log_time".into(),
            time,
        }
    }
    fn join(id: u64) -> Value {
        json!({"type":"link_request","action":"join","request_id":id,"group":"shared","authority":"clients","desktop":false})
    }
    #[test]
    fn all_numeric_rates_round_trip_through_link_types_and_encoding() -> Result<()> {
        for rate in [0.5, 1., 2., 3., 5., 10.] {
            let broker = Broker::default();
            let mut owner = Controller::new(&broker)?;
            let speed = PlaybackSpeed::from_rate(rate)?;
            assert_eq!(speed.rate(), rate);
            let ack = owner.request_clock(
                join(1),
                cursor(9007199254740993),
                Playback {
                    mode: PlaybackMode::Playing,
                    speed,
                },
                false,
            )?;
            assert_eq!(ack["update"]["playback"]["speed"], rate);
        }
        for rate in [f64::NAN, f64::INFINITY, -1., 0., 0.75, 4., 16.] {
            assert!(PlaybackSpeed::from_rate(rate).is_err());
        }
        Ok(())
    }
    #[test]
    fn encoded_clock_is_exact_and_source_change_revokes_mode_updates() {
        let broker = Broker::default();
        let mut owner = Controller::new(&broker).unwrap();
        let playback = Playback {
            mode: PlaybackMode::FollowLive,
            speed: PlaybackSpeed::Half,
        };
        let ack = owner
            .request_clock(join(1), cursor(9007199254740993), playback, false)
            .unwrap();
        assert_eq!(
            ack["update"]["playback"],
            json!({"mode":"follow_live","speed":0.5})
        );
        assert_eq!(ack["update"]["time"].as_i64(), Some(9007199254740993));
        owner.source_changed();
        assert!(
            owner
                .publish_clock(cursor(9007199254740993), playback)
                .unwrap()
                .is_none()
        );
    }
    #[test]
    fn exact_context_strict_controls_and_transactional_source_reset() {
        let broker = Broker::default();
        let mut owner = Controller::new(&broker).unwrap();
        let mut peer = Controller::new(&broker).unwrap();
        let start = 9_007_199_254_740_993;
        let ack = owner
            .request(join(start as u64), cursor(start), false, false)
            .unwrap();
        assert_eq!(ack["update"]["time"].as_i64(), Some(start));
        peer.request(join(1), cursor(start), false, false).unwrap();
        peer.member.updates.borrow_and_update();
        let mut forged = join(start as u64 + 1);
        forged["store_id"] = json!("replacement");
        assert!(owner.request(forged, cursor(start), false, false).is_err());
        assert!(
            owner
                .request(join(start as u64 + 1), cursor(start), false, false)
                .is_err()
        );
        owner.publish(cursor(start + 1), false).unwrap();
        assert!(peer.member.updates.has_changed().unwrap());
        assert_eq!(
            peer.member
                .updates
                .borrow_and_update()
                .as_ref()
                .unwrap()
                .cursor
                .time,
            start + 1
        );
        let mut wrong = cursor(start + 2);
        wrong.timeline = "another".into();
        assert!(owner.publish(wrong, false).unwrap().is_none());
        assert!(owner.publish(cursor(start + 3), false).unwrap().is_none());
        assert!(!peer.member.updates.has_changed().unwrap());
        assert!(owner.member.updates.borrow().is_none());
    }
    #[test]
    fn unavailable_desktop_and_bad_authority_preserve_existing_group() {
        let broker = Broker::default();
        let mut owner = Controller::new(&broker).unwrap();
        owner.request(join(1), cursor(10), false, false).unwrap();
        let mut bad = join(2);
        bad["desktop"] = json!(true);
        assert!(owner.request(bad, cursor(10), false, false).is_err());
        let mut bad = join(3);
        bad["authority"] = json!("desktop");
        assert!(owner.request(bad, cursor(10), false, true).is_err());
        assert!(owner.publish(cursor(20), false).unwrap().is_some());
        owner
            .request(
                json!({"type":"link_request","action":"leave","request_id":4}),
                cursor(20),
                false,
                false,
            )
            .unwrap();
        assert!(owner.publish(cursor(30), false).unwrap().is_none());
    }
}

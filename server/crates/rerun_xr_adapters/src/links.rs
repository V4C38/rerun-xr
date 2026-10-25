//! Bounded cursor link groups. Desktop observations are cursors, never inferred playback states.
use anyhow::{Result, ensure};
use std::collections::{BTreeMap, BTreeSet};
const MAX_GROUPS: usize = 32;
const MAX_MEMBERS: usize = 64;
/// Explicit local intent. Desktop observations do not supply this state.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PlaybackMode {
    Paused,
    Playing,
    FollowLive,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PlaybackSpeed {
    Half,
    Normal,
    Double,
    Triple,
    Quintuple,
    Tenfold,
}
impl PlaybackSpeed {
    pub fn rate(self) -> f64 {
        match self {
            Self::Half => 0.5,
            Self::Normal => 1.,
            Self::Double => 2.,
            Self::Triple => 3.,
            Self::Quintuple => 5.,
            Self::Tenfold => 10.,
        }
    }
    pub fn from_rate(rate: f64) -> Result<Self> {
        match rate {
            0.5 => Ok(Self::Half),
            1. => Ok(Self::Normal),
            2. => Ok(Self::Double),
            3. => Ok(Self::Triple),
            5. => Ok(Self::Quintuple),
            10. => Ok(Self::Tenfold),
            _ => anyhow::bail!("Unsupported playback speed"),
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Playback {
    pub mode: PlaybackMode,
    pub speed: PlaybackSpeed,
}
impl Playback {
    pub fn from_play(play: bool) -> Self {
        Self {
            mode: if play {
                PlaybackMode::Playing
            } else {
                PlaybackMode::Paused
            },
            speed: PlaybackSpeed::Normal,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Cursor {
    pub store_id: String,
    pub timeline: String,
    pub time: i64,
}
impl Cursor {
    fn validate(&self) -> Result<()> {
        ensure!(
            !self.store_id.is_empty()
                && self.store_id.len() <= 4096
                && !self.store_id.contains('\0'),
            "Invalid source identity"
        );
        ensure!(
            !self.timeline.is_empty()
                && self.timeline.len() <= 1024
                && !self.timeline.contains('\0'),
            "Invalid timeline"
        );
        ensure!(self.time != i64::MIN, "Static time is not a cursor");
        Ok(())
    }
}
/// Trusted server clock intent. JSON controls cannot supply a monotonic anchor.
#[derive(Clone, Debug)]
pub struct ClockIntent {
    pub cursor: Cursor,
    pub playback: Playback,
    pub anchor: std::time::Instant,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Authority {
    Clients,
    Desktop,
}
struct Group {
    members: BTreeSet<u64>,
    cursor: Cursor,
    playback: Option<Playback>,
    anchor: std::time::Instant,
    authority: Authority,
    revision: u64,
    desktop: bool,
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Update {
    pub group: String,
    pub revision: u64,
    pub cursor: Cursor,
    pub playback: Option<Playback>,
    /// Shared server monotonic origin; all sessions must initialize clocks here.
    pub anchor: std::time::Instant,
    pub recipients: Vec<u64>,
    pub push_desktop: bool,
}
#[derive(Default)]
pub struct Links {
    groups: BTreeMap<String, Group>,
    members: BTreeMap<u64, String>,
    // Only one physical desktop cursor may be controlled by one group at a time.
    desktop_group: Option<String>,
    next_revision: u64,
}
impl Links {
    pub fn allows_client_intent(&self, client: u64) -> bool {
        self.members
            .get(&client)
            .and_then(|name| self.groups.get(name))
            .is_none_or(|g| g.authority == Authority::Clients)
    }
    pub fn join(
        &mut self,
        client: u64,
        name: String,
        cursor: Cursor,
        authority: Authority,
        desktop: bool,
    ) -> Result<Update> {
        self.join_clock(
            client,
            name,
            cursor,
            authority,
            desktop,
            Playback::from_play(false),
        )
    }
    pub fn join_clock(
        &mut self,
        client: u64,
        name: String,
        cursor: Cursor,
        authority: Authority,
        desktop: bool,
        playback: Playback,
    ) -> Result<Update> {
        cursor.validate()?;
        ensure!(
            authority != Authority::Desktop || desktop,
            "Desktop authority requires desktop membership"
        );
        ensure!(
            client != 0 && !name.is_empty() && name.len() <= 128 && !name.contains('\0'),
            "Invalid link identity"
        );
        ensure!(
            self.members.contains_key(&client) || self.members.len() < MAX_MEMBERS,
            "Link membership limit reached"
        );
        ensure!(
            self.groups.contains_key(&name) || self.groups.len() < MAX_GROUPS,
            "Link group limit reached"
        );
        ensure!(
            !desktop || self.desktop_group.as_ref().is_none_or(|old| old == &name),
            "Desktop already belongs to another link group"
        );
        if let Some(group) = self.groups.get(&name) {
            ensure!(
                group.cursor.store_id == cursor.store_id
                    && group.cursor.timeline == cursor.timeline,
                "Link source/timeline mismatch"
            );
            ensure!(
                group.authority == authority && group.desktop == desktop,
                "Link authority mismatch"
            );
        }
        if self.members.get(&client) == Some(&name) {
            let group = &self.groups[&name];
            return Ok(Update {
                group: name,
                revision: group.revision,
                cursor: group.cursor.clone(),
                playback: group.playback,
                anchor: group.anchor,
                recipients: vec![client],
                push_desktop: false,
            });
        }
        let initial_revision = if self.groups.contains_key(&name) {
            0
        } else {
            self.next_revision
                .checked_add(1)
                .ok_or_else(|| anyhow::anyhow!("Link revision exhausted"))?
        };
        // All validation precedes mutation; a failed join preserves the previous membership.
        if initial_revision != 0 {
            self.next_revision = initial_revision;
        }
        self.leave(client);
        let group = self.groups.entry(name.clone()).or_insert_with(|| Group {
            members: BTreeSet::new(),
            cursor,
            playback: (authority == Authority::Clients).then_some(playback),
            anchor: std::time::Instant::now(),
            authority,
            revision: initial_revision,
            desktop,
        });
        group.members.insert(client);
        self.members.insert(client, name.clone());
        if desktop {
            self.desktop_group = Some(name.clone());
        }
        Ok(Update {
            group: name,
            revision: group.revision,
            cursor: group.cursor.clone(),
            playback: group.playback,
            anchor: group.anchor,
            recipients: vec![client],
            push_desktop: initial_revision != 0 && desktop && authority == Authority::Clients,
        })
    }
    pub fn join_intent(
        &mut self,
        client: u64,
        name: String,
        intent: ClockIntent,
        authority: Authority,
        desktop: bool,
    ) -> Result<Update> {
        let fresh = !self.groups.contains_key(&name);
        let mut update = self.join_clock(
            client,
            name.clone(),
            intent.cursor,
            authority,
            desktop,
            intent.playback,
        )?;
        if fresh {
            self.groups.get_mut(&name).expect("Joined group").anchor = intent.anchor;
            update.anchor = intent.anchor;
        }
        Ok(update)
    }
    /// Only explicit accepted local intent may call this. Preserve its original
    /// anchor through async conversion; receipt time must not shift other members.
    pub fn publish_intent(&mut self, client: u64, intent: ClockIntent) -> Result<Option<Update>> {
        intent.cursor.validate()?;
        let name = self
            .members
            .get(&client)
            .ok_or_else(|| anyhow::anyhow!("Client is not linked"))?
            .clone();
        let group = self.groups.get_mut(&name).expect("Membership owns a group");
        ensure!(
            group.authority == Authority::Clients,
            "Desktop owns this link cursor"
        );
        let force = intent.playback.mode == PlaybackMode::Playing && group.anchor != intent.anchor;
        let mut update = Self::publish(
            name,
            group,
            intent.cursor,
            Some(intent.playback),
            true,
            force,
            &mut self.next_revision,
        )?;
        if let Some(update) = update.as_mut() {
            group.anchor = intent.anchor;
            update.anchor = intent.anchor;
        }
        Ok(update)
    }
    /// Capture this revision before starting a desktop RPC. Import only if it still matches.
    pub fn desktop_snapshot(&self) -> Option<(Update, Authority)> {
        let name = self.desktop_group.as_ref()?;
        let group = self.groups.get(name)?;
        Some((
            Update {
                group: name.clone(),
                revision: group.revision,
                cursor: group.cursor.clone(),
                playback: group.playback,
                anchor: group.anchor,
                recipients: group.members.iter().copied().collect(),
                push_desktop: false,
            },
            group.authority,
        ))
    }
    pub fn leave(&mut self, client: u64) {
        let Some(name) = self.members.remove(&client) else {
            return;
        };
        if let Some(group) = self.groups.get_mut(&name) {
            group.members.remove(&client);
            if group.members.is_empty() {
                self.groups.remove(&name);
                if self.desktop_group.as_ref() == Some(&name) {
                    self.desktop_group = None;
                }
            }
        }
    }
    pub fn publish_client(&mut self, client: u64, cursor: Cursor) -> Result<Option<Update>> {
        self.publish_client_mode(client, cursor, false)
    }
    pub fn publish_client_mode(
        &mut self,
        client: u64,
        cursor: Cursor,
        force: bool,
    ) -> Result<Option<Update>> {
        cursor.validate()?;
        let name = self
            .members
            .get(&client)
            .ok_or_else(|| anyhow::anyhow!("Client is not linked"))?
            .clone();
        let group = self.groups.get_mut(&name).expect("Membership owns a group");
        ensure!(
            group.authority == Authority::Clients,
            "Desktop owns this link cursor"
        );
        let playback = group.playback;
        Self::publish(
            name,
            group,
            cursor,
            playback,
            true,
            force,
            &mut self.next_revision,
        )
    }
    pub fn publish_clock(
        &mut self,
        client: u64,
        cursor: Cursor,
        playback: Playback,
    ) -> Result<Option<Update>> {
        cursor.validate()?;
        let name = self
            .members
            .get(&client)
            .ok_or_else(|| anyhow::anyhow!("Client is not linked"))?
            .clone();
        let group = self.groups.get_mut(&name).expect("Membership owns a group");
        ensure!(
            group.authority == Authority::Clients,
            "Desktop owns this link cursor"
        );
        Self::publish(
            name,
            group,
            cursor,
            Some(playback),
            true,
            false,
            &mut self.next_revision,
        )
    }
    /// Apply only an observation started at this revision. A delayed poll cannot undo a later seek.
    /// Client-authority groups never import desktop polls; acknowledged pushes have no feedback path.
    pub fn observe_desktop(
        &mut self,
        name: &str,
        started_revision: u64,
        cursor: Cursor,
    ) -> Result<Option<Update>> {
        cursor.validate()?;
        let group = self
            .groups
            .get_mut(name)
            .ok_or_else(|| anyhow::anyhow!("Link group no longer exists"))?;
        if !group.desktop
            || group.authority != Authority::Desktop
            || group.revision != started_revision
        {
            return Ok(None);
        }
        Self::publish(
            name.to_owned(),
            group,
            cursor,
            None,
            false,
            false,
            &mut self.next_revision,
        )
    }
    fn publish(
        name: String,
        group: &mut Group,
        cursor: Cursor,
        playback: Option<Playback>,
        from_client: bool,
        force: bool,
        next_revision: &mut u64,
    ) -> Result<Option<Update>> {
        ensure!(
            group.cursor.store_id == cursor.store_id && group.cursor.timeline == cursor.timeline,
            "Link source/timeline changed"
        );
        if cursor == group.cursor && playback == group.playback && !force {
            return Ok(None);
        }
        let revision = next_revision
            .checked_add(1)
            .ok_or_else(|| anyhow::anyhow!("Link revision exhausted"))?;
        *next_revision = revision;
        group.revision = revision;
        group.cursor = cursor.clone();
        group.playback = playback;
        group.anchor = std::time::Instant::now();
        Ok(Some(Update {
            group: name,
            revision: group.revision,
            cursor,
            playback,
            anchor: group.anchor,
            recipients: group.members.iter().copied().collect(),
            push_desktop: from_client && group.desktop,
        }))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn cursor(time: i64) -> Cursor {
        Cursor {
            store_id: "Recording:original:abc".into(),
            timeline: "timestamp".into(),
            time,
        }
    }
    #[test]
    fn exact_shared_cursors_transactional_membership_and_cleanup() -> Result<()> {
        let mut links = Links::default();
        links.join(1, "robot".into(), cursor(0), Authority::Clients, true)?;
        links.join(2, "robot".into(), cursor(123), Authority::Clients, true)?;
        let update = links
            .publish_client(1, cursor(9_007_199_254_740_993))?
            .unwrap();
        assert_eq!(update.recipients, vec![1, 2]);
        assert!(update.push_desktop);
        assert_eq!(update.cursor.time, 9_007_199_254_740_993);
        assert!(
            links
                .observe_desktop("robot", update.revision, cursor(0))?
                .is_none()
        );
        let mut wrong = cursor(4);
        wrong.store_id = "Recording:other:def".into();
        assert!(
            links
                .join(2, "robot".into(), wrong, Authority::Clients, true)
                .is_err()
        );
        assert_eq!(
            links
                .publish_client(2, cursor(i64::MAX))?
                .unwrap()
                .recipients,
            vec![1, 2]
        );
        links.leave(1);
        links.leave(2);
        assert!(links.groups.is_empty());
        assert!(links.desktop_group.is_none());
        Ok(())
    }
    #[test]
    fn desktop_cursor_authority_has_no_echo_or_guessed_play_state() -> Result<()> {
        let mut links = Links::default();
        let joined = links.join(1, "desktop".into(), cursor(0), Authority::Desktop, true)?;
        assert!(links.publish_client(1, cursor(1)).is_err());
        let update = links
            .observe_desktop("desktop", joined.revision, cursor(i64::MIN + 1))?
            .unwrap();
        assert!(!update.push_desktop);
        assert!(
            links
                .observe_desktop("desktop", joined.revision, cursor(0))?
                .is_none()
        );
        assert!(
            links
                .observe_desktop("desktop", update.revision, update.cursor)?
                .is_none()
        );
        assert!(
            links
                .join(2, "other".into(), cursor(0), Authority::Desktop, true)
                .is_err()
        );
        Ok(())
    }
    #[test]
    fn idempotent_join_and_group_recreation_do_not_accept_old_polls() -> Result<()> {
        let mut links = Links::default();
        let first = links.join(1, "desktop".into(), cursor(123), Authority::Desktop, true)?;
        let second = links.join(1, "desktop".into(), cursor(0), Authority::Desktop, true)?;
        assert_eq!(first, second);
        links.leave(1);
        let recreated = links.join(1, "desktop".into(), cursor(7), Authority::Desktop, true)?;
        assert!(recreated.revision > first.revision);
        assert!(
            links
                .observe_desktop("desktop", first.revision, cursor(123))?
                .is_none()
        );
        assert!(
            links
                .join(2, "invalid".into(), cursor(0), Authority::Desktop, false)
                .is_err()
        );
        Ok(())
    }
}

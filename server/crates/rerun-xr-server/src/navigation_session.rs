//! Static navigation is UI metadata, never a recorded temporal clock.
use super::*;
pub fn validate(hub: &StoreHub, client: &ClientSession, request: &Request) -> Result<()> {
    let Some(store) = client.store.as_deref() else {
        return Ok(());
    };
    match request {
        Request::Step { .. } => {
            ensure!(
                !hub.timeline_info(store)?
                    .iter()
                    .any(|t| t.name == client.timeline && t.navigation.is_some()),
                "Static navigation does not support stepping"
            );
        }
        Request::Time {
            timeline,
            t,
            mode,
            speed,
        } => {
            let name = timeline.as_deref().unwrap_or(&client.timeline);
            if hub
                .timeline_info(store)?
                .iter()
                .any(|info| info.name == name && info.navigation.is_some())
            {
                ensure!(
                    t.is_none_or(|t| t == 0)
                        && mode.as_deref().is_none_or(|m| m == "paused")
                        && speed.is_none(),
                    "Static navigation has one cursor and no playback, speed or stepping"
                );
            }
        }
        _ => {}
    }
    Ok(())
}

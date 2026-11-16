# Saved workspace settings

Open **Settings** from the main menu to change reduced motion or the dominant hand, reset saved presentation settings, or forget recent hosts. Changing hands first ends active grabs. The preferences page uses the same bounded pointer/modal-capture path as connection setup.

Map scale, title-row panel moves and the selected playback speed belong to the recording's `application_id`. Panel identities prefer authored view UUIDs; automatic views use class, name, origin and filters. Numeric delivery IDs and recording StoreIds are not persistence identities. Identical automatic view definitions deliberately share their semantic placement. Individual raster panels additionally identify their source path. The source entity IDs, RowIds, clocks and recorded blueprints are unchanged.

Drag a panel title with the desktop left mouse button or a controller trigger,
or use the existing controller grip/hand pinch grab. Hidden recorded titles
retain their grab region. Controller grabbing uses the pointer aim pose. Moves
retain free XYZ placement relative to the workspace, saved per recording;
lower-corner controls save uniform scale. Legacy arc placements still migrate.

Panels initially face the user and retain that orientation as the head moves.
Dragging the 3D base smoothly retargets associated panels, including a final
settle after release. With the base stationary, a turn starts only when the
retained facing direction differs from the direction toward the user by more
than 120°. That target is latched until the smooth turn completes. Individual
panel dragging and resizing preserve the displayed orientation. Recenter and
reopen establish a fresh facing direction. Reduced motion remains respected;
the viewport Menu button and palm controls keep their independent behavior.

The timeline sits in front of both the map base and the 3D bounds, below the
base. Its title is independently grabbable; the saved timeline displacement
survives layout updates.

For the map/3D workspace, hold the right controller trigger or desktop left mouse
button and drag. A short stationary click still picks an entity. Scroll while
pointing at the workspace, or while dragging it, to scale around that point.
With a controller, hold the trigger and move the right thumbstick vertically to
scale. Existing one-hand grip translation and two-hand grip scale/yaw remain
available. UI capture and tracking loss release/block background manipulation.

Room position is never saved. Reopening places the workspace in front of the user. Reset changes scale and arc offsets without moving the current room position or changing the source cursor. A saved playback preference is restored only on initial paused, non-navigation playback. Restoring or resetting local preferences never changes a linked group's shared playback clock; follow-live is left alone.

Storage retains up to 16 applications, 128 panel moves per application and eight canonical HTTP origins. Least recently used entries are evicted. Per-application and panel identities are SHA-256 hashes, not plaintext source/application names. Offsets and scales must be finite. Data scale accepts every positive finite value whose resulting transform remains representable; the circle retains its independent 250% limit, and panel resizing retains its existing bounds. Valid extreme data scales round-trip through the settings journal. Storage is two checksum-validated JSON slots of at most 512 KiB each, with strict schema/count/depth validation and backup/default recovery. Changes apply in memory if device storage fails; the preferences page displays the storage diagnostic. Reset and forget operations write both slots so a valid old backup does not resurrect forgotten state. Reset also blocks migration from old keys.

Recent hosts contain only an HTTP origin, including an optional port. HTTP and HTTPS input origins normalize to HTTP for the current plain-LAN connection. User information, source paths, query strings, fragments, PINs, authentication tokens and certificates are never stored. Forget one origin or all origins from Preferences. The old raw endpoint key is removed on startup. Existing legacy scalar/panel values migrate lazily only when their exact known key is visited and validates; reset tombstones prevent their resurrection. Legacy keys cannot be enumerated portably and are not used for new writes.

Reduced motion and handedness are device-wide boolean preferences. Reset application settings leaves these choices and recent hosts intact; hosts have separate explicit forget controls.

Verification combines independent managed malformed-input/reopen/storage-bound tests with `RerunXR.Spikes.Editor.PreferenceReplayVerification.Run`. The Editor helper replays the authentic Go2 source, saves through real title grabs and map-scale release callbacks, creates a fresh repository from isolated real PlayerPrefs, reconnects to fresh runtime panels, and exercises preferences through pointer target 20. It checks source identity/cursor invariance and room-position behavior. Its recent-origin entry is an explicitly synthetic UI fixture and does not perform a network connection. Physical input and device storage remain hardware checks until executed on the headset.

Bundled source presentation is declared in each catalogue entry's source-bound
`presentation_profile`: initial content multiplier, canonical subject anchor,
pin availability/default, permanent-label policy and friendly display aliases.
Go2 starts at four times its normal fit scale and nuScenes at 6.4 times,
with the same independent circle radius. Go2 floor placement uses the declared
source-bound recorded-root plane (normal `[0,0,1]`, height `-0.1` m), matching
the authored prior-map floor coverage; it is not inferred from outlier bounds.
The prior map starts hidden on every Go2 load, with source-bound initial fit
computed from the unfiltered admission bounds so normal and tutorial scale agree. Their subject pin starts enabled; MASt3R offers pinning initially
disabled. Data dragging releases pinning while circle dragging preserves it.
Aliases only change display text, leaving source identities and assistant
references intact. MRI has no permanent subject label.

Library thumbnails use the isolated licensed 3D introductory models under
`RerunXR/MenuIllustrations`, rendered with their matching mesh depth. This
supersedes the earlier runtime-data thumbnail choice. The menu order is Go2,
nuScenes, HO-Cap, UR5e, MRI, then MASt3R. The recording paths and identities stay
unchanged. Runtime-data captures remain separate diagnostic evidence.
Credits show one concise page per
recording; full licences and modification notices remain in the packaged
notice files and source-bound credits catalogue.

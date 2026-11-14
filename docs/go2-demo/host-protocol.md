# Go2 showcase host and XR protocol

The showcase uses the unchanged normal DimOS launcher. Enable its existing Rerun
bridge if disabled. Install the showcase APK and matching native host. Configure
one explicit computer-local ARModule/proxy pair and the Python executable from
the existing DimOS environment. No separate dimos-ar PIN or second robot stack
is involved. The normal secure XR discovery/pairing flow remains in use. LAN binding
automatically uses TLS; `--tls` also enables it for explicit loopback testing.

## Saved configuration

Run `rerun-xr-server --go2-showcase /absolute/showcase.json` (normal `--bind`,
`--status-bind`, `--advertise-host` and host discovery options remain available).
Run `rerun-xr-server --doctor --go2-showcase /absolute/showcase.json` first to
probe the owned detector's imports and exact marker profile without a robot
connection. Ordinary `--doctor` and replay have no Python dependency.

```json
{
  "schema": 1,
  "ar_endpoint": "ws://127.0.0.1:8787/ws",
  "rerun_proxy": "rerun+http://127.0.0.1:9877/proxy",
  "python": "/absolute/path/to/dimos/.venv/bin/python",
  "same_stack": true,
  "application_id": "dimos",
  "timeline": "log_time",
  "pose_path": "/world/odom",
  "lidar_path": "/world/lidar",
  "costmap_path": "/world/global_costmap",
  "space_origin": "/",
  "ar_from_native": [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]
}
```

The headset listener defaults to `0.0.0.0:9880`; the status page remains
computer-local at `127.0.0.1:9881`. The computer and Space Pro must share a LAN.
Use `--advertise-host` when the selected address belongs to another network
interface, as described in [connection setup](../CONNECTIVITY.md).

The normal launcher ARModule endpoint is `ws://127.0.0.1:8787/ws`; the Rerun
proxy uses the existing bridge setting. Override endpoints only when the saved
launcher setup changes them. The Python path must be the installed DimOS environment. The fields through
`same_stack` are mandatory; remaining fields default to the values shown.
`ar_from_native` is a row-major rigid gravity-preserving native-root-to-AR
odometry transform, before the server-advertised XY correction. The host applies
that correction exactly once, after the rigid transform. Metric robot/camera
placement never uses it. Reflection, scale, non-affine matrices and nonlocal
endpoints are rejected.

`same_stack:true` explicitly associates the configured endpoints. ARModule and
the Rerun bridge do not advertise a common robot/run identity; the host does not
claim automatic proof of one. It requires exactly one matching live recording,
pins its StoreID, compares pose and heading, and retires pending intent when the
source, odometry reference or upstream connection generation changes. It requires
two advancing pose and LiDAR source rows, current odometry (500ms), LiDAR (2.5s),
and dynamic costmap geometry (3s); static costmap geometry is permitted. Missing
or stale data stays visibly not ready. Historical proxy replay is not live data.

Pose agreement joins the newest AR or Rerun observation to a matching counterpart
within the same 500ms freshness horizon, so ordinary bounded cross-stream delay
does not masquerade as a frame change during movement or completion. Both latest
streams must still be fresh; the source-row advancement requirements remain.
Each history holds at most sixteen actual sample timestamps. Polling the same row
does not refresh its age, and an old-old matching pair cannot mask unrelated new
poses. Histories reset across store, odometry reference, proxy connection, AR
backend generation/epoch or advertised XY correction changes. The configured
rigid transform is immutable for the host run. Persistent disagreement retires
readiness when the genuinely matching observations expire; there is no separate
last-good grace period.

## Main XR lane

The production headset automatically requests `follow_live` once for each ready
Go2 source binding after the matching live recording and active timeline have
arrived. Metadata may arrive in either order. The request uses the existing
authenticated display-clock protocol, without inventing a seek or replaying a
robot command. Duplicate Ready facts do not repeat it; an explicit later seek or
pause remains authoritative. Ordinary replay/live connections retain their
existing explicit follow behavior. Source/frame mismatch or missing live data
never triggers admission.

Negotiate `go2_demo` in the existing authenticated `rerun-xr/1` hello extensions.
The hello advertises `capabilities.go2_demo.available`. Go2 controls are outside
scene transactions and each main XR connection owns an independent upstream
ARModule identity. A retained read-only observer performs host preflight. The showcase explicitly
uses the existing automatic source-derived layout, because the normal desktop
Go2 blueprint hides LiDAR by default. Ordinary replay continues to honor recorded
blueprints; neither the source recording nor DimOS blueprint is edited.

JSON commands keep the existing newline framing and 32KiB control bound:

```json
{"type":"go2_request","request_id":1,"action":"candidate","source_generation":2,"offer_id":10,"view_id":0,"entity_path":"/world/global_costmap","space_origin":"/","sample_time":1780000000000000000,"position":[1.2,0.4,0],"yaw":0}
{"type":"go2_request","request_id":2,"action":"confirm","source_generation":2,"candidate_id":"host-issued-id"}
{"type":"go2_request","request_id":3,"action":"cancel"}
{"type":"go2_request","request_id":4,"action":"stop"}
{"type":"go2_request","request_id":5,"action":"workspace","visible":false}
{"type":"go2_request","request_id":6,"action":"heartbeat"}
{"type":"go2_request","request_id":7,"action":"retire"}
{"type":"go2_request","request_id":8,"action":"workspace","visible":false,"stop_scope":"owned"}
{"type":"go2_request","request_id":9,"action":"resume","source_generation":2,"epoch":"current-ar-epoch","stop_id":"current-stop-id"}
```

Well-formed request IDs strictly increase, including commands rejected by the
Go2 handler. Malformed JSON/schema, including an invalid `stop_scope`, receives
the existing `error` / `invalid_request` response before Go2 admission; it has no
`go2_result` correlation and executes nothing. `candidate` validates the
completed presentation's configured Mesh3D costmap quad, view, source, cursor,
plane and bounds. The offer retains the exact presented view-origin affine;
view-origin points are converted back to the bound native root before applying
the configured mapping. LiDAR cannot supply a destination. Offers expire after three
seconds. Candidate creation acquires/releases a planning lease and executes no
navigation. The bounded candidate expires after ten seconds from submission.
Confirm consumes it before awaiting delivery and is never replayed after loss.
Cancel retires a draft. Automatic input/tracking loss, draft expiry and request
timeout use `retire`, which cancels this controller's draft and conditionally
stops only its actor-proven own or uncertain motion. They never infer global Stop
permission from local UI phase. Explicit Stop remains global.
`workspace.stop_scope` accepts only `owned` or `global`; omission defaults to
`global`. Automatic initial/programmatic visibility synchronization sends `owned`:
hiding updates visibility and uses conditional retirement without permission to
Stop foreign motion. User-initiated hiding sends the default/global scope.
Hiding explicitly cancels drafts and sends Stop while keeping status
and detection services. Heartbeats should arrive at least every 500ms; a two-second
silence retires control and stops this controller's movement.

For ARModule builds advertising canonical `state.safety`, explicit Stop latches
operation. The host preserves the opaque `stop_id` and current interaction epoch.
Only an explicit `resume` request can clear it: the host first obtains fresh,
ordered upstream state, checks the exact source generation, epoch and stop ID,
and requires `can_resume` with no editing authority or pending native recovery.
It sends the existing `resume_operation_request` without changing dimos-ar.
There is no upstream Resume ACK or request ID; success requires observing a
new canonical stopped=false fact on the same upstream connection and epoch. The
request remains bound to its source generation through the final delivery check;
a source change during the fresh-state probe prevents delivery. The native
operation has a four-second deadline; the headset bounds its pending UI to six
seconds without enabling planning while the result remains uncertain. A rejected, stale or unobserved Resume
never enables navigation locally. A newer Stop supersedes an older Resume. Any
Resume delivery error discards the AR control connection without flushing its
buffered frame; a fresh connection never retransmits or automatically resumes.

A latched Stop blocks planning independently of source readiness. It does not
hide a newly qualified stationary outline, disconnect detection, or prevent
workspace reveal. Resume executes no navigation and never restores a retired
draft. Startup, reconnect, workspace reveal and Confirm never resume operation
automatically. Builds without canonical safety state keep protocol-v2 legacy
behavior and do not display a Resume action.

Every admitted command returns `go2_result` with `request_id`, `ok`, `reason`,
optional `candidate_id`, effective native view-origin `candidate_position`,
`candidate_yaw`, and remaining `expires_in_ms`. Success acknowledges the relevant
ARModule admission; it does not claim physical completion.

The host emits changed `go2_state` snapshots at most ten times per second:
`source_generation`, `ready`, `reason`, `store_id`, `timeline`, `costmap_path`,
`offer_id`, `offer_sample_time`, `offer_view_id`, `offer_space_origin`,
`offer_view_from_root`, `odom_reference_id`,
`backend` (typed AR adapter snapshot, including optional canonical `safety` and
its locally observed `safety_sequence`), `camera_ticket`, `camera_path`,
`reacquisition_generation`, `outline_eligible`, `motion_phase`,
`workspace_visible`, `candidate_id`, `candidate_position`, `candidate_yaw`,
`effective_goal_position`, `effective_goal_yaw`, `detector_status`. The effective goal is converted
from the authoritative native planner endpoint to the confirmed view origin.
`motion_phase` is `executing`, `stopping`, `reacquiring`, or `stationary`.

Source/view intents such as subscription, timeline changes and seeks cancel this
controller's draft and stop only its actor-proven own motion, while retaining its
connection. A passive client entering live view must not stop another controller.
The managed client clears its local intent and sends the source request; the host
performs this conditional retirement before scene work. Explicit Emergency Stop,
explicit user-initiated workspace hiding and whole-host shutdown continue to send
global Stop.

Heartbeat expiry, source/reference invalidation and backend reconnection use the
same conditional retirement. A local pending operation, frozen candidate or stale
UI execution is never evidence of mobile motion ownership. A planning draft can
coexist with another running mobile goal: retiring the draft cancels only its
lease, and observing a foreign draft/cancellation does not erase the continuing
mobile goal owner's responsibility to stop it.

Fallback through a surviving connection first obtains an ordered read-only
snapshot. It requires actor-proven own or uncertain submitted motion, matching
odometry reference/epoch, and no known later committed foreign target. Canonical
accepted targets are compared independently of planner-adjusted effective goal
positions. Local `motion_sequence` only deduplicates fallback for one submission;
it is not an upstream goal ID. A fresh reconnected identity never unconditionally
sends Stop or replays a goal; only unresolved old ownership can request guarded
fallback against fresh state.

Closing a controller cancels its own draft and sends Stop only for its own
submitted or uncertain motion. Passive controller shutdown never deliberately
issues a global Stop. The actor drains pending control facts and, while still
owning motion, fences teardown against the existing snapshot RPC (250ms bound)
before deciding. A surviving observer provides fallback only for actor-proven
uncertain own motion, never known foreign supersession. Explicit Stop,
user-initiated hiding and whole-host shutdown retain global Stop behavior. The unchanged protocol has
no atomic conditional Stop: a future ownership handoff after the snapshot barrier
cannot be guarded atomically at this client boundary. The actor also remembers
ordered foreign planning-to-commit transitions, including an identical destination.
After losing that control stream, a surviving observer cannot prove a completely
unobserved same-destination replacement from canonical target equality alone;
the safety policy favors stopping uncertain own motion and may therefore Stop
that indistinguishable same-target replacement. This is a deliberate protocol
limit, not a claim of complete noninterference. Distinct committed replacements,
changed epochs/references and observed foreign takeovers block fallback.

Execution association uses the exact accepted confirmation result, upstream epoch
and interaction revision, observed active goal and subsequent ordered terminal
facts. There is no invented upstream goal ID. Transport Stop alone cannot restore
an outline. Reacquisition needs new measured stationary odometry and new visual
captures. A source loss/restart creates fresh identities and permits read-only
recovery; goals are never replayed.

## Camera lane

`/go2-camera` uses the same TLS certificate/run credentials. Its first text message
is `{"type":"go2_camera_hello","token":"...","host_identity":{...},"ticket":"..."}`.
The host validates credentials and a per-main-session one-use attachment ticket.
Only one camera socket may attach to a controller. Closing it retires the ticket;
the next main state supplies a replacement. Camera attachment creates no second
AR controller. The server replies `go2_camera_ready` with version, packet bounds
and detector profile metadata.

Binary packets are little-endian uint32 JSON-header length, UTF-8 JSON header,
then exact native-resolution grayscale bytes. Header limit is 4096 bytes;
image limit is 2048 per edge and 4Mi pixels. There is one frame in flight, at
most 5Hz; clients discard intermediate captures. No JPEG or downscaling is needed.
The metadata contains `capture_id`, raw `capture_time_ns`, `width`, `height`,
`intrinsics:[fx,fy,cx,cy]`, row-major proper-right-handed `room_from_optical`,
`camera_generation`, `calibration_generation`, `tracking_generation`,
`reacquisition_generation` and `session_generation` (the main source generation).
The optical frame is X right/Y down/Z forward. Room uses the metric,
gravity-aligned right-handed OpenXR application space: X right/Y up/Z backward.
`room_from_base` maps the robot's FLU base (X forward/Y left/Z up) into that room
space. The headset performs the separate OpenXR-to-Unity reflection once when
rendering. Camera pose is sampled at exposure time; neither camera placement nor
the physical outline inherits workspace motion or map scale.

Replies are capture-correlated `go2_observation` records with echoed capture and
generation values, `qualified`, `outline_eligible`, optional `reason`,
`room_from_base` and quality fields. Eligibility requires measured stationary
odometry and four coherent room-space visual sightings over at least 600ms,
within 3cm/5deg. Submission, movement, uncertain stopping, stale observations,
tracking/calibration changes and session loss suppress outline rendering and
hit testing. Qualified replies expire after 500ms at the capturing client.

The native host embeds and owns the Python worker. The worker imports the
installed DimOS fiducial/PnP helpers and existing Go2 marker profile (36h11,
ID0, 56mm black square and inverse marker mount). Frames never enter dimos-ar's
protocol and Python opens no public network listener. Worker inference has a
500ms processing deadline; timeout retires the entire process/pipe generation.
An owned background supervisor reaps failed/exited workers and retries startup
with one-to-five-second backoff. Camera requests remain bounded and return an
explicit unavailable/restarting reason. Every failure retires visual observations
and advances reacquisition generation while preserving navigation and drafts.
Replacement workers must match the startup marker profile hash. Host shutdown
cancels and joins recovery before reaping the final worker; no restart survives it.

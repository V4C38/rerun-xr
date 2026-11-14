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

## Main XR lane

Negotiate `go2_demo` in the existing authenticated `rerun-xr/1` hello extensions.
The hello advertises `capabilities.go2_demo.available`. Go2 controls are outside
scene transactions and each main XR connection owns an independent upstream
ARModule identity. A retained read-only observer performs host preflight. The showcase explicitly
uses the existing automatic source-derived layout, because the normal desktop
Go2 blueprint hides LiDAR by default. Ordinary replay continues to honor recorded
blueprints; neither the source recording nor DimOS blueprint is edited.

JSON commands keep the existing newline framing and 32KiB control bound:

```json
{"type":"go2_request","request_id":1,"action":"candidate","source_generation":2,"offer_id":10,"view_id":0,"entity_path":"/world/global_costmap","space_origin":"/","sample_time":1780000000000000000,"position":[1.2,0.4,0.015],"yaw":0}
{"type":"go2_request","request_id":2,"action":"confirm","source_generation":2,"candidate_id":"host-issued-id"}
{"type":"go2_request","request_id":3,"action":"cancel"}
{"type":"go2_request","request_id":4,"action":"stop"}
{"type":"go2_request","request_id":5,"action":"workspace","visible":false}
{"type":"go2_request","request_id":6,"action":"heartbeat"}
```

IDs strictly increase, including rejected commands. `candidate` validates the
completed presentation's configured Mesh3D costmap quad, view, source, cursor,
plane and bounds. The offer retains the exact presented view-origin affine;
view-origin points are converted back to the bound native root before applying
the configured mapping. LiDAR cannot supply a destination. Offers expire after three
seconds. Candidate creation acquires/releases a planning lease and executes no
navigation. The bounded candidate expires after ten seconds from submission.
Confirm consumes it before awaiting delivery and is never replayed after loss.
Cancel retires a draft. Hiding cancels drafts and sends Stop while keeping status
and detection services. Heartbeats should arrive at least every 500ms; a two-second
silence retires control and stops this controller's movement.

Every admitted command returns `go2_result` with `request_id`, `ok`, `reason`,
optional `candidate_id`, effective native view-origin `candidate_position`,
`candidate_yaw`, and remaining `expires_in_ms`. Success acknowledges the relevant
ARModule admission; it does not claim physical completion.

The host emits changed `go2_state` snapshots at most ten times per second:
`source_generation`, `ready`, `reason`, `store_id`, `timeline`, `costmap_path`,
`offer_id`, `offer_sample_time`, `offer_view_id`, `offer_space_origin`,
`offer_view_from_root`, `odom_reference_id`,
`backend` (typed AR adapter snapshot), `camera_ticket`, `camera_path`,
`reacquisition_generation`, `outline_eligible`, `motion_phase`,
`workspace_visible`, `candidate_id`, `candidate_position`, `candidate_yaw`,
`effective_goal_position`, `effective_goal_yaw`, `detector_status`. The effective goal is converted
from the authoritative native planner endpoint to the confirmed view origin.
`motion_phase` is `executing`, `stopping`, `reacquiring`, or `stationary`.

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
The optical frame is X right/Y down/Z forward; room is metric gravity-aligned
right-handed Z-up. Camera pose is sampled at exposure time.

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

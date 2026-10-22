# Robot controls and linked playback

These optional adapters run on the server. Ordinary recordings and all binary
payloads are unchanged. No robot or desktop connection is inferred from a recording.
Authenticated clients receive `capabilities.writeback` and `viewer_sync`, including
availability and a reason; later `capabilities` facts update actual connectivity.

## DimOS

Start with `--dimos ws://HOST:PORT/ws`. `--dimos-navigation FILE` additionally
allows selected-point goals. The calibration JSON requires exact `store_id`,
`space_origin`, `frame_id`, and a finite nonsingular row-major 4×4
`planner_from_origin` affine matrix. It maps the Rerun view origin in its
recorded basis/units into the planner's frame in metres. DimOS's planner does not transform `PointStamped.frame_id`,
so the adapter applies this explicit mapping before publication. A replay test
calibration does not establish physical robot calibration.

`writeback_request` has a monotonically increasing exact unsigned64 `request_id`
and a strict `kind`: `twist`, `stop`, `heartbeat`, or `click`. Twist carries finite
`linear:[x,y,z]` and `angular:[x,y,z]`. The shipped pad limits forward speed to
0.5m/s and yaw to0.8rad/s; the transport forwards finite vectors and does not
assert robot-specific physical limits. Click
carries only `selection_request_id` and `offer_id`; replacement coordinates,
paths, and frames are rejected. The server resolves its bounded previously
validated selection, checks its three-second age and source/view validity, and
uses the original `space_origin` and position. Source, seek, membership and
visibility changes revoke the original offered credentials. While replay pages
prepare a new explicit target, writeback validates against that desired target
epoch, so the last complete visible scene cannot keep an old goal credential
alive. Ordinary continued-playback target changes retain captured offers for the
original bounded lifetime.

The response is `{type:"writeback",request_id,kind,ok,reason}`. Success means the
bounded adapter delivered the message to the configured transport. It does not
mean the robot reached a goal. The client shows an acknowledged goal ring and
an explicit arrival-unverified state.

Only one client owns active motion. A competing client cannot replace that
lease. Actual fresh twist input renews the 500ms lease; heartbeat does not.
Input silence, release, hide, tracking loss, focus loss, disconnect, source
navigation, and shutdown send Stop. Priority Stop invalidates queued old
motion across all clients before delivery. Reconnection sends Stop and never
replays stale motion. Queues are bounded: 32 normal commands, 64 priority
acknowledgements, 64 registered clients; a socket has one ordinary and one
priority delivery task. Client input coalesces latest velocity at at most20Hz
and stops capture after150ms without pointer updates.

## XR and desktop links

`link_request` is either `{request_id,action:"join",group,authority,desktop}` or
`{request_id,action:"leave"}`, plus `type:"link_request"`. Group names and request
fields are strictly bounded. `authority` is `clients` or `desktop`; `desktop` is
a boolean. `link_result` acknowledges membership. `link_update` carries the
server's monotonically revised authoritative state. `link_revoked` clears a
membership that can no longer import its source state.

Links preserve the exact original recording StoreID and timeline. XR groups
share paused/playing/follow-live mode, .5/1/2 speed, and the original monotonic
clock anchor. Only accepted explicit local intent publishes; ordinary playback
ticks and imported state do not echo. Delayed page commits and late joining do
not create new clock anchors. Source/timeline changes leave the group.

For desktop links, configure `--viewer-control http://127.0.0.1:PORT` and
`--viewer-store-map FILE`. The latter is an explicit JSON map from original
recording StoreIDs to the exact StoreIDs open in that desktop Viewer. Missing
mappings fail; the server never infers identity or UUID equivalence. The pinned
Viewer may remap the application namespace when opening a recording.

The pinned ViewerControl API can read/set a cursor and retrieve blueprint JSON;
it cannot observe playback mode or set general speed/follow-live. Normal 1×
playing may use its native play flag. Other speeds and follow-live use visible,
explicit sampled cursor mirroring at no more than10Hz with native playback off.
Desktop-authoritative updates are cursor-only (`playback:null`) and pause XR at
that observed cursor; the adapter does not invent an observed desktop mode.
Local navigation is rejected while the desktop owns that group. Broker state is
bounded to32 groups/64 members and latest-only updates. RPC responses are bounded
at4MiB, requests64KiB and deadlines2s.

Software acceptance uses original Go2 bytes, the unmodified local DimOS WebSocket
module without any robot module, and the unmodified pinned native Viewer on
loopback. Physical robot calibration, navigation/arrival, controllers and headset
execution remain hardware gates.

## Optional source pose feedback

The optional advertised `capabilities.writeback.goal_feedback` policy enables read-only, correlated `navigation_pose_request` / `navigation_pose` controls. Original Transform3D observations, explicit calibration/tolerances, bounded eager/paged queries and marker confirmation are specified in [GOAL_FEEDBACK.md](GOAL_FEEDBACK.md). Command delivery remains separate from source-observed goal tolerance and physical robot arrival. Legacy hosts/clients retain their existing behavior.

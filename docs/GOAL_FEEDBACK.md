# Source-bound navigation goal feedback

A successful DimOS delivery acknowledgement means that a command reached the adapter. It does not mean the robot arrived. The Blue.500 goal marker now appears while delivery is pending, stays after a successful acknowledgement, and clears only after independently observed original source poses satisfy the explicitly configured tolerance and hold. Feedback says **recorded pose reached goal tolerance; physical arrival unverified**. Physical navigation and stopping remain device/robot gates.

## Explicit host configuration

The existing `--dimos-navigation navigation.json` accepts an optional `feedback` object. Existing calibrations without it remain valid; the client explicitly reports pose feedback unconfigured and retains its acknowledged marker. There is no guessed robot entity, timeline, calibration or tolerance.

```json
{
  "store_id": "<exact original recording StoreID>",
  "space_origin": "/map",
  "frame_id": "world",
  "planner_from_origin": [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1],
  "feedback": {
    "timeline": "robot_time",
    "pose_path": "/robot/base",
    "planner_from_root": [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1],
    "distance_metres": 0.1,
    "hold_seconds": 0.5,
    "max_pose_age_seconds": 1.0,
    "seconds_per_tick": 1e-9
  }
}
```

Matrices are row-major affine mappings into the same planner frame, measured in metres. `planner_from_origin` maps the original picked `space_origin`; `planner_from_root` maps the recording root containing the actual robot Transform3D. These are separate explicit calibrations. The application does not derive either from Unity placement, rendered bounds, an arbitrary instance, or similarly named paths. Temporal timelines use nanoseconds (`1e-9`); a sequence timeline requires an explicit source seconds-per-tick convention.

Distance is a 3D Euclidean sphere, not an unconfigured planar projection. Supported explicit bounds are 0.01–1 metre, 0.2–10 seconds hold, and 0.1–5 seconds maximum pose age. Source-origin units and axes are handled by the supplied calibration, not assumed to be metres/RDF/FLU. No physical navigation accuracy is asserted by these bounds.

## Observation and lifecycle

The host exposes the configuration under `capabilities.writeback.goal_feedback`. A client with an acknowledged goal requests `navigation_pose_request{request_id}` at most 5 Hz, with one pending request and a two-second deadline. The host resolves only its configured exact StoreID/timeline/path at the authoritative current cursor. The client cannot supply a pose, path, time, planner frame or coordinates to this observation request.

`navigation_pose` returns correlated `request_id`, `ok`, original StoreID/timeline, query cursor, configured pose path/frame, `planner_position[3]`, and `source_time`. Errors are explicit and do not complete arrival. This additive control is used only when the host advertised the configuration; legacy clients and hosts retain their existing behavior.

Source extraction resolves original Transform3D tree W with current Clear/named-frame semantics. It never reads InstancePoses3D, a mesh/point centroid or the Unity workspace transform. The response uses the conservative oldest original dynamic transform-component timestamp in the chain. Static calibration contributes no live timestamp; static-only pose cannot prove progress. A sparse temporal orientation/ancestor row can therefore withhold confirmation even while translation moves. Correct that source's static/temporal logging or explicit policy; do not silently treat an old row as fresh.

Paged observations use the same virtual-manifest dependency planner and charged QuerySnapshot/PageCache pipeline as source inspection. Only transform/calibration/Clear dependencies are loaded; the read does not seek, replace the playback snapshot, acquire visible membership or request configured-path geometry components. Source chunks may physically cohost components; all loaded bytes remain charged. Its private cache is bounded to at most 16 MiB plus a 64 KiB response charge under the shared source budget. Admission/cancellation/source failure returns unverified status rather than reusing unrelated resident rows.

Confirmation requires delivery success followed by distinct fresh source rows strictly later than the command cursor. Both source-time dwell and local monotonic wall-time dwell must pass; a seek jump, duplicate replies, static row, paused source, missing source, nonfinite coordinate, old sample or reversed observation cannot substitute. Leaving the sphere or losing fresh updates resets the hold. No timeout is interpreted as success. Store/timeline/configuration changes, explicit navigation, view/source hiding, workspace hiding, connection/recovery or capability loss revoke the old goal state and outstanding presentation epoch. No goal is replayed on reconnect.

## Verification and limits

Portable checks cover independent calibration/unit conversion, ACK versus arrival, both clocks, stale/duplicate/reverse/missing/static/wrong-identity observations, sphere exit/reentry, source cancellation and correlated bounded observation requests. Original SDK source regressions cover parent calibration, exact component timestamps, unrelated geometry, reverse/repeated queries and clears. The standalone Editor helper exercises production pick, explicit goal-button pointer dispatch, command delivery, actual source-pose polling and marker lifecycle against a labelled SDK-authored recording and a loopback DimOS adapter. That fixture is supplemental software evidence, not an authentic navigation recording or a physical robot demonstration.

No extra persisted data or third-party package is added. Goal state, source observations and query-resume state remain memory-only. The existing resource cache does not store robot feedback/control messages. The source/adapter connection remains authenticated through the existing verified-host flow.

## Integrated verification

The source-bound SDK regression passes eager and paged wire observations, repeated/reverse queries, and continuous 1× playback polling. Actual Unity replay reaches the configured tolerance after 32 fresh observations, with the source-time and wall-time holds both satisfied. Production GPU picking and pointer dispatch send exactly one original calibrated point through the unmodified DimOS dispatcher; the acknowledged marker remains visible until the observed hold completes. This is labelled synthetic supplemental evidence, not physical robot arrival.

The verifier uses an explicit 1 GiB shared host profile. The rejected 512 MiB profile is retained as negative budget evidence: the host correctly refused the additional 96 MiB network allocation. The Unity test waits for initial settings/subscription restoration and authoritative playing acknowledgement before selecting the goal.

Sustained playback produces time, scene and network-status controls at up to 90 messages per second. The client retains exactly one future logical frame behind a small text control, avoids starting a successor behind binary resources, and yields after eight completed receives. Transport work does not publish scene or resource state off the owning context. First-hello negotiation, source changes, cancellation and disposal remain ordering barriers. The original failed runs, causal transport regressions and bounded lifecycle checks are kept with the external evidence.

Final Unity v15 and the complete original-Go2 replay against host SHA-256 `768e87ca0614805ba258f53ecadd6be4a475788f489b02926cbc5e5ac0fed506` pass. Go2 delivered 875 scene revisions and 59 completed camera images over 30 seconds. The fresh development-signed ARM64 IL2CPP APK (`Builds/source-goal-final-next/android-build/audio/rerun-xr-replay.apk`, SHA-256 `f17c7be8fde67abdf816aefdb869b83b7238a730757b8877ac049efe08549897`) passes the full retained package/plugin guard chain. Evidence: `Builds/goal-feedback-next/root-goal-unity-v15`, final managed/API logs in that parent, and `Builds/source-goal-final-next`. Four actual-WebSocket race tests causally reproduce the previous failures and verify cancellation ordering and disposal fences. Software feature acceptance does not establish physical robot arrival or headset performance.

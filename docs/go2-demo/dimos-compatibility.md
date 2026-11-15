# Current dimos-ar compatibility

The XR host attaches to dimos-ar without modifying its source or launcher.
The November 15, 2026 review covered upstream commit `ab9beb8` and the local
protocol, navigation, localization and transport changes present in that checkout.
Uncommitted upstream changes remain upstream-owned; they are not a pinned release.

The existing XR adapter already consumes canonical `state.safety`, fences Resume
with the interaction epoch and current stop identity, waits for native recovery,
and never replays navigation on Resume or reconnection. An explicit headset Stop
remains a global E-stop. The new `cancel_navigation` action is distinct: another
connected client can cancel the matching manual goal without creating that latch.
Our draft Cancel still discards only the pending destination.

Goal cancellation now retires XR execution when a newer interaction revision has
removed the active goal and a subsequent navigation state reports `idle`.
An idle update while the goal remains active cannot retire it. Retirement is
retained across coalesced host updates, releases local motion ownership, and
allows the existing fresh stationary-odometry and camera reacquisition gates to
run again. It does not label cancellation as successful arrival or send Resume.
The adapter explicitly enables exact JSON float round trips because upstream
uses the goal timestamp as an equality-checked identity. This also makes its
standalone contract tests use the precision already enabled by the native host.

Other upstream additions do not require headset protocol changes:

- Agent takeover is an explicit optional action. This demo continues to request
  ordinary manual planning authority and respects busy/Agent rejection.
- Presence and speech transcription are optional and are not negotiated by XR.
- The longer reconnect window does not change XR's deliberate fresh-session,
  no-goal-replay behavior. Bulk connections still obtain fresh credentials.
- Marker-only localization statuses and VPS fallback belong to upstream's
  localization clients. XR uses its own calibrated-frame detector and ignores
  upstream capture prompts. The installed marker profile and PnP helpers remain
  the detector's source of truth.
- Native stop recovery can temporarily reject new goals. XR continues to use
  authoritative interaction results rather than treating a submitted goal as
  accepted motion.

Verification uses isolated loopback sockets and synthetic native ports, with the
actual installed ARModule callbacks. The adapter regression covers cancellation
without an extra E-stop or replay; the current-ARModule contract also checks
stale epochs/goals and duplicate cancellation. These checks establish software
compatibility, not physical braking or camera calibration on the headset.

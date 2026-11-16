# Connection recovery

A dropped connection retries the same selected host up to five times. Each attempt has a ten-second hello deadline. Retry delays start at half a second and increase to at most eight seconds. After the retry budget, choose **Retry verified host now** or **Cancel recovery**. Cancel, app suspension or teardown prevents further automatic attempts. Resume after suspension requires an explicit reconnect.

The original recording is matched by its complete StoreID. Its original timeline/cursor, speed, layout visibility/tabs, hidden source paths and explicit rate/tensor/map query choices restore when available. A complete paused scene is admitted before prior playing intent resumes. Follow-live resumes only for the same original live source. Missing recordings, timelines or retained history require an explicit source/position choice; recovery does not choose another recording or clamp the cursor silently.

Query restoration waits authoritative server acceptance and complete rendering. Hidden tensor/map choices wait until the original view opens. Plot, text-log, table, audio and categorical query windows currently reset to recorded/default state: their controls use active presentation epochs and are not inferred from delivered samples. Volumes retain recorded settings; the XR client currently exposes no volume-control request API.

The current host connection is plain LAN HTTP/WebSocket, without certificate pairing or headset authentication tokens. A saved address identifies a destination, not cryptographic host identity. Non-retryable connection/protocol failures require an explicit reconnect decision. See [connection setup](CONNECTIVITY.md).

Connection loss revokes selected goals, inspection credentials, linked-clock membership and motion controls. These commands are never replayed. Release held input before using controls again. Explicit shutdown gives priority Stop a bounded 500 ms delivery opportunity; an offline host cannot acknowledge it, and the existing host input-silence lease remains necessary. A new goal, clock-group join or teleop action always requires fresh user input.

The optional immutable resource cache keeps its normal ownership/validation rules across reconnect. Disabling/clearing it is separate from transport recovery. No cached record authorizes source identity, clock control or robot commands.

Functional Editor/loopback evidence does not establish headset Wi-Fi timing, physical robot stopping behavior or store acceptance.

## Historical software acceptance

The following records the recovery milestone and its original APK, not the latest build. See [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for the current catalogue and qualified APK.

The original private Go2 recording passes two actual loopback transport interruptions, original StoreID/cursor/paused-speed restoration, hidden view/source and requested-rate restoration, exact production GPU mesh comparisons, real pointer Cancel/Retry, no retry after Cancel and release-before-rearm. The complete Go2 compressed replay regression also passes, including plots, costmap, camera focus, reverse/hide/reopen and 30-second bounded playback. Evidence: external `Builds/recovery-next/root-unity-v6/` and `root-full-go2/`.

Full managed/cache/zstd/recovery and Editor API checks pass. Fresh signed Android ARM64 IL2CPP packaging and the complete retained package guard chain pass; APK SHA-256 `e00fa2ed232be71b39e203acc11efa4510d78c24c0b9c9bf0029daaaa3d2cc77`. Real-headset networking, robot behavior and physical performance remain unverified.

The failed v1–v5 probes remain preserved. They exposed send-versus-ACK readiness, recording-reset ordering, saved-speed precedence and pruned auto-layout visibility intent. Restoration now waits authoritative membership/query facts and records effective per-view availability independently of inactive-tab rectangles. The independent pruned-echo regression preserves that distinction.

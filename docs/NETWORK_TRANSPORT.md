# Network delivery

`network_budget` is an optional minor-1 extension. Updated Unity clients offer it and use `max_bitrate_mbps: 120` in the hello budget. Existing peers keep ordinary frames. An explicit null limit disables pacing/adaptation; once negotiated segmentation has started, it remains enabled until disconnect, including the explicit uncapped profile.

Caps are finite numbers from 1 through 1024 Mbps, converted to integer bytes/second by rounding down. A transactional `network_budget_request` contains an increasing positive `request_id` and a required `max_bitrate_mbps` number or null. The acknowledgement alone does not commit a cap: the matching scene and `network_status.budget.request_id` establish publication. `network_budget_failed` preserves the previous scene, cap and immutable resources. Initial admission failure leaves metadata and recovery controls available.

Forecasting preserves original source-time grids, minimum rates, stable entity identities and static precedence. Opaque JPEG quality is reduced before dynamic point density, followed by integer class caps when a full source plan permits resampling. Point reduction copies original quantized position/color/radius records. Retained JPEG snapshots are not repeatedly recompressed. Static data is reported separately as cold bytes. An unsatisfiable request is visible rather than silently dropping source presence or sending above the actual byte limit.

Optional `client_pose` feedback contains up to eight subscribed view IDs and finite column-major `clip_from_root` matrices. It changes point allocation preference, never source membership. Feedback expires after 500 ms. Unobserved cameras and bounds involving unsupported instance/screen-radius semantics remain neutral.

## Segmented frames

The WebSocket binary payload begins with the existing 24-byte header:

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | four bytes | `NSEG` |
| 4 | u16 | minor 1 |
| 6 | u16 | flags 0 |
| 8 | u64 | connection-local increasing transfer ID |
| 16 | u32 | kind: 0 binary inner frame, 1 UTF-8 control text |
| 20 | u32 | remaining payload length |
| 24 | u32 | complete inner-frame byte length |
| 28 | u32 | this fragment's byte offset |
| 32 | bytes | 1–16,352 original bytes |

All integers are little-endian. Each WebSocket payload is at most 16 KiB. The complete inner binary frame retains its original header, entity ID, content-addressed blob ID, payload and hash; the outer transfer ID is not a content ID. Text includes the original newline. Clients expose only complete inner frames to existing typed readers. One binary and one text assembly may coexist, bounded respectively to 64 MiB + 24 bytes and 4 MiB. Offsets must be contiguous; conflicting identity, size, flags, ordering, duplicates, truncation and replay are errors.

`network_cancel` identifies a transfer, whether its first fragment started, and optionally an original blob ID. Native video cancellation legitimately has `blob_id: null`. The client releases a started assembly and schedules a bounded retry for a still-required immutable blob. `blob_deferred` explicitly schedules the same retry at 250 ms rather than blocking the owner receive loop on a large queued resource.

The writer retains one sink owner, bounded queues, actual source-memory loans and bounded conversion scratch. Scene/ACK publication controls wait for their actual writes. Video EOF uses the data lane behind its packets; stopped streams are canceled before another fragment is exposed. A source/seek epoch cancels stale queued work. Closing the owner aborts the writer and drops all loans. A stalled individual sink write has a two-second deadline.

All WebSocket framing, controls and cancellation messages use the same byte pacer. Its burst is bounded to the smaller of one second and 256 KiB; there is no unmetered priority bypass. Telemetry counts unmasked WebSocket frame bytes and uses the host monotonic elapsed clock. It excludes TCP/IP/TLS overhead and does not measure physical Wi-Fi bandwidth. Integer counters remain exact before rate deltas are converted to display numbers.

Run `scripts/dev run -- python3 scripts/verify-network-unity.py --server PATH --server-sha256 SHA256` against a frozen executable to exercise the actual Go2 profile controls, authentic TUM depth rejection/recovery, and initial-scene recovery. The last case uses the explicitly synthetic `Builds/network-next/fixtures/depth-rate.synthetic.rrd`; it supplements the authentic recording checks. The driver owns and stops each loopback server, checks its executable hash, records source checksums and saves Unity logs and captures on the external SSD. These checks do not certify headset or physical Wi-Fi throughput.

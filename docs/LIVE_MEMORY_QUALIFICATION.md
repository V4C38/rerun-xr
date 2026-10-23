# Live memory, query-cache GC and reconnect qualification

Live history GC now publishes deletion events through the pinned EntityDb event path. Query results and row metadata cannot retain references to physically collected chunks. Protected video GOP chunks remain protected. Two narrowly vendored pinned crates retain upstream licenses and provenance; their only changes are documented in their UPSTREAM.json files.

Live residency includes conservative latest-at/range query-cache allocations, shared payload aliases, map capacity and Clear classification. A live-only 16 MiB query-result cutoff purges completed query results while retaining Clear classification and returned Arc ownership. Cache pressure is handled before history GC. Finite replay retains its existing converted-only cache charge because its query arena is reserved separately.

The merged GC/mappings workspace passed 594 tests, with 18 deliberately ignored upstream tests across 13 targets. Source tests cover physical GC invalidation, transforms/Clear/reverse queries above 2^53, 5,000 paused cursors, protected GOPs, shared-budget pressure and finite replay accounting. Producer strict Clippy and formatting pass.

## Continuous local recording-derived live run

The unchanged private Go2 recording SHA `af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864` supplies 4,096 selected map vertices and eight camera frames. The native publisher authors a new derived clock and RowIds, repeats these recorded values at 2/1 Hz and separately adds a clearly synthetic Clear/Add channel. These are recorded sensor values, not newly arriving robot observations.

The single contiguous accepted run measured 1,801.500 seconds against a configured 1,800 seconds. Its fixed 1 GiB host profile peaked at 1,008,070,439 bytes. All 343 main memory samples were authoritative; 13 busy retries recovered. Six primary-client reconnects, six SDK publisher reconnects and 15 transient legacy TLS slow-reader/cancellation cases completed. Fourteen transient two-client meter readings were available; one unavailable value remains explicitly unknown. Two simultaneous Network-enabled clients are outside this profile. Maximum primary control latency was 1.305 seconds. Peak host RSS was 71,057,408 bytes; final-period RSS spread was 16,629,760 bytes. All eight source-image hashes and original point/color probes passed, including after reconnect. Both owned children were reaped, and the host exited successfully.

Evidence lives on the external SSD under `Builds/m4-soak-next/soak-1800-fixed-v2`. The immutable evidence manifest is `SOAK-FINAL-MANIFEST.json`, SHA `81aa1527a734056f4c9352dbb4649f161e3423ad1713269270b9d69c16ccc170`. Earlier failed runs remain preserved and contribute no elapsed-time credit. The executed driver is checked in as `scripts/verify-live-soak.py` with trailing whitespace normalized; its four status retry/unknown regressions are in `scripts/test-live-soak-status.py`.

The 24-hour software soak, sustained Unity rendering, full-rate broad stress, physical Go2/PICO/Wi-Fi/thermal tests and headset performance remain separate gates. This local result does not complete M4 hardware acceptance.

## Resumed qualification — 23 October 2026

The previous `soak-86400-fixed-v2` run stopped at its last recorded sample of
28,017.590 seconds (about 7 hours 47 minutes). No owned processes, completion
verification, shutdown receipt or supervisor result remain. The interruption cause
is unknown. Its source and raw metrics are retained; it supplies no elapsed-time
credit toward the required contiguous 24 hours. The interruption audit is
`Builds/m4-soak-next/soak-86400-fixed-v2/interruption-audit-20261023.json`.

A new detached run is active under
`Builds/m4-soak-next/soak-86400-final-20261023`, using the committed
`scripts/verify-live-soak.py`, unchanged source/producer/rates/thresholds, and the
qualified final packaged host SHA-256
`768e87ca0614805ba258f53ecadd6be4a475788f489b02926cbc5e5ac0fed506`
(source feature commit `f8c86e1`). The launch receipt records exact input hashes,
command, owned process IDs and the idle-sleep inhibitor. The external supervisor
is `Builds/m4-soak-next/run24h-final-20261023.py`, executed with
`Development/Caches/python/rgbd-verification/bin/python`.

Startup verified eight original camera hashes and eight source point/color
probes, progressing source clocks and authoritative memory accounting within the
fixed 1 GiB profile. This is a running test, not a 24-hour pass. Consult
`progress.json`, then require both `verification.json` and a successful
`supervisor-result.json` before accepting completion; a vanished process or stale
progress file is not success. Physical headset/robot/Wi-Fi/thermal results remain
separate. No Android device was connected when work resumed.

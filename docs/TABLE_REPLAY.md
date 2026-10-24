# Recorded dataframe tables

The `table_panels` extension requires protocol minor 1 and `multi_view`. SDK-authored `Dataframe` views keep their original view ID and exact view-filter membership. They are not created automatically for every possible entity. A peer without the extension receives the existing explicit unsupported-view card.

The source adapter uses the pinned `re_dataframe::QueryEngine` and `DataframeQuery` semantics: recorded or active timeline, inclusive range, event/not-null filtering, sparse or global latest-at fill, selected real schema fields, entity-group order and auto-scroll. Unknown selected columns are ignored as upstream does. Selecting fewer columns does not remove source event rows. Changing the table timeline clears the local range; auto-scroll follows the viewer cursor only when the effective table timeline matches the viewer timeline. Controls affect this session's table and do not write the recorded blueprint.

A scene contains a `table` descriptor with an opaque source/layout epoch, original member source IDs, effective timeline and query summary. A `table_request` sends `{view_id,request_id,epoch,window,controls}`; `window` contains `{anchor,direction,rows,column_offset,columns}`. Anchors are strict keyset cursors; previous/next cursors are supplied by the response, including progress over scanned empty/clear events. `table_page` is one atomic page. `table_error` retains the last valid page and controls. Increasing request IDs and the layout epoch prevent late responses from replacing a different source or view. Controls preserve authored column selection and order.

Pages contain at most 128 rows, 8 columns and 512 KiB. The runtime shows 12 recycled rows of Rerun's 24-unit height and 5 columns, with vertical/horizontal paging. Each cell preserves null separately from empty content, its instance count, native Arrow datatype, bounded 512-byte UTF-8 display preview, truncation flag, original source RowId and original source time (null for static data). SDK-synthesized clear tombstones carry `derived_clear:true`, an empty cell and no invented component RowId/time; the UI labels their derived provenance. Previews use the pinned Arrow formatter without copying whole images, strings or component arrays. Exact i64 row clocks travel as JSON integers. Recorded strings always have TMP rich text disabled. Control JSON preserves timestamp-shaped strings verbatim instead of coercing them into runtime date objects. A failed request keeps its visible diagnostic and the last valid page until retry or a new descriptor. Clicking a source column/cell shows source path/type/instance/time/RowId provenance; the not-null control uses that real column.

Admission is bounded before UI creation: 8 active Dataframe panels, 64 panels overall, 8192 schema columns and 2048 source members per table. The renderer creates 60 recycled data-cell graphics. It keeps the previous page visible while a request is pending, with one active and one latest waiting request per panel. Auto-scroll issues at most 5 requests per second. Malformed pages cannot partially replace a scene or page.

The paging adapter merges exact per-component and ancestor-clear source clocks with a bounded heap and `TimeIndex::neighbor`; it never maps a whole timestamp history. It charges 4 MiB scratch, separately retained plan metadata, bounded decoded chunk residency, conversion and control leases. Out-of-band table pages have independent cancellation and source loans, so scrolling does not replace/cancel the active playback snapshot or video epoch. One server conversion runs at a time, with one latest waiting request for each of at most 8 visible table views.

A recording with no native clocks exposes one separately labelled `@static_navigation` clock: `navigation.kind=static`, `source=derived_ui`, one cursor 0, no playback or stepping. This is read-only query context; EntityDb's original clock inventory remains empty. No source chunks, timestamps, samples or RowIds are inserted. Static table rows retain `time:null`, `source_time:null` and their original RowIds. Server and typed client reject attempts to play or step this navigation clock.

## Evidence and reproduction

### Prepared offline tables

`table_rows_v1` packages retain the same table descriptors, controls, typed pages
and production renderer as server replay. The preparer runs the pinned native
dataframe engine to write indexed sparse cells, latest-at deltas and separate
candidate/row-presence lanes. It stores bounded native previews, not full Arrow
arrays or captured pages. See [the package contract](OFFLINE_TABLE_CONTRACT.md).

Local requests never open a WebSocket. A shared worker admits one conversion,
with one active and one replaceable pending request per view. Source/navigation
changes, suspension, hidden views and shutdown cancel obsolete work. Only a
current validated result commits controls; a failed request retains its previous
page. Commit precedes result callbacks so a synchronously queued successor sees
the newly accepted controls. Cancelled renderer requests retry after suspension
or presentation work completes. Installation deep-verifies table catalogue,
scene, stream and provenance bindings before publishing the immutable recording.

`scripts/verify-standalone-unity.py --tables --package PACKAGE --output OUTPUT`
tests local production controls and text rendering. Adding `--host-source RRD`
tests the same controls against an owned Rust host. Both accepted runs below use
the same Unity source digest and include actual pointer routing, 82 GPU cell
reads, keyset/horizontal paging, fill/not-null/range controls, failed-control
rollback, stale-page rejection, visibility restoration and paused auto-scroll:

- `Builds/standalone/local-table-unity-v3`
- `Builds/standalone/host-table-unity-v3`

Portable native-reference comparisons pass 102 SDK windows, including narrow
ranges, recursive clears, global latest-at bootstrap and filters retained across
timelines where their component is absent; two static windows;
and 16 authentic Go2 windows. The Go2 source is the existing source-preserving
table corpus described below, restricted to exact interval
`1792330119445764000..1792330121445764000`. Its independent oracle verifies 142
original f64 bit patterns, source timestamps and RowIds. Static source clocks
remain null, including long Unicode previews. Session tests cover 100-request
supersession, reentrant controls, cancellation, suspension, hide/reopen, stale
navigation and drained shutdown. Synthetic complete-manifest installation tests
exercise library plumbing without relabelling the actual development packages.

Package sizes are 506,786 bytes for the 46,941-byte SDK source, 20,988 bytes for
the 19,456-byte static source and 188,623 bytes for the selected Go2 interval.
The Go2 input corpus is 562,280 bytes over its full range; that is not an
interval-matched expansion comparison. Preparation uses an explicit 768 MiB
source budget for these receipts; local query payload admission remains 64 MiB
plus bounded index and metadata allowances. These are software checks, not
physical device performance qualification. Android hover testing caught a legacy
input API call incompatible with the app's Input System configuration. The wheel
path now uses `Mouse.current`; both `local-table-unity-input-v1` and
`host-table-unity-input-v1` pass the added next/reverse wheel regression and the
prior 82 GPU reads. Their shared source digest is
`a67456a4e81ada6d3009b6bcdff86987f640be315323029269eb86b2e597652d`.
The corrected signed Android APK passes the package guards and the offline
emulator eight-control table check at
`Builds/standalone/offline-tables-20261024/input-fix/emulator-local-final`.
Later combined navigation/Go2 artifacts are recorded in [progress](PROGRESS.md).
Strict full-feature export remains blocked
by other unfinished providers; these retained development packages remain
`complete:false`.

`export-table-corpus` copies the four actual Go2 scalar channels from the user's recording into an ordinary RRD with an explicitly SDK-authored two-table blueprint. It preserves the selected original chunks, ChunkIds, RowIds, source clocks and values; it generates no sensor rows. The companion oracle reads original scalar arrays independently of the dataframe query engine. Original source SHA256 is `af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864`. Redistribution permission was not supplied.

Run `cargo run -p rerun_xr_ingest --features tables --example export-table-corpus -- ORIGINAL.rrd OUTPUT.rrd REFERENCE.json`, then `scripts/verify-table-replay.py` with the prepared paths and server binary. The wire verifier proves original f64 bits, RowIds and exact source clocks across sparse/latest-at pages, independent views, range/not-null controls, horizontal windows, reverse/repeat, rejected controls and hidden views.

`TableReplayVerification.Run` exercises the actual production session, recycled TMP cells, pointer 14 capture, source provenance, page/window/filter/fill controls, source-cursor auto-scroll, hidden restoration, stale-page rejection and per-cell glyph pixel readback. `verify-m5-replays.py --only table` runs it through the serialized Unity driver. `verify-table-package.py` validates the fresh signed ARM64 IL2CPP package and retained Table/baseline types. Physical headset execution, input feel and device performance remain hardware gates.

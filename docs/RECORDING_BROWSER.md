# XR recording browser

The Connect panel offers Recordings while connected. It displays five recordings per page with source names, original StoreIDs, snapshot/live provenance and unavailable reasons. Catalog admission is atomic and bounded to 1,024 entries; each original ID is limited to 2,048 characters. No StoreID is reconstructed from a UUID or display label.

A multi-recording catalog opens this pointer-operated panel automatically. A one-recording host keeps its existing automatic opening behavior. Selecting the current recording explicitly reopens it. The XR Connect button remains the route back to this catalog after a recording opens.

Switching cancels local pointer/pick input, revokes held robot motion, leaves any linked playback group, releases renderer presentation loans and clears old panels. Source-mutating controls already queued behind transport are rejected before send when their source generation changes. Immutable blob transfers retain their existing bounded cache and wire validation. An incoming recording header clears portable scene, blueprint, subscriptions and source-specific requests; the subsequent matching scene re-enables presentation. View visibility and subscription signatures are rebuilt for the new source, including reopen.

Cancel during opening requests the previous original StoreID again and restores its captured cursor, paused. Intermediate canceled-source scenes remain hidden. Canceling an initial opening leaves the catalog unselected and sends an empty subscription. Back to connection returns an unselected browser to connection controls without exposing an intermediate source. Request delivery keeps at most one in-flight command and one replaceable pending target. Pending operations can be retried or canceled; a 45-second notice exposes stalled opening. The server advances an activation generation on every successful source opening, including a same-recording reopen. Prior delivery acknowledgements, resource epochs and selection offers cannot cross that boundary; selection credential serials remain monotonic. Invalid source requests do not advance the generation. No new protocol extension is required: existing recording_request and ordered recording/blueprint/scene messages are used.

The UI reuses ConnectWizard pointer kind 20, including controller rays, hand near input and Editor pointer dispatch. RecordingBrowser is the portable catalog/transaction model; WorkspacePresenter.Recordings owns presentation and request orchestration.

Verification: RecordingBrowserChecks covers malformed catalogs/headers, atomic publication, original IDs, initial choice, reopen, reverse, cancel-to-captured-cursor, 1,000 bounded model switches, stale queued source controls and a real WebSocket source reset. RecordingBrowserReplayVerification.Run is the production Unity entry point for the two-recording authored SDK supplement. It exercises actual pointer selection/cancel, hidden-view reset, source isolation, reopen/reverse and screenshots. Hardware execution remains a separate gate.

The following is historical recording-browser milestone evidence; see [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for the latest APK. Integrated Unity verification passes ten actual pointer dispatches through initial cancel/back navigation, source switch/reopen/reverse, captured-cursor cancellation, original source isolation and subscription acknowledgements. Server regressions pass same-source activation fencing, cross-source serial continuity, ordinary delivery inheritance and invalid-request rollback. Fresh development-signed ARM64 IL2CPP APK `7b983d069422b6cb8d0af52d10cd23d1a4f892e5863f5c2a14d3cbfd0a40db04` passes the complete package guard chain. The multi-store regression source preserves all 45 original decoded SDK messages in one indexed RRD; independently concatenated RRD stream paging has a separate compatibility regression.

## Recorded entities within one recording

This host recording selector is distinct from **Recorded entities**. The entity
panel lists the entire recording catalogue plus current contributors, retaining
original IDs and inactive entries labelled “No current presentation” without an
eye toggle. It uses the available body height, normally eight rows in the default
three/four-window layout, with at most 32 recycled visible rows. Contextual Page
up/down buttons and a range label reach all entries; optional controls reserve
space only when visible. See [UI regression checks](UI_REGRESSIONS.md).

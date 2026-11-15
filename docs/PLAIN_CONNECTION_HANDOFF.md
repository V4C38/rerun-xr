# Plain connection handoff to main

## Simple architecture and run flow

```text
QR (address directly) ─┐
PIN → existing locator ├→ ConnectionTarget → ws://HOST:9880/rerun-xr → immediate hello
optional address ─────┘
```

There is no certificate, token, bootstrap, comparison or approval step. All LAN
services use plain HTTP/WS. Normal protocol limits and robot-control leases stay
in place. The PIN locator uses ordinary external HTTPS and carries only IP/port.

For ordinary recordings, run `rerun-xr-server --file recording.rrd`. For Go2, start
the unchanged normal DimOS launcher yourself, then run:

```sh
rerun-xr-server --go2-showcase /absolute/path/showcase.json
```

Open the printed local status page (`http://127.0.0.1:9881` by default). On the
headset choose Scan QR code or Enter PIN, then connect. Address entry is optional
and needs no PIN. Do not use `--tls` or configure a headset token. In this local
checkout the installed demo executable is
`/Volumes/M2_EXT_1/Development/Toolchains/rerun-xr/bin/rerun-xr-go2-server`.


This change is developed on `go2-demo-video` in the separate Go2 checkout. The
main checkout and DimOS/launcher sources are not modified. The main checkout has
unrelated presentation work: apply focused commits/patches and resolve overlapping
methods; do not replace whole presenter, wizard or onboarding files.

## Contract and delivery

[CONNECTIVITY.md](CONNECTIVITY.md) is the user journey;
[PROTOCOL_CONNECTIVITY.md](PROTOCOL_CONNECTIVITY.md) is the canonical wire and
migration contract. QR or PIN locates the host, then one ordinary WS connection
is admitted immediately. There is no security mode or approval fallback.

The final change is one coherent commit: removing credential types and updating
the Go2 consumers must land together to keep the checkout buildable. The shared
host/client/UI paths are the main-repo patch; omit the demo-only integration
paths described below. The review/build metadata binds the exact final commit
to source/APK/native hashes. Never cherry-pick build outputs.

## Applying shared changes to main

1. Preserve and record main's pre-existing uncommitted work. Apply the final
   connectivity commit without committing (`git cherry-pick --no-commit COMMIT`),
   exclude demo-only files and resolve only connectivity overlaps.
2. Replace the portable credential API with `ConnectionTarget` (`Endpoint`,
   `HttpOrigin`); update consumers to `session.Target`. Assets presenter uses
   `ConnectToHostAsync` and `AssistantConnectionTarget`.
3. Keep main's newer operation-generation ordering: increment generation before
   cancelling the old attempt, and check generation after awaits before
   publishing success/failure. Do not overwrite these fixes with older demo
   presenter methods.
4. Main already has `ButtonActivationGuard` and central input-release admission.
   Do not apply the demo's duplicate port. Keep the existing shared 0.5-second
   owner and ensure new PIN/Retry controls use ordinary shared button surfaces.
5. Main does not need demo-only `Go2CameraClient`, detector or robot UI. Apply its
   own headset-facing assistant HTTP updates, while retaining private worker
   credentials. Source/run identity remains functional, without fingerprints.
6. Remove obsolete code and build references rather than keeping unused pairing
   classes: Rust pairing/TLS generation and admission, credential tokens, pinned
   C# WebSockets, transcript/challenge types, bootstrap and approval routes.
   Update package metadata audits to require `ConnectionTarget` and reject
   stripped-but-still-packaged obsolete pairing classes.
7. Update all shipped launch examples and wrappers: no `--tls`, headset token or
   old pairing-relay option. Normal startup registers the existing PIN locator;
   isolated tests pass `--no-pin-relay`. Old saved HTTPS host origins become HTTP
   addresses; do not restore credential-bearing QR formats.

## Qualification and evidence

Finish the integration before the final pass. Run targeted native/managed
connectivity tests, real host-to-production-client proof, fake-locator lifecycle,
and portable replay/source-switching against the rebuilt host. The proof must
show absent or obsolete authentication fields never require approval, actual QR
pixels connect directly with zero bootstrap HTTP requests, and cancellation
closes a stalled attempt before retry.

Run `scripts/dev run -- python3 scripts/verify-ui.py --android` once on completed
code, inspect its production screenshots, and retain passing receipts. After a
failure rerun only the affected checks and dependents; use `--package-only` when
only packaging remains. Before committing/pushing to main, also run the required
`scripts/dev run -- python3 scripts/run-unit-tests.py all`. Review media must
show real startup, full tutorial and normal main menu before the final review
commit, then be bound using `create-review.py --bind-commit`.

No physical robot, emulator or headset installation is part of software
qualification. Camera permission, actual LAN/PIN reachability, physical tracking
and robot braking remain separate acceptance results, never inferred from an APK
build. All owned fixture processes must be stopped after verification.

Use `Development/Caches/cargo-target` sequentially. Install runnable host tools in
`Development/Toolchains/rerun-xr/bin`, preserve the previous known-good build, and
remove disposable staging after retaining evidence. Final delivery supplies the
APK/native paths and hashes, software receipts, review media and cleanup figures.

## Delivery qualification status

The user explicitly stopped the remaining broad UI/tutorial checks and review
recording, and requested APK packaging plus commit/push immediately. No new
walkthrough is claimed for this delivery. The full UI/Android qualification is
therefore incomplete; packaging-only does not claim to rerun software tests.

Completed software evidence includes the actual native host and production C#
client connecting from real endpoint QR pixels without bootstrap/approval,
11 Rust connectivity tests, managed core/connection and fake-PIN-locator checks,
preference migration, all ten portable replay fixtures, targeted Python lifecycle
and localization repairs, and English localization/render/window/menu-depth/
usability and Go2 rendering/camera contracts. Passing results were preserved
rather than rerun after each test-harness repair. Remaining tutorial and Chinese
UI checks were stopped at the user's request. Physical HMD/robot qualification
was not performed. The fresh APK's package audits and hashes are reported in
the delivery metadata alongside this handoff.

## Delivered build

- Implementation commit: `8db39c11f2278811e91bcb0da9821506b2ac7dd8` (`go2-demo-video`), pushed before this handoff.
- APK: `/Volumes/M2_EXT_1/Development/Builds/go2-demo-video/apk-plain-303caadd/rerun-xr-replay.apk`
- APK SHA-256: `303caadd3747fddbbfa979bdeb2f57ec609d8148a9176be85683f9165cc9d95c`
- Native SHA-256: `75739981e4b70a7f1868c9d5c1ae17b97744878208715508c2f6b19c5c0e68d2`
- Package inspections passed against that exact APK. The missing external
  prepared-example manifests were reconstructed from the hash-checked embedded
  APK archives; no datasets were regenerated and no APK rebuild was needed.
- Full UI qualification remains incomplete by the user's explicit stop request.
  No new review media or physical-device qualification is claimed.
- APK not installed; native host and all owned verification processes stopped.

Use the package `BUILD.json` and the native source receipt for exact artifact
binding. Re-run neither software suites nor builds for this documentation-only
handoff. Main already has button admission and newer cancellation fixes; preserve
them while porting the shared connection changes.

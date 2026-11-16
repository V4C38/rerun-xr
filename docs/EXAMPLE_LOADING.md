# Faster bundled recording loading

Bundled examples open local prepared packages. Opening must authenticate the data
needed for the initial frame, rather than read every frame in the recording.
The loader remains visible until the production presenter has both `Ready` and
`motion.ContentReady`; introduction narration and reveal animation are outside
the loading measurement.

## Runtime integrity and ownership

Pinned bundled packages use authenticated demand reads. Metadata, indices,
component rows and state packs are authenticated before use. Blob index pages
must be authenticated before their expected hashes can be trusted; each resource
retains its SHA256, header and canonical content-identity checks. Ordinary local
imports keep full-package verification. Unused damaged data is detected when
accessed; full extraction and diagnostic verification still check the entire
package. Root leases protect active reads from application cache retirement,
not arbitrary external writes.

Cold extraction hashes compressed input during decompression, validates every
extracted member and its manifest inventory, and publishes only complete valid
staging output. Cancellation cannot publish a partial package or scene.

## Delivery derivatives

The tracked recipe is `preparation/selection-six/loading.json`. Its input pins
identify the retained packages and portable knowledge used for generation.
Original RRDs are missing for several examples, so this pipeline intentionally
uses verified package-to-package transformations and never reclaims original
source qualification. Original source/store identities, clocks, frame spans,
RGB resources, annotations and logical semantic inventory remain unchanged.

| Example | Delivery change |
| --- | --- |
| HO-Cap | All eight cameras; exact subset of retained depth grids at 160×120. Preserve per-pixel original source indices where present. |
| UR5e | Exact subset of retained side depth at 320×180; retain both original RGB streams and robot-state history. |
| Go2 | Exact deterministic subset of prior-map points, capped at 200,000; live LiDAR and RGB unchanged. |
| nuScenes | Lossless state-pack layout only. |
| MRI | Exact original package/archive. |
| MASt3R | Lossless state-pack layout only. |

State packs are kept small enough that demand authentication does not require an
8 MB scan to read a small checkpoint. Canonical resource IDs, timeline references
and parameter bounds are rebuilt by the native deriver. Independent verification
checks exact transformed resources and reconstructed state at original
boundaries and adjacent cursors before packaging. Portable snapshot derivation
retains source facts and changes only replay response bindings.

No clip is shortened and no temporal cadence is reduced. This preserves complete
manipulation actions and the hand example's existing motion cadence.

Measured generated delivery sizes (decimal MB; these are byte measurements, not
headset timing claims):

| Example | Previous extracted | New extracted | New archive | Maximum frame resources |
| --- | ---: | ---: | ---: | ---: |
| HO-Cap | 601.22 | 204.58 | 68.23 | 0.768 |
| UR5e | 550.81 | 191.97 | 81.86 | 0.185 |
| Go2 | 228.89 | 220.88 | 79.41 | 2.910 |
| nuScenes | 251.24 | 247.63 | 97.80 | 4.476 |
| MRI | 20.46 | 20.46 | 6.59 | 20.447 |
| MASt3R | 36.16 | 35.11 | 15.30 | 5.765 |

All six archives total 349,194,880 bytes. Small compressed-size increases in the
lossless nuScenes/MASt3R layouts are admitted within a 1% archive budget; their
source content remains identical and their state authentication reads are
bounded. The tracked recipe also enforces per-example extracted and frame-byte
budgets before materialization.

## Reproduce the delivery

Install the `derive-loading-package` native tool under
`Development/Toolchains/rerun-xr/bin`, using the shared Cargo target directory.
Then run the following from the repository:

```sh
scripts/dev run -- python3 scripts/prepare-loading-examples.py prepare
scripts/dev run -- python3 scripts/prepare-loading-examples.py archive
scripts/dev run -- python3 scripts/prepare-loading-examples.py companions
scripts/dev run -- python3 scripts/prepare-loading-examples.py materialize
```

All generated packages, canonical RXBA archives, retained input metadata and
independent receipts live in `Development/Builds/example-loading`. Originals
under `Builds/recording-corrections/packages` are immutable inputs. The
orchestrator rejects changed input pins, existing derivatives without generation
receipts, stale portable bindings and archives without round-trip verification.
It copies generated archive bytes into StreamingAssets and updates Resources and
StreamingAssets indices together. Unchanged introductory assets retain their
historical generation-source pins. Runtime delivery proof pins are updated only
after independent package verification.

Materialization is explicitly a development delivery. It resets runtime proof
checks for the new hashes, preserves rights restrictions and incomplete-source
status, and never promotes software or physical-device qualification.

## Evidence and qualification

Generation and verification receipts are in `example-loading/receipts`;
`packages.json`, `archives.json`, `portable-recipe.json` and `materialization.json`
bind the final generated bytes. Loading benchmark results belong in
`example-loading/evidence/loading.json` and must identify runtime, package and
archive hashes, cold/installed cases, actual loader duration, bytes read/hashed,
staging blockers, cancellation and admission peaks. Host/Unity software timings
must be distinguished from physical-headset measurements.

After completing implementation and materialization, run the relevant final
qualification once:

```sh
scripts/dev run -- python3 scripts/run-unit-tests.py all
scripts/dev run -- python3 scripts/verify-local.py --existing-build
scripts/dev run -- python3 scripts/verify-ui.py --android --defer-package --selection-root /Volumes/M2_EXT_1/Development/Builds/example-loading
```

The native host must be unchanged and already qualified for `--existing-build`.
Run the production recording-cancellation verification separately and inspect
rendered screenshots. No emulator is needed for software verification. Review
media must be created and inspected before the final milestone commit, and bound
to that commit afterward using the existing review workflow.

# Semantic recording preparation

The generic companion is a verified, immutable SQLite graph plus original typed
measurement streams. It binds the exact original source SHA-256, replay manifest
SHA-256, StoreID and included timeline ranges. It does not duplicate an RRD onto
the headset or treat reduced render geometry/table previews as source observations.

Every successful `rerun-xr-prepare export` emits a descriptor in the output parent's
`.semantic-jobs` directory, after package validation and publication. Native CLI
output explicitly reports `semantic_status: pending_worker`. The separate job
descriptor avoids circular hashes and does not modify the immutable playback
manifest. Duplicate exports can have separate jobs and share one semantic content
identity.

Start the host worker with administrator-selected directories:

```sh
python3 -m assistant.broker \
  --semantic-jobs /trusted/prepared/.semantic-jobs \
  --semantic-allow-root /trusted/prepared \
  --semantic-allow-root /trusted/original-recordings \
  --semantic-preparer /trusted/bin/rerun-xr-prepare
```

The existing backend authentication token and OpenAI environment configuration
still apply. The background worker admits only local descriptors in configured
job directories and package/source paths beneath explicitly allowed roots. Models
cannot submit paths or commands. It rehashes original source bytes, verifies the
package, publishes `semantics/<replay-manifest-sha>/<compiler-and-artifact-hash>/`
atomically, and registers
`rec-<first-32-replay-manifest-sha-characters>` for queries. Source or artifact
mismatches fail closed. Adjacent `*.status.json` records report processing,
availability with explicit capability coverage, or typed failure. Registration
discovery updates while the broker serves requests.

After publication, the same job exports a source-bound portable JSON companion
beside the immutable semantic directory (`<directory>.local.json`). Its status
entry includes the recording ID, original/replay/semantic identities, checksum
and byte count. This derived file does not change either manifest. It preserves
original payloads, exact integer clocks, evidence references, source-qualified
trajectories and available mask surfaces. The current portable format has a
16 MiB limit; oversized recordings report `local_knowledge: unavailable` and
need partitioning rather than silently dropping evidence.

`prepare-selection-knowledge.py` invokes this same preparation stage after final
package attachments and fit transforms. Its catalogue includes semantic identity,
profile, host transport and source verification. `--semantic-mode off` is
an explicit diagnostic bypass. A future upload service must enqueue through this
same post-publication stage.

## Current bundled delivery

The active six recordings and source limitations are listed in [bundled examples](BUNDLED_EXAMPLES.md).
The current [loading derivative pipeline](EXAMPLE_LOADING.md) rebinds verified
portable snapshots to new replay hashes while retaining existing source facts.
It does not rerun inference or claim fresh acquisition of missing originals.
ARKit/URDF specialist examples below describe supported imported or historical
recordings, not the current catalogue.

## Standalone bundled knowledge

All six bundled examples have local query companions installed with the app.
The headset uses `AssistantLocalQueryClient` through the same
`IAssistantQueryClient` contract as the optional host. It verifies the
companion checksum and exact active source/replay/StoreID/semantic binding before
answering recording queries. It does not run Python, SQLite, segmentation or an
LLM on the headset. Cloud reasoning and live speech still require internet;
questions about these six recordings do not require a connected computer.

`scripts/prepare-assistant-knowledge.py` materializes the flat Unity Resources
registry and companions from the exact external inputs pinned in
`assistant/semantic/bundled-local-inputs.json`. `verify-ui.py` invokes it before
hashing build inputs. Identical bytes are reused. Generated recording data and
its Unity metas are ignored build inputs; source recordings and source-specific
observations must not be committed to Git. The tracked recipe contains hashes
and cache-relative locations, not observation data.

For another verified companion, use the explicit export command:

```sh
python3 -m assistant.semantic mobile --bundle /trusted/semantic \
  --package /trusted/replay-package --output /trusted/recording.local.json
```

Installing arbitrary new companions remains an application packaging step;
exporting a file alone does not install it on the headset. The local reader
supports search, inspection, original measurement paging, scalar/threshold/XY
analysis, inferred anatomy and source-frame trajectories. It retains partial
playback coverage and unreviewed inference qualifiers. It cannot turn preview
geometry into a complete original-source replay.

Direct `rerun-xr-server open original.rrd` remains a playback source, without an
immutable replay/semantic package. Assistant `preparation_status` returns
`semantic_preparation_required` and explains the export/worker action when its
recording is unregistered. Opening source bytes does not imply model access or
completed semantic processing. Legacy/unindexed files remain subject to native
preparer admission; this worker cannot repair source identity by rewriting rows.

## Queries and current coverage

The closed query API supports catalogue, capability coverage, bilingual search,
evidence inspection, typed stream enumeration, bounded exact observations and
trusted scalar statistics, threshold intervals and same-clock XY trajectories.
Original integer clocks and RowIDs are preserved as exact strings. Static rows,
clears, missing samples and nonfinite values remain explicit. The XY trajectory
operation advertises source scalar axes; a physical world frame and units are
not inferred from plot names.

All six bundled profiles have actual source inventory, initial representation
evidence and original prepared measurement/text streams where the package exports
them. Coverage remains partial because native component preparation follows
blueprint-selected providers. Broad raw-source enumeration, frame-resolved robot
pose history beyond explicitly exported targets, quantitative causal/stuck
conclusions and dense room segmentation remain separate capabilities.

The trusted native `pose-trajectory` preparer command resolves original
Transform3D/CoordinateFrame/Pinhole relationships with the same frame resolver as
playback, without a render sampling clock. It keeps exact original timestamps,
RowIDs and ChunkIDs, stable recording root identity and the original view frame.
Go2 robot-body and ARKit physical-camera trajectories run automatically when a
native preparer is explicitly configured; bundled preparation uses its configured
preparer too. A pinhole camera uses its 3D optical center rather than an image
plane's origin. Queries break lines at clears, unresolved frames, frame changes
and explicit gap limits. Identical held display positions can be omitted while
original component evidence remains available. No source unit is invented.

`trajectory(entity_ref, start?, end?, maximum_gap_ticks?)` returns bounded
`recording_root` vertices, source-view ID/origin/matrix, frame provenance and gap
semantics. The renderer must verify its active source binding and view frame
before applying the existing view's scene matrix. Changing the canonical root
inside an interval rejects that artifact. It is never inferred from scalar plots.

The exact source-associated SO-ARM100 URDF can be imported with `--urdf`; its
definitions, physical link/joint relations and limits become evidence. Its demo
animation is authored synthetic movement; it is not measured robot dynamics.

## Actual MRI specialist

Install `assistant/semantic/requirements-mri.txt` into an external host environment.
The generic Python worker has no scientific runtime dependency. Provision the
official SynthSeg source at revision
`2a2aa3bbfccb83f8253a51ca8b329b9938a2646d`; the accepted v1 model weight SHA-256 is
`7d2e32d298fe38dc51ea38e6a8e8fc5c665d56b63cddb409e8b199535f8b5298`.
Upstream does not bundle v2 weights at this revision. The worker intentionally
uses the real v1 model rather than calling v1 weights v2. Its isolated adapter
maps upstream Keras 2 imports to official `tf_keras` and restores deprecated
NumPy builtin aliases without modifying model/source files.

```sh
python -m assistant.semantic mri-input --package /trusted/mri-package --output /trusted/mri-work
python -m assistant.semantic mri-infer --input /trusted/mri-work --synthseg /trusted/pinned-SynthSeg --threads 2
python -m assistant.semantic mri-surfaces --input /trusted/mri-work
python -m assistant.semantic mri-review --input /trusted/mri-work
python -m assistant.semantic prepare --package /trusted/mri-package --output /trusted/mri-semantic \
  --source /trusted/original-mri.rrd --anatomy /trusted/mri-work/anatomy.json --allow-preview
```

Conversion only accepts the pinned original MRI whose DICOM patient coordinates
are verified. It reads original f16 VOLM texels, undoes the source's kji transpose,
stores exact f32 intensities, derives millimetre affine from the original volume
transform and converts patient LPS to NIfTI RAS. It verifies serialized intensities
and affine. Unknown volume orientation fails explicitly.

Inference processes the full source, internally at 1mm; no arbitrary anatomical
crop is used. Flip augmentation is disabled for the official fast configuration.
The model-grid mask is retained and resampled onto the exact original grid with
nearest-label sampling. Counts, bounds and centers are derived from the actual
integer mask. These hard-label volumes are not posterior soft-volume estimates.

Named English/Chinese region references, mask hash, original volume association,
patient and recording render transforms and model/review metadata enter the semantic graph.
`anatomy_regions` and `region_geometry(ref)` expose actual mask-derived surfaces
with at most 10,000 vertices/triangles and 2 MiB per response. Marching-cubes and
quadric-decimated surfaces are approximate display derivatives; no unmeasured
decimation error or calibrated confidence is invented. Geometry declares
`coordinate_space: recording_root` and millimetre units. The renderer applies the
existing volume view's source transform, never places these coordinates directly
in headset world space. Patient integer voxel centers and XR normalized texture
centers `(i+0.5)/dimensions` differ by half a voxel; separate patient and render
affines align the mask surface with actual recorded texels without changing
patient coordinates.

Structural alignment does not establish anatomical accuracy or patient
laterality review. A model result stays `unreviewed_model_inference`, and broad
`anatomical_regions` remains unavailable until independent review. The narrower
`anatomy_model_regions` capability can expose estimated regions with that
qualification. Source/overlay QC images are real rendered scientific data, not
fabricated brain illustrations. No absent QC network or clinical ground truth is
claimed.

## Validation

Preparation and analysis extensions are composed by trusted application startup
code. `SpecialistRegistry` collaborators receive a narrow preparation context and
their artifact input; `AnalysisRegistry` collaborators receive the source store
and validated arguments. Production defaults install the existing URDF, anatomy,
trajectory, statistics, threshold and XY implementations. Adding a collaborator
does not require changing the bundle pipeline or analysis dispatcher.

Registries are immutable. `extended(..., revision="implementation-and-config-v2")`
creates a separate registry and requires an explicit revision. Update that
revision when external collaborator code or configuration changes. Specialist
registry identity and supplied artifact content hashes participate in semantic
cache selection, including collaborators outside this package. `SemanticJobs`
accepts those trusted specialist collaborators and inputs at startup.
`RecordingQueries(analysis_registry=...)` injects trusted operators; each result
identifies its operator/revision and preserves the exact source binding. Model
requests cannot register collaborators, name Python modules/handlers, supply
unknown arguments, or replace production registrations.

Run the stdlib tests with `python3 -m unittest assistant.semantic.test_semantic
assistant.semantic.test_jobs assistant.semantic.test_mobile assistant.semantic.test_registries assistant.test_queries assistant.test_broker`.
`scripts/verify-local-assistant-knowledge.py` independently derives local-query
oracles from the verified SQLite source stores. The managed
`assistant-local-knowledge` test mode runs those cases through the production
portable reader, including original-row pagination, source rejection and asset
integrity. Explicit `assistant-standalone-live` acceptance uses the private local
credential file and real OpenAI calls; it is separate from offline tests and
never emits credentials, headers or raw provider errors.
Run `assistant.semantic.test_mri` in the scientific environment; asymmetric
phantoms verify axis/laterality preservation, affine roundtrips, grid rejection
and actual mask-boundary surfaces. Native preparer tests verify immutable job
publication and deterministic actual RRD exports. Keep actual dataset/model
qualification receipts outside Git under the external build/evidence directory.

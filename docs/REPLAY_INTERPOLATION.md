# Recording motion interpolation

Local Hand and Vehicle playback derives display motion between original samples.
Paused inspection, analytical queries, original resources and measurement clocks
retain their original latest-at behavior. A separate decimal presentation cursor
preserves fractional sequence indices, so Hand smoothing is not capped at the
30-index/second sample clock. This is presentation, not new evidence.

`prepare-motion-companions.py` creates bounded gzip companions and source/package/
store bindings from authenticated prepared packages. The materialization pipeline
runs it after producing the final package identities. Catalogue hashes authenticate
the compressed companion bytes. Runtime admission caps compressed input at 8 MiB,
expanded JSON at 32 MiB, intervals at 16,384, and mapped vertices at two million.
Old packages without a companion retain their existing playback behavior.

Hand's full 21-joint streams and 40 bone endpoints interpolate positions.
Point tiles spatially reorder their records: preparation recovers named joint IDs
from the authenticated full bone topology and uniquely matches each quantized
point to its original joint. Consecutive point arrays are never zipped by index. Partial
joint sets are held because the rendered compact array lacks joint slot IDs.
Named object annotations interpolate rigid root poses. Vehicle boxes are matched
to publisher identities using the retained source annotations, with unique
geometry correspondence required during preparation. Box corners follow linear
translation/dimensions and shortest-path quaternion interpolation. Disappearing
objects hold to the sample boundary rather than morph into a different object.

Interpolation stops at clears, source switches, unavailable brackets, pause and
buffering. Hand brackets are at most six sequence ticks; Vehicle boxes at most
one second; vehicle position anchors retain their existing 160 ms limit. Picking
owns a snapshot of derived positions until GPU readback completes. Labels, bounds
and subject anchors use the same presentation placement.

## Investigation: other point-based data

The retained packages and preparation code establish these different cases:

| Data | Existing correspondence | Appropriate next approach |
| --- | --- | --- |
| Stable named joints / tracked landmarks | Semantic point identity | Position interpolation, as used for full Hand joint streams |
| Static map or reconstruction points | Fixed geometry | Keep points fixed; interpolate their moving sensor/object pose |
| Hand and UR5 RGB-D surfaces | Calibrated pixel/ray address, not material-point identity | Offline motion estimation with occlusion-aware warping |
| Vehicle moving LiDAR | Changing, world-space returns; object-box identities are separate | Assign returns to tracked rigid objects, then interpolate actor poses |
| Unassigned LiDAR | No persistent return identity | Confidence-gated scene flow; retain original samples when correspondence fails |
| Radar | Per-return compensated velocity is retained in source preparation | First export velocity with calibration/time/frame semantics; investigate short bounded advection |

### RGB-D

`DepthProjection.SourcePixel` and the DPTH source-index/grid metadata recover the
original camera ray. That makes same-pixel depth interpolation technically easy,
but does not establish correspondence: a hand moving sideways replaces background
at that ray. Blending depth would draw an artificial surface between foreground
and background. Zero/invalid depth, depth edges and disocclusions also need explicit
handling, while RGB must follow the same warp as depth.

The useful experiment is an offline derivative from consecutive RGB-D observations:
bidirectional image flow or 3D scene flow, forward/backward consistency, depth-edge
rejection and visibility checks. Render intermediate surfels only where both views
support the correspondence; retain original samples elsewhere. Compare hand edges,
finger gaps and contact surfaces against held-out original frames. Preserve all
original depth values and identify the synthetic presentation separately.

Restoring omitted original Hand frames is the simpler fidelity baseline. The
current recipe retains every third frame and uses a nominal 30-index/second clock;
original capture timestamps are unavailable. Restoring all indices can provide
approximately 30 display updates/second under that clock, at the cost of larger
packages, more image/depth decoding and GPU uploads. Measure this baseline before
accepting synthesized surface motion.

### LiDAR and radar

`selection_nuscenes.py` transforms each selected scan into world coordinates,
partitions points using interpolated publisher boxes, and retains one second of
static history. The point arrays have neither stable identities nor equal counts.
Index-based or unrestricted nearest-neighbor interpolation would invent motion
between unrelated returns and can smear static geometry.

A bounded first experiment can use existing box tracks to assign isolated returns
to rigid actors, retain each point in actor-local coordinates, and move those
returns with the interpolated actor pose. Reject overlapping/ambiguous assignments,
human articulation, births/deaths and occlusions. A bounding-box assignment alone
is not verified surface correspondence. General untracked motion needs scene-flow
estimation, confidence and visibility masks; it should be prepared offline rather
than added to the headset frame loop.

The radar recipe retains `source_velocity_compensated`, but the display point
payload does not expose a velocity field. Before any advection, export its sensor
frame, units, calibration, timestamp and uncertainty. Velocity extrapolation is a
motion model, not interpolation between matched returns. Do not silently treat it
as measured intermediate geometry.

### Recommended follow-up

First compare denser original RGB-D playback against an offline confidence-gated
warp prototype. For Vehicle, prototype rigid actor-local LiDAR using the existing
box tracks. Assess visual artifacts, exact endpoint recovery, added storage,
preparation time, decoder/upload cost and physical-headset frame timing separately.
No surface synthesis or point advection is enabled by this implementation.


## Hand depth interpolation experiment

Set `RERUN_XR_HAND_DEPTH_INTERPOLATION=1` before launching the Unity Editor
to try the prototype in bundled Hand playback. It uses two existing GPU depth
buffers from normal playback. An unavailable or incompatible next sample leaves
the recorded surface visible. The blend adds no samples, motion files, resource
requests, uploads, or admission conditions. Pause and seek retain exact depth.

The shader checks the centre and four neighbouring camera rays in both samples.
It blends along the shared ray when the depth change and each local depth step
are at most 20 mm. Changing rays, invalid depth, and detected edges hold their
recorded positions. Picking evaluates the same surface and keeps the buffers
alive until its GPU result returns. Colour uses the current sample.

The Unity entry point `RerunXR.Spikes.Editor.HandDepthInterpolationVerification.Run`
compares matching on/off captures with `RERUN_XR_UI_EXAMPLE_ROOT` set to the
prepared examples directory. The prototype is opt-in pending a visual and
GPU cost assessment.

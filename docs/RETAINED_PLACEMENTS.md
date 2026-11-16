# Independent retained placements

Build hashes and acceptance counts on this page record the original feature
milestone. See [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for
the latest inspected runtime, catalogue and APK.


Geometry and its transform owners have separate source clocks. Lowering point,
mesh, image or depth delivery does not lower the transform clock implicitly.
Tree transforms, pinhole calibration and coordinate-frame owners use their own
deterministic sampling grid and per-entity overrides. Local instance poses remain
a separate family, shown as “Instance poses” in the inspector.

The `retained_placements` minor-1 extension requires `instance_poses`. Legacy
clients retain the existing layouts. Negotiating clients receive canonical source
geometry with placement metadata; transform-only updates reuse immutable blobs.
Source entity IDs stay stable across views. Clears terminate retained lifetimes,
and invalid frames keep explicit diagnostics until valid calibration returns.
Singular transforms do not require recovering canonical data through an inverse.

Indexed replay loads the exact selected owner rows and retained geometry rows,
including clear ancestry and annotation dependencies. These internal dependencies
do not expand visible view membership. Inspection reports the delivered owner's
actual component query time while retaining the captured scene cursor and source
credentials. Reverse and repeated seeks use the same original clocks and rows.

Verification uses a labelled authored fixture for precise independent-rate,
clear and GPU checks, plus the original user-provided Go2 recording for actual
transform-owner clocks, unchanged robot-body LINE bytes and production rendering.
The Go2 recording is not redistributed. Use
`scripts/verify-placement-replay.py` with the original file and an independently
exported pinned-Rerun transform oracle, then run
`PlacementReplayVerification.Run` and `Go2PlacementReplayVerification.Run` in Unity.
Set `RERUN_XR_PLACEMENT_SOURCE` and `RERUN_XR_PLACEMENT_REFERENCE` to the fixture
and oracle respectively. Build with `WalkingSkeletonBuild.PlacementAndroid` and
run `scripts/verify-placement-package.py` against the APK and build log.

Software acceptance passes: 463 Rust tests (16 ignored), formatting, strict
Clippy, managed checks, 14 Python checks, all eleven M2 and seven M5 renderer
cases, and ten portable loopbacks. The authored fixture passes 60 geometry checks
and five GPU payload checks. Original Go2 replay passes three wire/Unity seeks
with 5,124 source pixels and unchanged robot-body LINE identity.

ROS expectations use the original recorded TF row at each delivered owner's
query time. A 50 Hz source capped at 30 Hz delivers a deterministic 25 Hz grid;
comparing against a newer cursor-time TF row would test a different placement.
`scripts/verify-ros-transform-clocks.py --export-only` recreates the checksum-bound
4,611-row original SQLite/CDR oracle. Source cardinalities, 96 original-ray
comparisons, the 0.5 mm tolerance and production GPU checks remain enforced.
The separately authored static laser calibration remains labelled as such.

The fresh signed ARM64 package and retained baseline/table/connectivity checks
pass. APK SHA256:
`29fceb8e39320e17028a39e293d0b6daa202b94c96c5fe052a6b75e52f671a29`.
Physical headset
refresh, stereo correctness, upload throughput and thermal behavior remain
separate hardware gates.

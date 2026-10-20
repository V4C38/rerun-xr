# ROS MCAP supplemental conversion

The pinned upstream revision is `da3164fcb09437b5b32375460a8626cd3f960ddd`.
The normal MCAP importer and its existing Foxglove/ROS lenses run first. This
module adds bounded LaserScan, Marker and MarkerArray conversion into that
**same recording StoreId**, retaining upstream converted data and raw channels.
It does not register these conversions in the upstream `re_lenses` registry.
This is an explicit compatibility adaptation of brief §4.2.

## Why a supplemental pass

At this revision, `re_importer::importer_mcap::McapImporter` exposes builders for
raw fallback, topic/time filters and recovery. Its `emit_chunks` method constructs
`DecoderRegistry::all_builtin` internally and accesses private `lenses_for` /
`build_lenses` methods. There is no public lens or decoder registry injection
method. Public `mcap_lenses` builds the standard upstream lenses;
`register_custom_importer` adds another importer rather than extending the
existing MCAP importer. The relevant pinned sources are:

- `crates/data_flow/re_importer/src/importer_mcap/importer.rs`
- `crates/data_flow/re_importer/src/importer_mcap/lenses/mod.rs`
- `crates/data_flow/re_importer/src/lib.rs`
- `crates/data_flow/re_mcap/src/decoders/mod.rs`

Marker conversion additionally needs recording-wide event ordering, cross-channel
TF lookup, replacement generations, namespace deletion and future expiry clears.
Ordinary chunk-local transforms in a parallel import pipeline cannot supply that
ordering. The supplemental pass first gathers TF and bounded marker events, then
emits deterministic lifecycle rows and scans. Frozen markers resolve TF at their
source stamp; frame-locked markers retain their coordinate frame. Querying the
result forward, backward or repeatedly uses normal recording semantics.

## Data and resource boundaries

The local CDR1 reader validates encapsulation, byte order, alignment, strings and
sequence counts before allocation. Unsupported or malformed channels remain
visible diagnostic cards. Original message-log, message-publish and header clocks
are preserved; automatic SDK log-time/log-tick injection is disabled for the
supplemental recorder. No network resources are fetched for marker meshes or
textures. Local resources require the configured resource root.

A checksum-bound author calibration sidecar may supplement a missing static edge.
It never overrides a recorded edge and is identified as author calibration rather
than recorded TF. Genuine missing transforms remain diagnostics. Synthetic parser
and lifecycle fixtures test software behavior; they do not replace authentic
recording acceptance evidence.

## Authentic scan calibration and origin

The real localization tutorial MCAP has 662 LaserScan messages and recorded
`odom`→`base_link` transforms, but no recorded laser extrinsic. Its original author
publishes `base_link`→`laser` translation `[0.085, 0, 0]` metres and yaw `3.14`
radians (retain that exact value, rather than replacing it with pi):

`https://raw.githubusercontent.com/christiaantheunisse/localization-with-ROS/40a8a3da2813b5e3185f5d67f146fbca1b954614/slam_tutorial/launch/slam_launch.py`

The source file SHA-256 is
`2ca524b5ddff84cb5c93f4115ba8a7da4223a9ee8a4815be69a6999d6d0f58fc`.
The corpus sidecar binds this MIT-licensed source to MCAP SHA-256
`a68faf0125fdfda087bc2eb28fac35e056c0f04b3cdcef1fcb74c44f5f6a926f`.
The app exposes the sidecar as a provenance card. This calibration is supplemental
original-author evidence, not a recorded TF sample.

When the TF graph has exactly one root, that named root is explicitly designated
as the display origin by an identity frame anchor. This chooses coordinates; it
does not estimate any relationship between sensors. Multiple disconnected roots
are not merged. Header-stamp and recorder clocks remain distinct: this corpus's
sensor clock differs from its recorder clock by approximately 29 days. Current
spatial transforms use the selected recorder cursor; frozen marker lookup uses
its explicit source stamp.

The separate authentic EgoViz corpus proves ADD/DELETE MarkerArray behavior.
It contains no LaserScan and no finite-lifetime/DELETEALL events. Those final
cases have synthetic software regression coverage and remain named authentic
recording-evidence gates.

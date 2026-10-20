# ROS Marker CDR goldens

`produce.py` is an independent Python standard-library producer for ROS 2 CDR1
encapsulation and alignment (relative to the four-byte encapsulation header).
It produces eight byte vectors: little/big endian, classic/modern declared
Marker schema, and Marker/MarkerArray envelopes. Regenerate with
`scripts/dev run -- python3 tests/fixtures/ros-markers/produce.py`.

The modern schema explicitly contains `texture_resource`, compressed texture,
UV coordinates, and `mesh_file`; the classic schema omits those fields. The
reader selects fields from the actual recorded schema definition rather than
trying to infer a schema version from payload bytes. Every vector carries a
negative marker ID, slash-containing namespace, nanosecond timestamp and
lifetime, per-point RGBA, and a frame-locked pose.

Rust tests independently assert decoded values, reject nonpadding truncations
without partially admitting events, and validate generation-safe replacement,
DELETE, namespace/topic DELETEALL and exact positive-lifetime expiry. These are
synthetic regression fixtures. They are not evidence of corresponding events in
an authentic recording.

Converted markers preserve original `message_log_time`,
`message_publish_time`, and `header_stamp` clocks, alongside receipt/publish
aliases. Positive lifetimes are scheduled on original receipt time and mapped
by the same exact integer duration onto each clock. Marker source paths include
losslessly escaped original topic and namespace and signed marker ID; changing
a marker type first recursively clears the old archetype and asset children.

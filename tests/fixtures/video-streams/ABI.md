# Negotiated video replay

`video_streams` requires binary minor 1. The existing 16-byte VSMP prefix is
unchanged: stream ID u32, codec u8, keyframe u8, zero u16, source PTS i64.
Codec IDs 0/1/2 remain H.264/H.265/AV1. IDs 3/4 are VP8/VP9 and are rejected
by minor-0 encoders/readers. Samples arrive in decode order; PTS is not an
ordering requirement for MP4 assets containing B-frames.

Before samples, `video_stream` announces `stream_id`, stable source `entity_idx`,
canonical `view_id`, `codec`, `width`, `height`, `timescale`, `pts_origin`,
`target_pts`, `csd0`, `csd1`, `color_matrix`, and nullable `full_range`.
Codec configuration is decoder-ready bytes, represented as JSON byte arrays
(or base64 strings accepted by the portable reader). It is not an MP4 stsd
box. Matrix is `bt601`, `bt709`, or `unspecified`; decoder output metadata is
authoritative. Missing color metadata must not be represented as known.

PTS retains exact native source ticks. Temporal `timescale` is ticks/second;
zero explicitly means a sequence timeline without a recorded frame rate.
Relative decoder microseconds are integer `(PTS-origin)*1_000_000/timescale`,
truncated toward zero. Sequence ticks map one-to-one to decoder ordering
units and do not claim a frame rate. Source epochs never pass through floats.
The declared timescale is bounded by 10^12 and conversion overflow is rejected.

A source decoder is shared across visible view instances. Every reset/seek
uses a fresh nonzero stream ID. `video_target` updates a persistent generation's
source cursor. `video_stop` cancels it; late packets from known cancelled
IDs are ignored. Packets for never-configured IDs are malformed. The first
sample in a generation must be a keyframe. For a source seek, encoded delivery
starts at the preceding keyframe while presentation follows the authoritative
target; seeking must not display a lookahead frame in the future.

The binary header's `blob_id` is `(stream_id << 32) | ordinal`, where ordinal
starts at one and increases consecutively in decode order. These are transient
sample IDs, never immutable blob-cache entries. The header's entity index must
match the configured source entity.

Each stream has at most 32 unacknowledged samples and 8 MiB of unacknowledged
binary bytes (including the 40-byte frame/prefix). A sample exceeding that
window is rejected. `video_ack {stream_id,sample_id}` is sent only after the
decoder consumes encoded input. Receiving or presenting a frame does not
release credit. Duplicate/stale acknowledgements do not grant more credit.
Owner-side acknowledgement pumping continues while paused. Server pending
continuations are additionally bounded by 4096 samples / 64 MiB.

`video_end {stream_id}` follows all samples at source EOF. The client drains
its encoded queue before flushing decoder reorder buffers. EOF does not
remove the last complete displayed frame. Future lookahead output remains
bounded and must not advance presentation beyond the source cursor.

`produce.py` creates independent Python `struct` byte vectors for all five
codecs, nanosecond epoch precision, negative PTS, and malformed reserved bytes,
keyframe flags, codec IDs, and legacy-version gating.

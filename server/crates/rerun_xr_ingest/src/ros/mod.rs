//! Custom ROS 2 CDR lenses supplement the pinned upstream MCAP importer.
pub mod cards;
pub mod cdr;
pub mod import;
pub mod marker_geometry;
pub mod markers;
pub mod scan;
pub mod tf;
pub const SOURCE_COMPONENT: &str = "rerunxr.ros_source";

/// Borrowed original MCAP payload; timestamps remain exact signed nanoseconds.
pub struct RawRosMessage<'a> {
    pub topic: &'a str,
    pub schema: &'a str,
    pub schema_definition: &'a str,
    pub log_time: i64,
    pub publish_time: i64,
    pub data: &'a [u8],
}

/// Lossless path segment escape: namespace separators and punctuation never alias.
pub fn path_segment(value: &str) -> String {
    if value.is_empty() {
        return "%00".into();
    }
    let mut result = String::new();
    for byte in value.as_bytes() {
        if byte.is_ascii_alphanumeric() || matches!(byte, b'_' | b'-') {
            result.push(char::from(*byte));
        } else {
            use std::fmt::Write as _;
            write!(&mut result, "%{byte:02X}").unwrap();
        }
    }
    result
}

/// Preserve pinned MCAP receipt/publish clocks and expose explicit ROS header clock.
pub fn set_times(
    recorder: &re_sdk::RecordingStream,
    log_time: i64,
    publish_time: i64,
    header_stamp: i64,
) {
    for (name, value) in [
        ("message_log_time", log_time),
        ("message_publish_time", publish_time),
        ("log_time", log_time),
        ("publish_time", publish_time),
        ("header_stamp", header_stamp),
    ] {
        recorder.set_time(
            name,
            re_log_types::TimeCell::from_timestamp_nanos_since_epoch(value),
        );
    }
}

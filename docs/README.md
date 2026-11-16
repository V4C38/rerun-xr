# Documentation

The current development catalogue is Go2, nuScenes, HO-Cap, UR5e, MRI and
MASt3R-SLAM. Start with the guides below; older milestone evidence retains its
original source/build identity. A successful development build does not clear
unresolved dataset rights or establish physical-headset qualification.

## Start here

- [Development](DEVELOPMENT.md)
- [Architecture](ARCHITECTURE.md)
- [Connecting a headset](CONNECTIVITY.md)
- [Headset interaction](HMD_INTERACTION.md)
- [Bundled examples](BUNDLED_EXAMPLES.md)
- [Faster bundled recording loading](EXAMPLE_LOADING.md)
- [Six-recording app integration](SIX_RECORDINGS_INTEGRATION.md)
- [Six-recording copyright and release audit](SIX_RECORDINGS_RIGHTS.md)

## Builds, verification and preparation

- [Android development builds](ANDROID_BUILD_CONFIGURATION.md)
- [Optional workspace launcher](EXTERNAL_WORKSPACE.md)
- [Host distribution](HOST_DISTRIBUTION.md)
- [UI implementation and regression checks](UI_REGRESSIONS.md)
- [Semantic recording preparation](SEMANTIC_PREPARATION.md)
- [Ordinary source importing](SOURCE_IMPORT.md)
- [SDK producer compatibility](SDK_COMPATIBILITY.md)

## Presentation and interaction

- [Saved workspace settings](presentation-settings.md)
- [Headset playback performance](HMD_PERFORMANCE.md)
- [XR recording browser](RECORDING_BROWSER.md)
- [Independent retained placements](RETAINED_PLACEMENTS.md)
- [Calibrated camera views](CAMERA_LOOK_THROUGH.md)
- [Recorded Audio views](AUDIO.md)
- [Source-bound navigation goal feedback](GOAL_FEEDBACK.md)
- [Linked point selection and hover](POINT_HIGHLIGHTS.md)
- [Native spatial presentation parity](SPATIAL_PARITY.md)

## Protocol and data reference

- [Plain connectivity for rerun-xr/1](PROTOCOL_CONNECTIVITY.md)
- [Network delivery](NETWORK_TRANSPORT.md)
- [Robot controls and linked playback](PROTOCOL_CONTROLS.md)
- [GeoMap negotiated extension](PROTOCOL-GEO.md)
- [Recorded categorical component mappings](COMPONENT_MAPPINGS.md)
- [Indexed replay of concatenated RRD streams](CONCATENATED_RRD.md)
- [Recorded line and arrow radii](LINE_RADII.md)
- [Prepared dataframe table contract, version 1](OFFLINE_TABLE_CONTRACT.md)
- [Recorded dataframe tables](TABLE_REPLAY.md)
- [StateTimeline and BarChart feature](STATE_TIMELINE_BAR_CHART.md)
- [Persistent recording resources](PERSISTENT_RESOURCE_CACHE.md)
- [Connection recovery](TRANSPORT_RECOVERY.md)
- [Negotiated binary transport compression](ZSTD_TRANSPORT.md)

## Assistant and investigation records

- [Recording assistant](AI_ASSISTANT_IMPLEMENTATION.md)
- [Recording exploration by the AI sphere](assistant-recording-exploration.md)
- [UR5e floating selection box](ur5-selection-box-investigation.md)

## Historical selection records

- [Seven-recording external preparation](SEVEN_RECORDINGS_PREPARATION.md)
- [Seven-recording source and rights qualification](SEVEN_RECORDINGS_RIGHTS.md)

## Other references

- [Wire protocol](../PROTOCOL.md)
- [Assistant worker setup](../assistant/README.md)
- [Recording regression corpus](recordings/README.md) — separate from bundled examples
- [README screenshot provenance](images/README.md)
- [Third-party notices](../THIRD_PARTY_NOTICES.md)

The current inspected runtime is `0489bcb` (November 16, 2026). Its
[integration record](SIX_RECORDINGS_INTEGRATION.md) pins the APK and review media.
A later documentation commit does not rebuild or relabel that runtime.

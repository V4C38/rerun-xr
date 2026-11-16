# Architecture

Rerun XR has two replay paths. The Rust host ingests recordings or live SDK data, queries source rows, and delivers bounded scene/resource updates over plain LAN WebSockets. Prepared recordings use indexed local packages on the headset. Both feed the portable .NET session and Unity presentation layer.

- `server/crates`: ingestion, protocol, preparation, replay, connectivity and the native server.
- `clients/unity/Packages/com.rerunxr.client`: portable session, transport, package readers and replay scheduling.
- `clients/unity/Assets/RerunXRUnityClient`: Unity rendering, interaction and Android build integration.
- `assistant`: optional host-side model broker, speech and semantic preparation.
- `native`: image/video decoder integration.
- `tests` and `scripts`: shared fixtures, regression checks and build tooling.

[Protocol](../PROTOCOL.md) defines wire formats. [Development](DEVELOPMENT.md) covers builds and tests. [Host connection](CONNECTIVITY.md) covers direct QR/PIN location and plain WebSocket transport. [Bundled examples](BUNDLED_EXAMPLES.md) records example provenance.

Pinned bundled packages authenticate indexed metadata/state before use and resources on demand; generic imports retain full verification. Archive integrity is separate from network authentication. The optional assistant gateway supplies a configured bearer credential to its loopback worker; the headset connection has no certificate or pairing approval. See [loading](EXAMPLE_LOADING.md) and [assistant setup](../assistant/README.md).

Source timestamps, immutable resource identity and bounded residency apply across both replay paths. Presentation stages complete replacements while retaining the displayed front; controls and source changes revoke obsolete work. Provider-specific behavior and limits are described in the adjacent reference documents.

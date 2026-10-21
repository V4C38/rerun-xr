# Connectivity additions to rerun-xr/1

The existing minor-0 and minor-1 binary payloads are unchanged. Bootstrap uses
bounded HTTPS JSON. Canonical WebSocket path is `/rerun-xr`; `/ws` remains a
compatibility alias. Secure sessions require token **and** the exact host identity:

```json
{"type":"hello_request","protocol":"rerun-xr/1","token":"<private>","host_identity":{"server_id":"<32 hex>","source_id":"<64 hex>","certificate_sha256":"<64 hex>"},"client":{"device":"<at most 64 UTF-8 bytes>"},"ts_client":0}
```

Secure `hello` includes the identical `host_identity` object. The client validates
it before publishing Hello or any capabilities. Certificate validation is pinned
to SHA-256 of the actual leaf DER and its validity interval. Discovery metadata
never supplies trust by itself. Plain loopback compatibility has null/absent host
identity and retains the previous explicit-token handshake.

## Bootstrap

- `GET /connect/info`: `{protocol,version:1,identity,name,pairing:"host_confirmation"}`.
- `POST /pair/challenges`: `{pin,client_name,client_commit}` →
  `{id,identity,server_commit,expires_in_seconds}`.
- `POST /pair/challenges/{id}/reveal`: `{client_nonce}` → `{id,server_nonce}`.
- `POST /pair/challenges/{id}/poll`: `{client_nonce}` → `{state:"pending"}`;
  after trusted host approval, one response is
  `{state:"approved",identity,token}`. Subsequent consumption/expiry fails.

All identities/nonces/commitments are canonical lower-case hex. Nonces and hashes
are 32 bytes; run/challenge IDs are 16 bytes. The transcript is the concatenation
of UTF-8 fields, each preceded by its UTF-8 byte length as u32 little-endian:

1. `"rerun-xr-pair-v1"`, operation label, server_id, source_id, certificate_sha256;
2. client commitment adds client_nonce with label `"client-commit"`;
3. server commitment adds challenge_id, server_nonce with label `"server-commit"`;
4. comparison adds challenge_id, client_nonce, server_nonce with label `"comparison"`.

Commitments are SHA-256 hex. Comparison takes the first four hash bytes as a
big-endian u32, modulo 1,000,000, formatted with six decimal digits. Each peer
commits before it learns the other nonce. The headset compares the displayed code
with the trusted host page; the host approves with its local CSRF-guarded endpoint.
The independent Python-produced transcript fixture is in
`tests/fixtures/connectivity/pair-transcript.json`. This is this protocol's explicit
commit/reveal construction, not a claim of compatibility with another pairing RFC.

The host issues a complete credential URI:
`rerun-xr://HOST:PORT?token=...&fp=...&server=...&source=...`.
Unknown/duplicate fields, userinfo, fragments, other paths and malformed identities
are rejected. Only a trusted QR/status screen or explicit verified pairing should
supply it. It must never be included in telemetry, mDNS, logs or persisted history.

## Discovery and status

mDNS service `_rerun-xr._tcp.local.` has TXT `protocol`, `server`, `source`, `fp`,
`tls=1`, `path=/rerun-xr`, `name`; it contains no token or PIN. The managed browser
uses PTR/SRV/TXT/A/AAAA with bounded compression parsing, expiry and endpoint
inventory. The optional Spectacles relay publishes only IP/port; its assigned PIN
becomes the host pairing PIN, while the private refresh key stays on the host.
Relay discovery still requires the committed comparison and host approval.

Loopback-only status endpoints are `/`, `/api/status`, `/api/qr.svg`,
`/api/clients/{id}/rates?offset=...&limit=...`, and guarded local approval/rejection
endpoints. Status rate rows carry entity/view IDs, source path, rate class,
source/delivered rates and **string or null** `sample_time`. Limits: 16 sessions,
4 MiB immutable status scene per session, 2 Hz publication, 128 rows per rate page,
8 pending challenges and 60-second challenge expiry. Status source inventory has
at most 256 displayed store IDs plus its actual total count. The memory gauge
names charged reservations rather than RSS; unavailable measurements remain
explicit. Source strings must be assigned using DOM `textContent`.

## Live static startup

`@static_navigation` is a derived, query-only sequence cursor with range `[0,0]`,
zero playback rate and explicit navigation metadata; it is never a recorded time
column. No timeline density is generated for it. A live recording can initially
contain only static data. Its first real source clock replaces the navigation
cursor without changing source IDs, subscriptions, visibility or manual rates.
The new `recording_update` catalog precedes its exact native `time`/`scene` facts.
Original EntityDb clock/row inventories remain untouched. The client accepts the
single explicitly tagged navigation entry, rejects it mixed with real clocks, and
preserves native i64 precision when real clocks arrive.

### Unity transport compatibility

Verified connections use per-connection SslStream leaf validation, TLS1.2 and a
bounded RFC6455 HTTP upgrade (8KiB,10seconds), followed by the framework WebSocket
framing implementation. No global trust callback is installed. Unrequested
extensions/subprotocols, duplicate or invalid accept values and incomplete or
oversized headers fail before the authenticated hello. Cancellation/disposal
owns and closes the TLS/TCP connection even during handshake.

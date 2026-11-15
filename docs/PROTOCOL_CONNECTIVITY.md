# Plain connectivity for rerun-xr/1

The existing scene protocol, binary payloads and capability negotiation remain
`rerun-xr/1`. Connections are ordinary WebSockets on
`ws://HOST:PORT/rerun-xr`; `/ws` is an alias. Local auxiliary services use HTTP.
There is no TLS, authentication, pairing or approval phase.

## Locator interfaces

A QR/deep link is exactly `rerun-xr://HOST:PORT`, with no token, fingerprint,
query, capability or bootstrap path. `ConnectionTarget` parses it directly into
the canonical WebSocket endpoint and its `HttpOrigin`. QR connection sends no
HTTP bootstrap request. Manual address and discovered hosts produce the same
target. Saved host origins from the old HTTPS UI are migrated to HTTP addresses,
without preserving any credentials.

PIN lookup uses the existing locator API: register `{ip,port}` at `POST /v1/pins`,
receive the six-digit PIN and private registration-management key, renew and
remove that registration through the existing service, and resolve a PIN with
`GET /v1/pins/PIN` returning `{ip,port}`. The registration key belongs only to the
host-to-locator service. The XR host does not validate the PIN or require it on a
WebSocket connection. Only a currently registered PIN is shown to users.

## Immediate session admission

The client opens WS and sends its ordinary hello, for example:

```json
{"type":"hello_request","protocol":"rerun-xr/1","max_minor":1,"client":{"device":"RerunXR headset"},"ts_client":0}
```

A valid hello is admitted immediately, subject only to protocol, resource and
connection bounds. Legacy extra token/host-identity fields do not grant or deny
admission. No credential is needed. The host's hello may retain functional
`host_identity:{server_id,source_id}` for source/cache/run identity; it contains no
certificate fingerprint and is not a trust challenge. Cache keys use endpoint
and received source/store identity rather than a certificate.

Go2 camera WS uses `/go2-camera` on the same host, without authentication fields.
Its parent-session ticket and source/capture/reacquisition generations remain
routing and correlation requirements: frames must reach the correct active XR
session. Headset assistant HTTP requests likewise need no bearer token. Private
host-to-worker credentials and external API keys are outside this LAN protocol.

## Ownership and deadlines

There is one pending connection attempt per UI owner. PIN lookup is bounded to
five seconds, then socket plus hello to ten seconds. QR skips lookup. Cancel,
back, replacement and shutdown dispose pending transports and retire their
operation generation. A late callback cannot publish into a newer session.
Failure returns control with an explicit error; no approval polling or automatic
QR retry loop exists. Runtime recovery remains separate and cannot replay robot
goals or revive a retired source generation.

## Removed interfaces

Remove `/connect/info`, `/pair/qr`, challenge/reveal/poll/approval/rejection routes,
credential-bearing/compact-bootstrap QR forms, certificate generation/validation,
custom pinned TLS WebSockets, pairing transcript types and headset auth tokens.
Remove `--tls` and pairing configuration rather than retaining a selectable
second mode. Rebuild host and APK together; an old pairing APK is not a supported
client for this connection UI.

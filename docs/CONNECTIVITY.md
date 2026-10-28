# Connecting a headset

Run the host against a recording, SDK proxy, or local SDK ingress:

```sh
rerun-xr-server --file recording.rrd --paging-cache /external-ssd/rerun-xr-cache
rerun-xr-server --connect rerun+http://127.0.0.1:9877/proxy
rerun-xr-server --serve 127.0.0.1:9877
```

The headset listener defaults to `0.0.0.0:9880`. LAN connections use TLS. Open the
printed **loopback-only** status URL on the host. The status page displays the
current six-digit PIN, temporary QR code, source inventory, clients, charged
memory and paginated source/delivered rates. Source timestamps are decimal
strings so browser JavaScript cannot round nanosecond clocks.

On startup, a compact main menu offers **Connect to Rerun** and **Local replays**.
The small **Menu** button remains available during replay. It reopens navigation
without closing the current recording; **Back to replay** returns to it. Choose
another local recording or connect to a host from this menu without restarting
the app. Expanded pages provide a **Main menu** action.

Choose **Connect to Rerun**, then select a discovered or recent host to send a
connection request without entering a PIN. Compare its code and approve the
request on the Mac status page. An older host that does not advertise direct
pairing still requires manual pairing. You can also enter the
host address and PIN, use **Find host by PIN** when the host has explicitly enabled
the optional relay, or scan the QR code on the trusted host screen. IP entry has
an on-screen keyboard; copying a complete connect code is also supported. Recent
hosts remember addresses for this app run; credentials are never saved with them.

For PIN pairing, compare the six-digit comparison code on both devices and approve
it on the trusted host status page only when they match. The host and client first
commit to independent random nonces, then reveal them. Their comparison binds the
run ID, source identity and actual TLS certificate. The token is released only
after host approval and a matching reveal. A challenge expires after 60 seconds;
its credential grant can be consumed once. A new host run has a fresh token and
certificate. Old QR codes and paired credentials therefore fail closed.

QR scanning requests camera permission only after **Scan QR code**. It reads one
bounded frame per second, reuses its buffers and permits one decode task at a
time. A missing camera, denied permission or an unsupported camera mode gives a
visible IP/PIN/paste alternative. A verified complete `rerun-xr://` connect code
can also open the Android app through its intent handler. Treat connect codes as
credentials: do not post them or include them in logs.

The six-digit PIN itself is not a TLS fingerprint. mDNS and the optional PIN relay
locate the host; they do not authorize it. The manual pairing comparison or a QR
code obtained from the trusted host supplies that decision. TLS validation is
pinned per connection. No process-wide certificate bypass is installed.

## Host options

- `--bind IP:PORT`: headset listener; defaults to `0.0.0.0:9880`.
- `--tls`: also enable TLS and the pairing status page on a loopback listener.
- `--status-bind 127.0.0.1:9881`: local status listener; remote binding is rejected.
- `--advertise-host IP_OR_ASCII_NAME`: override the advertised address when route
  selection is unsuitable, for example with several network interfaces.
- `--host-name NAME`: display name, bounded to 96 UTF-8 bytes.
- `--no-discovery`: disable mDNS publication.
- `--pairing-relay https://spectacles-ip-relay.johannestscharn.workers.dev/`:
  explicitly register the host IP/port with the existing Spectacles PIN locator.
  The relay receives no RerunXR token or certificate. Registration retries are
  bounded, refresh is every 30 seconds and shutdown withdraws the locator.

The terminal QR is printed only to an interactive terminal. Redirected output
contains public listener/status addresses, never the pairing token or QR URI.
The local status page remains available when no terminal QR is printed.

Existing local verification clients can use a plain loopback `--bind` with an
explicit `RERUN_XR_TOKEN` (24–256 printable ASCII bytes). Remote plain WebSockets
are rejected. `/ws` remains a compatibility endpoint; the canonical endpoint is
`/rerun-xr`. Secure sessions require the source/run/certificate identity in their
hello in addition to the token. Do not use local compatibility mode for a headset.

## Bounds and shutdown

There are at most 16 upgraded WebSocket sessions and 16 pending secure HTTP/TLS
connections. TLS/hello operations have deadlines; unauthenticated clients cannot
hold a source extraction indefinitely. Pairing admits eight pending challenges,
five attempts per IP per minute, and 30 attempts globally per minute. Host status
keeps one immutable scene snapshot of at most 4 MiB per client, publishes at most
2 Hz, and returns at most 128 rate rows per request. It never queries source data
in response to a browser request. Source paths and names use `textContent`, never
HTML interpolation.

TLS/status reserve 96 MiB from the existing process-wide paged or live source
budget before opening listeners. The reservation includes the 16 snapshots and
bounded HTTP/TLS/serialization scratch, and remains held while any status/session
owner can retain those allocations. Admission failure is explicit; this does not
increase the configured process budget. The status memory gauge reports charged
source/application reservations, not operating-system RSS. Legacy eager loading
without a shared source budget is labelled unavailable rather than represented
as a complete process-memory measurement.

Ctrl+C and Unix SIGTERM cancel listeners and every session and drain them for a
bounded time. The optional robot adapter must invalidate/wake its priority Stop
before network/source cancellation, then await its own bounded shutdown. Discovery
and relay registrations are withdrawn. Live source joins and runtime shutdown are
bounded; a stalled component produces an explicit shutdown error.

## Verification boundary

Automated checks exercise the original Rust mDNS publisher against the production
managed UDP browser; independent committed-pair transcript and QR-pixel fixtures;
actual Rust TLS/HTTP pairing and production C# WebSocket authentication; rejection
of wrong PIN, token, leaf, source and mismatched hello; cancellation, bounded
admission, original-source replay/status and SIGTERM with an open session. Unity
helpers exercise the production camera-frame conversion, visible wizard pixels,
real pointer typing, PIN approval and ordinary-source workspace connection. A
fresh Android package must include the QR decoder, its Apache-2.0 license,
optional camera permission, multicast permission and connect-code intent.

Physical PICO camera/passthrough access, Android permission behavior, multicast
across the actual Wi-Fi network, certificate callbacks under IL2CPP, stereo,
headset ergonomics and device/network performance remain explicit hardware gates.
A software proof or signed package does not satisfy them. Store submission,
distribution packaging and persisted layouts remain separate release work.

Memory admission remains transactional. The status page distinguishes
`budget_too_small` when requested work plus the known persistent TLS/status
reservation already exceeds the configured limit, from
`shared_budget_pressure` when current resident leases prevent admission. The
latter does not promise that retry alone will succeed: some source combinations
require smaller public delivery caps or a larger explicitly configured budget.
The host never raises the source budget automatically. A footerless recording
that uses eager compatibility reports source memory accounting unavailable,
rather than presenting its paging cache reservation as complete eager usage.

The Unity runtime uses a separate TLS stream for each verified connection because
Unity Mono's built-in WebSocket ignores its certificate validation callback. The
stream validates the paired leaf and its validity dates, uses TLS1.2, bounds the
HTTP upgrade to8KiB/10seconds, and delegates framing to the standard WebSocket.
It never changes global certificate trust. Disposing or cancelling a session
closes an incomplete TLS handshake and its owned TCP socket.

Software acceptance passes original Go2 and TUM TLS/PIN sessions, incorrect
certificate/token/source rejection, actual Unity wizard/pointer/QR/UI/workspace
checks, portable loopbacks and a fresh signed ARM64 IL2CPP package. Physical
camera permissions, on-device TLS, Wi-Fi/mDNS/relay reachability and headset
performance remain unverified.

### Direct requests from discovered hosts

`GET /connect/info` advertises `direct_pairing: true`. Such hosts accept
`POST /pair/requests` with the existing challenge body and an empty `pin`.
The PIN is unnecessary when the address is already known. Commitment/reveal,
TLS/source identity binding, 60-second expiry, shared rate/pending limits,
trusted-host approval and one-use credential grants remain required.
`/pair/challenges` retains its original PIN validation for manual/relay pairing.
Discovery and recent-address entries never grant credentials by themselves.

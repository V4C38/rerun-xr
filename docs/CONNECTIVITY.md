# Connecting a headset

Start the host against a recording, SDK proxy, or local SDK ingress:

```sh
rerun-xr-server --file recording.rrd --paging-cache /external-ssd/rerun-xr-cache
rerun-xr-server --connect rerun+http://127.0.0.1:9877/proxy
rerun-xr-server --serve 127.0.0.1:9877
```

The headset listener defaults to `0.0.0.0:9880`. Open the printed local status
page, normally `http://127.0.0.1:9881`, on the computer. Connect the headset to
the same LAN, open **Connect to Rerun XR Desktop**, then:

- **Scan QR code:** scan the computer's QR. It contains the address directly;
  the app immediately opens the connection.
- **Enter PIN:** enter the six-digit PIN shown on the computer. The existing
  Spectacles/DimOS locator returns the address and the app immediately connects.
- **Enter address:** optional manual fallback, with no PIN required.

No certificate check, authentication token, comparison code, or computer-side
approval is involved. The local connection uses ordinary HTTP/WebSocket.
The host accepts valid XR clients immediately. Source selection and recording
loading follow the ordinary session handshake.

PIN registration starts automatically. The computer shows **Getting PIN…** until
registration succeeds. A PIN is displayed only while its locator registration is
usable. If the locator is unavailable, use QR or address entry; both work without
Internet access. The public locator uses its ordinary HTTPS service, receives
only the host IP and port, and is not a data relay or admission authority.
Registration is renewed while the host runs and removed on shutdown.

QR scanning requests camera permission only after choosing Scan. Denied camera
permission leaves PIN and address available. A `rerun-xr://HOST:PORT` link can also
open the Android app directly. Addresses, QR locators and PINs are locators, not
credentials. Generate a fresh QR from this host after upgrading from the old
pairing implementation; old credential-bearing QR codes are no longer supported.

## Attempts and errors

One user action owns one attempt. PIN lookup has a five-second deadline; socket
connection and hello have a ten-second deadline. Cancel/back disposes the pending
socket. Late results cannot replace a newer attempt. Failure returns to the
originating screen with Retry; the scanner does not repeatedly reconnect to the
same QR. Saved addresses contain no credentials.

Buttons use the shared 0.5-second visibility admission policy. A rejected early
press must be released before pressing again; holding through the delay does not
activate it. Hiding/showing or returning from focus/pause loss restarts admission.

## Host options and lifecycle

- `--bind IP:PORT`: headset listener, default `0.0.0.0:9880`.
- `--status-bind 127.0.0.1:9881`: local status page; it remains loopback-only.
- `--advertise-host IP_OR_NAME`: select the LAN address on multi-interface hosts.
- `--host-name NAME`: display name.
- `--no-discovery`: disable mDNS advertisement.
- `--no-pin-relay`: disable public PIN registration, useful for isolated tests.

TLS/token/pairing options have been removed. Do not supply `--tls` or configure a
headset bearer token. The canonical WebSocket endpoint is `/rerun-xr`; `/ws`
remains an alias for existing protocol clients.

The status page shows clients, source inventory, charged memory and paginated
source/delivery rates. Normal protocol limits, bounded allocations, cancellation,
source generations, and robot interaction leases still apply. Connecting does not
authorize stale robot commands or replay a goal. Shutdown cancels and drains
owned sessions and withdraws discovery/PIN registration.

## Verification boundary

Software checks cover real QR pixels to direct WS, fake-locator PIN lookup,
immediate admission, cancellation/retry, replay/source switching, and packaging.
They do not establish physical camera access, actual Wi-Fi reachability, headset
tracking or real robot stopping. Device acceptance is reported separately.

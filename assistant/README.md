# Assistant host components

The model adapter uses Python's standard library and keeps provider credentials on
the host. Recording preparation and source access are separate concerns from model
inference. Install the worker separately from the native host; it then runs from
any directory without a repository checkout.

## Installation

Build the private pure-Python companion wheel from the project root:

```sh
uv build --wheel --out-dir /external/artifacts
python3.12 -m venv /external/assistant-runtime
/external/assistant-runtime/bin/python -m pip install --no-deps /external/artifacts/rerun_xr_assistant-0.1.0-py3-none-any.whl
/external/assistant-runtime/bin/rerun-xr-assistant --help
```

The base worker requires Python 3.11+ and has no third-party runtime dependencies.
The native host archives/wheel continue to install native commands; install this
companion wheel for assistant service. Host source archives include its package and
root `pyproject.toml`. The wheel contains source and pinned speech manifest/lexicon,
and excludes model weights, recordings, credentials and test fixtures. Optional MRI
processing uses the `mri` extra in a separate Python 3.12 environment; weights remain
explicitly provisioned external artifacts. `rerun-xr-semantic` provides preparation
and scientific-worker commands. No service is launched or API key configured by
installation.

## OpenAI adapter

Set `OPENAI_API_KEY` and `RERUN_XR_ASSISTANT_TOKEN` in the host environment. The latter
must contain at least 32 characters and is a separate client credential. Never
commit either value or embed the provider key in the APK.

```sh
python3 -m assistant.broker --port 9890
```

The adapter listens on loopback. The native host exposes the same endpoints over
its existing paired TLS listener when `RERUN_XR_ASSISTANT_TOKEN` is configured.
Give both processes the same worker token; the native host substitutes that token
after validating the client's existing paired credential. `RERUN_XR_ASSISTANT_PORT`
selects the loopback worker port (9890 by default). The headset uses its paired
host URL/certificate and never receives the worker token or OpenAI key.

`POST /v1/assistant/responses` requires a bearer client token. The JSON body accepts
`model`, `input`, `tools`, and `context`. Models are limited to [`gpt-6.1-sol`](https://developers.openai.com/api/docs/models/gpt-6.1-sol) and
[`gpt-6-astra`](https://developers.openai.com/api/docs/models/gpt-6-astra); tools must be custom functions with `xr_` names. Provider-hosted shell
and other built-in tools are not accepted. The adapter enforces a 2 MiB request/
response limit, 30 requests/minute, two active provider requests, and provider
timeouts. A missing provider key returns `model_not_configured`.

Context contains nonnegative integer `source_generation`, `intent_revision`,
`turn_id`, and `focus_revision`. These values must originate in the application,
not model-editable tool arguments. The adapter returns the context and the full
provider response. Clients must preserve output items, call IDs, and encrypted
reasoning items for tool continuations, then reject responses whose application
context has become obsolete. Transport completion does not establish presentation.

The adapter supplies the fixed agent instructions, requests `store:false`, uses low reasoning effort and a 4096-token response budget, and does not log credentials or request contents. It never
executes a model tool. The scoped application dispatcher executes validated tools
and sends their results in the next request.

## Registered recording queries

Register only recordings this host is authorized to serve:

```sh
python3 -m assistant.broker --recording example /absolute/semantic-bundle /absolute/playback-package
```

`POST /v1/assistant/query` uses the same client authorization and context stamp,
plus `recording_id`, `operation`, and a closed `arguments` object. Operations are
`recordings`, `catalog`, `coverage`, `search`, `inspect`, `measurement_streams`,
`query_measurements`, `analyze`, `preparation_status`, `anatomy_regions`,
`region_geometry`, and `trajectory`. Every source-bound result includes its exact
source, playback-manifest, store, and semantic revision bindings. The client must
check those bindings against its active recording before using the result.

Queries work without an OpenAI key. The model cannot register a recording, supply
a filesystem path, execute SQL, or grant itself access to another source. No
recording is uploaded by this service. Native recording preparation automatically
emits source-bound jobs; the explicitly configured `--semantic-jobs` worker prepares
and registers them beneath administrator-selected `--semantic-allow-root` paths.
See [semantic preparation](../docs/SEMANTIC_PREPARATION.md) for the pipeline and
direct-open preparation status. Specialist capability status
distinguishes unavailable anatomy/pose data from absent objects or events.

## Verification

```sh
python3 -B -m unittest assistant.test_broker assistant.test_queries assistant.semantic.test_semantic -v
```

These tests use a recording transport, not OpenAI. Live API access, headset
connectivity, source query authorization, local speech quality, and renderer
presentation require their separate qualification gates.

## Local voice pack delivery

Prepare the pinned runtime and pack once with
`python3 scripts/prepare-local-speech.py --models`. Start the broker with
`--speech-pack /absolute/prepared/pack` (the default preparation destination is
`/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v5-chatterbox-alba`). Preparation downloads
model assets; recognition and synthesis run locally after installation.

The APK carries the pinned manifest identity and Android runtime, rather than
about 334 MiB of model weights. The headset installs the pack from its paired host into
private storage, verifies every file's exact length and SHA-256, and publishes
verified files atomically. The installed pack can then be used offline. Until the
first installation, the sphere shows voice availability and setup status.

`POST /v1/assistant/speech` uses the existing paired authentication and TLS pinning;
it is not exposed as a model tool. `{"operation":"manifest"}` returns the exact
`manifest_base64` and its `sha256`. `{"operation":"chunk","path":"inventory/member","offset":0,"limit":262144}` returns
`path`, `offset`, `total_bytes` and `bytes_base64`; the limit is 1–262144 raw bytes.
Only exact inventoried members can be requested. The worker verifies the complete
pack at startup. The client verifies final file hashes before activation, including
when a same-size host file changes during installation. Downloads never place a
complete model in the Unity managed heap. No provider key is needed for delivery.

# Assistant host components

The host-side model adapter uses Python's standard library and keeps provider credentials on
the host. Explicitly authorized private PICO APKs can instead call OpenAI directly as described below.
Recording preparation and source access are separate concerns from model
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
root `pyproject.toml`. The wheel contains source and preparation metadata,
and excludes model weights, recordings, credentials and test fixtures. Optional MRI
processing uses the `mri` extra in a separate Python 3.12 environment; weights remain
explicitly provisioned external artifacts. `rerun-xr-semantic` provides preparation
and scientific-worker commands. No service is launched or API key configured by
installation.

## OpenAI adapter

Set `OPENAI_API_KEY` and `RERUN_XR_ASSISTANT_TOKEN` in the host environment. The latter
must contain at least 32 characters and authenticates the loopback worker. Never
commit either value. The host-side configuration does not embed the provider key in the APK.

```sh
python3 -m assistant.broker --port 9890
```

The adapter listens on loopback. The native host proxies these endpoints over
its plain LAN HTTP listener when `RERUN_XR_ASSISTANT_TOKEN` is configured.
Give both processes the same worker token; the native host supplies that bearer
credential to the worker. `RERUN_XR_ASSISTANT_PORT` selects the loopback worker
port (9890 by default). The headset connection has no paired certificate or
client credential. The worker token and OpenAI key remain on the host. See
[connection setup](../docs/CONNECTIVITY.md).

For the user's explicitly authorized private PICO APKs, set `RERUN_XR_PRIVATE_OPENAI=1` explicitly. Only then the Android build reads
`~/.config/rerun-xr/pico-assistant/openai-api-key` when present. Ordinary builds do not read this file. A scoped build step
temporarily injects the ignored resource `Assets/Resources/RerunXRPrivate/OpenAI.json`,
packages it, and deletes the resource and its metadata on success or failure. The
outer build snapshot/restore also removes this exact transient file before backups
and after interrupted builds. Never include its contents or a credential hash in
Git, logs or review provenance. `RERUN_XR_PRIVATE_OPENAI_KEY_FILE` selects another
private file; `RERUN_XR_PRIVATE_OPENAI=0` explicitly produces an APK without it.
These APKs contain a recoverable credential and are intended only for the authorized
private headset, not public distribution. The direct client sends requests only to
`https://api.openai.com/v1/responses`, with the same bounded tools and canonical
`system-prompt.txt` instructions as the host adapter. Run
`python3 scripts/prepare-assistant-policy.py --verify` to check the portable policy export.
The six bundled recordings include local source-bound knowledge and require no computer;
a computer connection remains optional for streaming, imports and desktop preparation.

Direct access to the loopback worker’s `POST /v1/assistant/responses` requires its bearer token. The native host gateway supplies that token for headset requests. The JSON body accepts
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

## Standalone cloud speech

The headset includes all six recordings and their verified portable knowledge
companions. Connecting a PC is optional; menus, examples and recording playback work
offline. Dynamic AI conversation requires internet access to OpenAI.

Speech recognition uses `gpt-transcribe`; live synthesis uses `gpt-4o-mini-tts`
with the selected Alloy Round 2 settings in the app's `OpenAIVoice.json`. Authored
tutorial lines and the immediate acknowledgement use the identical voice settings
and are bundled as small PCM files for offline, immediate playback. No Sherpa,
Chatterbox, Kokoro, ONNX speech weights or paired voice-pack installation is needed.

`python3 scripts/prepare-authored-narration.py --generate /external/stage` generates
and verifies narration using the private host credential loader. The review key
is never source-controlled. Android captures audio locally; only managed cloud
transport sees the API credential. Recording capture ends on a second click or
2.5 seconds of silence after speech, and releases the microphone before uploading.

Historical speech manifests/licenses remain as provenance for previous builds;
they are not current runtime dependencies.

# Six-recording app integration

The replacement catalogue is `go2-moving` (Hong Kong), `aist`, `pandaset`, `hocap`,
`openneuro-mri` and `mast3r-slam`. The Go2 ID now resolves to the Hong Kong source;
its source/store/manifest identities prevent reuse of apartment-recording state.
Mid360 remains unavailable and is excluded without substitution. Preload intros
retain the narrated, rotatable 3D hardware/subject models and feature callouts.

## Content and measured payloads

Sizes below are exact bytes of the app-ready archives and portable AI companions.
Presentation duration does not imply an established sensor capture rate.

| Recording | Duration / clock | Archive bytes | AI bytes |
| --- | --- | ---: | ---: |
| Hong Kong Go2 | 29.964 s, recorded time | 34,320,168 | 423,861 |
| AIST towel folding | 19.98 s, derived nominal 50 Hz | 8,793,095 | 2,360,562 |
| PandaSet street sensors | 7.961 s, recorded time | 106,822,715 | 3,266,616 |
| HO-Cap hand–object interaction | 15 s presentation; frames 45–495 | 146,646,776 | 864,418 |
| OpenNeuro structural MRI | Static navigation | 6,587,401 | 11,483 |
| MASt3R-SLAM reconstruction | 120 frames; 3.97 s presentation | 5,140,703 | 68,164 |

- **Go2:** late 449–479 s excerpt with a mature prior-only map, live LiDAR, RGB
  and recorded pose. Opens at +0.04 s, after the first real pose and camera image.
  AI exposes 561 source poses and derived low-speed/turn intervals; these do not
  establish a causal obstruction or calibrated camera–LiDAR registration. The
  native trajectory adapter remains unavailable.
- **AIST:** overhead and two wrist RGB views, 14 original qpos streams with
  14,000 measurements and six reviewed visual bookmarks. Depth-shaped uint8
  arrays lack verified metric calibration; cloth geometry, gripper localization
  and continuous segmentation are unavailable.
- **PandaSet:** street LiDAR, three default front cameras, publisher cuboids and
  171 UUID tracks across 12 bilingual classes. Opens at +0.2 s to avoid the
  camera-only prefix. An 80-pose source/RowId-verified sidecar anchors the vehicle
  label. Batched boxes do not support individual UUID geometry highlighting.
- **HO-Cap:** calibrated workbench clouds, three RGB panels, published hand
  joints and four object poses. Six streams contain 906 measurements across 151
  selected frames. Hand identity comes from publisher ordering; pixel-mask
  queries and default 2D annotation rendering remain unavailable.
- **MRI:** defaced CC0 T1 volume and three independently controlled orthogonal
  slices share one original-grid volume resource. No inferred anatomy or clinical
  classification is supplied.
- **MASt3R:** current/reference RGB, camera/path and recorded reconstruction
  transform updates. Five clouds are active in this crop; no new cloud appears.
  Source FPS, metric scale and physical accuracy are not established.

## Binding, labels and size

Every recording binds source, final replay manifest, semantic revision and
portable knowledge hashes. Label descriptors include source identity, frame and
validity; absent/invalid evidence suppresses a label. AI metadata separates original observations, publisher annotations,
deterministic derivations and reviewed bookmarks, and retains unavailable
capabilities. Spatial-fit bounds use `recording_root`: after geometry placement,
before view placement and recorded axis conversion, without inferred gravity.

Archives total **308,310,858 bytes**; extracted content totals **484,005,149 bytes**;
AI companions total **6,995,104 bytes**. Adding the historical 130,731,056-byte app
baseline gives a **446,037,018-byte planning subtotal**, not a measured APK. New
intro assets, narration, thumbnails, credits, anchors, replaced baseline assets
and packaging effects are included in the measured final APK: **440,256,237 bytes**
(440.26 MB), below the **599,000,000-byte** cap. APK SHA-256:
`7977b78638ba47ff5618e76b411a2333046aa5570470def861de3730c28801ae`.

## Preparation and retirement

Use the intended checkout's workspace configuration; an unmatched `scripts/dev`
configuration can change the working directory to the canonical checkout.
Sources remain under external `Datasets/selection-seven`; immutable app derivatives,
archives and receipts are under `Builds/selection-six-integration`.

```sh
python3 scripts/integrate-selection.py prepare
python3 scripts/integrate-selection.py archive
python3 scripts/prepare-selection-knowledge.py
python3 scripts/prepare-assistant-knowledge.py
python3 scripts/integrate-selection.py materialize
```

Preparation preserves original source clocks/resources and `complete=false`,
rechecks source-equivalent states, enforces bounded reconstruction and verifies
archive round trips. After actual runtime checks, rematerialize with
`--runtime-proof /absolute/path/to/runtime-proof.json`; receipts must match source,
manifest, archive, semantic and portable identities. Do not manufacture proof or
change package completeness to bypass admission.

Only **after replacement qualification**, run:

```sh
python3 scripts/integrate-selection.py materialize --runtime-proof /absolute/path/to/runtime-proof.json --retire-obsolete
python3 scripts/integrate-selection.py verify-apk --apk /absolute/path/to/build.apk
```

The explicit retirement flag validates all six replacement resources before
pruning known ARKitScenes/URDF/old-MRI generated files and legacy aliases. Default
materialization does not delete them. Custom imports, datasets, evidence and
known-good builds are preserved; tracked artwork/narration retirement is separate.
Installed bundled-cache retirement also protects current identities and borrowed
readers and requires the qualified replacement to become ready first.

## Evidence and release status

Software qualification covers the full Rust workspace (702 passed), managed and
portable replay checks, 212 Python checks (data-dependent coverage also passed in
the full dependency environment), both UI languages and tutorial variants, all-six
seek/render/label coverage, 12 actual cancellation cases, 3×/5×/10× playback and
three independent MRI slice controls. The final glyph preparation covers 765
characters, retains all 666 earlier glyphs/pixels and is byte-idempotent. Its
localization, render and complete-tutorial dependents were rerun in both languages;
unchanged checks retain their earlier evidence. Final Android package-only
qualification passes with unchanged source hashes and restored build inputs.

Evidence is under `Builds/selection-six-integration/qualification`,
`font-stabilization` and the immutable `receipts/runtime-proof-evidence` snapshot.
The final runtime proof SHA-256 is
`fad49bd92e2c31e2fafcfce51e6e1fece3e361fd1838b86204bae1fa3b7ccc75`.

The inspected review package is in `Development/Review Data`: startup, complete
Go2 tutorial, normal menu and all six 3D introductions/replays. Both encoded videos
pass narration verification; 22 full-walkthrough screenshots come directly from
source-bound capture frames. Commit binding is performed after the milestone
commit, without replacing the videos. Captures are actual Unity rendering with
scripted input. No emulator or physical-headset qualification is claimed.

Application code is MIT; datasets retain their separate notices and terms in the
runtime data credits. Hong Kong and MASt3R recording-specific redistribution rights
remain unresolved. The single six-recording public catalogue stays gated; public
validation must use `verify-apk --public-release`. See
[SIX_RECORDINGS_RIGHTS.md](SIX_RECORDINGS_RIGHTS.md). Replay success or local review
is not redistribution clearance.

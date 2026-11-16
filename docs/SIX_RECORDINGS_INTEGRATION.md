# Six-recording app integration

This page records the inspected November 16, 2026 runtime at commit
`0489bcb9b21234432ef89f9c3f47727f87b8e074`. Documentation-only changes do not
produce a new APK or change this build identity.

## Delivered content

The menu order is Hong Kong Go2 (`go2-moving`), `nuscenes`, `hocap`, `ur5-hanoi`,
`openneuro-mri`, then `mast3r-slam`. [Bundled examples](BUNDLED_EXAMPLES.md) records
source spans, clocks and limitations. AIST/PandaSet and the apartment Go2 are
superseded selections. Mid360 is unavailable and excluded without substitution.

| Recording | Extracted MB | Archive MB | Catalogue entity rows |
| --- | ---: | ---: | ---: |
| Hong Kong Go2 | 220.88 | 79.41 | 11 |
| nuScenes | 247.63 | 97.80 | 24 |
| HO-Cap | 204.58 | 68.23 | 55 |
| UR5e Hanoi | 191.97 | 81.86 | 20 |
| OpenNeuro MRI | 20.46 | 6.59 | 3 |
| MASt3R-SLAM | 35.11 | 15.30 | 18 |

Sizes are rounded decimal MB; exact archive total is 349,194,880 bytes.
HO-Cap and UR5e retain their complete selected spans and RGB; lower depth display
resolution is the principal content reduction. Go2 retains live sensors while
reducing its prior-only map. nuScenes/MASt3R use lossless timeline repacking; MRI
is unchanged. [Loading evidence](EXAMPLE_LOADING.md) includes before/after sizes,
production-loader timings, authentication and reproduction steps.

Recorded entities unions the complete recording catalogue with current
contributors, preserves original identities, and retains inactive rows marked
“No current presentation”. Available height determines the visible rows (eight
in the default three/four-window layout, capped at 32 recycled rows); contextual
Page up/down controls make every row reachable. The separate host recording
browser retains five recordings per page. See [UI checks](UI_REGRESSIONS.md).

## Qualified build

- APK: `Development/Builds/ui-audit/android/audio/rerun-xr-replay.apk`.
- Size: **509,247,949 bytes**, below the 599,000,000-byte cap.
- SHA-256: `e3baa77d334e38939356eb8c3c3fe87ebad52b0ac0c182a7d2bbd767aba4fcba`.
- Qualification: `Development/Builds/ui-audit/final-qualification.json`.
- [Passing remote CI for the runtime commit](https://github.com/V4C38/pico-rerun-xr/actions/runs/43911345141).

The completed implementation received the full Python, managed, Rust, portable
replay and Unity UI validation scope. Failures were repaired with affected checks
and actual dependents; valid results for unchanged inputs were retained. The
qualification report records that provenance rather than claiming every check
was freshly rerun after each repair. Production recording cancellation runs
inside the examples replay suite, not as a competing duplicate Unity scenario.

The latest inspected visual captures are English. Localization key/placeholder
checks cover both English and Simplified Chinese; that is not a fresh Chinese
visual review. No emulator was started. Physical headset rendering, input,
networking, memory/thermal behavior and loading times remain separate gates.

## Review package

The inspected real Unity walkthrough is `Development/Review Data/walkthrough.mp4`
(4:47), with launch, tutorial, then normal menu and all six examples. The index is
`Development/Review Data/index.html`; screenshot captions, chapter times and hash
bindings are in its metadata. This is application rendering, not a headset capture.

Video SHA-256:
`9d9299b33c05c129fdabe9ab7b35dc90b7221cdd7a826ea4d641a37010f188d4`.
The review package is bound to runtime commit `0489bcb`; the README's six replay
images are exact copies with [recorded hashes](images/captures.json).

## Reproduction and distribution boundaries

Use `scripts/prepare-loading-examples.py` through the configured workspace,
following [EXAMPLE_LOADING.md](EXAMPLE_LOADING.md). Recipe and retained source
pins live in `preparation/selection-six/loading.json`; outputs and independent
receipts live in `Development/Builds/example-loading`. This does not re-acquire
missing RRDs or promote incomplete source qualification.

The [rights ledger](SIX_RECORDINGS_RIGHTS.md) retains the unresolved MASt3R grant;
public distribution of the complete catalogue remains blocked. Review/build
qualification is separate from permission to redistribute datasets.

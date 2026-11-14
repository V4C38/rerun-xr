# Six-recording copyright and release audit

Original Rerun XR application code is MIT-licensed in the root `LICENSE`, with
copyright credited to the Rerun XR contributors. Python package metadata declares
MIT and includes that notice and `THIRD_PARTY_NOTICES.md`. Third-party software,
SDKs, models, datasets and media keep their own terms. The project's noncommercial
intent does not narrow MIT's grant or expand any third-party grant.

The current six targets are `go2-moving`, `aist`, `pandaset`, `hocap`,
`openneuro-mri` and `mast3r-slam`. The machine-readable audit is
`preparation/selection-six/rights.json`. Four source licences and their staged
original notices are identified; **public distribution of the complete six-item
selection remains blocked by the Hong Kong and MASt3R recording rights**.
Local integration or review evidence is not permission to publish those data.
There is no automatic four-recording public release or hidden substitution.

## Source-specific decisions

| Target | Verified evidence | Copyright decision |
| --- | --- | --- |
| `aist` | [Official AIST release](https://aistairc.github.io/aist_bimanip_site/) explicitly declares CC BY 4.0; the declaration snapshot and selected source/replay hashes are retained. | Identified grant; retain AIST/Motoda et al. credit, source/licence links and modifications, including authored layout and derived nominal timing. This does not qualify calibration, metric depth or runtime rendering. |
| `pandaset` | [Publisher repository](https://github.com/scaleapi/pandaset-devkit) and the staged original Dataset Terms declare CC BY 4.0 with additional terms. | Identified grant; retain full Dataset Terms, attribution and changes. Observe the source terms on privacy and publicity; do not imply Scale/Hesai endorsement. The devkit's Apache-2.0 licence is separate. |
| `hocap` | The [current publisher release](https://irvlutd.github.io/HOCap/) explicitly declares CC BY 4.0 and links the data/calibration/model/pose downloads. | Identified current-release grant; retain authors, source and declaration snapshot. Describe the actual selected streams, crop and annotations accurately; older paper terms and third-party RRD hosting do not replace this source evidence. |
| `openneuro-mri` | [Publisher dataset metadata](https://raw.githubusercontent.com/OpenNeuroDatasets/ds000114/master/dataset_description.json) declares CC0; [dataset paper](https://pmc.ncbi.nlm.nih.gov/articles/PMC3641991/) documents anonymization and defacing. | CC0 source; retain scientific provenance/citation and accurately identify f16 conversion and authored slices. No restored face, clinical diagnosis or unavailable inferred anatomy is claimed. |
| `go2-moving` | [DimOS PR 1991](https://github.com/dimensionalOS/dimos/pull/1991) introduces the Hong Kong recording and replay command; [DimOS LICENSE](https://github.com/dimensionalOS/dimos/blob/main/LICENSE) supplies the repository's Apache-2.0 notice. | Recording-specific redistribution coverage is unresolved. A publicly downloadable LFS archive and repository licence have not established an explicit grant for this selected recording's imagery/data. Keep public-release clearance false. |
| `mast3r-slam` | [Hosted RRD collection](https://huggingface.co/datasets/pablovela5620/rrd-examples), [related example videos](https://huggingface.co/datasets/pablovela5620/mast3r-slam-example-data), [upstream algorithm licence](https://github.com/rmurai0610/MASt3R-SLAM/blob/main/LICENSE.md), [Naver MASt3R licence](https://github.com/naver/mast3r/blob/main/LICENSE). | The inspected data hosts contain no licence card/declaration for these files. Original input-footage and stored recording/reconstruction permissions remain unestablished. Code licences do not automatically license every output or unrelated image. Keep public-release clearance false. |

## Bounded investigation of unresolved recordings

The Hong Kong PR body, discussion, introducing-commit licence/LFS pointer and
current licence/LFS pointer were inspected. The discussion describes the demo and
tests; no additional recording-specific permission statement was found. The
introducing pointer identifies archive SHA-256
`d9f472bc9b0b8ce86c6253013800cca86e149b0ab5868c79e5072c7e07f2e3a5`
(770,750,369 bytes); the current pointer identifies
`d1bb7de9a090b4053ba1ee4f36d776e439d970cba08ebb489f9311f26946f56c`
(772,688,230 bytes). A future clearance needs to identify the actual selected
source, rather than relying on a demo introduction for a different archive.
This difference alone is not a finding that redistribution is prohibited.

For MASt3R, Hugging Face metadata was inspected at RRD collection revision
`5052ae662217f0930ce6fb587463d2bdafa34a24` and related-video revision
`d854367ff41a4c3915e5db27349a776239ce1cd8`. Neither provided licence metadata or
a listed licence file. The [Rerun example README](https://github.com/rerun-io/mast3r-slam)
names an apartment-tour input, which is a provenance lead, not proof that it is
the input behind the selected RRD. The algorithm and Naver MASt3R code declare
CC BY-NC-SA 4.0; this audit does not assume that declaration automatically covers
the hosted RRD or its original footage, nor that it automatically applies to all
generated output. No algorithm code or model weights are added by this audit.

Bounded original snapshots and their URLs/SHA-256 hashes are retained externally
under `Builds/six-recording-integration/rights-audit/evidence.json`. Only legal
text, API metadata and small pointer files were fetched; no new dataset, model
weights or large media were downloaded. No permission request or other message
was sent to a publisher, uploader or other external party.

## Conditions for public packaging

- Preserve the source-bound notices, creator/title/source/licence credits,
  original supplied terms and accurate modification descriptions in each
  distributed data package and accessible application credits. Do not label all
  bundled data MIT or imply creator endorsement.
- Obtain an applicable, source-specific licence or authorized grant covering the
  selected Hong Kong and MASt3R imagery/recording before clearing the complete
  public catalogue. Record the source hashes, permitted redistribution/adaptation,
  required attribution and any applicable output conditions; do not invent grants.
- Keep copyright clearance, software qualification, physical-headset evidence and
  final APK size as separate checks. The latest APK cap is **strictly below
  599,000,000 bytes**; being below it does not clear rights or runtime behaviour.
- Existing original datasets, notices, evidence and known-good builds remain
  preserved. This audit changes source licence metadata and release decisions;
  it does not install, publish or retire application content.

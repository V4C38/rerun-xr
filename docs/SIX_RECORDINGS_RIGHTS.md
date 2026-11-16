# Six-recording copyright and release audit

Original Rerun XR application code is MIT-licensed in the root `LICENSE`, with
copyright credited to the Rerun XR contributors. Python package metadata declares
MIT and includes that notice and `THIRD_PARTY_NOTICES.md`. Third-party software,
SDKs, models, datasets and media keep their own terms. The project's noncommercial
intent does not narrow MIT's grant or expand any third-party grant.

The current six targets are `go2-moving`, `ur5-hanoi`, `nuscenes`, `hocap`,
`openneuro-mri` and `mast3r-slam`. The machine-readable audit is
`preparation/selection-six/rights.json`. Five dataset grants and six separate hero-model grants are identified; source and
package pins remain explicit in the ledger. The nuScenes grant is noncommercial
and ShareAlike, so the bundled data are not all MIT or unrestricted open-source.
**Public distribution of the complete six-item selection remains blocked by the
MASt3R recording rights.**
Local integration or review evidence is not permission to publish those data.
There is no automatic smaller public selection or hidden substitution.

The current [loading derivatives](EXAMPLE_LOADING.md) additionally reduce HO-Cap depth to 160×120 and Go2 prior-map display points to 200,000, while retaining RGB and complete selected spans. These delivery changes do not change the grant findings below.

## Source-specific decisions

| Target | Verified evidence | Copyright decision |
| --- | --- | --- |
| `ur5-hanoi` | [Pinned source card](https://huggingface.co/datasets/ChangChrisLiu/GNN_Disassembly_WorldModel/blob/25acbbffa280702cc321be51c965b847f0924b13/README.md) declares CC BY 4.0 and names **Texas A&M University** as author; ChangChrisLiu is the publishing handle. | Retain author, dataset title, pinned source/licence links and original card. Identify every-third-frame selection plus endpoint, exact stride-two RGB-D, JPEG85 colour, lossless original depth, display depth mask, subsequent exact side-depth display subset at 320×180 and authored tabletop alignment. No camera-to-robot registration is claimed. |
| `nuscenes` | [Official Dataset Terms](https://www.nuscenes.org/terms-of-use), including its pinned noncommercial terms JavaScript, declare **CC BY-NC-SA 4.0 plus Dataset Terms**. | Noncommercial redistribution only. Retain Motional AD Inc. and affiliates attribution, complete Dataset Terms and changes. Project copyright in nuScenes Adapted Material, to the extent created, is offered under CC BY-NC-SA 4.0; app code remains separately MIT. Preserve no-endorsement/no-association, privacy, third-party exception and downstream-rights conditions. This is not an MIT relicense of nuScenes. |
| `hocap` | The [current publisher release](https://irvlutd.github.io/HOCap/) explicitly declares CC BY 4.0 and links the data/calibration/model/pose downloads. | Identified current-release grant; retain authors, source and declaration snapshot. Describe the actual selected streams, crop and annotations accurately; older paper terms and third-party RRD hosting do not replace this source evidence. |
| `openneuro-mri` | [Publisher dataset metadata](https://raw.githubusercontent.com/OpenNeuroDatasets/ds000114/master/dataset_description.json) declares CC0; [dataset paper](https://pmc.ncbi.nlm.nih.gov/articles/PMC3641991/) documents anonymization and defacing. | CC0 source; retain scientific provenance/citation and accurately identify f16 conversion and authored slices. No restored face, clinical diagnosis or unavailable inferred anatomy is claimed. |
| `go2-moving` | [Exact archive at commit 8593533](https://github.com/dimensionalOS/dimos/blob/85935339895e254088ff359e19d9e6713c9a9d9f/data/.lfs/go2_hongkong_office.db.tar.gz), [Apache-2.0 notice at the same commit](https://raw.githubusercontent.com/dimensionalOS/dimos/85935339895e254088ff359e19d9e6713c9a9d9f/LICENSE), [GitHub contribution terms D.6](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service#6-contributions-under-repository-license). | Identified Apache-2.0 grant for the actual versioned repository recording, based on ordinary repository/contributor licence coverage and no selected-asset exception found. Retain Dimensional copyright, full Apache licence and crop/colour/pose/illustrative image-plane modification notice. This is an evidence-based repository-grant inference, not a separate signed recording-only grant or a guarantee of every third-party right. |
| `mast3r-slam` | [Hosted RRD collection](https://huggingface.co/datasets/pablovela5620/rrd-examples), [related example videos](https://huggingface.co/datasets/pablovela5620/mast3r-slam-example-data), [upstream algorithm licence](https://github.com/rmurai0610/MASt3R-SLAM/blob/main/LICENSE.md), [Naver MASt3R licence](https://github.com/naver/mast3r/blob/main/LICENSE). | The inspected data hosts contain no licence card/declaration for these files. Original input-footage and stored recording/reconstruction permissions remain unestablished. Code licences do not automatically license every output or unrelated image. Keep public-release clearance false. |

## Recording provenance and licence basis

The Hong Kong recording is a versioned contribution to the DimOS repository,
not an unrelated externally linked video. Its initial PR 1991 and archive update
PR 2034 were submitted by `leshy`. The exact selected archive is pinned at commit
`85935339895e254088ff359e19d9e6713c9a9d9f`, where both the archive's Git LFS
pointer and the root Apache-2.0 notice are present. That pointer identifies
archive SHA-256
`d1bb7de9a090b4053ba1ee4f36d776e439d970cba08ebb489f9311f26946f56c`
(772,688,230 bytes), matching the acquired source. The untruncated pinned tree
and source archive show no selected-data-specific licence or exception. The
archive contains only its SQLite DB, and the displayed prior map is derived
from the same DB's earlier original LiDAR rows, not a separately licensed map.

GitHub's Terms define Content to include data and images. Section D.6 makes
contributed Content subject to the repository's licence notice unless another
agreement supplies different terms. This supports normal Apache-2.0 repository
licence reliance for the actual Git LFS recording. Its location in LFS does not
turn it into unrelated externally licensed content. No private CLA acceptance
record is imposed as an extra approval requirement. The earlier audit's demand
for a separate recording-only grant was overconservative and is superseded by
this source-specific chain. No new permission was requested or invented.

The initial May 6 archive had a different hash; that historical version is not
silently substituted for the selected May 9 version. Copyright clearance does
not certify the current native package, rendering or physical device behavior.

For MASt3R, Hugging Face metadata was inspected at RRD collection revision
`5052ae662217f0930ce6fb587463d2bdafa34a24` and related-video revision
`d854367ff41a4c3915e5db27349a776239ce1cd8`. Neither provided licence metadata or
a listed licence file. The [Rerun example README](https://github.com/rerun-io/mast3r-slam)
names an apartment-tour input, which is a provenance lead, not proof that it is
the input behind the selected RRD. The algorithm and Naver MASt3R code declare
CC BY-NC-SA 4.0; this audit does not assume that declaration automatically covers
the hosted RRD or its original footage, nor that it automatically applies to all
generated output. No algorithm code or model weights are added by this audit.

The original hosted MASt3R file is pinned to SHA-256
`395ac5b2b45c03b13ef433d3bfb0db3a5505fc1fa4ccf7182b1557d4fddeb515`
(200,903,380 bytes), uploaded on March 9, 2025 in commit
`06405f1532cb11b62edf452af486feab4334817f`. Local codec/index migration,
entity filtering and authored layout receipts trace that input to the selected
`70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52`
recording. Both the first-upload and current hosting trees lack a recording
licence. The example repository's downloader fetches a separate Hugging Face
video; that external video is not a versioned asset in its licensed Git tree.
The matching upload date and example filename are provenance leads, not proof
of the input's copyright grant. Hugging Face's public-content terms describe
rights through its services and functionalities, which do not establish an
offline APK redistribution licence for this selected recording.

Bounded original snapshots and their URLs/SHA-256 hashes are retained externally
under `Builds/recording-corrections/rights-blocker-research/fetch-index.json`,
with earlier snapshots in `Builds/six-recording-integration/rights-audit/evidence.json`. Only legal
text, API metadata and small pointer files were fetched; no new dataset, model
weights or large media were downloaded. No permission request or other message
was sent to a publisher, uploader or other external party.


## Hero models and measured illustrations

Hero geometry is separately credited inside each recording's existing paginated
Data credits page. The runtime catalogue retains original notices and verifies
both source SHA-256 and the actual prepared `.bytes` output hash. Model and
recording grants remain separate: the HK recording uses Apache-2.0, its Go2
model uses BSD-3-Clause, and MASt3R recording redistribution remains unresolved.

| Hero | Source and creator | Applicable grant and changes |
| --- | --- | --- |
| Go2Robot | Unitree Robotics, pinned `unitree_ros` revision `41dec58c7a3ccb3050243ef16ac2ca74b2b0f9ca` | BSD-3-Clause original notice retained; URDF standing pose, vertex clustering and baked illustrative material/light. |
| BimanualRig / UR5e with Robotiq 2F-85 | Official Universal Robots/ROS-Industrial UR5e visual meshes at `0eb1a861f7772fceb38510d90fa2f98ec668070c`; Robotiq/ROS-Industrial and MuJoCo Menagerie contributors, model-specific source at `71f066ad0be9cd271f7ed58c030243ef157af9f4` | **BSD-3-Clause AND BSD-2-Clause**, both complete original notices and source-pin indexes retained. Published visual geometry/offsets and smooth normals; authored static six-joint pose, open gripper attachment, scale and silver/blue palette. This hero is an explanatory robot illustration, not recovered calibration or recorded joint playback. The live Hanoi RGB-D data remain separately CC BY 4.0. |
| SensorVehicle / Car Concept | Eric Chadwick; Darmstadt Graphics Group GmbH; pinned Khronos glTF-Sample-Assets revision `7d4ba189827916452eeadc82d4b712dbc6280a6f` | CC BY 4.0 for model/texture copyright; branded texture decals and logo-bearing licence-plate geometry omitted. Original licence/metadata/trademark exceptions remain retained. This does not claim a trademark grant or endorsement. |
| HandCaptureRig / Hand | Artec Group inc. / Artec 3D | **CC BY 3.0 Unported supplied inside the exact downloaded archive**. Current web page separately says BY4; the preparation uses the archive's BY3 grant and retains its full original notice. Decimated from 800,000 to 50,000 triangles, rescaled/reflected, smooth normals and illustrative warm material. |
| MriScanner | Innerscene | CC0-1.0; converted source GLB and illustrative scale. |
| ReconstructionCamera / Compact camera | Innerscene | CC0-1.0; coordinate reflection/scale, indexed subdivision, source UV colour sampled to vertices, dark illustrative optical glass and source normals. |

The current correction evidence is staged under
`Builds/recording-corrections/handoff`, with bounded publisher fetches in
`Builds/recording-corrections/rights-evidence`. All 13 original nuScenes
metadata JSON files were hashed and inspected for separately labelled licence,
copyright, rights or exception fields; none were found. The publisher Dataset
Terms still govern the selected data.

The ledger's `assets` rows and external handoff `assets/*/data-notice.json` retain
full source/archive/output hashes and precise modification descriptions, not just
these summaries. `scripts/stage-correction-rights.py` stages the evidence and
refreshes source/package pins without downloading data. Re-run it after final
packages or hero meshes change; the materializer rejects stale output hashes.

The official nuScenes page loads its terms dynamically. A byte-exact publisher
JavaScript snapshot is retained, together with a readable extraction of its
static text; dynamic email links are explicitly labelled instead of guessed.
The extraction is not a new licence. The source terms cover derived data and
state that Dataset Terms prevail if they conflict with CC BY-NC-SA 4.0.

## Conditions for public packaging

- Preserve the source-bound notices, creator/title/source/licence credits,
  original supplied terms and accurate modification descriptions in each
  distributed data package and accessible application credits. Do not label all
  bundled data MIT or imply creator endorsement.
- Obtain an applicable, source-specific licence or authorized grant covering the
  selected MASt3R imagery/recording before clearing the complete
  public catalogue. Record the source hashes, permitted redistribution/adaptation,
  required attribution and any applicable output conditions; do not invent grants.
- Keep copyright clearance, software qualification, physical-headset evidence and
  final APK size as separate checks. The latest APK cap is **strictly below
  599,000,000 bytes**; being below it does not clear rights or runtime behaviour.
- Existing original datasets, notices, evidence and known-good builds remain
  preserved. This audit changes source licence metadata and release decisions;
  it does not install, publish or retire application content.

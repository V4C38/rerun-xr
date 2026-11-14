# Seven-recording source and rights qualification

Current copyright correction: the selected DimOS Hong Kong recording is now
identified under its Apache-2.0 repository contribution grant, using the exact
versioned Git LFS archive and GitHub D.6 terms. A separate private CLA or
recording-only grant is not required as an extra gate. Earlier HK unresolved
findings below are historical; see [the current six-recording audit](SIX_RECORDINGS_RIGHTS.md).
MASt3R recording rights remain unresolved.

This is the historical preparation selection. The active six-recording
integration and source-bound release audit are documented in
[SIX_RECORDINGS_RIGHTS.md](SIX_RECORDINGS_RIGHTS.md).

This catalogue is a source-selection work product. It does not certify a public
APK, clear unidentified third-party copyrights, or replace original licences.
Application source licensing and recording asset licensing are separate. A
project MIT licence cannot relicense these third-party datasets as MIT.

| Selection | Applicable source evidence | Distribution status and conditions |
| --- | --- | --- |
| DimOS Go2 Hong Kong office | [Recording introduction](https://github.com/dimensionalOS/dimos/pull/1991), [repository licence](https://github.com/dimensionalOS/dimos/blob/main/LICENSE) | The repository is Apache-2.0; a separate, recording-specific rights statement has not been located. Preserve attribution and require explicit coverage of sensor imagery before declaring this archive cleared for public redistribution. Availability through Git LFS is not an independent licence. |
| AIST large-towel folding | [Official dataset](https://aistairc.github.io/aist_bimanip_site/), [schema](https://aistairc.github.io/aist_bimanip_site/dataset.html) | Official site states CC BY 4.0. Keep AIST/author attribution, source and licence links, and modifications (cropping, conversion, derived depth views). Downloaded release must agree with this statement. Calibration not documented publicly is a technical limitation, not permission to invent geometry. |
| PandaSet | [Publisher source](https://github.com/scaleapi/pandaset-devkit) | Dataset is CC BY 4.0; devkit code has a separate Apache-2.0 licence. Retain PandaSet attribution and exact release licence; describe frame selection, point reduction, layout and format conversion. Do not imply publisher endorsement. |
| HO-Cap | [Official release](https://irvlutd.github.io/HOCap/) | Current release states CC BY 4.0. Older papers used different terms, so bind the downloaded release and its actual licence. Source camera observations are distinct from fitted hand/object poses. Third-party RRD hosting alone does not grant broader rights. |
| OpenNeuro ds000114 anatomical MRI | [Official metadata](https://raw.githubusercontent.com/OpenNeuroDatasets/ds000114/master/dataset_description.json), [dataset paper](https://pmc.ncbi.nlm.nih.gov/articles/PMC3641991/), [DOI](https://doi.org/10.18112/openneuro.ds000114.v1.0.2) | CC0; the publisher explicitly reports anonymization and defacing of T1 volumes. Preserve provenance and scientific citation. Do not reconstruct facial information, imply clinical interpretation, or present model-derived anatomy as original labels. |
| DimOS Mid360 San Francisco office/outdoor | [Technical dataset description](https://github.com/dimensionalOS/dimos/blob/main/dimos/mapping/relocalization/lidar/tune.md), [repository licence](https://github.com/dimensionalOS/dimos/blob/main/LICENSE) | Same recording-specific rights uncertainty as Hong Kong. Verify which actual streams exist and their notices; do not imply the premapped environment or replay imagery is separately cleared merely because the code is Apache-2.0. |
| MASt3R-SLAM | [Research project](https://github.com/rmurai0610/MASt3R-SLAM), [converted example](https://huggingface.co/datasets/pablovela5620/rrd-examples) | Algorithm/code, pretrained weights, source footage, and converted recording have separate rights. Identify the selected clip's original dataset/creator and licence before public redistribution. A downloadable RRD with no blanket data licence is not sufficient. Models used only for offline preparation are not automatically assets included in the APK. |

## MRI implementation and inference

`scripts/selection_mri.py prepare` verifies the pinned original defaced T1 SHA-256,
copies its unchanged NIfTI for the specialist, and inventories the original
qform/sform, RAS+ affine, physical units and laterality. Optional Rerun conversion
transposes ijk storage to kji, narrows values to f16, reports the maximum numerical
error, and uses the complete affine including reflection and half-voxel correction.
No orientation is inferred from anatomy or array dimensions.

The isolated SynthSeg invocation uses the existing pinned 1.0 weights (revision
`2a2aa3bbfccb83f8253a51ca8b329b9938a2646d`, SHA-256
`7d2e32d298fe38dc51ea38e6a8e8fc5c665d56b63cddb409e8b199535f8b5298`).
It consumes the original NIfTI, not the replay f16 values. Labels are resampled
back to the original grid using nearest neighbours and checked against the model
vocabulary. Segmentation is model inference requiring human review, never clinical
ground truth. Preserve SynthSeg notices and citation if model-derived assets are
distributed; model weights remain outside the APK.

## PDF and APK notices

- Each recording page needs creator/dataset credit, source link, licence link,
  and an explicit description of authored layout and derived/converted content.
- Use our own source-data renders or licence-qualified source images. Research
  screenshots, website thumbnails, publisher logos and third-party footage are
  not automatically licensed by the associated software repository.
- Keep original notices next to downloadable assets and in an accessible APK
  third-party data credits page. Preserve licence-specific obligations and
  downstream usage restrictions. Do not apply an MIT blanket statement to data.
- Sources with unresolved rights can remain research candidates with clearly
  labelled schematic mockups; they cannot silently become public bundled assets.
- Noncommercial project intent does not itself grant copying, adaptation or
  redistribution rights. No external permission request has been sent.

## Existing assets and retention

ARKitScenes, old URDF, the private apartment Go2, and the previous CPTAC full-head
MRI remain intact until a replacement passes integration validation. The CPTAC
source ZIP contains a CC BY 3.0 notice, but [TCIA's usage policy](https://wiki.cancerimagingarchive.net/display/Public/Data+Usage+Policies+and+Restrictions)
restricts identifying facial reconstruction; the selected OpenNeuro source avoids
that full-head presentation issue through the publisher's existing defacing.
No existing working build or recording is deleted by this selection work.

## Application licensing

The preparation baseline had proprietary Python metadata and no root licence.
The six-recording integration aligns original application code with the user's
MIT intent through a root MIT notice credited to the Rerun XR contributors and
matching Python package metadata. Third-party assets retain their own terms;
this source metadata correction does not clear the unresolved recording rights
or certify a public APK. See the active six-recording rights audit linked above.

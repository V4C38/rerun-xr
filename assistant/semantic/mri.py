"""Source-bound MRI conversion and real specialist inference artifacts.

Scientific dependencies are optional. Generic preparation has no TensorFlow,
NumPy or NIfTI dependency. No orientation is guessed for unknown recordings.
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys

from .package import SemanticError, VerifiedPackage, canonical, digest, index, parse_json
from .profiles import PINS

SYNTHSEG_REVISION = "2a2aa3bbfccb83f8253a51ca8b329b9938a2646d"
SYNTHSEG_MODEL_SHA = "7d2e32d298fe38dc51ea38e6a8e8fc5c665d56b63cddb409e8b199535f8b5298"


def scientific_dependencies():
    try:
        import numpy as np
        import nibabel as nib
    except ImportError as error:
        raise SemanticError("specialist_unavailable", "MRI processing requires installed NumPy and nibabel") from error
    return np, nib


def volume_evidence(package):
    """Read exact admitted VOLM/f16 texels plus original tensor identity."""
    tensors = package.json_path("queries/tensors.json").get("sources", [])
    sources = [s for s in tensors if s.get("encoding") == "volume_f16"]
    if len(sources) != 1:
        raise SemanticError("volume_unsupported", "Expected one source-preserving f16 volume")
    source = sources[0]
    blob_id = int(source["blob_id"])
    found = None
    for page in package.json_path("blobs/directory.json").get("pages", []):
        records = index(package.read(page["file_id"]), 1, 64)
        for position in range(0, len(records), 64):
            bid, fid, length, offset, fourcc, minor, reserved, checksum = struct.unpack_from("<QIIQ4sHH32s", records, position)
            if bid == blob_id:
                if found is not None or fourcc != b"VOLM" or minor != 1 or reserved != 0:
                    raise SemanticError("invalid_volume", "Invalid or duplicate original VOLM blob")
                found = package.read(fid, offset, length, limit=128 * 1024 * 1024 + 60)
                if hashlib.sha256(found).digest() != checksum:
                    raise SemanticError("package_integrity", "Volume blob checksum differs")
    if found is None or len(found) < 60:
        raise SemanticError("invalid_volume", "Original f16 volume is absent")
    fourcc, minor, flags, bid, eid, length = struct.unpack_from("<4sHHQII", found)
    x, y, z, fmt, colormap = struct.unpack_from("<3HBB", found, 24)
    count = x * y * z
    # Content-addressed package resources use entity index zero; the tensor
    # catalogue plus checkpoint supplies the source entity association.
    if ((fourcc, minor, flags, bid, fmt) != (b"VOLM", 1, 0, blob_id, 2)
            or eid not in (0, source["entity_idx"])
            or not 0 < count <= 64 * 1024 * 1024 or length + 24 != len(found)
            or len(found) != (60 + 2 * count + 3) // 4 * 4
            or any(found[60 + 2 * count:])):
        raise SemanticError("invalid_volume", "Original f16 volume header or dimensions differ")
    matches = []
    for timeline in package.timelines:
        state, locator = package.first_state(timeline)
        for entity in state.get("scene", {}).get("entities", []):
            if entity.get("kind") == "volume" and entity.get("entity_idx") == source["entity_idx"] and blob_id in entity.get("blob_ids", []):
                matches.append(entity["params"])
    if not matches or any(p.get("source_dimensions") != [x, y, z] for p in matches):
        raise SemanticError("source_mismatch", "Volume has no matching original-resolution transform evidence")
    if any(p.get("world_from_volume") != matches[0].get("world_from_volume") for p in matches):
        raise SemanticError("volume_unsupported", "Ambiguous volume transforms")
    return source, found, (x, y, z), matches[0]


def export_mri_nifti(package_path, output_directory):
    """Undo the pinned source's .T, preserve values, convert DICOM LPS to RAS.

    Package world coordinates are source DICOM millimetres for this exact source
    hash. The shader's RFU display convention is not patient laterality.
    """
    np, nib = scientific_dependencies()
    package = VerifiedPackage(package_path)
    if package.source_sha != PINS["mri"]:
        raise SemanticError("orientation_unqualified", "Patient LPS convention is verified only for the pinned MRI source")
    output = Path(output_directory).absolute()
    if output.exists():
        raise SemanticError("output_exists", "Refusing to replace MRI conversion artifacts")
    source, raw, shape, params = volume_evidence(package)
    values_zyx = np.frombuffer(raw, dtype="<f2", offset=60, count=int(np.prod(shape))).reshape(shape[::-1])
    # The input generator logs voxels.T as (k,j,i); NIfTI stores (i,j,k).
    values_ijk = values_zyx.transpose(2, 1, 0).astype(np.float32)
    if not np.isfinite(values_ijk).all():
        raise SemanticError("volume_unsupported", "Nonfinite MRI intensities require explicit preprocessing")
    world_from_volume = np.asarray(params.get("world_from_volume"), dtype=np.float64).reshape((4, 4), order="F")
    if not np.isfinite(world_from_volume).all() or not np.allclose(world_from_volume[3], [0, 0, 0, 1]):
        raise SemanticError("invalid_affine", "Volume transform is not a finite affine")
    voxel_lps = world_from_volume @ np.diag([1 / shape[0], 1 / shape[1], 1 / shape[2], 1])
    voxel_ras = np.diag([-1., -1., 1., 1.]) @ voxel_lps
    half_voxel = np.eye(4)
    half_voxel[:3, 3] = .5
    voxel_render = voxel_lps @ half_voxel
    if abs(np.linalg.det(voxel_ras[:3, :3])) < 1e-9:
        raise SemanticError("invalid_affine", "Singular source voxel transform")
    output.mkdir(parents=True)
    target = output / "source.nii.gz"
    image = nib.Nifti1Image(values_ijk, voxel_ras)
    image.header.set_xyzt_units("mm")
    image.set_sform(voxel_ras, code=1)
    image.set_qform(voxel_ras, code=1)
    nib.save(image, target)
    # Inspect the serialized file, not just the in-memory constructor.
    reread = nib.load(target)
    if not np.allclose(reread.affine, voxel_ras, atol=1e-5) or not np.array_equal(np.asarray(reread.dataobj), values_ijk):
        raise SemanticError("conversion_failed", "NIfTI intensity/affine roundtrip differs")
    receipt = {"format": "rerun-xr-mri-input/1", "source_sha256": package.source_sha,
               "replay_manifest_sha256": package.identity, "store_id": package.store_id,
               "tensor_source": source, "original_blob_sha256": hashlib.sha256(raw).hexdigest(),
               "original_shape_zyx": list(shape[::-1]), "nifti_shape_ijk": list(shape),
               "voxel_to_source_lps_mm": voxel_lps.tolist(), "voxel_to_nifti_ras_mm": voxel_ras.tolist(),
               "voxel_to_patient_lps_mm": voxel_lps.tolist(), "voxel_to_recording_root_mm": voxel_render.tolist(),
               "voxel_center_convention": "NIfTI integer patient centers; XR normalized texture centers at (i+0.5)/dimensions",
               "nifti_path": target.name, "nifti_sha256": digest(target),
               "input_conversion": "Original f16 -> exact f32; transpose kji to ijk; LPS to RAS",
               "intensity_roundtrip_exact": True, "affine_roundtrip_verified": True,
               "patient_orientation_basis": "Pinned original dicom_mri generator and DICOM ImageOrientationPatient"}
    (output / "input.json").write_bytes(canonical(receipt))
    return receipt


def run_synthseg_v1(input_directory, synthseg_directory, *, timeout_seconds=1800, threads=2):
    """Run pinned official v1 weights with the installed legacy Keras runtime.

    v1 is intentional: official upstream bundles those weights. Missing v2/QC
    weights are not silently substituted. Results remain unreviewed inferences.
    """
    root, model_root = Path(input_directory).absolute(), Path(synthseg_directory).absolute()
    receipt = parse_json((root / "input.json").read_bytes())
    source = root / "source.nii.gz"
    model = model_root / "models/synthseg_1.0.h5"
    if digest(source) != receipt["nifti_sha256"] or not model.is_file() or digest(model) != SYNTHSEG_MODEL_SHA:
        raise SemanticError("source_mismatch", "MRI input or pinned SynthSeg weights differ")
    if not 1 <= threads <= 4 or not 1 <= timeout_seconds <= 3600:
        raise SemanticError("invalid_specialist_request", "CPU thread/timeout bounds exceeded")
    output = root / "segmentation.nii.gz"
    if output.exists():
        raise SemanticError("output_exists", "Segmentation output already exists")
    environment = os.environ.copy()
    environment.update({"TF_USE_LEGACY_KERAS": "1", "TF_NUM_INTEROP_THREADS": "1",
                        "TF_NUM_INTRAOP_THREADS": str(threads), "OMP_NUM_THREADS": str(threads),
                        "TF_CPP_MIN_LOG_LEVEL": "2", "CUDA_VISIBLE_DEVICES": "-1"})
    command = [sys.executable, "-m", "assistant.semantic.synthseg_worker", str(root), str(model_root)]
    with (root / "synthseg.log").open("wb") as log:
        try:
            result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                                    env=environment, timeout=timeout_seconds, check=False)
        except (OSError, subprocess.TimeoutExpired) as error:
            raise SemanticError("specialist_failed", "SynthSeg failed/timed out; inspect the retained specialist log") from error
    if result.returncode != 0 or not output.is_file():
        raise SemanticError("specialist_failed", "SynthSeg failed; inspect the retained specialist log")
    align_mask_to_original(root)
    return summarize_segmentation(root, model_root)


def align_mask_to_original(input_directory):
    """Return the model's 1mm mask to the exact original grid, nearest label only."""
    np, nib = scientific_dependencies()
    from nibabel.processing import resample_from_to
    root = Path(input_directory)
    output_path, model_grid = root / "segmentation.nii.gz", root / "segmentation-model-grid.nii.gz"
    mask_path = output_path if output_path.exists() else model_grid
    source, mask = nib.load(root / "source.nii.gz"), nib.load(mask_path)
    if mask_path == output_path and source.shape == mask.shape and np.allclose(source.affine, mask.affine, atol=1e-4):
        return
    if model_grid.exists() and mask_path != model_grid:
        raise SemanticError("output_exists", "Original model-grid segmentation already exists")
    # Nibabel retains a lazy file proxy: finish reading before renaming its input.
    aligned = resample_from_to(mask, (source.shape, source.affine), order=0, mode="constant", cval=0)
    image = nib.Nifti1Image(np.asarray(aligned.dataobj).astype(np.uint16), source.affine)
    image.header.set_xyzt_units("mm")
    image.set_sform(source.affine, code=1)
    image.set_qform(source.affine, code=1)
    if mask_path != model_grid:
        os.rename(output_path, model_grid)
    temporary = root / ".aligned.nii.gz"
    nib.save(image, temporary)
    os.replace(temporary, output_path)


def summarize_segmentation(input_directory, synthseg_directory):
    """Bind actual integer masks and their named regions to the original volume."""
    np, nib = scientific_dependencies()
    root, models = Path(input_directory), Path(synthseg_directory)
    receipt = parse_json((root / "input.json").read_bytes())
    source, output = nib.load(root / "source.nii.gz"), nib.load(root / "segmentation.nii.gz")
    if digest(root / "source.nii.gz") != receipt["nifti_sha256"]:
        raise SemanticError("source_mismatch", "MRI input was replaced")
    if source.shape != output.shape or not np.allclose(source.affine, output.affine, atol=1e-4):
        raise SemanticError("alignment_failed", "SynthSeg output was not returned to the original NIfTI grid")
    mask = np.asarray(output.dataobj)
    if not np.isfinite(mask).all() or not np.array_equal(mask, mask.astype(np.uint16)):
        raise SemanticError("invalid_segmentation", "Segmentation contains invalid labels")
    labels = np.load(models / "data/labels_classes_priors/synthseg_segmentation_labels.npy", allow_pickle=False)
    names = np.load(models / "data/labels_classes_priors/synthseg_segmentation_names.npy", allow_pickle=False)
    known = {int(label): str(name) for label, name in zip(labels, names)}
    if set(map(int, np.unique(mask))) - known.keys():
        raise SemanticError("invalid_segmentation", "Segmentation contains labels outside the pinned model vocabulary")
    volume_per_voxel = abs(float(np.linalg.det(source.affine[:3, :3])))
    patient_affine = np.asarray(receipt["voxel_to_source_lps_mm"])
    half_voxel = np.eye(4)
    half_voxel[:3, 3] = .5
    render_affine = patient_affine @ half_voxel
    regions = []
    for value in sorted(map(int, np.unique(mask))):
        if value == 0:
            continue
        indices = np.argwhere(mask == value)
        center = indices.mean(axis=0)
        patient_center = (patient_affine @ np.append(center, 1))[:3]
        render_center = (render_affine @ np.append(center, 1))[:3]
        regions.append({"label_value": value, "name": known[value], "voxel_count": int(len(indices)),
                        "hard_label_volume_mm3": len(indices) * volume_per_voxel,
                        "center_ijk": center.tolist(), "center_patient_lps_mm": patient_center.tolist(),
                        "center_recording_root_mm": render_center.tolist(),
                        "bounds_min_ijk": indices.min(axis=0).tolist(), "bounds_max_ijk": indices.max(axis=0).tolist()})
    if not regions:
        raise SemanticError("invalid_segmentation", "Model output contains no foreground regions")
    artifact = {"format": "rerun-xr-anatomy/1", **{k: receipt[k] for k in ("source_sha256", "replay_manifest_sha256", "store_id")},
                "input_sha256": receipt["nifti_sha256"], "mask_path": "segmentation.nii.gz",
                "mask_sha256": digest(root / "segmentation.nii.gz"), "mask_shape_ijk": list(mask.shape),
                "voxel_to_patient_lps_mm": receipt["voxel_to_source_lps_mm"],
                "voxel_to_recording_root_mm": render_affine.tolist(),
                "voxel_center_convention": "recorded_normalized_texture_centers",
                "voxel_to_nifti_ras_mm": receipt["voxel_to_nifti_ras_mm"],
                "method": "SynthSeg 1.0", "inference_mode": "Full volume, 1mm processing; flip augmentation disabled (fast)",
                "original_grid_resampling": "Nearest label; no interpolated label IDs", "model_revision": SYNTHSEG_REVISION,
                "model_sha256": SYNTHSEG_MODEL_SHA, "regions": regions,
                "alignment_verified": True, "review_status": "unreviewed_model_inference",
                "qc_model_available": False, "clinical_ground_truth": False,
                "volume_measure": "Hard mask voxel counts, not posterior soft volumes"}
    model_grid = root / "segmentation-model-grid.nii.gz"
    if model_grid.exists():
        artifact["model_grid_sha256"] = digest(model_grid)
    (root / "anatomy.json").write_bytes(canonical(artifact))
    return artifact


def export_region_surfaces(input_directory, *, maximum_faces=5000, selected_labels=None):
    """March actual mask boundaries, then bound display geometry by decimation.

    A surface is an approximate display derivative, not the original voxel mask
    and not evidence for more accurate volume measurements or confidence.
    """
    np, nib = scientific_dependencies()
    try:
        from skimage.measure import marching_cubes
        import fast_simplification
    except ImportError as error:
        raise SemanticError("specialist_unavailable", "Surface export requires scikit-image and fast-simplification") from error
    if not 100 <= maximum_faces <= 10000:
        raise SemanticError("size_limit", "Surface budget must be 100..10000 triangles")
    root = Path(input_directory)
    artifact = parse_json((root / "anatomy.json").read_bytes())
    if digest(root / artifact["mask_path"]) != artifact["mask_sha256"]:
        raise SemanticError("source_mismatch", "Original segmentation mask changed")
    image = nib.load(root / artifact["mask_path"])
    mask = np.asarray(image.dataobj)
    affine = np.asarray(artifact["voxel_to_recording_root_mm"])
    directory = root / "surfaces"
    directory.mkdir(exist_ok=True)
    for region in artifact["regions"]:
        label = region["label_value"]
        if selected_labels is not None and label not in selected_labels:
            continue
        lower = np.maximum(np.asarray(region["bounds_min_ijk"]) - 1, 0)
        upper = np.minimum(np.asarray(region["bounds_max_ijk"]) + 2, mask.shape)
        cut = mask[tuple(slice(a, b) for a, b in zip(lower, upper))] == label
        # Padding seals any label touching original volume edges; offset is exact.
        cut = np.pad(cut, 1)
        vertices, faces, _, _ = marching_cubes(cut.astype(np.float32), level=0.5, allow_degenerate=False)
        vertices += lower - 1
        original_faces = len(faces)
        if len(faces) > maximum_faces:
            vertices, faces = fast_simplification.simplify(vertices, faces, target_count=maximum_faces)
        if len(vertices) > 10000 or len(faces) > maximum_faces:
            raise SemanticError("size_limit", "Decimated surface exceeds declared budget")
        points = (affine[:3, :3] @ vertices.T).T + affine[:3, 3]
        geometry = {"format": "rerun-xr-region-surface/1", "source_sha256": artifact["source_sha256"],
                    "replay_manifest_sha256": artifact["replay_manifest_sha256"],
                    "store_id": artifact["store_id"], "label_value": label, "name": region["name"],
                    "mask_sha256": artifact["mask_sha256"], "model_sha256": artifact["model_sha256"],
                    "coordinate_space": "recording_root", "units": "mm", "source_entity_path": "/volume",
                    "voxel_center_convention": artifact["voxel_center_convention"],
                    "patient_voxel_affine": artifact["voxel_to_patient_lps_mm"],
                    "render_voxel_affine": artifact["voxel_to_recording_root_mm"],
                    "vertices": np.round(points, 6).tolist(), "triangles": faces.astype(int).tolist(),
                    "derivation": "Marching cubes at voxel label boundary; quadric triangle decimation",
                    "original_triangle_count": original_faces, "triangle_count": len(faces),
                    "vertex_count": len(vertices), "approximate_display_geometry": True,
                    "decimation_error_bound_mm": None, "review_status": artifact["review_status"]}
        path = directory / (str(label) + ".json")
        data = canonical(geometry)
        if len(data) > 2 * 1024 * 1024:
            raise SemanticError("size_limit", "Region surface exceeds 2 MiB query admission")
        path.write_bytes(data)
        region["surface"] = {"path": "surfaces/" + path.name, "sha256": digest(path),
                             "bytes": len(data), "vertex_count": len(vertices), "triangle_count": len(faces),
                             "coordinate_space": "recording_root", "approximate_display_geometry": True}
    (root / "anatomy.json").write_bytes(canonical(artifact))
    return artifact


def render_review_slices(input_directory):
    """Actual source intensity and label-overlay QC panels, with RAS directions."""
    np, nib = scientific_dependencies()
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    root = Path(input_directory)
    source = nib.as_closest_canonical(nib.load(root / "source.nii.gz"))
    mask = nib.as_closest_canonical(nib.load(root / "segmentation.nii.gz"))
    if source.shape != mask.shape or not np.allclose(source.affine, mask.affine):
        raise SemanticError("alignment_failed", "QC source/mask grids differ")
    data, labels = np.asarray(source.dataobj), np.asarray(mask.dataobj)
    positions = [int(data.shape[a] * f) for a, f in enumerate([.5, .5, .5])]
    fig, axes = plt.subplots(2, 3, figsize=(12, 9), layout="constrained")
    zooms = source.header.get_zooms()[:3]
    maximum = float(np.percentile(data, 99.5))
    for axis in range(3):
        intensity = np.take(data, positions[axis], axis=axis).T
        label_slice = np.ma.masked_where(np.take(labels, positions[axis], axis=axis).T == 0,
                                        np.take(labels, positions[axis], axis=axis).T)
        displayed_axes = [a for a in range(3) if a != axis]
        horizontal, vertical = displayed_axes
        extent = (0, data.shape[horizontal] * float(zooms[horizontal]), 0, data.shape[vertical] * float(zooms[vertical]))
        for row in range(2):
            axes[row, axis].imshow(intensity, cmap="gray", origin="lower", vmin=0, vmax=maximum, extent=extent, aspect="equal")
            if row:
                axes[row, axis].imshow(label_slice, cmap="tab20", origin="lower", alpha=.45, vmin=0, vmax=60, extent=extent, aspect="equal")
            axes[row, axis].set_title(["Sagittal: A right / S up", "Coronal: R right / S up", "Axial: R right / A up"][axis])
            axes[row, axis].axis("off")
    fig.suptitle("Pinned original MRI + actual SynthSeg 1.0 mask (model inference; not clinical ground truth)")
    target = root / "anatomy-review.png"
    fig.savefig(target, dpi=140)
    plt.close(fig)
    return target


def import_anatomy(db, package, profile, pinned, artifact_path, entity_refs, staging):
    """Install actual model-mask regions without calling them annotated truth."""
    import shutil
    from .bundle import _coverage, _ref, _text
    from .package import child
    np, nib = scientific_dependencies()
    path = Path(artifact_path).absolute()
    if not (profile == "mri" and pinned) or path.is_symlink() or path.stat().st_size > 2 * 1024 * 1024:
        raise SemanticError("source_mismatch", "Anatomy artifact is not associated with this qualified MRI source")
    value = parse_json(path.read_bytes())
    if (value.get("format") != "rerun-xr-anatomy/1" or value.get("source_sha256") != package.source_sha
            or value.get("replay_manifest_sha256") != package.identity or value.get("store_id") != package.store_id
            or value.get("model_sha256") != SYNTHSEG_MODEL_SHA or value.get("model_revision") != SYNTHSEG_REVISION
            or value.get("alignment_verified") is not True or value.get("clinical_ground_truth") is not False):
        raise SemanticError("source_mismatch", "Anatomy model/source binding or inference qualification differs")
    regions = value.get("regions", [])
    if not isinstance(regions, list) or not 1 <= len(regions) <= 128 or "/volume" not in entity_refs:
        raise SemanticError("invalid_segmentation", "Invalid region inventory or original volume association")
    mask_path = child(path.parent, value["mask_path"])
    if mask_path.stat().st_size > 32 * 1024 * 1024 or digest(mask_path) != value["mask_sha256"]:
        raise SemanticError("source_mismatch", "Anatomy mask checksum/size differs")
    image = nib.load(mask_path)
    if (list(image.shape) != value.get("mask_shape_ijk") or np.prod(image.shape) > 64 * 1024 * 1024
            or len(image.shape) != 3 or not np.allclose(image.affine, value.get("voxel_to_nifti_ras_mm"), atol=1e-4)):
        raise SemanticError("alignment_failed", "Anatomy mask and declared original grid differ")
    source, raw, shape, params = volume_evidence(package)
    del raw
    affine = np.asarray(params["world_from_volume"]).reshape((4, 4), order="F") @ np.diag([1 / s for s in shape] + [1])
    half_voxel = np.eye(4)
    half_voxel[:3, 3] = .5
    affine_render = affine @ half_voxel
    if (list(image.shape) != list(shape) or not np.allclose(affine, value["voxel_to_patient_lps_mm"], atol=1e-5)
            or not np.allclose(affine_render, value["voxel_to_recording_root_mm"], atol=1e-5)):
        raise SemanticError("alignment_failed", "Anatomy mask transform differs from original XR volume")
    data = np.asarray(image.dataobj)
    label_values, counts = np.unique(data, return_counts=True)
    observed = {int(k): int(v) for k, v in zip(label_values, counts) if k != 0}
    if {r["label_value"]: r["voxel_count"] for r in regions} != observed or len(regions) != len(observed):
        raise SemanticError("invalid_segmentation", "Region counts differ from actual original-grid mask")
    directory = staging / "assets/anatomy"
    directory.mkdir(parents=True)
    shutil.copyfile(mask_path, directory / "mask.nii.gz")
    document_ref = _ref("anatomy", package.source_sha, value["mask_sha256"], value["model_sha256"])
    db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (document_ref, "model_segmentation",
        _text({"mask_asset": "assets/anatomy/mask.nii.gz", "mask_sha256": value["mask_sha256"]}),
        _text({k: v for k, v in value.items() if k != "regions"})))
    chinese = {2: "左大脑白质", 3: "左大脑皮层", 8: "左小脑皮层", 10: "左丘脑", 16: "脑干", 17: "左海马", 18: "左杏仁核",
               41: "右大脑白质", 42: "右大脑皮层", 47: "右小脑皮层", 49: "右丘脑", 53: "右海马", 54: "右杏仁核"}
    refs = []
    for region in regions:
        label = int(region["label_value"])
        if not isinstance(region.get("name"), str) or len(region["name"].encode()) > 256:
            raise SemanticError("invalid_segmentation", "Invalid anatomical region label")
        ref = _ref("region", package.source_sha, value["mask_sha256"], label)
        refs.append(ref)
        properties = {**region, "source_entity_ref": entity_refs["/volume"], "source_entity_path": "/volume",
                      "mask_asset": "assets/anatomy/mask.nii.gz", "mask_sha256": value["mask_sha256"],
                      "coordinate_space": "recording_root", "units": "mm",
                      "voxel_center_convention": "recorded_normalized_texture_centers",
                      "patient_voxel_affine": affine.tolist(), "render_voxel_affine": affine_render.tolist(),
                      "method": value["method"], "model_sha256": value["model_sha256"],
                      "review_status": value["review_status"], "confidence": None,
                      "confidence_reason": "No calibrated per-region probability is provided",
                      "grounding_kind": "model_inference", "evidence_ref": document_ref}
        surface = region.get("surface")
        if surface:
            surface_path = child(path.parent, surface["path"])
            if surface_path.stat().st_size > 2 * 1024 * 1024 or digest(surface_path) != surface["sha256"]:
                raise SemanticError("semantic_integrity", "Anatomical surface checksum/size differs")
            geometry = parse_json(surface_path.read_bytes())
            if (geometry.get("source_sha256") != package.source_sha or geometry.get("mask_sha256") != value["mask_sha256"]
                    or geometry.get("label_value") != label or geometry.get("coordinate_space") != "recording_root"
                    or len(geometry.get("vertices", [])) > 10000 or len(geometry.get("triangles", [])) > 10000):
                raise SemanticError("source_mismatch", "Anatomical surface identity or geometry bounds differ")
            target = directory / (str(label) + ".json")
            shutil.copyfile(surface_path, target)
            properties["surface_asset"] = target.relative_to(staging).as_posix()
        db.execute("INSERT INTO regions VALUES(?,?,?,?,?)", (ref, entity_refs["/volume"], region["name"],
                   chinese.get(label, ""), _text(properties)))
        db.execute("INSERT INTO relations VALUES(?,?,?,?)", (ref, "model_inferred_region_of", entity_refs["/volume"], document_ref))
    _coverage(db, "anatomy_model_regions", "available", "Actual source-aligned SynthSeg 1.0 mask; labels are model inferences requiring review", refs)
    _coverage(db, "anatomical_regions", "unavailable", "Source-aligned model regions are queryable; anatomical accuracy and patient laterality still require independent review", refs)
    _coverage(db, "anatomy_surface_presentation", "available" if any(r.get("surface") for r in regions) else "unavailable",
              "Bounded recording-root approximate mask surfaces" if any(r.get("surface") for r in regions) else "No surfaces exported", refs)

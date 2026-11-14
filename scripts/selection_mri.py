#!/usr/bin/env python3
"""Prepare the CC0, defaced OpenNeuro MRI from its original NIfTI grid.

No orientation is inferred from array shape. Rerun's voxel minimum-corner
transform is derived from the NIfTI voxel-centre affine, including reflection.
The optional SynthSeg worker consumes the unchanged original NIfTI, not the
lossily narrowed replay volume. All inference labels remain unreviewed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import uuid

DATASET = "OpenNeuro ds000114 v1.0.2"
DOI = "https://doi.org/10.18112/openneuro.ds000114.v1.0.2"
T1 = "sub-01_ses-test_T1w.nii.gz"
T1_SHA256 = "2bbe4430223d9b9ce47d4dab3ff398a69fefbb481cbf3bd136e07f363a73919c"
MODEL_REVISION = "2a2aa3bbfccb83f8253a51ca8b329b9938a2646d"
MODEL_SHA256 = "7d2e32d298fe38dc51ea38e6a8e8fc5c665d56b63cddb409e8b199535f8b5298"


def digest(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, value):
    Path(path).write_text(json.dumps(value, indent=2, allow_nan=False) + "\n")


def geometry(image):
    """Preserve NIfTI RAS+, q/sform, and the entire original affine."""
    import numpy as np
    import nibabel as nib
    affine = np.asarray(image.affine, dtype=np.float64)
    units, time_units = image.header.get_xyzt_units()
    scales = {"meter": 1.0, "mm": .001, "micron": .000001}
    if units not in scales or affine.shape != (4, 4) or not np.isfinite(affine).all():
        raise ValueError("Explicit finite NIfTI affine and physical units required")
    if not np.allclose(affine[3], [0, 0, 0, 1]) or abs(np.linalg.det(affine[:3, :3])) < 1e-12:
        raise ValueError("Noninvertible or projective NIfTI affine")
    if not int(image.header["sform_code"]) and not int(image.header["qform_code"]):
        raise ValueError("NIfTI has no declared qform/sform; orientation is unqualified")
    scale = scales[units]
    mm = affine.copy(); mm[:3, :] *= scale * 1000
    columns = affine[:3, :3]
    spacing = np.linalg.norm(columns, axis=0) * scale
    basis = columns * scale / spacing
    corner = (affine[:3, 3] - .5 * columns.sum(axis=1)) * scale
    return {
        "source_shape_ijk": list(image.shape), "source_units": [units, time_units],
        "voxel_to_nifti_ras_mm": mm.tolist(), "source_affine": affine.tolist(),
        "voxel_to_source_lps_mm": (np.diag([-1., -1., 1., 1.]) @ mm).tolist(),
        "axis_codes": list(nib.aff2axcodes(affine)),
        "laterality_basis": "NIfTI RAS+: +x is patient right; no array reorientation or left/right flip",
        "qform_code": int(image.header["qform_code"]), "sform_code": int(image.header["sform_code"]),
        "qform": image.get_qform().tolist(), "sform": image.get_sform().tolist(),
        "voxel_size_metres": spacing.tolist(), "volume_basis": basis.tolist(),
        "minimum_corner_ras_metres": corner.tolist(),
        "affine_determinant": float(np.linalg.det(columns)),
        "voxel_centre_rule": "world(i,j,k)=minimum_corner+basis@(voxel_size*([i,j,k]+0.5))",
    }


def qualified_image(path, expected_sha256=T1_SHA256):
    import nibabel as nib
    import numpy as np
    if digest(path) != expected_sha256:
        raise ValueError("Original MRI checksum differs")
    image = nib.load(path)
    if len(image.shape) != 3:
        raise ValueError("Expected one 3D anatomical T1 volume")
    values = np.asanyarray(image.dataobj)
    if not np.isfinite(values).all() or np.max(np.abs(values)) > 65504:
        raise ValueError("Original values cannot be narrowed to finite f16 without clamping")
    return image, values, geometry(image)


def prepare(source, output, *, rrd=False):
    import numpy as np
    source, output = Path(source).resolve(), Path(output).resolve()
    image, values, spatial = qualified_image(source)
    if output.exists() and any(output.iterdir()):
        raise ValueError("Output directory must be empty; never overwrite qualified evidence")
    output.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, output / "source.nii.gz")
    voxels = np.ascontiguousarray(values.transpose(2, 1, 0), dtype="<f2")
    receipt = {
        "schema": 1, "dataset": DATASET, "doi": DOI, "license": "CC0-1.0",
        "source_name": source.name, "source_sha256": digest(source),
        "nifti_sha256": digest(output / "source.nii.gz"), "nifti_path": "source.nii.gz",
        "source_unchanged": True, "source_bytes": source.stat().st_size,
        "source_dtype": str(values.dtype), "defacing": "Original publisher reports mri_deface; no face restored",
        "defacing_evidence": "https://pmc.ncbi.nlm.nih.gov/articles/PMC3641991/",
        "license_evidence": "https://raw.githubusercontent.com/OpenNeuroDatasets/ds000114/master/dataset_description.json",
        "replay_array_zyx": list(voxels.shape), "replay_conversion": "Transpose ijk to kji and narrow source values to IEEE f16; no normalization, clamping or reorientation",
        "f16_max_abs_error": float(np.max(np.abs(voxels.astype(np.float32)-values.transpose(2,1,0).astype(np.float32)))),
        "replay_duration_seconds": None, "static_volume": True,
        "clinical_ground_truth": False, **spatial,
    }
    if rrd:
        import rerun as rr
        import rerun.blueprint as rrb
        from rerun.blueprint.encodings import ComponentSourceKind, VisualizerComponentMapping
        recording = rr.RecordingStream("rerun_xr_openneuro_defaced_t1")
        target = output / "openneuro-t1.rrd"
        recording.save(target)
        recording.log("mri/t1", rr.Transform3D(mat3x3=spatial["volume_basis"], translation=spatial["minimum_corner_ras_metres"]), static=True)
        recording.log("mri/t1", rr.Volume3D(values=rr.TensorData(array=voxels), voxel_size=spatial["voxel_size_metres"], optical_density=8.0), static=True)
        recording.set_time("navigation", sequence=0)
        recording.log("description", rr.TextDocument(f"# Defaced anatomical MRI\n{DATASET}; CC0. Source NIfTI RAS+ affine preserved. Original subject T1, not a clinical diagnosis.\n{DOI}\nThe single navigation tick is authored UI metadata, not a recorded scan timestamp."))
        tensor = rr.Tensor.from_fields().visualizer(mappings=[VisualizerComponentMapping(target="Tensor:data", source_kind=ComponentSourceKind.SourceComponent, source_component="Volume3D:values")])
        from rerun.encodings import TensorDimensionSelection, TensorDimensionIndexSelection
        slices = []
        for _, name, width, height, hidden in orthogonal_slices():
            selection = rrb.TensorSliceSelection(width=TensorDimensionSelection(width), height=TensorDimensionSelection(height, invert=True), indices=[TensorDimensionIndexSelection(hidden, voxels.shape[hidden]//2)], slider=[hidden])
            slices.append(rrb.TensorView(name=name, origin="/mri/t1", overrides={"/mri/t1": tensor}, slice_selection=selection))
        recording.send_blueprint(rrb.Horizontal(rrb.Spatial3DView(name="MRI volume", origin="/mri"), slices[0], rrb.Vertical(slices[1], slices[2], row_shares=[1, 1]), column_shares=[2, 1, 1]))
        recording.flush()
        recording.disconnect()
        receipt["rrd"] = {"file": target.name, "sha256": digest(target), "bytes": target.stat().st_size, "sdk": rr.__version__, "timeline": "navigation", "authored_navigation_tick": 0, "recorded_temporal_data": False}
    recipe = {
        "schema": 1, "input": "source.nii.gz", "input_sha256": receipt["nifti_sha256"],
        "model_revision": MODEL_REVISION, "model_sha256": MODEL_SHA256,
        "command": [sys.executable, "-m", "assistant.semantic.synthseg_worker", str(output), "PINNED_SYNTHSEG_DIRECTORY"],
        "source_input": "Unchanged original NIfTI including original affine and units; not replay f16",
        "postprocess": "Nearest-neighbour resample label mask to original source shape+affine; preserve RAS+/LPS metadata; labels are unreviewed model inference",
        "inference_completed": False,
    }
    write_json(output / "input.json", receipt)
    write_json(output / "synthseg-recipe.json", recipe)
    return receipt


def infer(output, model_root, *, timeout=1800):
    import nibabel as nib
    import numpy as np
    from nibabel.processing import resample_from_to
    output, model_root = Path(output).resolve(), Path(model_root).resolve()
    receipt = json.loads((output / "input.json").read_text())
    model = model_root / "models/synthseg_1.0.h5"
    if digest(output / "source.nii.gz") != receipt["nifti_sha256"] or digest(model) != MODEL_SHA256:
        raise ValueError("Source or pinned SynthSeg model differs")
    if (output / "segmentation.nii.gz").exists():
        raise ValueError("Inference output already exists")
    env = dict(os.environ, TF_USE_LEGACY_KERAS="1", TF_NUM_INTEROP_THREADS="1", TF_NUM_INTRAOP_THREADS="2", OMP_NUM_THREADS="2", TF_CPP_MIN_LOG_LEVEL="2", CUDA_VISIBLE_DEVICES="-1")
    command = [sys.executable, "-m", "assistant.semantic.synthseg_worker", str(output), str(model_root)]
    with (output / "synthseg.log").open("wb") as log:
        subprocess.run(command, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT, env=env, timeout=timeout, check=True)
    source = nib.load(output / "source.nii.gz")
    raw_path = output / "segmentation.nii.gz"
    predicted = nib.load(raw_path)
    aligned = resample_from_to(predicted, (source.shape, source.affine), order=0, mode="constant", cval=0)
    labels = np.asanyarray(aligned.dataobj)
    if not np.isfinite(labels).all() or not np.array_equal(labels, labels.astype(np.uint16)):
        raise ValueError("Model labels are invalid")
    names_root = model_root / "data/labels_classes_priors"
    known_labels = np.load(names_root / "synthseg_segmentation_labels.npy", allow_pickle=False)
    known_names = np.load(names_root / "synthseg_segmentation_names.npy", allow_pickle=False)
    vocabulary = {int(label): str(name) for label, name in zip(known_labels, known_names)}
    if set(map(int, np.unique(labels))) - vocabulary.keys():
        raise ValueError("Model emitted unknown labels")
    aligned_image = nib.Nifti1Image(labels.astype(np.uint16), source.affine)
    aligned_image.header.set_xyzt_units(*source.header.get_xyzt_units())
    aligned_image.set_sform(source.affine, code=int(source.header["sform_code"]) or 1)
    aligned_image.set_qform(source.affine, code=int(source.header["qform_code"]) or 1)
    nib.save(aligned_image, output / "segmentation-source-grid.nii.gz")
    foreground = [int(x) for x in np.unique(labels) if x]
    if not foreground:
        raise ValueError("Model emitted no foreground regions")
    result = {"schema": 1, "model": "SynthSeg 1.0", "model_sha256": digest(model), "model_revision": MODEL_REVISION,
              "input_sha256": digest(output / "source.nii.gz"), "mask_sha256": digest(output / "segmentation-source-grid.nii.gz"),
              "mask": "segmentation-source-grid.nii.gz", "alignment": "Nearest-neighbour back to original NIfTI grid; no left/right reorientation",
              "source_shape": list(source.shape), "source_affine": source.affine.tolist(), "inference_completed": True,
              "clinical_ground_truth": False, "human_reviewed": False,
              "regions": [{"label": label, "name": vocabulary[label], "voxel_count": int(np.count_nonzero(labels == label))} for label in foreground]}
    write_json(output / "synthseg-result.json", result)
    return result


def verify_prepared(source, package, output):
    """Compare the actual native VOLM bytes and world positions to original MRI."""
    import numpy as np
    image, values, _ = qualified_image(source)
    package = Path(package)
    manifest = json.loads((package / "manifest.json").read_text())
    for item in manifest["files"]:
        relative = Path(item["path"])
        if relative.is_absolute() or ".." in relative.parts:
            raise ValueError("Package path escapes root")
        target = package / relative
        if target.stat().st_size != item["length"] or digest(target) != item["sha256"]:
            raise ValueError("Prepared package inventory changed")
    state = json.loads((package / "timelines/0000/state-0000.pack").read_bytes())
    entities = [e for e in state["scene"]["entities"] if e["kind"] == "volume"]
    if len(entities) != 1 or entities[0]["params"]["entity_path"] != "/mri/t1":
        raise ValueError("Expected one original T1 volume")
    blob = (package / "blobs/data-0000.pack").read_bytes()
    magic, minor, flags, blob_id, _, length = struct.unpack_from("<4sHHQII", blob)
    x, y, z, fmt, _ = struct.unpack_from("<3HBB", blob, 24)
    if (magic, minor, flags, fmt) != (b"VOLM", 1, 0, 2) or length + 24 != len(blob):
        raise ValueError("Expected an original f16 VOLM")
    if (x, y, z) != image.shape or blob_id not in entities[0]["blob_ids"]:
        raise ValueError("Volume dimensions/identity differ")
    expected = np.ascontiguousarray(values.transpose(2, 1, 0), dtype="<f2").tobytes()
    if blob[60:60+len(expected)] != expected or any(blob[60+len(expected):]):
        raise ValueError("Native texels differ from independently narrowed original values")
    world = np.asarray(entities[0]["params"]["world_from_volume"]).reshape(4, 4, order="F")
    affine = np.asarray(image.affine).copy()
    scales = {"mm": .001, "meter": 1., "micron": .000001}
    affine[:3] *= scales[image.header.get_xyzt_units()[0]]
    probes = [(i, j, k) for i in [0, x-1] for j in [0, y-1] for k in [0, z-1]] + [(x//2, y//2, z//2)]
    errors = []
    for probe in probes:
        actual = world @ np.r_[(np.asarray(probe)+.5)/image.shape, 1.]
        original = affine @ np.r_[probe, 1.]
        errors.append(float(np.max(np.abs(actual-original))))
    if max(errors) > 1e-7:
        raise ValueError("Native world positions fail original-affine laterality checks")
    result = {"schema": 1, "result": "passed", "original_sha256": digest(source),
              "package_manifest_sha256": digest(package / "manifest.json"), "exact_f16_voxels_compared": x*y*z,
              "original_affine_probes": len(probes), "max_world_error_metres": max(errors),
              "package_complete": manifest["complete"], "device_verified": False,
              "scope": "Native package bytes and original-grid positions; software rendering and APK admission remain separate"}
    write_json(output, result)
    return result


def archive_prepared(package, output, compression_level=10):
    """Create the bounded RXBA0001/Zstandard container used by bundled examples."""
    if not isinstance(compression_level, int) or isinstance(compression_level, bool) or not 1 <= compression_level <= 19:
        raise ValueError("Compression level must be an integer from 1 through 19")
    package, output = Path(package).resolve(), Path(output).resolve()
    manifest = json.loads((package / "manifest.json").read_text())
    files = {"manifest.json": package / "manifest.json"}
    for item in manifest["files"]:
        relative = Path(item["path"])
        if relative.is_absolute() or ".." in relative.parts:
            raise ValueError("Package path escapes root")
        target = package / relative
        if target.is_symlink() or not target.is_file() or digest(target) != item["sha256"] or target.stat().st_size != item["length"]:
            raise ValueError("Prepared package inventory changed")
        files[relative.as_posix()] = target
    if len(files) > 4096 or sum(path.stat().st_size for path in files.values()) > 1024**3:
        raise ValueError("Archive exceeds bounded extraction allowance")
    if output.exists():
        raise ValueError("Archive output already exists")
    with output.open("xb") as stream:
        process = subprocess.Popen(["zstd", f"-{compression_level}", "-T1", "--check", "--zstd=wlog=23", "-c"], stdin=subprocess.PIPE, stdout=stream)
        try:
            process.stdin.write(b"RXBA0001" + struct.pack("<I", len(files)))
            for name, path in sorted(files.items()):
                encoded = name.encode("utf-8")
                if not 0 < len(encoded) <= 1024:
                    raise ValueError("Invalid archive path length")
                process.stdin.write(struct.pack("<HQ", len(encoded), path.stat().st_size) + bytes.fromhex(digest(path)) + encoded)
                with path.open("rb") as source:
                    shutil.copyfileobj(source, process.stdin)
            process.stdin.close()
            if process.wait():
                raise ValueError("Zstandard compression failed")
        except BaseException:
            process.kill(); process.wait()
            raise
    receipt = {"schema": 1, "format": "RXBA0001", "bytes": output.stat().st_size, "sha256": digest(output),
               "package_manifest_sha256": digest(package / "manifest.json"), "files": len(files),
               "package_complete": manifest["complete"], "qualified_for_apk": False,
               "compression_level": compression_level,
               "scope": "Measured container only; final runtime rendering and APK admission remain separate"}
    write_json(output.with_suffix(".json"), receipt)
    return receipt


def parse_tensor_identity(dump):
    """Read identity from a real upstream verbose dump; chunk IDs are not RowIds."""
    stores = set(re.findall(r'StoreId\(\s*Recording,\s*"([^"]+)",\s*"([0-9a-fA-F]{32})",', dump))
    if len(stores) != 1:
        raise ValueError("Expected one original recording store")
    chunks = [chunk for chunk in re.split(r"(?m)^Chunk\(", dump)[1:] if "Volume3D:values" in chunk]
    if len(chunks) != 1:
        raise ValueError("Expected one original volume component chunk")
    chunk = chunks[0]
    header = chunk.splitlines()[0]
    if not re.search(r"with 1 rows .* - /mri/t1 -\s*$", header):
        raise ValueError("Expected one static volume row without temporal columns")
    rows = re.findall(r"\brow_([0-9a-fA-F]{32})\b", chunk)
    shape = re.findall(r"shape: \[([0-9, ]+)\]", chunk)
    chunk_id = re.match(r"chunk_([0-9a-fA-F]{32})", chunk)
    if len(rows) != 1 or len(shape) != 1 or chunk_id is None:
        raise ValueError("Original volume row identity/shape is ambiguous")
    dims = [int(x.strip()) for x in shape[0].split(",")]
    if len(dims) != 3 or any(x <= 0 for x in dims):
        raise ValueError("Expected original three-dimensional tensor")
    app, store = next(iter(stores))
    return {"store_id": f"Recording:{app}:{store.lower()}", "entity_path": "/mri/t1", "row_id": rows[0].lower(),
            "chunk_id": chunk_id.group(1).lower(), "component": "Volume3D:values", "dimensions_zyx": dims,
            "static_data": True, "sample_time": None}


def capture_tensor_identity(rrd, output, *, rerun_cli="rerun"):
    rrd, output = Path(rrd).resolve(), Path(output).resolve()
    if output.exists() or output.with_suffix(".txt").exists():
        raise ValueError("Identity evidence output already exists")
    command = [rerun_cli, "rrd", "print", "-vvv", "--entity", "/mri/t1", str(rrd)]
    result = subprocess.run(command, check=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=90)
    if len(result.stdout.encode()) > 1024 * 1024:
        raise ValueError("Unexpectedly large source identity dump")
    identity = parse_tensor_identity(result.stdout)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.with_suffix(".txt").write_text(result.stdout)
    identity.update(schema=1, source_rrd_sha256=digest(rrd), source_bytes=rrd.stat().st_size,
                    source_dump_sha256=digest(output.with_suffix(".txt")), command=command)
    write_json(output, identity)
    return identity


def atomic_bytes(path, body):
    """Break a cloned package's hard link before modifying metadata."""
    path = Path(path); temporary = path.with_name(path.name + ".selection-tmp")
    temporary.write_bytes(body); os.replace(temporary, path)


def orthogonal_slices():
    """view id, anatomical name, source width/height dimensions, hidden dimension."""
    return [(0, "T1 axial", 2, 1, 0), (2, "T1 coronal", 2, 0, 1), (3, "T1 sagittal", 1, 0, 2)]


def orthogonal_layout():
    """Authored MRI workbench: volume, top slice, then two side slices."""
    return {
        "root_container": 0,
        "containers": [
            {"container_id": 0, "kind": "Horizontal", "children": [{"view_id": 1, "share": 2}, {"view_id": 0, "share": 1}, {"container_id": 1, "share": 1}], "col_shares": [2, 1, 1], "visible": True},
            {"container_id": 1, "kind": "Vertical", "children": [{"view_id": 2, "share": 1}, {"view_id": 3, "share": 1}], "row_shares": [1, 1], "visible": True},
        ],
        "layout_rects": [{"view_id": 1, "rect": [0, 0, .5, 1]}, {"view_id": 0, "rect": [.5, 0, .25, 1]}, {"view_id": 2, "rect": [.75, 0, .25, .5]}, {"view_id": 3, "rect": [.75, .5, .25, .5]}],
    }


def attach_tensors(package, rrd, identity_path, output):
    """Add three authored orthogonal controls backed by one original static VOLM.

    The original RRD, source package, geometry, RowId, staticness and texels stay
    unchanged. The new presentation is explicitly authored, not a recorded layout.
    """
    package, rrd, output = Path(package).resolve(), Path(rrd).resolve(), Path(output).resolve()
    identity_path = Path(identity_path).resolve()
    identity = json.loads(identity_path.read_text())
    dump_path = identity_path.with_suffix(".txt")
    if digest(dump_path) != identity["source_dump_sha256"] or parse_tensor_identity(dump_path.read_text()) != {k: identity[k] for k in parse_tensor_identity(dump_path.read_text())}:
        raise ValueError("Original source identity evidence changed")
    manifest = json.loads((package / "manifest.json").read_text())
    original_manifest_sha = digest(package / "manifest.json")
    if digest(rrd) != identity["source_rrd_sha256"] or identity["source_rrd_sha256"] != manifest["source_sha256"] or identity["store_id"] != manifest["store_id"]:
        raise ValueError("Tensor source recording association differs")
    if output.exists() or output == package or package in output.parents:
        raise ValueError("New immutable output must be outside the original package")
    inventory = {item["path"]: item for item in manifest["files"]}
    for relative, item in inventory.items():
        if Path(relative).is_absolute() or ".." in Path(relative).parts:
            raise ValueError("Package path escapes root")
        if digest(package / relative) != item["sha256"] or (package / relative).stat().st_size != item["length"]:
            raise ValueError("Original package inventory changed")
    directory = json.loads((package / "timelines/0000/directory.json").read_text())
    if len(manifest["timelines"]) != 1 or directory["transitions"] or len(directory["checkpoints"]) != 1 or directory["checkpoints"][0]["count"] != 1:
        raise ValueError("Expected one static original checkpoint")
    checkpoint_item = next(item for item in manifest["files"] if item["id"] == directory["checkpoints"][0]["file_id"])
    checkpoint = bytearray((package / checkpoint_item["path"]).read_bytes())
    if len(checkpoint) != 64 or struct.unpack_from("<4sHHIIQQ", checkpoint) != (b"RXPK", 1, 3, 32, 32, 1, 0):
        raise ValueError("Unexpected checkpoint index")
    _, _, state_id, length, offset = struct.unpack_from("<qQIIQ", checkpoint, 32)
    state_item = next(item for item in manifest["files"] if item["id"] == state_id)
    state_body = (package / state_item["path"]).read_bytes()
    if offset or length != len(state_body):
        raise ValueError("Expected an isolated static checkpoint")
    state = json.loads(state_body)
    volumes = [item for item in state["scene"]["entities"] if item["kind"] == "volume" and item["params"]["entity_path"] == identity["entity_path"]]
    if len(volumes) != 1:
        raise ValueError("Missing original volume representation")
    volume = volumes[0]; params = volume["params"]
    if params["static_data"] is not True or params["source_sample_time"] is not None or params["source_dimensions"] != identity["dimensions_zyx"][::-1]:
        raise ValueError("Original volume lifetime or dimensions differ")
    if volume["density"]["delivered"] != volume["density"]["source"] or len(volume["blob_ids"]) != 1:
        raise ValueError("Expected full original volume")
    blob_id = volume["blob_ids"][0]
    # Original package includes exactly one VOLM. Reuse it without a texel copy.
    blob_files = [item for item in manifest["files"] if item["path"].startswith("blobs/data-")]
    if len(blob_files) != 1:
        raise ValueError("Expected a single original volume pack")
    with (package / blob_files[0]["path"]).open("rb") as stream:
        header = stream.read(60)
    if header[:4] != b"VOLM" or struct.unpack_from("<Q", header, 8)[0] != blob_id or header[30] != 2 or list(struct.unpack_from("<3H", header, 24)) != params["source_dimensions"]:
        raise ValueError("Original tensor volume header differs")
    low, high = struct.unpack_from("<2f", header, 44)
    templates = [view for view in state["blueprint"]["views"] if view["class"] == "Tensor"]
    if len(templates) not in (1, 3):
        raise ValueError("Expected one template or three original orthogonal tensor views")
    template = templates[0]
    maps = template.get("settings", {}).get("$entities", {}).values()
    if not any(v.get("VisualizerInstruction", {}).get("component_map", {}).get("source_component") == "Volume3D:values" for v in maps):
        raise ValueError("Original Tensor view does not map this volume component")
    definition = orthogonal_slices()
    sources, views = [], [view for view in state["blueprint"]["views"] if view["class"] != "Tensor"]
    if len(views) != 1 or views[0]["class"] != "Spatial3D":
        raise ValueError("Expected the one original volume view")
    # Rerun source view UUID ordering can assign different integer ids between
    # exports. Normalize only authored presentation ids, retaining source UUIDs
    # and original geometry/texels and recording the previous source blueprint.
    original_volume_view = volume["view_id"]
    views[0]["view_id"] = volume["view_id"] = 1
    for anchor in state["provenance"].get("query_anchors", []):
        if anchor["view_id"] == original_volume_view and anchor["entity_idx"] == volume["entity_idx"]:
            anchor["view_id"] = 1
    dims = identity["dimensions_zyx"]
    for view_id, name, width, height, hidden in definition:
        view = json.loads(json.dumps(template)); view.update(view_id=view_id, name=name, entity_idx=[volume["entity_idx"]], source_uuid=str(uuid.uuid5(uuid.NAMESPACE_URL, manifest["source_sha256"]+":"+name)))
        views.append(view)
        sources.append({"view_id": view_id, "entity_idx": volume["entity_idx"], "entity_path": identity["entity_path"], "timeline": state["timeline_id"],
                        "static_data": True, "sample_time": None, "row_id": identity["row_id"], "component": identity["component"],
                        "dimensions": [{"size": n} for n in dims], "encoding": "volume_f16", "blob_id": str(blob_id), "value_range": [low, high],
                        "default_controls": {"selection": {"width": {"dimension": width, "invert": False}, "height": {"dimension": height, "invert": True},
                                                           "indices": {str(hidden): dims[hidden]//2}, "sliders": [hidden]}, "colormap": "Grayscale", "gamma": 1, "filter": "Nearest", "value_range": None}})
    blueprint = state["blueprint"]
    original_blueprint_store = blueprint.get("source_store_id")
    blueprint.update(source="authored_package_presentation", source_store_id=None, views=sorted(views, key=lambda v: v["view_id"]), active_views=[0,1,2,3], **orthogonal_layout())
    state["provenance"]["authored_tensor_presentation"] = {"source_package_manifest_sha256": original_manifest_sha, "recorded_blueprint_store_id": original_blueprint_store,
        "description": "Three independent source-array orthogonal slices; authored layout and anatomical view names; original static volume row reused"}
    body = json.dumps(state, sort_keys=True, separators=(",", ":")).encode()
    struct.pack_into("<I", checkpoint, 52, len(body))
    output.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(package, output, copy_function=os.link)
    def replace(relative, raw):
        target=output/relative; target.parent.mkdir(parents=True, exist_ok=True); atomic_bytes(target, raw)
        item=inventory.get(relative)
        if item is None:
            item={"id": max(x["id"] for x in manifest["files"])+1,"path":relative}; manifest["files"].append(item); inventory[relative]=item
        item.update(length=len(raw), sha256=digest(target))
    replace(state_item["path"], body)
    replace(checkpoint_item["path"], bytes(checkpoint))
    catalog={"schema":1,"store_id":manifest["store_id"],"source_sha256":manifest["source_sha256"],"sources":sources}
    replace("queries/tensors.json", json.dumps(catalog,sort_keys=True,separators=(",",":")).encode())
    if "tensor_rows_v1" not in manifest["required_features"]:
        manifest["required_features"].append("tensor_rows_v1")
    manifest["profile"]["selected_views"] = [0, 1, 2, 3]
    manifest["provenance"]["tensor_presentation"]={"source_package_manifest_sha256":original_manifest_sha,"identity_evidence_sha256":digest(identity_path),"layout_authored":True,"texel_bytes_added":0}
    atomic_bytes(output/"manifest.json",json.dumps(manifest,sort_keys=True,separators=(",",":")).encode())
    if digest(package/"manifest.json") != original_manifest_sha:
        raise ValueError("Original package was changed")
    original_inventory=json.loads((package/"manifest.json").read_text())["files"]
    if any(digest(package/x["path"]) != x["sha256"] for x in original_inventory):
        raise ValueError("Original package file changed")
    receipt={"schema":1,"result":"attached","original_package_manifest_sha256":original_manifest_sha,"new_package_manifest_sha256":digest(output/"manifest.json"),
             "source_rrd_sha256":manifest["source_sha256"],"source_row_id":identity["row_id"],"static_data":True,"sample_time":None,"tensor_views":3,
             "reused_volume_blob_id":str(blob_id),"added_voxel_bytes":0,"original_package_unchanged":True,"package_complete":manifest["complete"],"rendered_in_app":False}
    write_json(output.parent/(output.name+"-attachment.json"), receipt)
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    prep = sub.add_parser("prepare"); prep.add_argument("--source", type=Path, required=True); prep.add_argument("--output", type=Path, required=True); prep.add_argument("--rrd", action="store_true")
    run = sub.add_parser("infer"); run.add_argument("--output", type=Path, required=True); run.add_argument("--model-root", type=Path, required=True); run.add_argument("--timeout", type=int, default=1800)
    verify = sub.add_parser("verify"); verify.add_argument("--source", type=Path, required=True); verify.add_argument("--package", type=Path, required=True); verify.add_argument("--output", type=Path, required=True)
    archive = sub.add_parser("archive"); archive.add_argument("--package", type=Path, required=True); archive.add_argument("--output", type=Path, required=True)
    identity = sub.add_parser("source-row"); identity.add_argument("--rrd", type=Path, required=True); identity.add_argument("--output", type=Path, required=True); identity.add_argument("--rerun-cli",default="rerun")
    attach = sub.add_parser("attach-tensors"); attach.add_argument("--package",type=Path,required=True); attach.add_argument("--rrd",type=Path,required=True); attach.add_argument("--identity",type=Path,required=True); attach.add_argument("--output",type=Path,required=True)
    args = parser.parse_args()
    if args.action == "prepare":
        value = prepare(args.source, args.output, rrd=args.rrd)
    elif args.action == "infer":
        value = infer(args.output, args.model_root, timeout=args.timeout)
    elif args.action == "verify":
        value = verify_prepared(args.source, args.package, args.output)
    elif args.action == "archive":
        value = archive_prepared(args.package, args.output)
    elif args.action == "source-row":
        value = capture_tensor_identity(args.rrd, args.output, rerun_cli=args.rerun_cli)
    else:
        value = attach_tensors(args.package,args.rrd,args.identity,args.output)
    print(json.dumps(value, indent=2))


if __name__ == "__main__":
    main()

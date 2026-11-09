"""Optional specialist inputs must be real, source-associated artifacts."""
from __future__ import annotations

import hashlib
import math
from pathlib import Path
import xml.etree.ElementTree as ET

from .package import SemanticError, canonical
from .profiles import SO100_URDF_SHA, UPSTREAM


def import_urdf(db, package, profile, pinned, path, entity_refs):
    from .bundle import _coverage, _ref, _text
    raw = Path(path).read_bytes()
    if len(raw) > 4 * 1024 * 1024 or b"<!DOCTYPE" in raw or b"<!ENTITY" in raw:
        raise SemanticError("invalid_urdf", "URDF exceeds bounds or contains DTD/entity declarations")
    actual = hashlib.sha256(raw).hexdigest()
    if not (profile == "urdf" and pinned and actual == SO100_URDF_SHA):
        raise SemanticError("source_mismatch", "URDF has no verified association with this recording")
    try:
        root = ET.fromstring(raw)
    except ET.ParseError as error:
        raise SemanticError("invalid_urdf", "Malformed URDF XML") from error
    if root.tag != "robot":
        raise SemanticError("invalid_urdf", "URDF root must be robot")
    links = {link.get("name") for link in root.findall("link")}
    if None in links or len(links) != len(root.findall("link")) or len(links) > 1024:
        raise SemanticError("invalid_urdf", "Invalid/duplicate URDF links")
    document_ref = _ref("urdf", package.source_sha, actual)
    db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (document_ref, "pinned_robot_description",
        _text({"sha256": actual, "source_url": UPSTREAM + "rust/animated_urdf/data/so100.urdf"}),
        _text({"authored_synthetic_animation": True, "link_count": len(links),
               "recorded_joint_angles": False, "frame_history_available": False})))
    joint_refs = []
    names = set()
    for joint in root.findall("joint"):
        name, kind = joint.get("name"), joint.get("type")
        parent, child = joint.find("parent"), joint.find("child")
        if (not name or name in names or parent is None or child is None
                or parent.get("link") not in links or child.get("link") not in links):
            raise SemanticError("invalid_urdf", "Invalid joint identity or frame links")
        names.add(name)
        definition = {"name": name, "joint_type": kind, "parent_frame": parent.get("link"),
                      "child_frame": child.get("link"), "urdf_sha256": actual,
                      "source_sha256": package.source_sha, "authored_synthetic_animation": True}
        for element, fields in [("origin", ("xyz", "rpy")), ("axis", ("xyz",)),
                                ("limit", ("lower", "upper", "effort", "velocity"))]:
            node = joint.find(element)
            if node is not None:
                definition[element] = {}
                for field in fields:
                    if node.get(field) is not None:
                        try:
                            values = [float(v) for v in node.get(field).split()]
                        except ValueError as error:
                            raise SemanticError("invalid_urdf", "Non-numeric joint definition") from error
                        if not values or not all(math.isfinite(v) for v in values):
                            raise SemanticError("invalid_urdf", "Nonfinite joint definition")
                        definition[element][field] = values
        ref = _ref("joint", package.source_sha, actual, name)
        joint_refs.append(ref)
        db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (ref, "urdf_joint_definition",
                   _text({"urdf_sha256": actual, "joint": name}), _text(definition)))
        for entity_path, entity_ref in entity_refs.items():
            if "/visual_geometries/" + child.get("link") + "/" in entity_path:
                db.execute("INSERT OR IGNORE INTO relations VALUES(?,?,?,?)",
                           (entity_ref, "visual_geometry_of_joint_child", ref, document_ref))
    _coverage(db, "joint_definitions", "available", "Exact pinned SO-ARM100 URDF; dynamics remain synthetic", joint_refs)
    _coverage(db, "joint_kinematics", "unavailable", "Joint definitions installed; original frame-resolved angle history is not exported")


def run_synthseg(input_nifti, output_nifti, executable, *, timeout_seconds=600):
    """Execute an explicitly installed real SynthSeg binary, never an emulated result.

    This produces an *unreviewed* artifact. It does not set anatomical_regions
    available: original-volume alignment, laterality and anatomy QC must follow.
    No model installation or network access is performed by this function.
    """
    import subprocess
    source, output, binary = map(lambda p: Path(p).absolute(), (input_nifti, output_nifti, executable))
    if not source.is_file() or not binary.is_file():
        raise SemanticError("specialist_unavailable", "Explicit NIfTI input or installed SynthSeg executable is missing")
    if output.exists() or not output.parent.is_dir() or not 1 <= timeout_seconds <= 3600:
        raise SemanticError("invalid_specialist_request", "Output exists, parent is absent, or timeout is outside bounds")
    qc = output.with_name(output.name + ".qc.csv")
    if qc.exists():
        raise SemanticError("invalid_specialist_request", "QC output already exists")
    command = [str(binary), "--i", str(source), "--o", str(output), "--qc", str(qc), "--cpu"]
    try:
        completed = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                   stderr=subprocess.DEVNULL, timeout=timeout_seconds, check=False)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise SemanticError("specialist_failed", "SynthSeg execution failed or timed out") from error
    if completed.returncode != 0 or not output.is_file() or not qc.is_file():
        raise SemanticError("specialist_failed", "SynthSeg did not produce successful segmentation and QC outputs")
    if output.stat().st_size > 256 * 1024 * 1024 or qc.stat().st_size > 1024 * 1024:
        raise SemanticError("size_limit", "SynthSeg result exceeds admitted artifact bounds")
    from .package import digest
    return {"status": "unreviewed", "input_sha256": digest(source),
            "mask_sha256": digest(output), "qc_sha256": digest(qc),
            "method": "SynthSeg", "anatomical_regions_available": False,
            "required_validation": ["source_volume_binding", "voxel_affine_alignment",
                                    "patient_laterality", "segmentation_quality_review"]}

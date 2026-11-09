"""Trusted native original-frame trajectory artifacts; no plot-axis calibration."""
from pathlib import Path
import math
import shutil
import hashlib
import subprocess

from .package import SemanticError, canonical, digest, integer, parse_json


def prepare_known_trajectory(package_path, source_path, preparer, cache_root):
    """Administrator-configured native preparation, never model-selected commands."""
    from .package import VerifiedPackage
    from .profiles import PINS
    package = VerifiedPackage(package_path, verify_all=False)
    targets = {PINS["go2"]: ("/world/robot_body", "log_time"), PINS["arkit"]: ("/world/camera_lowres", "time")}
    if package.source_sha not in targets:
        return []
    binary = Path(preparer).resolve(strict=True)
    if not binary.is_file():
        raise SemanticError("specialist_unavailable", "Configured native preparer is absent")
    path, timeline = targets[package.source_sha]
    directory = package.root.parent / "semantic-poses"
    directory.mkdir(exist_ok=True)
    identity = hashlib.sha256(canonical([package.identity, digest(binary), path, timeline])).hexdigest()
    output = directory / (identity + ".json")
    if not output.exists():
        command = [str(binary), "pose-trajectory", "--file", str(Path(source_path).resolve(strict=True)),
                   "--package", str(package.root), "--cache", str(Path(cache_root).resolve()),
                   "--output", str(output), "--entity", path, "--timeline", timeline,
                   "--maximum-gap-ticks", "250000000", "--memory-mib", "1024"]
        try:
            result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                    stderr=subprocess.DEVNULL, timeout=180, check=False)
        except (OSError, subprocess.TimeoutExpired) as error:
            raise SemanticError("specialist_failed", "Original pose extraction failed/timed out") from error
        if result.returncode:
            raise SemanticError("specialist_failed", "Native original pose extraction failed; run the configured preparer to inspect its diagnostic")
    validate(parse_json(output.read_bytes()), package)
    return [output]


def validate(value, package):
    expected = dict(source_sha256=package.source_sha, replay_manifest_sha256=package.identity, store_id=package.store_id)
    if (value.get("format") != "rerun-xr-pose-trajectory/1" or value.get("binding") != expected
            or value.get("coordinate_space") != "recording_root" or value.get("view_origin") != "/"
            or value.get("native_sdk_revision") != "da3164fcb09437b5b32375460a8626cd3f960ddd"):
        raise SemanticError("source_mismatch", "Pose artifact source/frame qualification differs")
    matrix = value.get("view_from_root", [])
    if len(matrix) != 12 or any(type(n) not in (float, int) or not math.isfinite(n) for n in matrix):
        raise SemanticError("invalid_trajectory", "Invalid source view transform")
    timeline = next((t for t in package.timelines if t["name"] == value.get("timeline")), None)
    if timeline is None or value.get("time_type") != timeline["time_type"] or value.get("range") != timeline["range"]:
        raise SemanticError("source_mismatch", "Pose clock/range differs from prepared source")
    vertices = value.get("vertices", [])
    if not isinstance(value.get("root_frame"), str) or not 2 <= len(vertices) <= 10000:
        raise SemanticError("invalid_trajectory", "Missing stable root frame or bounded motion history")
    previous = None
    for row in vertices:
        t = integer(row.get("time"))
        position = row.get("position", [])
        if (not integer(timeline["range"][0]) <= t <= integer(timeline["range"][1]) or (previous is not None and t <= previous)
                or len(position) != 3 or any(type(n) not in (float, int) or not math.isfinite(n) for n in position)
                or type(row.get("break_before")) is not bool):
            raise SemanticError("invalid_trajectory", "Invalid original-clock trajectory vertex")
        previous = t
    integer(value.get("maximum_gap_ticks"), minimum=1)
    provenance = value.get("frame_provenance", [])
    if not isinstance(provenance, list) or not provenance or len(provenance) > 10000:
        raise SemanticError("invalid_trajectory", "Missing bounded original component provenance")
    for row in provenance:
        if (not isinstance(row.get("row_id"), str) or len(row["row_id"]) != 32
                or not isinstance(row.get("chunk_id"), str) or not row["chunk_id"] or not row.get("components")):
            raise SemanticError("invalid_trajectory", "Missing original component row/chunk identities")
    # A root-space representation and original view transform must actually exist.
    state, _ = package.first_state(timeline)
    matches = [e for e in state.get("scene", {}).get("entities", []) if e.get("view_id") == value.get("source_view_id")
               and e.get("params", {}).get("entity_path") == value.get("entity_path")]
    views = state.get("blueprint", {}).get("views", [])
    view = next((v for v in views if v.get("view_id") == value.get("source_view_id") and v.get("class") == "Spatial3D"), None)
    if not matches or view is None or view.get("space_origin") != "/":
        raise SemanticError("source_mismatch", "Pose source view does not exist in the exact playback package")
    recorded_matrix = matches[0].get("params", {}).get("view_from_root", view.get("view_from_root",
                       [1.,0.,0.,0.,1.,0.,0.,0.,1.,0.,0.,0.]))
    if recorded_matrix != matrix:
        raise SemanticError("source_mismatch", "Pose view transform differs from exact playback frame")


def import_trajectories(db, package, paths, entity_refs, staging):
    from .bundle import _ref, _text, _coverage
    refs = []
    for original in paths:
        path = Path(original)
        if path.is_symlink() or path.stat().st_size > 2 * 1024 * 1024:
            raise SemanticError("size_limit", "Pose artifact exceeds 2 MiB or is symlinked")
        value = parse_json(path.read_bytes())
        validate(value, package)
        entity_path = value["entity_path"]
        if entity_path not in entity_refs:
            raise SemanticError("source_mismatch", "Unknown source pose entity")
        identity = digest(path)
        ref = _ref("trajectory", package.source_sha, package.store_id, identity)
        refs.append(ref)
        target = staging / "assets/poses" / (identity + ".json")
        target.parent.mkdir(exist_ok=True, parents=True)
        shutil.copyfile(path, target)
        properties = {k: v for k, v in value.items() if k not in ("vertices", "frame_provenance")}
        properties.update(vertex_count=len(value["vertices"]), original_component_rows=len(value["frame_provenance"]),
                          asset=target.relative_to(staging).as_posix(), artifact_sha256=identity)
        db.execute("INSERT INTO trajectories VALUES(?,?,?,?,?)", (ref, entity_refs[entity_path], value["timeline"],
                   target.relative_to(staging).as_posix(), _text(properties)))
        db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (ref, "original_frame_trajectory", _text({"asset": properties["asset"]}), _text(properties)))
    if refs:
        _coverage(db, "trajectory", "available", "Exact original-source LatestAt frame graph artifacts for explicitly listed entities only", refs)


def query(store, entity_ref, start=None, end=None, maximum_gap_ticks=None):
    from .package import child
    if not isinstance(entity_ref, str) or not 1 <= len(entity_ref) <= 256:
        raise SemanticError("invalid_reference", "Invalid source trajectory entity reference")
    exists = store.db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='trajectories'").fetchone()
    row = None if not exists else store.db.execute("SELECT * FROM trajectories WHERE entity_ref=?", (entity_ref,)).fetchone()
    if row is None:
        raise SemanticError("capability_unavailable", "No original frame-resolved trajectory was prepared for this entity")
    value = parse_json(child(store.root, row["asset"]).read_bytes())
    bounds = list(map(integer, value["range"]))
    lo, hi = (bounds[0] if start is None else integer(start)), (bounds[1] if end is None else integer(end))
    if not bounds[0] <= lo <= hi <= bounds[1]:
        raise SemanticError("invalid_query", "Trajectory query escapes the prepared original range")
    gap = integer(value["maximum_gap_ticks"], minimum=1)
    if maximum_gap_ticks is not None:
        gap = min(gap, integer(maximum_gap_ticks, minimum=1))
    vertices, previous = [], None
    for source in value["vertices"]:
        t = integer(source["time"])
        if lo <= t <= hi:
            vertices.append({**source, "break_before": source["break_before"] or previous is None or t - previous > gap})
            previous = t
    return {"ok": True, **value, "binding": store._binding(), "entity_ref": entity_ref,
            "trajectory_ref": row["ref"], "vertices": vertices, "range": [str(lo), str(hi)],
            "maximum_gap_ticks": str(gap)}

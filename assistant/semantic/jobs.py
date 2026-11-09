"""Automatic semantic jobs from native preparation; paths are administrator bound.

No model-supplied filesystem paths or commands are admitted. Descriptors are
local trusted export artifacts and are still checked against explicit roots.
"""
from __future__ import annotations

import os
from pathlib import Path
import re
import threading
import tempfile
import hashlib
from collections.abc import Mapping
from types import MappingProxyType

from .bundle import SemanticStore, prepare_semantics
from .package import SemanticError, VerifiedPackage, canonical, digest, parse_json, sha


def _input_identity(value):
    if isinstance(value, Path):
        return {"file_sha256": digest(value)}
    if isinstance(value, str):
        try:
            if Path(value).is_file():
                return {"file_sha256": digest(Path(value))}
        except (OSError, ValueError):
            pass
    if isinstance(value, Mapping):
        return {name: _input_identity(artifact) for name, artifact in value.items()}
    if isinstance(value, (tuple, list)):
        return [_input_identity(artifact) for artifact in value]
    return value


def semantic_cache_path(package_path, trajectory_paths=(), *, specialist_registry=None, specialist_inputs=None):
    package = VerifiedPackage(package_path, verify_all=False)
    from .preparation_specialists import SpecialistRegistry, default_specialists
    specialists = default_specialists() if specialist_registry is None else specialist_registry
    if not isinstance(specialists, SpecialistRegistry):
        raise TypeError("Expected a trusted preparation specialist registry")
    # A recording hash alone cannot distinguish revised compilers or specialist
    # artifacts. Immutable outputs coexist; no stale graph is silently reused.
    modules = {p.name: digest(p) for p in Path(__file__).parent.glob("*.py") if not p.name.startswith("test_")}
    revision = hashlib.sha256(canonical({"modules": modules, "trajectories": [digest(Path(p)) for p in trajectory_paths],
        "specialist_registry": specialists.identity(), "specialist_inputs": _input_identity(specialist_inputs or {})})).hexdigest()
    return package.root.parent / "semantics" / package.identity / revision


def enqueue_semantic_job(package_path, source_path):
    """Queue after final Python-side package attachments/fit transforms, too."""
    package = VerifiedPackage(package_path, verify_all=False)
    source = Path(source_path).resolve(strict=True)
    if not source.is_file():
        raise SemanticError("invalid_path", "Original semantic source is not a file")
    directory = package.root.parent / ".semantic-jobs"
    directory.mkdir(exist_ok=True)
    if directory.is_symlink():
        raise SemanticError("invalid_path", "Semantic job directory cannot be a symlink")
    job_id = hashlib.sha256(canonical({"package": str(package.root), "replay": package.identity})).hexdigest()
    descriptor = {"format": "rerun-xr-semantic-job/1", "job_id": job_id,
                  "package_path": str(package.root), "source_path": str(source),
                  "source_sha256": package.source_sha, "replay_manifest_sha256": package.identity,
                  "store_id": package.store_id, "status": "pending_worker", "preview_admission": True,
                  "action": "Run assistant.broker with --semantic-jobs pointing to this directory and explicit --semantic-allow-root directories"}
    target = directory / (job_id + ".json")
    if target.exists():
        if target.is_symlink() or parse_json(target.read_bytes()) != descriptor:
            raise SemanticError("source_mismatch", "Existing semantic job differs")
    else:
        with tempfile.NamedTemporaryFile(dir=directory, prefix=".job-", delete=False) as temporary:
            pending = Path(temporary.name)
            temporary.write(canonical(descriptor))
            temporary.flush()
            os.fsync(temporary.fileno())
        try:
            os.link(pending, target)  # Atomic no-replace publication.
        finally:
            pending.unlink()
    return job_id


class SemanticJobs:
    def __init__(self, directories, allowed_roots, registrations, *, interval_seconds=2, preparer=None,
                 specialist_registry=None, specialist_inputs=None):
        from .preparation_specialists import SpecialistRegistry, default_specialists
        self.specialists = default_specialists() if specialist_registry is None else specialist_registry
        if not isinstance(self.specialists, SpecialistRegistry):
            raise TypeError("Expected a trusted preparation specialist registry")
        if specialist_inputs is not None and not isinstance(specialist_inputs, Mapping):
            raise TypeError("Expected trusted specialist artifact inputs")
        self.specialist_inputs = MappingProxyType(dict(specialist_inputs or {}))
        self.directories = tuple(Path(p).resolve(strict=True) for p in directories)
        self.allowed_roots = tuple(Path(p).resolve(strict=True) for p in allowed_roots)
        if not self.directories or not self.allowed_roots:
            raise ValueError("Semantic jobs require explicit directories and allowed input roots")
        if any(not p.is_dir() for p in self.directories + self.allowed_roots):
            raise ValueError("Semantic job and allowed roots must be directories")
        self.registrations = registrations
        self.interval = interval_seconds
        self.stop = threading.Event()
        self.thread = None
        self.attempted = set()
        self.preparer = None if preparer is None else Path(preparer).resolve(strict=True)

    def _input(self, value, directory=False):
        if not isinstance(value, str) or len(value.encode()) > 4096:
            raise SemanticError("invalid_job", "Invalid job input path")
        path = Path(value)
        if not path.is_absolute() or path.is_symlink():
            raise SemanticError("invalid_path", "Job input must be an absolute non-symlink path")
        resolved = path.resolve(strict=True)
        if resolved != path or not any(resolved.is_relative_to(root) for root in self.allowed_roots):
            raise SemanticError("path_not_allowed", "Semantic input escapes explicitly configured roots")
        if (directory and not resolved.is_dir()) or (not directory and not resolved.is_file()):
            raise SemanticError("invalid_path", "Semantic input type differs")
        return resolved

    @staticmethod
    def _status(path, value):
        target = path.with_name(path.stem + ".status.json")
        # Local configured directory, atomic replacement of status only.
        with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".status-", delete=False) as output:
            temporary = Path(output.name)
            output.write(canonical(value))
            output.flush()
            os.fsync(output.fileno())
        try:
            os.replace(temporary, target)
        finally:
            temporary.unlink(missing_ok=True)

    def process(self, path):
        path = Path(path)
        if path.parent not in self.directories or path.is_symlink() or not re.fullmatch(r"[0-9a-f]{64}\.json", path.name):
            raise SemanticError("invalid_job", "Descriptor is outside configured job directories")
        if path.stat().st_size > 16 * 1024:
            raise SemanticError("size_limit", "Semantic job exceeds 16 KiB")
        raw = path.read_bytes()
        descriptor = parse_json(raw)
        job_id = sha(descriptor.get("job_id"))
        if descriptor.get("format") != "rerun-xr-semantic-job/1" or path.stem != job_id:
            raise SemanticError("invalid_job", "Unsupported descriptor or job identity")
        package = self._input(descriptor.get("package_path"), directory=True)
        source = self._input(descriptor.get("source_path"))
        verified = VerifiedPackage(package)
        if (verified.identity != descriptor.get("replay_manifest_sha256")
                or verified.source_sha != descriptor.get("source_sha256")
                or verified.store_id != descriptor.get("store_id")):
            raise SemanticError("source_mismatch", "Semantic job differs from immutable package binding")
        if not verified.manifest.get("complete") and descriptor.get("preview_admission") is not True:
            raise SemanticError("playback_unqualified", "Preview package requires explicit descriptor admission")
        trajectory_paths = []
        if self.preparer:
            from .trajectories import prepare_known_trajectory
            trajectory_paths = prepare_known_trajectory(package, source, self.preparer, path.parent.parent / "pose-source-cache")
        output = semantic_cache_path(package, trajectory_paths, specialist_registry=self.specialists,
                                     specialist_inputs=self.specialist_inputs)
        self._status(path, {"job_id": job_id, "status": "processing", "source_sha256": verified.source_sha})
        if not output.exists():
            prepare_semantics(package, output, source_path=source, allow_preview=descriptor.get("preview_admission") is True,
                              trajectory_paths=trajectory_paths, specialist_registry=self.specialists,
                              specialist_inputs=self.specialist_inputs)
        else:
            # Recheck original source even when recovering an already completed bundle.
            if digest(source) != verified.source_sha:
                raise SemanticError("source_mismatch", "Original source changed after preparation")
        with SemanticStore(output, package) as store:
            if not store.manifest.get("source_verified"):
                raise SemanticError("source_mismatch", "Recovered bundle did not verify original source")
            recording_id = "rec-" + verified.identity[:32]
            self.registrations.register(recording_id, output, package, allow_existing=True)
            status = {"job_id": job_id, "status": "available", "semantic_status": store.manifest["semantic_status"],
                      "recording_id": recording_id, "source_sha256": verified.source_sha,
                      "replay_manifest_sha256": verified.identity, "store_id": verified.store_id,
                      "semantic_manifest_sha256": store.identity, "capabilities": store.coverage()["capabilities"]}
        # A portable companion is derived after the immutable semantic manifest,
        # so it can retain that exact revision without creating a hash cycle.
        from .mobile import export_recording
        mobile = output.with_name(output.name + '.local.json')
        try:
            status['local_knowledge'] = {'status': 'available', **export_recording(output, package, mobile, recording_id=recording_id), 'path': str(mobile)}
        except SemanticError as error:
            status['local_knowledge'] = {'status': 'unavailable', 'code': error.code}
        self._status(path, status)
        return status

    def scan_once(self):
        results = []
        for directory in self.directories:
            # Per-scan admission prevents unbounded enumeration/work queues.
            paths = sorted(p for p in directory.iterdir() if re.fullmatch(r"[0-9a-f]{64}\.json", p.name))
            if len(paths) > 4096:
                raise SemanticError("size_limit", "Semantic job directory exceeds 4096 descriptors")
            for path in paths:
                if self.stop.is_set():
                    break
                key = (str(path), path.stat().st_mtime_ns, path.stat().st_size)
                if key in self.attempted:
                    continue
                self.attempted.add(key)
                try:
                    results.append(self.process(path))
                except (SemanticError, OSError, ValueError) as error:
                    result = {"job_id": path.stem, "status": "failed", "error":
                              error.as_dict() if isinstance(error, SemanticError) else {"code": "job_io_error"}}
                    self._status(path, result)
                    results.append(result)
        return results

    def start(self):
        if self.thread is not None:
            raise RuntimeError("Semantic job worker already started")
        def run():
            while not self.stop.is_set():
                try:
                    self.scan_once()
                except (SemanticError, OSError):
                    # A broken job root cannot terminate credentialed API serving.
                    pass
                self.stop.wait(self.interval)
        self.thread = threading.Thread(target=run, name="semantic-preparation", daemon=True)
        self.thread.start()

    def close(self):
        self.stop.set()
        if self.thread:
            self.thread.join(timeout=10)

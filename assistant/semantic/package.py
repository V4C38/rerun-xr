"""Bounded, checksum-verified reads of the existing RXPK package format.

Only original typed component streams are measurements. Display-table cells and
rendered geometry are never silently promoted to original source measurements.
"""
from __future__ import annotations

import hashlib
import json
import re
import struct
from pathlib import Path


class SemanticError(ValueError):
    def __init__(self, code: str, message: str):
        self.code = code
        super().__init__(message)

    def as_dict(self):
        return {"ok": False, "code": self.code, "reason": str(self)}


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def canonical(value) -> bytes:
    return json.dumps(value, ensure_ascii=False, sort_keys=True,
                      separators=(",", ":"), allow_nan=False).encode("utf-8")


def parse_json(data: bytes):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise SemanticError("invalid_json", "Duplicate JSON member")
            result[key] = value
        return result
    if len(data) > 4 * 1024 * 1024:
        raise SemanticError("size_limit", "JSON exceeds 4 MiB")
    try:
        return json.loads(data, object_pairs_hook=pairs,
                          parse_constant=lambda _: (_ for _ in ()).throw(ValueError("Nonfinite JSON")))
    except (ValueError, UnicodeError, RecursionError) as error:
        if isinstance(error, SemanticError):
            raise
        raise SemanticError("invalid_json", "Invalid bounded UTF-8 JSON") from error


def sha(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{64}", value):
        raise SemanticError("invalid_identity", "Expected lowercase SHA-256")
    return value


def integer(value, *, minimum=-(1 << 63), maximum=(1 << 63) - 1):
    if isinstance(value, bool) or not isinstance(value, (int, str)):
        raise SemanticError("invalid_number", "Expected exact integer")
    try:
        result = int(value)
    except ValueError as error:
        raise SemanticError("invalid_number", "Expected exact integer") from error
    if isinstance(value, str) and str(result) != value:
        raise SemanticError("invalid_number", "Noncanonical integer")
    if not minimum <= result <= maximum:
        raise SemanticError("invalid_number", "Integer outside bounds")
    return result


def child(root: Path, relative: str) -> Path:
    if (not isinstance(relative, str) or not relative or len(relative.encode()) > 1024
            or any(c in relative for c in "\\:\x00") or relative.startswith("/")
            or any(p in ("", ".", "..") for p in relative.split("/"))):
        raise SemanticError("invalid_path", "Invalid package-relative path")
    value = root.joinpath(*relative.split("/"))
    current = root
    for part in relative.split("/"):
        current /= part
        if current.is_symlink():
            raise SemanticError("invalid_path", "Symlink in package")
    if not value.resolve().is_relative_to(root.resolve()):
        raise SemanticError("invalid_path", "Package path escaped root")
    return value


def index(data: bytes, kind: int, stride: int):
    if len(data) < 32 or len(data) > 32 + 1024 * 1024:
        raise SemanticError("invalid_index", "Index page outside bounds")
    magic, major, found, header, width, count, reserved = struct.unpack_from("<4sHHIIQQ", data)
    if (magic, major, found, header, width, reserved) != (b"RXPK", 1, kind, 32, stride, 0):
        raise SemanticError("invalid_index", "Invalid RXPK header")
    if len(data) != 32 + count * stride:
        raise SemanticError("invalid_index", "Index count mismatch")
    return memoryview(data)[32:]


class VerifiedPackage:
    def __init__(self, path, verify_all=True):
        self.root = Path(path).resolve()
        manifest_path = self.root / "manifest.json"
        if manifest_path.is_symlink() or not manifest_path.is_file():
            raise SemanticError("invalid_package", "Package manifest is absent or symlinked")
        raw = manifest_path.read_bytes()
        self.identity = hashlib.sha256(raw).hexdigest()
        self.manifest = parse_json(raw)
        m = self.manifest
        if m.get("format") != "rerun-xr-package/1" or m.get("major") != 1:
            raise SemanticError("invalid_package", "Unsupported playback package")
        self.source_sha = sha(m.get("source_sha256"))
        self.store_id = m.get("store_id")
        if not isinstance(self.store_id, str) or not self.store_id or len(self.store_id.encode()) > 4096:
            raise SemanticError("invalid_identity", "Invalid original StoreID")
        self.files = {}
        self.paths = {}
        self.verified = set()
        inventory = m.get("files")
        if not isinstance(inventory, list) or len(inventory) > 65536:
            raise SemanticError("size_limit", "Invalid package inventory")
        for entry in inventory:
            fid = integer(entry.get("id"), minimum=0, maximum=(1 << 32) - 1)
            path = child(self.root, entry.get("path"))
            relative = entry["path"]
            length = integer(entry.get("length"), minimum=0, maximum=256 * 1024 * 1024)
            sha(entry.get("sha256"))
            if fid in self.files or relative in self.paths or relative == "manifest.json":
                raise SemanticError("invalid_package", "Duplicate/reserved package entry")
            if not path.is_file() or path.stat().st_size != length:
                raise SemanticError("package_integrity", "Package file length differs from manifest")
            self.files[fid] = entry
            self.paths[relative] = fid
        if verify_all:
            for fid in self.files:
                self.verify(fid)
        self.recording = self.json_path("metadata/recording.json")
        if self.recording.get("store_id") != self.store_id:
            raise SemanticError("source_mismatch", "Recording metadata changed original StoreID")
        self.entities = {}
        for entity in self.recording.get("entities", []):
            eid = integer(entity.get("entity_idx"), minimum=0, maximum=(1 << 32) - 1)
            path = entity.get("path")
            if eid in self.entities or not isinstance(path, str) or not path.startswith("/"):
                raise SemanticError("invalid_package", "Invalid source entity inventory")
            self.entities[eid] = path
        self.timelines = []
        definitions = {t["name"]: t for t in self.recording.get("timelines", [])}
        for path in sorted(self.paths):
            if re.fullmatch(r"timelines/\d+/directory.json", path):
                directory = self.json_path(path)
                name = directory.get("timeline_id")
                if name not in definitions or len(directory.get("range", [])) != 2:
                    raise SemanticError("invalid_package", "Unknown prepared timeline")
                lo, hi = map(integer, directory["range"])
                full = definitions[name].get("range", [])
                if len(full) != 2 or lo > hi or lo < integer(full[0]) or hi > integer(full[1]):
                    raise SemanticError("invalid_package", "Prepared range escapes original timeline")
                self.timelines.append({"name": name, "time_type": definitions[name]["time_type"],
                                       "range": [str(lo), str(hi)], "directory": directory,
                                       "directory_path": path})
        if not self.timelines:
            raise SemanticError("invalid_package", "Package has no prepared timelines")

    def verify(self, fid):
        if fid not in self.verified:
            entry = self.files[fid]
            if digest(child(self.root, entry["path"])) != entry["sha256"]:
                raise SemanticError("package_integrity", "Package file checksum mismatch")
            self.verified.add(fid)

    def read(self, fid, offset=0, length=None, limit=4 * 1024 * 1024):
        if fid not in self.files:
            raise SemanticError("invalid_reference", "Unknown package file ID")
        self.verify(fid)
        entry = self.files[fid]
        if length is None:
            length = entry["length"] - offset
        if offset < 0 or length < 0 or length > limit or offset + length > entry["length"]:
            raise SemanticError("size_limit", "Read escapes verified file or byte bound")
        with child(self.root, entry["path"]).open("rb") as source:
            source.seek(offset)
            value = source.read(length)
        if len(value) != length:
            raise SemanticError("package_integrity", "Package file changed during read")
        return value

    def json_path(self, path):
        if path not in self.paths:
            raise SemanticError("invalid_reference", "Missing declared package file: " + path)
        return parse_json(self.read(self.paths[path]))

    def first_state(self, timeline):
        pages = timeline["directory"].get("checkpoints", [])
        if not pages:
            raise SemanticError("invalid_index", "Missing initial checkpoint")
        page = pages[0]
        records = index(self.read(page["file_id"]), 3, 32)
        if len(records) != integer(page["count"], minimum=1) * 32:
            raise SemanticError("invalid_index", "Checkpoint page count mismatch")
        t, ordinal, fid, length, offset = struct.unpack_from("<qQIIQ", records)
        if str(t) != timeline["range"][0] or str(t) != page["first"]:
            raise SemanticError("invalid_index", "Initial checkpoint time differs")
        value = parse_json(self.read(fid, offset, length))
        if value.get("timeline_id") != timeline["name"] or integer(value.get("t")) != t:
            raise SemanticError("invalid_index", "Checkpoint has wrong timeline/time")
        return value, {"file_id": fid, "offset": offset, "length": length,
                       "time": str(t), "ordinal": ordinal}

    def component_rows(self, descriptor):
        directory = parse_json(self.read(descriptor["directory_file"]))
        if any(directory.get(k) != descriptor[v] for k, v in
               [("timeline_id", "timeline"), ("entity_idx", "entity_idx"),
                ("component", "component"), ("encoding", "encoding")]):
            raise SemanticError("invalid_reference", "Component directory identity mismatch")
        previous = None
        count = 0
        for page in directory.get("pages", []):
            records = index(self.read(page["file_id"]), 6, 40)
            if len(records) != integer(page["count"], minimum=1) * 40:
                raise SemanticError("invalid_index", "Component page count mismatch")
            first = last = None
            for offset in range(0, len(records), 40):
                t = struct.unpack_from("<q", records, offset)[0]
                row_id = int.from_bytes(records[offset + 8:offset + 24], "little")
                fid, length, position = struct.unpack_from("<IIQ", records, offset + 24)
                key = (t, row_id)
                if previous is not None and key <= previous:
                    raise SemanticError("invalid_index", "Unordered original component rows")
                payload = self.read(fid, position, length)
                if first is None:
                    first = key
                last = previous = key
                count += 1
                if count > 2_000_000:
                    raise SemanticError("size_limit", "Component import exceeds two million rows")
                yield t, f"{row_id:032x}", payload
            for actual, declared in [(first, page["first"]), (last, page["last"])]:
                if actual != (integer(declared["time"]), int(declared["row_id"], 16)):
                    raise SemanticError("invalid_index", "Component page endpoints differ")
        if count != integer(directory.get("row_count"), minimum=0):
            raise SemanticError("invalid_index", "Component row count mismatch")

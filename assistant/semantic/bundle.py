"""Build and query an immutable semantic companion to a verified XR package.

This worker extracts actual package evidence. It does not claim full RRD source
coverage, run imaginary perception, infer anatomy from a bounding box, or turn
rendered table previews into numerical observations.
"""
from __future__ import annotations

import hashlib
import math
import os
import re
import shutil
import sqlite3
import struct
import tempfile
from pathlib import Path

from .package import (SemanticError, VerifiedPackage, canonical, child, digest,
                      integer, parse_json, sha)
from . import profiles

FORMAT = "rerun-xr-semantic/1"
MAX_ROWS = 2_000_000
MAX_DATABASE = 256 * 1024 * 1024

SCHEMA = """
CREATE TABLE metadata(key TEXT PRIMARY KEY,value TEXT NOT NULL);
CREATE TABLE objects(ref TEXT PRIMARY KEY,entity_idx INTEGER UNIQUE NOT NULL,
 path TEXT UNIQUE NOT NULL,label TEXT NOT NULL,kind TEXT NOT NULL,properties TEXT NOT NULL);
CREATE TABLE aliases(ref TEXT NOT NULL REFERENCES objects(ref),text TEXT NOT NULL,
 PRIMARY KEY(ref,text));
CREATE TABLE relations(subject TEXT NOT NULL,predicate TEXT NOT NULL,object TEXT NOT NULL,
 evidence TEXT NOT NULL,PRIMARY KEY(subject,predicate,object));
CREATE TABLE evidence(ref TEXT PRIMARY KEY,kind TEXT NOT NULL,locator TEXT NOT NULL,
 properties TEXT NOT NULL);
CREATE TABLE streams(ref TEXT PRIMARY KEY,entity_ref TEXT NOT NULL,timeline TEXT NOT NULL,
 component TEXT NOT NULL,encoding TEXT NOT NULL,descriptor TEXT NOT NULL,row_count INTEGER NOT NULL);
CREATE TABLE measurements(stream TEXT NOT NULL REFERENCES streams(ref),t INTEGER NOT NULL,
 row_id TEXT NOT NULL,payload BLOB NOT NULL,PRIMARY KEY(stream,t,row_id)) WITHOUT ROWID;
CREATE TABLE knowledge(ref TEXT PRIMARY KEY,concept TEXT NOT NULL,english TEXT NOT NULL,
 chinese TEXT NOT NULL,source_url TEXT NOT NULL,scope TEXT NOT NULL);
CREATE TABLE regions(ref TEXT PRIMARY KEY,entity_ref TEXT NOT NULL REFERENCES objects(ref),
 label TEXT NOT NULL,chinese TEXT NOT NULL,properties TEXT NOT NULL);
CREATE TABLE trajectories(ref TEXT PRIMARY KEY,entity_ref TEXT NOT NULL REFERENCES objects(ref),
 timeline TEXT NOT NULL,asset TEXT NOT NULL,properties TEXT NOT NULL,UNIQUE(entity_ref,timeline));
CREATE TABLE coverage(capability TEXT PRIMARY KEY,status TEXT NOT NULL,reason TEXT NOT NULL,
 evidence TEXT NOT NULL);
CREATE INDEX alias_text ON aliases(text);
CREATE INDEX evidence_kind ON evidence(kind);
CREATE INDEX stream_entity ON streams(entity_ref,timeline,component);
CREATE VIRTUAL TABLE search_index USING fts5(ref UNINDEXED,text,tokenize='unicode61');
"""


def _text(value):
    return canonical(value).decode("utf-8")


def _ref(kind, *parts):
    return kind + ":" + hashlib.sha256(canonical(parts)).hexdigest()[:32]


def _decode(payload, encoding):
    if len(payload) < 4:
        raise SemanticError("invalid_component", "Component vector is truncated")
    count, = struct.unpack_from("<I", payload)
    if count > 1_000_000:
        raise SemanticError("size_limit", "Component vector exceeds one million cells")
    widths = {"f64": (8, "d"), "f32": (4, "f"), "u32": (4, "I"),
              "u8": (1, "B"), "bool": (1, "B"), "rgba8": (4, "I")}
    if encoding in widths:
        width, fmt = widths[encoding]
        if len(payload) != 4 + count * width:
            raise SemanticError("invalid_component", "Component vector length mismatch")
        values = list(struct.unpack_from("<" + str(count) + fmt, payload, 4))
        if encoding == "bool":
            if any(v not in (0, 1) for v in values):
                raise SemanticError("invalid_component", "Boolean component contains invalid values")
            values = list(map(bool, values))
        return [_json_number(v) for v in values]
    if encoding in ("utf8", "utf8_text"):
        values, offset = [], 4
        for _ in range(count):
            if offset + 4 > len(payload):
                raise SemanticError("invalid_component", "Truncated string length")
            length, = struct.unpack_from("<I", payload, offset)
            offset += 4
            if length > len(payload) - offset:
                raise SemanticError("invalid_component", "String escapes component payload")
            try:
                values.append(payload[offset:offset + length].decode("utf-8"))
            except UnicodeError as error:
                raise SemanticError("invalid_component", "Invalid component UTF-8") from error
            offset += length
        if offset != len(payload):
            raise SemanticError("invalid_component", "Trailing string component bytes")
        return values
    raise SemanticError("unsupported_encoding", "Not an original supported typed component: " + str(encoding))


def _json_number(value):
    if isinstance(value, float) and not math.isfinite(value):
        return {"nonfinite": "nan" if math.isnan(value) else "positive_infinity" if value > 0 else "negative_infinity"}
    return value


def _coverage(db, capability, status, reason, evidence=()):
    db.execute("INSERT OR REPLACE INTO coverage VALUES(?,?,?,?)",
               (capability, status, reason, _text(list(evidence))))


def prepare_semantics(package_path, output_path, profile="auto", source_path=None,
                      *, allow_preview=False, urdf_path=None, anatomy_path=None, trajectory_paths=(),
                      specialist_registry=None, specialist_inputs=None):
    """Publish a real source-bound companion atomically; never replace an output.

    Incomplete development playback packages require explicit allow_preview. An
    original source file can optionally be rehashed; absence is recorded, not
    represented as a completed source-reference verification.
    """
    package = VerifiedPackage(package_path)
    from .preparation_specialists import PreparationContext, SpecialistRegistry, default_specialists
    specialists = default_specialists() if specialist_registry is None else specialist_registry
    if not isinstance(specialists, SpecialistRegistry):
        raise TypeError("Expected a trusted preparation specialist registry")
    inputs = {"urdf": urdf_path, "anatomy": anatomy_path, "trajectories": trajectory_paths or None}
    inputs = {name: artifact for name, artifact in inputs.items() if artifact is not None}
    if specialist_inputs is not None:
        from collections.abc import Mapping
        if not isinstance(specialist_inputs, Mapping) or inputs.keys() & specialist_inputs.keys():
            raise SemanticError("invalid_specialist_input", "Invalid or duplicate specialist artifact input")
        inputs.update(specialist_inputs)
    target = Path(output_path).absolute()
    if target.exists() or target.is_symlink():
        raise SemanticError("output_exists", "Refusing to replace an existing semantic bundle")
    if target.resolve().is_relative_to(package.root):
        raise SemanticError("invalid_path", "Semantic companion must not modify its playback package")
    if not package.manifest.get("complete") and not allow_preview:
        raise SemanticError("playback_unqualified", "Incomplete playback requires explicit development-preview admission")
    source_verified = False
    if source_path is not None:
        source = Path(source_path)
        if not source.is_file() or digest(source) != package.source_sha:
            raise SemanticError("source_mismatch", "Original source bytes differ from playback manifest")
        source_verified = True
    selected, pinned = profiles.identify(package.source_sha,
        package.recording.get("application_id", ""), package.entities.values(), profile)
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".semantic-", dir=target.parent) as temporary:
        staging = Path(temporary) / "bundle"
        staging.mkdir()
        db = sqlite3.connect(staging / "knowledge.sqlite3")
        try:
            db.execute("PRAGMA foreign_keys=ON")
            db.execute("PRAGMA journal_mode=DELETE")
            db.executescript(SCHEMA)
            refs = {}
            properties = {}
            for eid, path in sorted(package.entities.items()):
                ref = _ref("entity", package.source_sha, package.store_id, path)
                refs[eid] = ref
                names = profiles.aliases(path, selected, pinned=pinned)
                label = next((n for n in names[2:] if n.isascii()), names[1] or path)
                data = {"source": "recording_inventory", "profile_binding": "pinned" if pinned else "template",
                        "source_sha256": package.source_sha, "store_id": package.store_id,
                        "entity_path": path, "snapshots": []}
                properties[eid] = data
                db.execute("INSERT INTO objects VALUES(?,?,?,?,?,?)", (ref, eid, path, label,
                           "source_entity", _text(data)))
                db.executemany("INSERT INTO aliases VALUES(?,?)", [(ref, n) for n in names])
                db.execute("INSERT INTO search_index VALUES(?,?)", (ref, " ".join(names)))
                db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (ref, "entity_inventory",
                    _text({"path": "metadata/recording.json", "entity_idx": eid}), _text(data)))
            path_refs = {path: refs[eid] for eid, path in package.entities.items()}
            for path, ref in path_refs.items():
                parent = path.rsplit("/", 1)[0] or "/"
                if parent in path_refs and parent != path:
                    db.execute("INSERT INTO relations VALUES(?,?,?,?)",
                               (ref, "entity_path_parent", path_refs[parent], ref))
            # Checkpoint evidence is explicitly presentation-derived, not a raw pose history.
            for timeline in package.timelines:
                state, locator = package.first_state(timeline)
                for representation in state.get("scene", {}).get("entities", []):
                    eid = representation.get("entity_idx")
                    if eid not in refs:
                        raise SemanticError("source_mismatch", "Checkpoint refers to an unknown source entity")
                    params = representation.get("params", {})
                    if params.get("entity_path") != package.entities[eid]:
                        raise SemanticError("source_mismatch", "Presentation changed original entity path")
                    er = _ref("snapshot", refs[eid], timeline["name"], locator["time"], representation.get("view_id"))
                    snapshot = {"evidence_ref": er, "timeline": timeline["name"], "time": locator["time"],
                                "view_id": representation.get("view_id"), "kind": representation.get("kind"),
                                "params": params, "attachments": representation.get("attachments", []),
                                "labels": representation.get("labels", [])}
                    properties[eid]["snapshots"].append(snapshot)
                    db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (er, "prepared_checkpoint",
                        _text(dict(locator, timeline=timeline["name"], entity_idx=eid,
                                   view_id=representation.get("view_id"))), _text(snapshot)))
                    for part in [representation, *representation.get("attachments", [])]:
                        for label in part.get("labels", []):
                            text = label.get("text")
                            if isinstance(text, str) and 0 < len(text.encode()) <= 4096:
                                db.execute("INSERT OR IGNORE INTO aliases VALUES(?,?)", (refs[eid], text))
                                db.execute("INSERT INTO search_index VALUES(?,?)", (refs[eid], text))
            for eid, data in properties.items():
                db.execute("UPDATE objects SET properties=? WHERE ref=?", (_text(data), refs[eid]))
            stream_count, row_count = _import_streams(package, db, refs)
            for concept, english, chinese, url in profiles.knowledge(selected, pinned):
                kr = _ref("knowledge", selected, concept, url)
                db.execute("INSERT INTO knowledge VALUES(?,?,?,?,?,?)",
                           (kr, concept, english, chinese, url, "specialist_documentation"))
            _coverage(db, "entity_inventory", "available", "All entities in original recording metadata are indexed", refs.values())
            _coverage(db, "initial_presentation", "available", "Pinned initial checkpoint evidence only; not a full source transform query")
            _coverage(db, "typed_components", "available" if stream_count else "unavailable",
                      "Original prepared typed streams only; blueprint-limited coverage" if stream_count else "No original typed streams were exported")
            _coverage(db, "full_source_components", "unavailable", "Raw RRD source enumeration is not provided by this companion worker")
            _coverage(db, "trajectory", "unavailable", "Exact frame-resolved source pose history is not exported; rendered checkpoints are not a replacement")
            _coverage(db, "object_segmentation", "unavailable", "Recorded boxes may be referenced; no dense geometry segmentation has been run")
            _coverage(db, "anatomical_regions", "unavailable", "No source-aligned, QC-reviewed anatomical segmentation is installed")
            _coverage(db, "joint_kinematics", "unavailable", "Exact source-associated URDF is not installed")
            specialists.prepare(PreparationContext(db, package, selected, pinned, path_refs, staging), inputs)
            # Trusted specialists can add typed streams after the generic import.
            # Publish actual final counts, retaining the global row admission bound.
            stream_count = db.execute("SELECT COUNT(*) FROM streams").fetchone()[0]
            row_count = db.execute("SELECT COUNT(*) FROM measurements").fetchone()[0]
            if row_count > MAX_ROWS:
                raise SemanticError("size_limit", "Semantic import exceeds two million component rows")
            meta = {"profile": selected, "pinned_example": pinned, "source_verified": source_verified,
                    "source_sha256": package.source_sha, "replay_manifest_sha256": package.identity,
                    "store_id": package.store_id, "timelines": [
                        {k: t[k] for k in ("name", "time_type", "range")} for t in package.timelines]}
            db.executemany("INSERT INTO metadata VALUES(?,?)", [(k, _text(v)) for k, v in meta.items()])
            db.commit()
            if db.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
                raise SemanticError("semantic_integrity", "SQLite integrity check failed")
        finally:
            db.close()
        database = staging / "knowledge.sqlite3"
        if database.stat().st_size > MAX_DATABASE:
            raise SemanticError("size_limit", "Semantic database exceeds 256 MiB")
        artifacts = [p for p in sorted(staging.rglob("*")) if p.is_file()]
        if len(artifacts) > 128 or sum(p.stat().st_size for p in artifacts) > MAX_DATABASE:
            raise SemanticError("size_limit", "Semantic bundle exceeds 128 artifacts or 256 MiB")
        manifest = {"format": FORMAT, "schema": 1, **meta,
                    "playback_complete": bool(package.manifest.get("complete")),
                    "semantic_status": "partial", "specialist_status": "partial",
                    "coverage_policy": "advertise_only_verified_available_capabilities",
                    "object_count": len(refs), "stream_count": stream_count, "measurement_row_count": row_count,
                    "files": [{"path": p.relative_to(staging).as_posix(), "bytes": p.stat().st_size,
                               "sha256": digest(p)} for p in artifacts]}
        (staging / "manifest.json").write_bytes(canonical(manifest))
        # Rename only after both independent files and their hashes are finalized.
        os.rename(staging, target)
    return manifest


def _import_streams(package, db, refs):
    imported, total = set(), 0
    for catalogue in ("queries/plots.json", "queries/texts.json"):
        if catalogue not in package.paths:
            continue
        value = package.json_path(catalogue)
        if value.get("schema") != 1 or len(value.get("streams", [])) > 16384:
            raise SemanticError("invalid_component", "Unsupported component catalogue")
        for descriptor in value.get("streams", []):
            eid = descriptor.get("entity_idx")
            if eid not in refs:
                raise SemanticError("source_mismatch", "Component refers to unknown source entity")
            timeline = next((t for t in package.timelines if t["name"] == descriptor.get("timeline")), None)
            if timeline is None:
                raise SemanticError("invalid_reference", "Component uses an unprepared timeline")
            key = (eid, timeline["name"], descriptor["component"])
            if key in imported:
                raise SemanticError("invalid_component", "Duplicate original component stream")
            imported.add(key)
            sr = _ref("stream", package.source_sha, package.store_id, *key)
            db.execute("INSERT INTO streams VALUES(?,?,?,?,?,?,?)",
                       (sr, refs[eid], timeline["name"], descriptor["component"], descriptor["encoding"], _text(descriptor), 0))
            count = 0
            for t, row_id, payload in package.component_rows(descriptor):
                _decode(payload, descriptor["encoding"])
                if t != -(1 << 63) and not integer(timeline["range"][0]) <= t <= integer(timeline["range"][1]):
                    # Native plot exports may include a predecessor needed for latest-at.
                    if t > integer(timeline["range"][1]):
                        raise SemanticError("invalid_reference", "Component escapes prepared upper bound")
                db.execute("INSERT INTO measurements VALUES(?,?,?,?)", (sr, t, row_id, payload))
                count += 1
                total += 1
                if total > MAX_ROWS:
                    raise SemanticError("size_limit", "Semantic import exceeds two million component rows")
            db.execute("UPDATE streams SET row_count=? WHERE ref=?", (count, sr))
            db.execute("INSERT INTO evidence VALUES(?,?,?,?)", (sr, "typed_component_stream",
                       _text(descriptor), _text({"exact_payloads": True, "row_count": count,
                       "effective_clear_derived": descriptor["component"].startswith("RerunXR:")})))
    return len(imported), total


class SemanticStore:
    def __init__(self, bundle_path, package_path=None, *, expected_source_sha=None,
                 expected_replay_sha=None, expected_store_id=None, analysis_registry=None):
        from .analysis import AnalysisRegistry, default_operators
        self.analysis_registry = default_operators() if analysis_registry is None else analysis_registry
        if not isinstance(self.analysis_registry, AnalysisRegistry):
            raise TypeError("Expected a trusted analysis operator registry")
        self.root = Path(bundle_path).resolve()
        mp = child(self.root, "manifest.json")
        self.manifest = parse_json(mp.read_bytes())
        m = self.manifest
        self.identity = digest(mp)
        if m.get("format") != FORMAT or m.get("schema") != 1:
            raise SemanticError("invalid_semantic_bundle", "Unsupported semantic bundle")
        sha(m.get("source_sha256")); sha(m.get("replay_manifest_sha256"))
        if package_path is not None:
            p = VerifiedPackage(package_path, verify_all=False)
            expected_source_sha, expected_replay_sha, expected_store_id = p.source_sha, p.identity, p.store_id
        for field, expected in [("source_sha256", expected_source_sha),
                                ("replay_manifest_sha256", expected_replay_sha), ("store_id", expected_store_id)]:
            if expected is not None and m.get(field) != expected:
                raise SemanticError("source_mismatch", "Semantic companion differs from active " + field)
        files = m.get("files", [])
        if not 1 <= len(files) <= 128 or sum(f.get("path") == "knowledge.sqlite3" for f in files) != 1:
            raise SemanticError("invalid_semantic_bundle", "Invalid semantic database inventory")
        paths = set()
        total = 0
        self.files = {}
        for asset in files:
            path = child(self.root, asset["path"])
            if asset["path"] in paths or not path.is_file():
                raise SemanticError("invalid_semantic_bundle", "Invalid duplicate/missing semantic asset")
            paths.add(asset["path"])
            length = integer(asset.get("bytes"), minimum=0, maximum=MAX_DATABASE)
            total += length
            if total > MAX_DATABASE or path.stat().st_size != length or digest(path) != sha(asset.get("sha256")):
                raise SemanticError("semantic_integrity", "Semantic artifact checksum/size mismatch")
            self.files[asset["path"]] = asset
        entry = self.files["knowledge.sqlite3"]
        database = child(self.root, entry["path"])
        if (database.stat().st_size > MAX_DATABASE or database.stat().st_size != entry["bytes"]
                or digest(database) != sha(entry["sha256"])):
            raise SemanticError("semantic_integrity", "Semantic database checksum/size mismatch")
        self.db = sqlite3.connect(database.as_uri() + "?mode=ro&immutable=1", uri=True)
        self.db.row_factory = sqlite3.Row
        self.db.execute("PRAGMA query_only=ON")
        self.db.execute("PRAGMA trusted_schema=OFF")

    def close(self):
        self.db.close()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

    def _binding(self):
        return {k: self.manifest[k] for k in ("source_sha256", "replay_manifest_sha256", "store_id")}

    def catalog(self):
        return {"ok": True, "binding": self._binding(), "semantic_revision": self.identity,
                "profile": self.manifest["profile"], "semantic_status": self.manifest["semantic_status"],
                "playback_complete": self.manifest["playback_complete"],
                "timelines": self.manifest["timelines"],
                "entities": [dict(r) for r in self.db.execute("SELECT ref,entity_idx,path,label,kind FROM objects ORDER BY entity_idx")],
                "inferred_regions": self.anatomy_regions()["regions"],
                "streams": self.measurement_streams()["streams"], "coverage": self.coverage()["capabilities"]}

    def coverage(self):
        return {"ok": True, "capabilities": [{**dict(r), "evidence": parse_json(r["evidence"].encode())}
                 for r in self.db.execute("SELECT * FROM coverage ORDER BY capability")]}

    def require_capability(self, capability):
        row = self.db.execute("SELECT * FROM coverage WHERE capability=?", (capability,)).fetchone()
        if row is None or row["status"] != "available":
            raise SemanticError("capability_unavailable", row["reason"] if row else "Unknown capability: " + capability)

    def search(self, query, limit=8):
        limit = integer(limit, minimum=1, maximum=32)
        if not isinstance(query, str) or not query.strip() or len(query.encode()) > 1024:
            raise SemanticError("invalid_query", "Search needs 1..1024 UTF-8 bytes")
        query = query.strip()
        pattern = "%" + query.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%"
        found = {}
        for row in self.db.execute("SELECT DISTINCT o.ref,o.entity_idx,o.path,o.label,o.kind FROM objects o JOIN aliases a ON a.ref=o.ref WHERE a.text LIKE ? ESCAPE '\\' COLLATE NOCASE ORDER BY o.entity_idx LIMIT ?", (pattern, limit)):
            found[row["ref"]] = dict(row)
        tokens = re.findall(r"\w+", query)
        if tokens and len(found) < limit:
            expression = " OR ".join('"' + t.replace('"', '""') + '"' for t in tokens[:16])
            for row in self.db.execute("SELECT DISTINCT o.ref,o.entity_idx,o.path,o.label,o.kind FROM search_index f JOIN objects o ON o.ref=f.ref WHERE search_index MATCH ? LIMIT ?", (expression, limit)):
                found.setdefault(row["ref"], dict(row))
        concepts = [dict(r) for r in self.db.execute("SELECT * FROM knowledge WHERE concept LIKE ? ESCAPE '\\' OR english LIKE ? ESCAPE '\\' OR chinese LIKE ? ESCAPE '\\' ORDER BY ref LIMIT ?", (pattern, pattern, pattern, limit))]
        regions = [r for r in self.anatomy_regions()["regions"] if query.casefold() in
                   (r["label"] + " " + r["chinese"]).casefold()][:limit]
        return {"ok": True, "binding": self._binding(), "matches": list(found.values())[:limit],
                "inferred_regions": regions, "knowledge": concepts, "coverage": self.coverage()["capabilities"]}

    def inspect(self, ref):
        if not isinstance(ref, str) or len(ref) > 256:
            raise SemanticError("invalid_reference", "Invalid evidence reference")
        for region in self.anatomy_regions()["regions"]:
            if region["ref"] == ref:
                return {"ok": True, "binding": self._binding(), "inferred_region": region}
        row = self.db.execute("SELECT * FROM objects WHERE ref=?", (ref,)).fetchone()
        if row:
            return {"ok": True, "binding": self._binding(), "object": {**dict(row),
                    "properties": parse_json(row["properties"].encode())},
                    "aliases": [r[0] for r in self.db.execute("SELECT text FROM aliases WHERE ref=?", (ref,))],
                    "relations": [dict(r) for r in self.db.execute("SELECT * FROM relations WHERE subject=? OR object=?", (ref, ref))]}
        row = self.db.execute("SELECT * FROM evidence WHERE ref=?", (ref,)).fetchone()
        if row:
            return {"ok": True, "binding": self._binding(), "evidence": {**dict(row),
                    "locator": parse_json(row["locator"].encode()), "properties": parse_json(row["properties"].encode())}}
        raise SemanticError("invalid_reference", "Reference is not present in this recording revision")

    def measurement_streams(self):
        return {"ok": True, "streams": [dict(r) for r in self.db.execute(
            "SELECT ref,entity_ref,timeline,component,encoding,row_count FROM streams ORDER BY timeline,entity_ref,component")]}

    def anatomy_regions(self):
        exists = self.db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='regions'").fetchone()
        regions = [] if not exists else [{**dict(r), "properties": parse_json(r["properties"].encode())}
                  for r in self.db.execute("SELECT * FROM regions ORDER BY label")]
        return {"ok": True, "binding": self._binding(), "regions": regions}

    def region_geometry(self, ref):
        region = next((r for r in self.anatomy_regions()["regions"] if r["ref"] == ref), None)
        if region is None:
            raise SemanticError("invalid_reference", "Unknown inferred region in this recording revision")
        asset = region["properties"].get("surface_asset")
        if asset is None:
            raise SemanticError("presentation_unsupported", "No source-aligned surface was prepared for this region")
        if asset not in self.files or self.files[asset]["bytes"] > 2 * 1024 * 1024:
            raise SemanticError("semantic_integrity", "Region surface is absent or exceeds query admission")
        value = parse_json(child(self.root, asset).read_bytes())
        return {"ok": True, "binding": self._binding(), "region_ref": ref, "geometry": value}

    def analyze(self, spec):
        from .analysis import execute
        return execute(self, spec, self.analysis_registry)

    def trajectory(self, entity_ref, start=None, end=None, maximum_gap_ticks=None):
        from .trajectories import query
        return query(self, entity_ref, start, end, maximum_gap_ticks)

    def query_measurements(self, stream_ref, start=None, end=None, limit=256, cursor=None):
        limit = integer(limit, minimum=1, maximum=1024)
        stream = self.db.execute("SELECT * FROM streams WHERE ref=?", (stream_ref,)).fetchone()
        if not stream:
            raise SemanticError("invalid_reference", "Unknown measurement stream")
        timeline = next(t for t in self.manifest["timelines"] if t["name"] == stream["timeline"])
        low, high = map(integer, timeline["range"])
        start = low if start is None else integer(start)
        end = high if end is None else integer(end)
        if start < low or end > high or start > end:
            raise SemanticError("range_unavailable", "Requested interval escapes the prepared source range")
        last_t, last_id = -(1 << 63), ""
        if cursor is not None:
            if not isinstance(cursor, dict) or cursor.get("stream_ref") != stream_ref:
                raise SemanticError("invalid_cursor", "Cursor belongs to a different stream")
            last_t = integer(cursor.get("time"))
            last_id = cursor.get("row_id")
            if not isinstance(last_id, str) or not re.fullmatch("[0-9a-f]{32}", last_id):
                raise SemanticError("invalid_cursor", "Invalid source row cursor")
        candidates = self.db.execute("SELECT t,row_id,payload FROM measurements WHERE stream=? AND (t BETWEEN ? AND ? OR t=?) AND (t>? OR (t=? AND row_id>?)) ORDER BY t,row_id LIMIT ?",
            (stream_ref, start, end, -(1 << 63), last_t, last_t, last_id, limit + 1))
        values, records, byte_count, more = [], [], 0, False
        for r in candidates:
            if len(values) == limit:
                more = True
                break
            value = {"time": None if r["t"] == -(1 << 63) else str(r["t"]),
                     "static": r["t"] == -(1 << 63), "row_id": r["row_id"],
                     "values": _decode(r["payload"], stream["encoding"]),
                     "original_payload_hex": bytes(r["payload"]).hex()}
            size = len(canonical(value))
            if size > 512 * 1024:
                raise SemanticError("size_limit", "A component row exceeds the 512 KiB query result bound")
            if byte_count + size > 512 * 1024:
                more = True
                break
            byte_count += size
            values.append(value)
            records.append(r)
        continuation = None
        if more:
            last = records[-1]
            continuation = {"stream_ref": stream_ref, "time": str(last["t"]), "row_id": last["row_id"]}
        return {"ok": True, "binding": self._binding(), "stream_ref": stream_ref,
                "timeline": stream["timeline"], "time_type": timeline["time_type"],
                "encoding": stream["encoding"], "component": stream["component"],
                "rows": values, "next_cursor": continuation,
                "semantics": "Original component observations; no interpolation or implicit latest-at join"}

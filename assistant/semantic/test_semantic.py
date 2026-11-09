"""Independent small RXPK goldens plus optional authentic package qualification."""
from __future__ import annotations

import hashlib
import math
import os
import sqlite3
import struct
import tempfile
import unittest
from pathlib import Path

from . import SemanticError, SemanticStore, prepare_semantics
from .package import canonical, digest, parse_json
from .specialists import run_synthseg


def fixture(root, *, complete=True, corrupt_order=False, encoding="f64", values=None, spatial_view=False):
    root.mkdir()
    files = []
    def put(path, data):
        if not isinstance(data, bytes):
            data = canonical(data)
        target = root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        fid = len(files) + 1
        files.append({"id": fid, "path": path, "length": len(data), "sha256": digest(target)})
        return fid
    lo, hi = 1792330200551222000, 1792330200551222100
    recording = {"store_id": "Recording:test:original", "application_id": "test",
                 "entities": [{"entity_idx": 0, "path": "/"}, {"entity_idx": 1, "path": "/world/lidar"}],
                 "timelines": [{"name": "clock", "time_type": "temporal", "range": [lo, hi]}]}
    put("metadata/recording.json", recording)
    state = {"t": lo, "timeline_id": "clock", "next_ordinal": 0,
             "blueprint": {"views": []}, "scene": {"entities": [{"entity_idx": 1,
             "view_id": 2, "kind": "points", "params": {"entity_path": "/world/lidar"}}]}, "provenance": {}}
    if spatial_view:
        state["blueprint"]["views"] = [{"view_id": 2, "class": "Spatial3D", "space_origin": "/"}]
    state_bytes = canonical(state)
    sf = put("timelines/0000/state-0000.pack", state_bytes)
    def idx(kind, stride, records):
        return struct.pack("<4sHHIIQQ", b"RXPK", 1, kind, 32, stride, len(records) // stride, 0) + records
    cp = put("timelines/0000/checkpoints.idx", idx(3, 32, struct.pack("<qQIIQ", lo, 0, sf, len(state_bytes), 0)))
    put("timelines/0000/directory.json", {"timeline_id": "clock", "range": [str(lo), str(hi)],
        "checkpoints": [{"file_id": cp, "count": 1, "first": str(lo), "last": str(lo)}], "transitions": [], "steps": []})
    values = values if values is not None else [(lo, 1, 1.), (lo, 2, 2.), (lo + 10, 3, 4.), (hi, 4, float("nan"))]
    if corrupt_order:
        values = list(reversed(values))
    data, rows = bytearray(), []
    for t, row_id, value in values:
        payload = struct.pack("<Id", 1, value)
        rows.append((t, row_id, len(payload), len(data)))
        data.extend(payload)
    df = put("components/0000/rows.pack", bytes(data))
    records = b"".join(struct.pack("<q", t) + rid.to_bytes(16, "little") +
                       struct.pack("<IIQ", df, length, offset) for t, rid, length, offset in rows)
    inf = put("components/0000/rows.idx", idx(6, 40, records))
    directory = {"timeline_id": "clock", "entity_idx": 1, "component": "Scalars:scalars", "encoding": encoding,
                 "row_count": len(rows), "pages": [{"file_id": inf, "count": len(rows),
                 "first": {"time": str(rows[0][0]), "row_id": f"{rows[0][1]:032x}"},
                 "last": {"time": str(rows[-1][0]), "row_id": f"{rows[-1][1]:032x}"}}]}
    directory_id = put("components/0000/directory.json", directory)
    put("queries/plots.json", {"schema": 1, "sources": [], "streams": [{"timeline": "clock", "entity_idx": 1,
        "component": "Scalars:scalars", "encoding": encoding, "directory_file": directory_id}]})
    manifest = {"format": "rerun-xr-package/1", "major": 1, "source_sha256": "a" * 64,
                "store_id": recording["store_id"], "complete": complete, "files": files}
    (root / "manifest.json").write_bytes(canonical(manifest))
    return lo, hi


class SemanticsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.package = self.root / "package"
        self.lo, self.hi = fixture(self.package)
        self.bundle = self.root / "semantic"

    def tearDown(self):
        self.temp.cleanup()

    def prepare(self, **kwargs):
        return prepare_semantics(self.package, self.bundle, **kwargs)

    def test_original_times_duplicate_row_ids_and_nan_survive(self):
        self.prepare()
        with SemanticStore(self.bundle, self.package) as store:
            ref = store.measurement_streams()["streams"][0]["ref"]
            first = store.query_measurements(ref, limit=1)
            self.assertEqual(first["rows"][0]["time"], str(self.lo))
            second = store.query_measurements(ref, limit=4, cursor=first["next_cursor"])
            self.assertEqual(second["rows"][0]["row_id"], "0" * 31 + "2")
            self.assertEqual(second["rows"][-1]["values"], [{"nonfinite": "nan"}])
            self.assertTrue(math.isnan(struct.unpack_from("<d", bytes.fromhex(second["rows"][-1]["original_payload_hex"]), 4)[0]))

    def test_readonly_source_binding_and_unknown_reference(self):
        self.prepare()
        with self.assertRaisesRegex(SemanticError, "active source_sha256"):
            SemanticStore(self.bundle, expected_source_sha="b" * 64)
        with SemanticStore(self.bundle, self.package) as store:
            with self.assertRaises(sqlite3.OperationalError):
                store.db.execute("DELETE FROM objects")
            with self.assertRaises(SemanticError):
                store.inspect("entity:does-not-exist")

    def test_changed_package_manifest_rejected(self):
        self.prepare()
        path = self.package / "manifest.json"
        path.write_bytes(path.read_bytes() + b"\n")
        with self.assertRaises(SemanticError):
            SemanticStore(self.bundle, self.package)

    def test_file_hash_rejection_and_atomic_cleanup(self):
        (self.package / "metadata/recording.json").write_bytes(b"x")
        with self.assertRaises(SemanticError):
            self.prepare()
        self.assertFalse(self.bundle.exists())
        self.assertEqual(list(self.root.glob(".semantic-*")), [])

    def test_preview_is_never_implicitly_qualified(self):
        raw = parse_json((self.package / "manifest.json").read_bytes())
        raw["complete"] = False
        (self.package / "manifest.json").write_bytes(canonical(raw))
        with self.assertRaises(SemanticError) as caught:
            self.prepare()
        self.assertEqual(caught.exception.code, "playback_unqualified")
        result = self.prepare(allow_preview=True)
        self.assertFalse(result["playback_complete"])
        self.assertEqual(result["semantic_status"], "partial")

    def test_unsorted_component_rows_fail(self):
        other = self.root / "bad"
        fixture(other, corrupt_order=True)
        with self.assertRaises(SemanticError):
            prepare_semantics(other, self.bundle)
        self.assertFalse(self.bundle.exists())

    def test_scalar_statistics_and_threshold_do_not_invent_causality(self):
        self.prepare()
        with SemanticStore(self.bundle, self.package) as store:
            ref = store.measurement_streams()["streams"][0]["ref"]
            result = store.analyze({"operation": "scalar_statistics", "stream_ref": ref})
            self.assertEqual((result["count"], result["nonfinite_rows"]), (3, 1))
            self.assertAlmostEqual(result["mean"], 7 / 3)
            intervals = store.analyze({"operation": "threshold_intervals", "stream_ref": ref,
                                      "threshold": 3, "comparison": "lt", "maximum_gap_ticks": "5"})
            self.assertEqual(intervals["intervals"][0]["matching_samples"], 2)
            self.assertIn("not proof of a cause", intervals["meaning"])

    def test_unavailable_anatomy_trajectory_and_source_inspection(self):
        self.prepare()
        with SemanticStore(self.bundle, self.package) as store:
            for capability in ("anatomical_regions", "trajectory", "full_source_components"):
                with self.assertRaises(SemanticError) as caught:
                    store.require_capability(capability)
                self.assertEqual(caught.exception.code, "capability_unavailable")
            self.assertEqual(store.search("海马")["matches"], [])

    def test_path_escape_and_symlink_rejected(self):
        manifest_path = self.package / "manifest.json"
        manifest = parse_json(manifest_path.read_bytes())
        manifest["files"][0]["path"] = "../outside"
        manifest_path.write_bytes(canonical(manifest))
        with self.assertRaises(SemanticError):
            self.prepare()

    def test_symlink_member_rejected(self):
        path = self.package / "metadata/recording.json"
        saved = self.root / "recording.json"
        path.rename(saved)
        path.symlink_to(saved)
        with self.assertRaises(SemanticError):
            self.prepare()

    def test_source_hash_and_existing_output_rejected(self):
        source = self.root / "source.rrd"
        source.write_bytes(b"other source")
        with self.assertRaises(SemanticError):
            self.prepare(source_path=source)
        self.prepare()
        with self.assertRaises(SemanticError):
            self.prepare()

    def test_query_admission_and_sql_text_is_data(self):
        self.prepare()
        with SemanticStore(self.bundle, self.package) as store:
            ref = store.measurement_streams()["streams"][0]["ref"]
            self.assertEqual(store.search("'; DROP TABLE objects; --")["matches"], [])
            self.assertEqual(len(store.catalog()["entities"]), 2)
            for kwargs in ({"limit": 100000}, {"start": str(self.lo - 1)}, {"end": str(self.hi + 1)}):
                with self.assertRaises(SemanticError):
                    store.query_measurements(ref, **kwargs)

    def test_static_observations_cannot_become_event_duration(self):
        package = self.root / "static"
        fixture(package, values=[(-(1 << 63), 1, 2.)])
        prepare_semantics(package, self.bundle)
        with SemanticStore(self.bundle, package) as store:
            ref = store.measurement_streams()["streams"][0]["ref"]
            self.assertTrue(store.query_measurements(ref)["rows"][0]["static"])
            with self.assertRaises(SemanticError):
                store.analyze({"operation": "threshold_intervals", "stream_ref": ref,
                               "threshold": 3, "maximum_gap_ticks": "1"})

    def test_exact_time_trajectory_has_explicit_nonworld_coordinates(self):
        self.prepare()
        with SemanticStore(self.bundle, self.package) as store:
            ref = store.measurement_streams()["streams"][0]["ref"]
            result = store.analyze({"operation": "trajectory_xy", "x_stream_ref": ref,
                                   "y_stream_ref": ref, "maximum_gap_ticks": "5"})
            self.assertFalse(result["world_frame_available"])
            self.assertEqual(result["vertices"][0]["xy"], [2., 2.])
            self.assertTrue(result["vertices"][1]["break_before"])

    def test_optional_segmentation_never_fabricates_outputs(self):
        with self.assertRaises(SemanticError) as caught:
            run_synthseg(self.root / "absent.nii", self.root / "mask.nii", self.root / "missing-tool")
        self.assertEqual(caught.exception.code, "specialist_unavailable")
        self.assertFalse((self.root / "mask.nii").exists())

    def test_duplicate_json_is_rejected(self):
        with self.assertRaises(SemanticError):
            parse_json(b'{"source":1,"source":2}')


if __name__ == "__main__":
    unittest.main()

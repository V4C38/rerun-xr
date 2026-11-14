"""Independent asymmetric-grid checks for the selection MRI converter."""
import importlib.util
from pathlib import Path
import tempfile
import unittest
import json

SPEC = importlib.util.spec_from_file_location("selection_mri", Path(__file__).resolve().parents[1] / "scripts/selection_mri.py")
mri = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(mri)
try:
    import numpy as np
    import nibabel as nib
except ImportError:
    np = nib = None


@unittest.skipUnless(np is not None, "NumPy and nibabel required")
class OriginalGridTests(unittest.TestCase):
    def image(self, affine, units="mm"):
        image = nib.Nifti1Image(np.arange(60, dtype=np.float32).reshape(3, 4, 5), np.asarray(affine, dtype=float))
        image.header.set_xyzt_units(units)
        return image

    def test_rotated_reflected_anisotropic_grid_retains_voxel_centres(self):
        affine = np.array([[0, -2, 0, 12], [-1, 0, 0, -9], [0, 0, 3, 5], [0, 0, 0, 1.]])
        evidence = mri.geometry(self.image(affine))
        basis = np.asarray(evidence["volume_basis"])
        corner = np.asarray(evidence["minimum_corner_ras_metres"])
        spacing = np.asarray(evidence["voxel_size_metres"])
        for index in np.ndindex(3, 4, 5):
            expected = (affine @ np.r_[index, 1])[:3] / 1000
            actual = corner + basis @ ((np.asarray(index) + .5) * spacing)
            np.testing.assert_allclose(actual, expected, atol=1e-12)
        self.assertLess(np.linalg.det(basis), 0)
        self.assertEqual(evidence["axis_codes"], ["P", "L", "S"])

    def test_ras_to_lps_flips_patient_axes_without_flipping_array(self):
        evidence = mri.geometry(self.image(np.diag([1, 2, 3, 1])))
        np.testing.assert_array_equal(evidence["voxel_to_source_lps_mm"], np.diag([-1, -2, 3, 1]))
        self.assertEqual(evidence["source_shape_ijk"], [3, 4, 5])

    def test_unit_conversion_has_same_world_coordinates(self):
        millimetres = np.array([[1, 0, 0, 10], [0, 2, 0, 20], [0, 0, 3, 30], [0, 0, 0, 1.]])
        metres = millimetres.copy(); metres[:3] /= 1000
        a, b = mri.geometry(self.image(millimetres)), mri.geometry(self.image(metres, "meter"))
        np.testing.assert_allclose(a["voxel_to_nifti_ras_mm"], b["voxel_to_nifti_ras_mm"])
        np.testing.assert_allclose(a["minimum_corner_ras_metres"], b["minimum_corner_ras_metres"])

    def test_unknown_units_or_orientation_rejected(self):
        image = self.image(np.eye(4)); image.header.set_xyzt_units("unknown")
        with self.assertRaisesRegex(ValueError, "units"):
            mri.geometry(image)
        image = self.image(np.eye(4)); image.set_sform(None, code=0); image.set_qform(None, code=0)
        with self.assertRaisesRegex(ValueError, "orientation"):
            mri.geometry(image)

    def test_source_hash_mismatch_is_rejected_before_loading(self):
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "source.nii.gz"; source.write_bytes(b"different source")
            with self.assertRaisesRegex(ValueError, "checksum"):
                mri.qualified_image(source)


class OrthogonalWorkbenchTests(unittest.TestCase):
    def test_each_source_dimension_has_exactly_one_orthogonal_slice(self):
        definitions = mri.orthogonal_slices()
        self.assertEqual([row[4] for row in definitions], [0, 1, 2])
        for _, _, width, height, hidden in definitions:
            self.assertEqual({width, height, hidden}, {0, 1, 2})

    def test_top_is_full_height_in_middle_and_sides_stack_at_right(self):
        layout = mri.orthogonal_layout()
        rects = {row["view_id"]: row["rect"] for row in layout["layout_rects"]}
        self.assertEqual(rects, {1: [0, 0, .5, 1], 0: [.5, 0, .25, 1], 2: [.75, 0, .25, .5], 3: [.75, .5, .25, .5]})
        self.assertEqual(layout["containers"][0]["children"], [{"view_id": 1, "share": 2}, {"view_id": 0, "share": 1}, {"container_id": 1, "share": 1}])
        self.assertEqual([row["view_id"] for row in layout["containers"][1]["children"]], [2, 3])
        self.assertEqual(sum(r[2] * r[3] for r in rects.values()), 1)


class ArchiveAdmissionTests(unittest.TestCase):
    def test_invalid_compression_level_rejected_before_reading_package(self):
        for level in (0, 20, True, 1.5, "19"):
            with self.assertRaisesRegex(ValueError, "Compression level"):
                mri.archive_prepared("missing", "unused.zst", compression_level=level)

    def test_archive_rejects_manifest_escape_before_compression(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "manifest.json").write_text(json.dumps({"files": [{"path": "../outside", "length": 0, "sha256": "0" * 64}]}))
            with self.assertRaisesRegex(ValueError, "escapes"):
                mri.archive_prepared(root, root / "out.zst")
            self.assertFalse((root / "out.zst").exists())

    def test_archive_rejects_changed_inventory_before_compression(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary); (root / "payload").write_bytes(b"changed")
            (root / "manifest.json").write_text(json.dumps({"files": [{"path": "payload", "length": 7, "sha256": "0" * 64}]}))
            with self.assertRaisesRegex(ValueError, "inventory changed"):
                mri.archive_prepared(root, root / "out.zst")
            self.assertFalse((root / "out.zst").exists())


class TensorIdentityTests(unittest.TestCase):
    DUMP = '''StoreId(
 Recording,
 "actual-recording",
 "abcdef0123456789abcdef0123456789",
)
Chunk(chunk_11111111111111111111111111111111) with 1 rows (19.5 MiB) - /mri/t1 -
 RowId | Volume3D:values
 row_22222222222222222222222222222222 | shape: [5, 4, 3]
'''

    def test_real_row_id_is_not_derived_from_chunk_id_or_navigation_tick(self):
        value = mri.parse_tensor_identity(self.DUMP)
        self.assertEqual(value["row_id"], "2" * 32)
        self.assertEqual(value["chunk_id"], "1" * 32)
        self.assertEqual(value["dimensions_zyx"], [5, 4, 3])
        self.assertTrue(value["static_data"])
        self.assertIsNone(value["sample_time"])

    def test_temporal_row_rejected_in_static_attachment(self):
        with self.assertRaisesRegex(ValueError, "static"):
            mri.parse_tensor_identity(self.DUMP.replace("- /mri/t1 -", "- /mri/t1 - log_time"))

    def test_ambiguous_source_component_rows_rejected(self):
        with self.assertRaisesRegex(ValueError, "one original volume"):
            mri.parse_tensor_identity(self.DUMP + self.DUMP[self.DUMP.index("Chunk("):])

if __name__ == "__main__":
    unittest.main()

"""Scientific invariants with explicit asymmetric synthetic phantoms, not anatomy."""
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from .package import canonical, digest, SemanticError
from .profiles import PINS
from . import mri

try:
    import numpy as np
    import nibabel as nib
    SCIENCE = True
except ImportError:
    SCIENCE = False


@unittest.skipUnless(SCIENCE, "Optional MRI scientific dependencies are not installed")
class MriTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def test_asymmetric_original_voxels_and_laterality_survive_nifti_conversion(self):
        # 2x3x4 with unique axis-encoded intensities catches swaps/reflections.
        ijk = np.fromfunction(lambda i, j, k: 100 * i + 10 * j + k, (2, 3, 4)).astype("<f2")
        raw = bytes(60) + ijk.transpose(2, 1, 0).tobytes()
        class Package:
            source_sha = PINS["mri"]
            identity = "b" * 64
            store_id = "synthetic-test-phantom"
        affine_lps = np.array([[2., 0, 0, 10], [0, 3., 0, 20], [0, 0, 4., 30], [0, 0, 0, 1]])
        normalized = affine_lps @ np.diag([2, 3, 4, 1])
        evidence = ({"row_id": "original-fixture-row"}, raw, (2, 3, 4),
                    {"world_from_volume": normalized.flatten(order="F").tolist()})
        output = self.root / "converted"
        with patch.object(mri, "VerifiedPackage", return_value=Package()), patch.object(mri, "volume_evidence", return_value=evidence):
            receipt = mri.export_mri_nifti("unused-test-path", output)
        image = nib.load(output / "source.nii.gz")
        self.assertEqual(image.shape, (2, 3, 4))
        self.assertEqual(np.asarray(image.dataobj)[1, 2, 3], 123)
        self.assertTrue(np.array_equal(np.asarray(image.dataobj), ijk))
        self.assertTrue(np.allclose(image.affine @ [1, 2, 3, 1], [-12, -26, 42, 1]))
        self.assertEqual(receipt["voxel_to_source_lps_mm"], affine_lps.tolist())
        self.assertTrue(np.allclose(np.asarray(receipt["voxel_to_recording_root_mm"]) @ [1, 2, 3, 1], [13, 27.5, 44, 1]))
        self.assertTrue(receipt["intensity_roundtrip_exact"])

    def test_unknown_patient_orientation_cannot_be_guessed(self):
        class Package:
            source_sha = "a" * 64
        with patch.object(mri, "VerifiedPackage", return_value=Package()):
            with self.assertRaises(SemanticError) as error:
                mri.export_mri_nifti("unused-test-path", self.root / "output")
        self.assertEqual(error.exception.code, "orientation_unqualified")

    def test_mask_grid_mismatch_rejected_before_region_claims(self):
        nib.save(nib.Nifti1Image(np.zeros((2, 3, 4)), np.eye(4)), self.root / "source.nii.gz")
        nib.save(nib.Nifti1Image(np.zeros((2, 4, 3)), np.eye(4)), self.root / "segmentation.nii.gz")
        (self.root / "input.json").write_bytes(canonical({"nifti_sha256": digest(self.root / "source.nii.gz")}))
        with self.assertRaises(SemanticError) as error:
            mri.summarize_segmentation(self.root, self.root)
        self.assertEqual(error.exception.code, "alignment_failed")
        self.assertFalse((self.root / "anatomy.json").exists())

    def test_model_grid_resampling_preserves_original_mask_and_label_values(self):
        nib.save(nib.Nifti1Image(np.zeros((4, 6, 8)), np.diag([.5, .5, .5, 1.])), self.root / "source.nii.gz")
        model = np.zeros((2, 3, 4), dtype=np.uint16)
        model[1, 1, 1] = 17
        nib.save(nib.Nifti1Image(model, np.eye(4)), self.root / "segmentation.nii.gz")
        original = digest(self.root / "segmentation.nii.gz")
        mri.align_mask_to_original(self.root)
        self.assertEqual(digest(self.root / "segmentation-model-grid.nii.gz"), original)
        aligned = nib.load(self.root / "segmentation.nii.gz")
        self.assertEqual(aligned.shape, (4, 6, 8))
        self.assertEqual(set(np.unique(np.asarray(aligned.dataobj))), {0, 17})
        self.assertEqual(np.asarray(aligned.dataobj)[2, 2, 2], 17)
        # Idempotent recovery must not overwrite the retained original model grid.
        mri.align_mask_to_original(self.root)
        self.assertEqual(digest(self.root / "segmentation-model-grid.nii.gz"), original)

    def test_surface_is_derived_from_actual_label_boundary_in_source_coordinates(self):
        try:
            import skimage, fast_simplification
        except ImportError:
            self.skipTest("Optional surface dependencies unavailable")
        mask = np.zeros((7, 8, 9), dtype=np.uint16)
        mask[2:5, 3:6, 4:7] = 17
        affine = np.diag([2., 3., 4., 1.])
        affine[:3, 3] = [10, 20, 30]
        nib.save(nib.Nifti1Image(mask, affine), self.root / "segmentation.nii.gz")
        artifact = dict(source_sha256="a" * 64, replay_manifest_sha256="b" * 64, store_id="synthetic-test-phantom",
                        mask_path="segmentation.nii.gz", mask_sha256=digest(self.root / "segmentation.nii.gz"),
                        model_sha256="c" * 64, voxel_to_recording_root_mm=affine.tolist(),
                        voxel_to_patient_lps_mm=affine.tolist(), voxel_center_convention="synthetic-test-only", review_status="synthetic-test-only",
                        regions=[dict(label_value=17, name="synthetic fixture label", bounds_min_ijk=[2, 3, 4], bounds_max_ijk=[4, 5, 6])])
        (self.root / "anatomy.json").write_bytes(canonical(artifact))
        result = mri.export_region_surfaces(self.root, maximum_faces=100)
        from .package import parse_json
        geometry = parse_json((self.root / result["regions"][0]["surface"]["path"]).read_bytes())
        points = np.asarray(geometry["vertices"])
        self.assertTrue(np.allclose(points.min(axis=0), [13, 27.5, 44]))
        self.assertTrue(np.allclose(points.max(axis=0), [19, 36.5, 56]))
        self.assertLessEqual(len(geometry["triangles"]), 100)
        self.assertEqual(geometry["coordinate_space"], "recording_root")
        self.assertTrue(geometry["approximate_display_geometry"])


if __name__ == "__main__":
    unittest.main()

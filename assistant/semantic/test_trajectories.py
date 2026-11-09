"""Source/frame identity and discontinuity contracts using explicit synthetic goldens."""
from pathlib import Path
import tempfile
import unittest

from .package import VerifiedPackage, canonical, SemanticError
from .bundle import prepare_semantics, SemanticStore
from .test_semantic import fixture


class TrajectoryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.package = self.root / "package"
        self.lo, self.hi = fixture(self.package, spatial_view=True)
        package = VerifiedPackage(self.package)
        self.artifact = self.root / "original-frame-fixture.json"
        self.value = dict(format="rerun-xr-pose-trajectory/1", binding=dict(source_sha256=package.source_sha,
            replay_manifest_sha256=package.identity, store_id=package.store_id), coordinate_space="recording_root",
            units=None, root_frame="synthetic-test-root", source_view_id=2, view_origin="/",
            view_from_root=[1.,0.,0.,0.,1.,0.,0.,0.,1.,0.,0.,0.], entity_path="/world/lidar", timeline="clock",
            time_type="temporal", range=[str(self.lo),str(self.hi)], maximum_gap_ticks="50",
            native_sdk_revision="da3164fcb09437b5b32375460a8626cd3f960ddd",
            frame_provenance=[dict(time=str(self.lo),static=False,row_id="0"*31+"1",chunk_id="synthetic-test-chunk",entity_path="/world/lidar",components=["Transform3D:translation"])],
            vertices=[dict(time=str(self.lo),position=[1.,2.,3.],break_before=True),
                      dict(time=str(self.lo+10),position=[2.,3.,4.],break_before=False),
                      dict(time=str(self.hi),position=[5.,6.,7.],break_before=True)])

    def tearDown(self):
        self.temp.cleanup()

    def prepare(self):
        self.artifact.write_bytes(canonical(self.value))
        return prepare_semantics(self.package,self.root/"semantic",trajectory_paths=[self.artifact])

    def test_source_identity_and_original_discontinuities_survive_query(self):
        self.prepare()
        with SemanticStore(self.root/"semantic",self.package) as store:
            entity=next(e for e in store.catalog()["entities"]if e["path"]=="/world/lidar")
            result=store.trajectory(entity["ref"],start=str(self.lo+10),maximum_gap_ticks="1")
            self.assertEqual(result["vertices"][0]["time"],str(self.lo+10))
            self.assertTrue(all(v["break_before"]for v in result["vertices"]))
            self.assertEqual(result["coordinate_space"],"recording_root")
            self.assertEqual(result["frame_provenance"][0]["row_id"],"0"*31+"1")
            store.require_capability("trajectory")
            with self.assertRaises(SemanticError):store.trajectory(entity["ref"],start=str(self.lo-1))
            with self.assertRaises(SemanticError):store.trajectory([])

    def test_different_source_or_view_is_rejected_before_publication(self):
        self.value["view_from_root"][9]=42.
        with self.assertRaises(SemanticError):self.prepare()
        self.assertFalse((self.root/"semantic").exists())

    def test_unresolved_scalar_axes_cannot_be_promoted_to_world_path(self):
        self.value["coordinate_space"]="source_scalar_axes"
        with self.assertRaises(SemanticError):self.prepare()
        self.assertFalse((self.root/"semantic").exists())


if __name__=="__main__":unittest.main()

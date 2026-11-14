"""Source-clock, calibration and moving-object history regression checks."""
import importlib.util
import io
import hashlib
import json
import tarfile
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

SPEC=importlib.util.spec_from_file_location('selection_nuscenes',Path(__file__).resolve().parents[1]/'scripts/selection_nuscenes.py')
module=importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(module)
try:
    import numpy as np
except ImportError:
    np=None

class SourceSelectionTests(unittest.TestCase):
    def test_rate_retains_original_clock_and_last_observation(self):
        rows=[dict(token=str(i),timestamp=t) for i,t in enumerate([3_000_004,3_049_992,3_100_006,3_149_991,3_200_004,3_249_998])]
        selected=module.select_rate(rows)
        self.assertEqual(selected,[rows[0],rows[1],rows[4],rows[-1]])
        self.assertTrue(all(row in rows for row in selected))
        self.assertEqual(module.select_rate([]),[])

    def test_scene_selection_excludes_other_scenes_and_rejects_cycle(self):
        meta=dict(scene=[dict(name=module.SCENE,first_sample_token='a',nbr_samples=2)],sample=[dict(token='a',next='b'),dict(token='b',next='')],sample_data=[dict(sample_token='a',filename='samples/a'),dict(sample_token='b',filename='sweeps/b'),dict(sample_token='c',filename='other')])
        self.assertEqual(len(module.scene_selection(meta)[1]),2)
        meta['sample'][1]['next']='a'
        with self.assertRaisesRegex(ValueError,'Cyclic'): module.scene_selection(meta)

    def test_tar_paths_cannot_escape_source_root(self):
        for value in ['/tmp/unsafe','../unsafe','samples/../../unsafe','samples\\unsafe']:
            with self.assertRaises(ValueError): module.safe_name(value)
        self.assertEqual(str(module.safe_name('samples/LIDAR_TOP/a.bin')),'samples/LIDAR_TOP/a.bin')

    def test_same_length_corruption_is_replaced_from_original_archive(self):
        metadata={name:[] for name in module.META}
        metadata.update(scene=[dict(name=module.SCENE,first_sample_token='a',nbr_samples=1)],sample=[dict(token='a',next='')],sample_data=[dict(sample_token='a',filename='samples/LIDAR_TOP/actual.bin')])
        encoded=io.BytesIO()
        with tarfile.open(fileobj=encoded,mode='w:gz') as archive:
            entry=tarfile.TarInfo('maps/unselected.bin'); entry.size=1; archive.addfile(entry,io.BytesIO(b'x'))
            for name,value in metadata.items():
                payload=json.dumps(value).encode(); entry=tarfile.TarInfo('v1.0-mini/'+name+'.json'); entry.size=len(payload); archive.addfile(entry,io.BytesIO(payload))
            entry=tarfile.TarInfo('samples/LIDAR_TOP/actual.bin'); entry.size=4; archive.addfile(entry,io.BytesIO(b'GOOD'))
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)/'source'; target=root/'samples/LIDAR_TOP/actual.bin'; target.parent.mkdir(parents=True); target.write_bytes(b'EVIL')
            # Existing unreceipted metadata must not drive selection before the
            # archive replaces it with the original tables.
            for name,value in metadata.items():
                path=root/'v1.0-mini'/f'{name}.json'; path.parent.mkdir(parents=True,exist_ok=True)
                path.write_text(json.dumps([dict(sample_token='a',filename='samples/evil.bin')] if name=='sample_data' else value))
            (Path(folder)/'acquisition.json').write_text(json.dumps(dict(source_url=module.URL,scene=module.SCENE,files=[dict(path='samples/LIDAR_TOP/actual.bin',bytes=4,sha256=hashlib.sha256(b'GOOD').hexdigest())])))
            with patch.object(module,'BoundedRangeReader',return_value=io.BytesIO(encoded.getvalue())),patch.object(module,'reserve',return_value=100*1024**3):
                receipt=module.acquire(folder)
            self.assertTrue(receipt['complete']); self.assertEqual(target.read_bytes(),b'GOOD')

    def test_range_prefetch_orders_blocks_and_rejects_ignored_range(self):
        source=b'abcdefghijklmnopqrst'
        class Connection:
            def __init__(self,*args,**kwargs): self.status=206
            def request(self,method,path,headers): self.first,self.last=map(int,headers['Range'].removeprefix('bytes=').split('-'))
            def getresponse(self):
                value=io.BytesIO(source[self.first:self.last+1]); value.status=self.status; value.headers={'Content-Range':f'bytes {self.first}-{self.last}/{len(source)}','ETag':module.ARCHIVE_ETAG}; return value
            def close(self): pass
        with patch.object(module.http.client,'HTTPSConnection',Connection):
            with module.BoundedRangeReader(size=len(source),workers=2,block_bytes=4) as reader:
                self.assertEqual(reader.read(7)+reader.read(20),source); self.assertEqual(reader.read(1),b'')
        class Ignored(Connection):
            def __init__(self,*args,**kwargs): self.status=200
        with patch.object(module.http.client,'HTTPSConnection',Ignored):
            with module.BoundedRangeReader(size=len(source),workers=1,block_bytes=4) as reader:
                with self.assertRaisesRegex(ValueError,'refusing full-object'): reader.read(1)

@unittest.skipIf(np is None,'NumPy source geometry checks run in the recording preparation environment')
class GeometryTests(unittest.TestCase):
    def test_resized_camera_ray_matches_pillow_pixel_center_mapping(self):
        source=np.array([[1200,0,802.5],[0,1190,451.25],[0,0,1.]])
        target=module.resized_intrinsics(source,[1600,900]); dest_pixel=np.array([123.,211.,1.])
        source_pixel=np.array([(dest_pixel[0]+.5)/.4-.5,(dest_pixel[1]+.5)/.4-.5,1.])
        np.testing.assert_allclose(np.linalg.inv(target)@dest_pixel,np.linalg.inv(source)@source_pixel,atol=1e-14)
    def test_sensor_and_ego_transforms_are_composed_in_source_order(self):
        q=[2**-.5,0,0,2**-.5]
        cal=dict(rotation=q,translation=[1,0,0]); ego=dict(rotation=q,translation=[10,20,3])
        points=np.array([[0,0,0],[1,2,3]])
        np.testing.assert_allclose(module.world_points(points,cal,ego),[[10,21,3],[9,19,6]],atol=1e-10)

    def test_rotated_source_box_masks_only_its_interior(self):
        box=dict(translation=[10,10,0],size=[2,6,2],rotation=[2**-.5,0,0,2**-.5])
        points=np.array([[10,12,0],[12,10,0],[10,10,2],[10,10,0]])
        np.testing.assert_array_equal(module.moving_mask(points,[box],padding=0),[True,False,False,True])

    def test_interpolated_box_uses_shortest_quaternion_arc(self):
        a=dict(timestamp=100,translation=[0,0,0],size=[1,2,3],rotation=[1,0,0,0]); b=dict(timestamp=200,translation=[2,4,6],size=[3,4,5],rotation=[-1,0,0,0])
        box=module.interpolate_box(a,b,150)
        np.testing.assert_allclose(box['translation'],[1,2,3]); np.testing.assert_allclose(box['size'],[2,3,4]); np.testing.assert_allclose(box['rotation'],[1,0,0,0])

    def test_pcd_parser_retains_unfiltered_measurements_and_rejects_truncation(self):
        header=b'FIELDS x y z dyn_prop\nSIZE 4 4 4 1\nTYPE F F F I\nCOUNT 1 1 1 1\nPOINTS 2\nDATA binary\n'
        values=np.array([(1,2,3,4),(5,6,7,1)],dtype=[('x','<f4'),('y','<f4'),('z','<f4'),('dyn_prop','i1')])
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder)/'radar.pcd'; path.write_bytes(header+values.tobytes()); points,data=module.radar_points(path)
            np.testing.assert_array_equal(points,[[1,2,3],[5,6,7]]); self.assertEqual(data['dyn_prop'].tolist(),[4,1])
            path.write_bytes(header+values.tobytes()+bytes(3726)); self.assertEqual(len(module.radar_points(path)[0]),2)
            path.write_bytes(header+values.tobytes()+b'\x01')
            with self.assertRaisesRegex(ValueError,'nonzero trailing'): module.radar_points(path)
            path.write_bytes(header+values.tobytes()[:-1])
            with self.assertRaisesRegex(ValueError,'byte count'): module.radar_points(path)

if __name__=='__main__': unittest.main()

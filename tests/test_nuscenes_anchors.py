"""Vehicle anchors require original ego metadata, actual RRD rows and a final package."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

SPEC=importlib.util.spec_from_file_location('nuscenes_anchors',Path(__file__).resolve().parents[1]/'scripts/prepare-nuscenes-anchors.py')
module=importlib.util.module_from_spec(SPEC); SPEC.loader.exec_module(module)

@unittest.skipUnless(importlib.util.find_spec('rerun') and importlib.util.find_spec('numpy'),'actual Rerun SDK and NumPy required')
class NuScenesAnchors(unittest.TestCase):
    def fixture(self,folder,offsets=(0,100000,200000,300000),duplicate=False):
        import numpy as np
        import rerun as rr
        from rerun.chunk import RrdReader
        root=Path(folder); data=root/'original'; metadata=data/'v1.0-mini'; metadata.mkdir(parents=True)
        values={name:[] for name in module.META}; start=1532402927647951
        poses=[dict(token=f'ego-{i}',translation=[400+i*.123,1100-i*.125,.5],rotation=[2**-.5,0,0,2**-.5]) for i in range(len(offsets))]
        rows=[dict(token=f'lidar-{i}',sample_token='sample',filename=f'lidar/{i}.bin',calibrated_sensor_token='lidar-calibration',ego_pose_token=f'ego-{i}',timestamp=start+offset) for i,offset in enumerate(offsets)]
        values.update(scene=[dict(name=module.SCENE,first_sample_token='sample',nbr_samples=1)],sample=[dict(token='sample',next='')],sample_data=rows,ego_pose=poses,calibrated_sensor=[dict(token='lidar-calibration',sensor_token='lidar-sensor')],sensor=[dict(token='lidar-sensor',channel='LIDAR_TOP')])
        for name,value in values.items(): (metadata/(name+'.json')).write_text(json.dumps(value))
        acquisition=root/'acquisition.json'
        self.receipt(acquisition,data)
        source=root/'source.rrd'; recording=rr.RecordingStream('original_nuscenes_ego_fixture'); recording.save(str(source))
        for i,row in enumerate(rows):
            recording.set_time('timestamp',timestamp=np.datetime64(row['timestamp']*1000,'ns'))
            recording.log('world/ego',rr.Transform3D(translation=poses[i]['translation'],quaternion=np.roll(poses[i]['rotation'],-1)))
            if duplicate and i==1: recording.log('world/ego',rr.Transform3D(translation=poses[i]['translation'],quaternion=np.roll(poses[i]['rotation'],-1)))
        recording.flush(); recording.disconnect()
        provenance=source.with_suffix('.provenance.json'); provenance.write_text(json.dumps(dict(rrd_sha256=module.digest(source),source_acquisition_sha256=module.digest(acquisition),frames=[dict(source_token=row['token'],timestamp_us=row['timestamp']) for row in rows])))
        entry=RrdReader(source).recordings()[0]; store='Recording:'+entry.application_id+':'+entry.recording_id
        package=root/'package'; package.mkdir(); manifest=package/'manifest.json'; manifest.write_text(json.dumps(dict(source_sha256=module.digest(source),store_id=store,timelines=['timestamp'])))
        return acquisition,source,package,root/'nuscenes-anchors.json',data

    def receipt(self,path,data):
        files=[dict(path=str(p.relative_to(data)),sha256=module.digest(p),bytes=p.stat().st_size) for p in sorted((data/'v1.0-mini').glob('*.json'))]
        path.write_text(json.dumps(dict(complete=True,scene=module.SCENE,source_url=module.URL,source_root=str(data),files=files)))

    def test_exact_original_rows_bind_final_store_and_manifest(self):
        with tempfile.TemporaryDirectory() as folder:
            acquisition,source,package,output,data=self.fixture(folder); before=module.digest(source)
            with patch.object(module,'SOURCE_SHA',before): result=module.build(acquisition,source,package,output)
            value=json.loads(output.read_text())
            self.assertEqual(result['rows'],4); self.assertEqual(value['samples'][0]['time'],'1532402927647951000'); self.assertEqual(len({row['source_row_id'] for row in value['samples']}),4)
            self.assertEqual(value['binding']['replay_manifest_sha256'],module.digest(package/'manifest.json')); self.assertEqual(value['maximum_gap_ticks'],'160000000'); self.assertEqual(module.digest(source),before)
            self.assertIn('not a substituted LiDAR position',value['evidence']['anchor_definition'])

    def test_validly_rebound_metadata_cannot_change_original_quaternion(self):
        with tempfile.TemporaryDirectory() as folder:
            acquisition,source,package,output,data=self.fixture(folder); p=data/'v1.0-mini/ego_pose.json'; values=json.loads(p.read_text()); values[1]['rotation']=[0,0,0,1]; p.write_text(json.dumps(values)); self.receipt(acquisition,data)
            provenance=source.with_suffix('.provenance.json'); info=json.loads(provenance.read_text()); info['source_acquisition_sha256']=module.digest(acquisition); provenance.write_text(json.dumps(info))
            with patch.object(module,'SOURCE_SHA',module.digest(source)):
                with self.assertRaisesRegex(ValueError,'Actual RRD ego pose differs'): module.build(acquisition,source,package,output)
            self.assertFalse(output.exists())

    def test_final_manifest_source_store_and_clock_must_match(self):
        with tempfile.TemporaryDirectory() as folder:
            acquisition,source,package,output,data=self.fixture(folder); path=package/'manifest.json'; valid=json.loads(path.read_text())
            with patch.object(module,'SOURCE_SHA',module.digest(source)):
                for key,value in [('source_sha256','0'*64),('store_id','wrong-store'),('timelines',['frame'])]:
                    path.write_text(json.dumps(dict(valid,**{key:value})))
                    with self.assertRaisesRegex(ValueError,'Final replay'): module.build(acquisition,source,package,output)
                    self.assertFalse(output.exists())

    def test_duplicate_actual_pose_clock_and_excessive_gap_fail_closed(self):
        for kwargs,error in [(dict(duplicate=True),'duplicate'),(dict(offsets=(0,100000,400000)),'sampling gap')]:
            with self.subTest(kwargs=kwargs),tempfile.TemporaryDirectory() as folder:
                acquisition,source,package,output,data=self.fixture(folder,**kwargs)
                with patch.object(module,'SOURCE_SHA',module.digest(source)):
                    with self.assertRaisesRegex(ValueError,error): module.build(acquisition,source,package,output)

    def test_real_jitter_gap_is_covered_and_anchor_count_is_bounded(self):
        with tempfile.TemporaryDirectory() as folder:
            acquisition,source,package,output,data=self.fixture(folder,offsets=(0,99987,250420,350400))
            with patch.object(module,'SOURCE_SHA',module.digest(source)):
                samples,evidence,_=module.verify_original_rows(acquisition,source)
                self.assertEqual(evidence['observed_maximum_gap_ticks'],'150433000'); self.assertEqual(len(samples),4)
                with patch.object(module,'MAXIMUM_ANCHORS',2):
                    with self.assertRaisesRegex(ValueError,'count exceeds'): module.verify_original_rows(acquisition,source)
            self.assertFalse(output.exists())

if __name__=='__main__': unittest.main()

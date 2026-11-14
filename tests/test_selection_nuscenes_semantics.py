"""nuScenes annotation identities, source clocks and actual RRD value checks."""
import importlib.util
from pathlib import Path
import sys
import tempfile
import struct
import json
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_nuscenes_semantics as n


def token(number): return f'{number:032x}'


def tables():
    rows = {
        'scene': [dict(token=token(1), name='scene-0061')],
        'sample': [dict(token=token(2+i), scene_token=token(1), timestamp=1000+i*50) for i in range(2)],
        'instance': [dict(token=token(5), category_token=token(6))],
        'category': [dict(token=token(6), name='vehicle.car')],
        'attribute': [dict(token=token(7), name='vehicle.moving')],
        'sample_annotation': [dict(token=token(8+i), sample_token=token(2+i), instance_token=token(5),
            translation=[10+i, 20, 30], size=[2, 4, 6], rotation=[1, 0, 0, 0],
            attribute_tokens=[token(7)], num_lidar_pts=12, num_radar_pts=3) for i in range(2)],
        'ego_pose': [dict(token=token(10+i), translation=[i, 2, 3], rotation=[1, 0, 0, 0]) for i in range(2)],
        'calibrated_sensor': [dict(token=token(14),sensor_token=token(15),translation=[0,0,1],rotation=[1,0,0,0],camera_intrinsic=[])],
        'sensor': [dict(token=token(15),channel='LIDAR_TOP',modality='lidar')],
        'sample_data': [dict(token=token(12+i), sample_token=token(2+i), ego_pose_token=token(10+i),calibrated_sensor_token=token(14), timestamp=1000+i*50) for i in range(2)]}
    return {name: n.index(items) for name, items in rows.items()}


class SourceMetadataTests(unittest.TestCase):
    def test_exact_source_tokens_clocks_attributes_and_units(self):
        t = tables(); tracks, samples = n.annotations(t, 'scene-0061', 1000000, 1050000)
        self.assertEqual(set(tracks), {token(5)})
        self.assertEqual([row['time'] for row in tracks[token(5)]], ['1000000', '1050000'])
        row = tracks[token(5)][0]
        self.assertEqual(row['attributes'], ['vehicle.moving'])
        self.assertEqual(row['size_width_length_height'], [2,4,6])
        self.assertEqual(row['source_annotation_token'], token(8))
        poses = n.expected_ego(t, samples, 1000000, 1050000)
        self.assertEqual(poses[1050000]['translation'], [1,2,3])
        self.assertNotIn('velocity', row)  # No inferred source velocity/intent.

    def test_source_frame_filter_and_unreviewed_class_fail(self):
        t = tables(); tracks, _ = n.annotations(t, 'scene-0061', 1050000, 1050000)
        self.assertEqual(len(tracks[token(5)]), 1)
        t['category'][token(6)]['name'] = 'invented.class'
        with self.assertRaisesRegex(ValueError, 'Unreviewed'): n.annotations(t, 'scene-0061', 1000000, 1050000)

    def test_duplicate_identity_and_conflicting_ego_time_are_rejected(self):
        with self.assertRaisesRegex(ValueError, 'duplicate'): n.index([dict(token=token(1)), dict(token=token(1))])
        t = tables(); _, samples = n.annotations(t, 'scene-0061', 1000000, 1050000)
        t['sample_data'][token(13)]['timestamp'] = 1000
        with self.assertRaisesRegex(ValueError, 'disagree'): n.expected_ego(t, samples, 1000000, 1050000)


@unittest.skipUnless(importlib.util.find_spec('numpy') and importlib.util.find_spec('rerun'), 'actual SDK and NumPy required')
class ActualRrdRowsTests(unittest.TestCase):
    def write(self, path, *, wrong_center=False, wrong_token=False, missing=False):
        import numpy as np
        import rerun as rr
        rec = rr.RecordingStream('nuscenes-original-publisher-fixture'); rec.save(str(path))
        for i in range(2):
            rec.set_time('timestamp', timestamp=np.datetime64(1000000+i*50000, 'ns'))
            rec.log('/world/ego', rr.Transform3D(translation=[i,2,3], quaternion=[0,0,0,1]))
            if missing and i == 1: continue
            rec.log('/world/boxes', rr.Boxes3D(centers=[[999 if wrong_center else 10+i,20,30]], half_sizes=[[2,1,3]], quaternions=[[0,0,0,1]], labels=['vehicle.car']),
                    rr.AnyValues(source_token=[token(99) if wrong_token else token(8+i)], instance=[token(5)], category=['vehicle.car']))
        rec.flush(); rec.disconnect()

    def test_source_vectors_narrowing_and_actual_row_ids(self):
        t = tables(); tracks, samples = n.annotations(t, 'scene-0061', 1000000, 1050000)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/'source.rrd'; self.write(path)
            rows = n.rrd_rows(path, tracks, n.expected_ego(t, samples, 1000000, 1050000))
            self.assertEqual(len(rows), 2)
            self.assertRegex(rows[0]['row_id'], r'^[0-9a-f]{32}$')
            self.assertRegex(tracks[token(5)][0]['converted_rrd_row_id'], r'^[0-9a-f]{32}$')
            self.assertNotEqual(rows[0]['row_id'], tracks[token(5)][0]['converted_rrd_row_id'])

    def test_tampered_tokens_vectors_and_missing_original_rows_fail(self):
        for change, message in [({'wrong_center':True}, 'differs from original'), ({'wrong_token':True}, 'token coverage'), ({'missing':True}, 'missing from RRD')]:
            t = tables(); tracks, samples = n.annotations(t, 'scene-0061', 1000000, 1050000)
            with tempfile.TemporaryDirectory() as directory:
                path = Path(directory)/'source.rrd'; self.write(path, **change)
                with self.assertRaisesRegex(ValueError, message): n.rrd_rows(path, tracks, n.expected_ego(t, samples, 1000000, 1050000))

    def test_compensated_radar_fields_are_checked_against_original_binary_pcd(self):
        import numpy as np
        import rerun as rr
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); pcd = root/'radar.pcd'
            header = b'FIELDS x y z dyn_prop rcs vx_comp vy_comp\nSIZE 4 4 4 1 4 4 4\nTYPE F F F I F F F\nCOUNT 1 1 1 1 1 1 1\nPOINTS 2\nDATA binary\n'
            pcd.write_bytes(header + struct.pack('<fffbfff',1,2,3,4,5,6,7) + struct.pack('<fffbfff',float('nan'),2,3,8,9,10,11))
            source = root/'source.rrd'; rec = rr.RecordingStream('original-radar-fixture'); rec.save(str(source))
            rec.set_time('timestamp', timestamp=np.datetime64(1000000,'ns'))
            rec.log('/world/radars/RADAR_FRONT', rr.Points3D([[1,2,3]]), rr.AnyValues(source_token=token(12), source_timestamp_us=1000, source_velocity_compensated=[[6,7]], source_dyn_prop=[4], source_rcs=[5]))
            rec.flush(); rec.disconnect()
            declaration=[dict(channel='RADAR_FRONT',source_token=token(12),timestamp_us=1000,source_points=2,delivered_points=1)]
            table={token(12):dict(filename='radar.pcd',timestamp=1000)}
            receipt={str(pcd.resolve()):dict(bytes=pcd.stat().st_size,sha256=n.digest(pcd))}
            rows=n.radar_rows(source,declaration,table,root,receipt)
            self.assertEqual(len(rows),1)
            self.assertEqual(bytes.fromhex(rows[0]['payloads']['source_velocity_compensated']),struct.pack('<Iff',2,6,7))
            pcd.write_bytes(pcd.read_bytes()[:-1]+b'!')
            with self.assertRaisesRegex(ValueError,'differs from acquisition'): n.radar_rows(source,declaration,table,root,receipt)

    def test_source_to_portable_companion_preserves_track_and_original_pose_rows(self):
        from assistant.semantic.bundle import SemanticStore
        from assistant.semantic.mobile import recording_document
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); source = root/'source.rrd'; self.write(source)
            acquired = root/'source'; metadata = acquired/'v1.0-mini'; metadata.mkdir(parents=True)
            files = []
            for name, rows in tables().items():
                path = metadata/(name+'.json'); path.write_bytes(n.canonical(list(rows.values())))
                files.append(dict(path=str(path.relative_to(acquired)),bytes=path.stat().st_size,sha256=n.digest(path)))
            (root/'acquisition.json').write_bytes(n.canonical(dict(complete=True,source_root=str(acquired),files=files)))
            provenance=root/'source.provenance.json'; provenance.write_bytes(n.canonical(dict(rrd_sha256=n.digest(source),source_acquisition_sha256=n.digest(root/'acquisition.json'),metadata_root=str(metadata),scene='scene-0061',radars=[])))
            package=root/'package'; package.mkdir(); package_files=[]
            def put(path, data):
                if not isinstance(data,bytes):data=n.canonical(data)
                target=package/path;target.parent.mkdir(parents=True,exist_ok=True);target.write_bytes(data)
                fid=len(package_files)+1;package_files.append(dict(id=fid,path=path,length=len(data),sha256=n.digest(target)));return fid
            record=dict(store_id='Recording:nuScenes:test',application_id='test',entities=[dict(entity_idx=1,path='/world/ego'),dict(entity_idx=2,path='/world/boxes')],timelines=[dict(name='timestamp',time_type='temporal',range=[1000000,1050000])])
            put('metadata/recording.json',record)
            state=n.canonical(dict(t=1000000,timeline_id='timestamp',next_ordinal=0,blueprint=dict(views=[]),scene=dict(entities=[dict(entity_idx=1,view_id=2,kind='points',params=dict(entity_path='/world/ego')),dict(entity_idx=2,view_id=2,kind='points',params=dict(entity_path='/world/boxes'))]),provenance={}))
            sf=put('timelines/0000/state-0000.pack',state)
            cp=put('timelines/0000/checkpoints.idx',struct.pack('<4sHHIIQQ',b'RXPK',1,3,32,32,1,0)+struct.pack('<qQIIQ',1000000,0,sf,len(state),0))
            put('timelines/0000/directory.json',dict(timeline_id='timestamp',range=['1000000','1050000'],checkpoints=[dict(file_id=cp,count=1,first='1000000',last='1000000')],transitions=[],steps=[]))
            put('queries/plots.json',dict(schema=1,sources=[],streams=[]))
            (package/'manifest.json').write_bytes(n.canonical(dict(format='rerun-xr-package/1',major=1,source_sha256=n.digest(source),store_id=record['store_id'],complete=True,files=package_files)))
            output=root/'semantic'; result=n.prepare(source,package,root,provenance,output)
            self.assertEqual(result['publisher_tracks'],1);self.assertEqual(result['ego_pose_samples'],2)
            self.assertEqual(len(result['labels']),1)
            document=recording_document(output,package)
            self.assertEqual(len(document['streams']),3)
            self.assertTrue(document['coverage']['ok'])
            with SemanticStore(output,package) as store:
                tracks=list(store.db.execute("SELECT properties FROM evidence WHERE kind='publisher_track_annotations'"))
                props=json.loads(tracks[0]['properties']);self.assertEqual(props['observations'][0]['source_annotation_token'],token(8))
                first=store.query_measurements(document['streams'][0]['ref'],limit=1)['rows'][0]
                self.assertRegex(first['row_id'],r'^[0-9a-f]{32}$')
            (metadata/'ego_pose.json').write_bytes(b'[]')
            with self.assertRaisesRegex(ValueError,'metadata differs from acquisition'):n.prepare(source,package,root,provenance,root/'tampered-semantic')


if __name__ == '__main__': unittest.main()

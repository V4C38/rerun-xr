"""Original AIST row identity, value and exact-image bookmark qualification."""
import copy
import hashlib
import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_aist_semantics as aist


@unittest.skipUnless(importlib.util.find_spec('h5py') and importlib.util.find_spec('numpy'), 'scientific source reader required')
class AistSemanticSourceTests(unittest.TestCase):
    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'actual SDK required')
    def test_source_values_and_actual_rrd_rowids_are_checked(self):
        import h5py
        import numpy as np
        import rerun as rr
        rr.set_strict_mode(True)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source, hdf = root / 'source.rrd', root / 'source.hdf5'
            original = np.arange(28, dtype=np.float32).reshape(2, 14) / 10
            with h5py.File(hdf, 'w') as f:
                f.attrs['frame_rate'] = 50
                f.create_dataset('observations/qpos', data=original)
            recording = rr.RecordingStream('aist-semantic-original-row-fixture')
            recording.save(str(source))
            for frame in range(2):
                recording.set_time('frame_index', sequence=frame)
                recording.set_time('nominal_time', duration=np.timedelta64(frame * 20_000_000, 'ns'))
                for channel in range(14):
                    recording.log(f'/joints/measured/{channel}', rr.Scalars(float(original[frame, channel])))
            recording.flush(); recording.disconnect()
            rows, rate = aist.joint_rows(source, hdf)
            self.assertEqual(rate, 50)
            self.assertEqual(len(rows), 14)
            actual_ids = set()
            for channel in range(14):
                values = rows[f'/joints/measured/{channel}']
                self.assertEqual([r['value'] for r in values], [float(v) for v in original[:, channel]])
                self.assertEqual(values[1]['nominal_time_ns'], '20000000')
                for value in values:
                    self.assertRegex(value['converted_rrd_row_id'], r'^[0-9a-f]{32}$')
                    actual_ids.add(value['converted_rrd_row_id'])
            self.assertEqual(len(actual_ids), 28)
            with h5py.File(hdf, 'a') as f: f['observations/qpos'][1, 7] = 123
            with self.assertRaisesRegex(ValueError, 'qpos'):
                aist.joint_rows(source, hdf)

    def test_bookmarks_require_review_exact_image_and_derived_clock(self):
        import h5py
        import numpy as np
        with tempfile.TemporaryDirectory() as directory:
            hdf = Path(directory) / 'source.hdf5'
            jpeg = b'\xff\xd8source fixture\xff\xd9'
            padded = jpeg + b'\0' * 12
            with h5py.File(hdf, 'w') as f:
                f.attrs['frame_rate'] = 50
                f.create_dataset('observations/images/cam_high', data=np.tile(np.frombuffer(padded, dtype=np.uint8), (1000, 1)))
            hdf_sha, source_sha, enrichment_sha = aist.digest(hdf), 'a' * 64, 'b' * 64
            observations, reviewed = [], []
            for frame in aist.FRAME_BOOKMARKS:
                tick = str(frame * 20_000_000)
                observations.append(dict(frame_index=str(frame), nominal_time_ns=tick, camera='cam_high',
                    entity_path='/cameras/cam_high/rgb', original_padded_payload_sha256=hashlib.sha256(padded).hexdigest(),
                    jpeg_container_sha256=hashlib.sha256(jpeg).hexdigest(), targets=[{'mask': 'unapproved candidate'}]))
                reviewed.append(dict(frame_index=str(frame), nominal_time_ns=tick, review='passed_as_visual_observation', description='Visual observation'))
            enrichment = dict(source_hdf5_sha256=hdf_sha, showcase_rrd_sha256=source_sha, rows=observations)
            review = dict(enrichment_sha256=enrichment_sha, source_hdf5_sha256=hdf_sha, showcase_rrd_sha256=source_sha, bookmarks=reviewed)
            result = aist.reviewed_bookmarks(review, enrichment, enrichment_sha, source_sha, hdf_sha, hdf)
            self.assertEqual(len(result), 6)
            self.assertTrue(all(r['validity'] == 'exact_source_sample_only' for r in result))
            self.assertTrue(all('targets' not in r and 'mask' not in r for r in result))
            changed = copy.deepcopy(review); changed['bookmarks'][2]['nominal_time_ns'] = '8000000001'
            with self.assertRaisesRegex(ValueError, 'clock'):
                aist.reviewed_bookmarks(changed, enrichment, enrichment_sha, source_sha, hdf_sha, hdf)
            changed = copy.deepcopy(enrichment); changed['rows'][0]['jpeg_container_sha256'] = 'f' * 64
            with self.assertRaisesRegex(ValueError, 'payload'):
                aist.reviewed_bookmarks(review, changed, enrichment_sha, source_sha, hdf_sha, hdf)
            changed = copy.deepcopy(review); changed['bookmarks'][0]['review'] = 'pending'
            with self.assertRaisesRegex(ValueError, 'review'):
                aist.reviewed_bookmarks(changed, enrichment, enrichment_sha, source_sha, hdf_sha, hdf)


if __name__ == '__main__': unittest.main()

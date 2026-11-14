"""Hanoi knowledge must retain original measurements and publisher scope."""
import copy
import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_hanoi_semantics as hanoi


@unittest.skipUnless(importlib.util.find_spec('numpy'), 'scientific source reader required')
class HanoiSemanticSourceTests(unittest.TestCase):
    def episode(self, root):
        import numpy as np
        metadata = dict(num_frames=3, robot_state_format=list(hanoi.CHANNELS),
                        timestamp_format=['record_ts', 'side_cam_ts', 'wrist_cam_ts'],
                        product_type='hanoi', goal_prompt='Move green from B to C.',
                        initial_state={'ring_3': {'peg': 'B', 'stack_index': 0}},
                        target_state={'ring_3': {'peg': 'C', 'stack_index': 0}},
                        end_state={'ring_3': {'peg': 'C', 'stack_index': 0}},
                        solver_moves=[dict(ring='ring_3', src_peg='B', dst_peg='C')],
                        completed_moves=1, n_moves_planned=1, outcome='completed')
        states = np.arange(39, dtype=np.float64).reshape(3, 13) / 10
        # Unequal intervals and camera clocks prove the recorder clock is used,
        # rather than frame/30 or either image's timestamp.
        times = np.asarray([[1780000000, 1780000000.001, 1780000000.002],
                            [1780000000.04, 1780000000.041, 1780000000.042],
                            [1780000000.09, 1780000000.091, 1780000000.092]], dtype=np.float64)
        (root / 'source-metadata.json').write_text(json.dumps(metadata))
        np.save(root / 'robot_states.npy', states)
        np.save(root / 'timestamps.npy', times)
        return metadata, states, times

    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'actual SDK required')
    def test_actual_scalar_rows_values_times_and_ids_match_source(self):
        import numpy as np
        import rerun as rr
        rr.set_strict_mode(True)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            metadata, states, times = self.episode(root)
            source = root / 'source.rrd'
            rec = rr.RecordingStream('hanoi-semantic-source-fixture')
            rec.save(str(source))
            for frame in (0, 2):
                rec.set_time('source_frame_index', sequence=frame)
                rec.set_time('recording_time', duration=np.timedelta64(hanoi.recording_tick(times[frame, 0], times[0, 0]), 'ns'))
                for channel, name in enumerate(hanoi.CHANNELS):
                    rec.log('/robot/state/' + name, rr.Scalars(float(states[frame, channel])))
            rec.flush(); rec.disconnect()
            rows = hanoi.state_rows(source, root, [0, 2])
            self.assertEqual(len(rows), 13)
            actual_ids = set()
            for channel, name in enumerate(hanoi.CHANNELS):
                samples = rows['/robot/state/' + name]
                self.assertEqual([r['value'] for r in samples], [float(states[i, channel]) for i in (0, 2)])
                self.assertEqual(samples[1]['recording_time_ns'], str(hanoi.recording_tick(times[2, 0], times[0, 0])))
                for sample in samples:
                    self.assertRegex(sample['converted_rrd_row_id'], r'^[0-9a-f]{32}$')
                    actual_ids.add(sample['converted_rrd_row_id'])
            self.assertEqual(len(actual_ids), 26)
            with self.assertRaisesRegex(ValueError, 'Incomplete'):
                hanoi.state_rows(source, root)
            changed = states.copy(); changed[2, 7] = 123
            np.save(root / 'robot_states.npy', changed)
            with self.assertRaisesRegex(ValueError, 'measured state'):
                hanoi.state_rows(source, root, [0, 2])
            np.save(root / 'robot_states.npy', states)
            times[2, 0] += .001
            np.save(root / 'timestamps.npy', times)
            with self.assertRaisesRegex(ValueError, 'clock'):
                hanoi.state_rows(source, root, [0, 2])

    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'actual SDK required')
    def test_full_compiler_exports_exact_source_rows_and_publisher_scope(self):
        import hashlib
        import struct
        import numpy as np
        import rerun as rr
        from assistant.semantic.bundle import SemanticStore
        from assistant.semantic.package import canonical, digest
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            metadata, states, times = self.episode(root)
            source = root / 'source.rrd'
            rec = rr.RecordingStream('hanoi-semantic-compiler-fixture')
            rec.save(str(source))
            for frame in (0, 2):
                rec.set_time('source_frame_index', sequence=frame)
                rec.set_time('recording_time', duration=np.timedelta64(hanoi.recording_tick(times[frame, 0], times[0, 0]), 'ns'))
                for channel, name in enumerate(hanoi.CHANNELS):
                    rec.log('/robot/state/' + name, rr.Scalars(float(states[frame, channel])))
            rec.flush(); rec.disconnect()
            hashes = hanoi.source_files(root)
            acquisition = dict(indices=[0, 2], source_metadata={name: dict(local=name, sha256=sha, bytes=(root / name).stat().st_size) for name, sha in hashes.items()})
            (root / 'acquisition.json').write_bytes(canonical(acquisition))
            source_sha, acquisition_sha = digest(source), digest(root / 'acquisition.json')
            provenance = dict(output_sha256=source_sha, source_acquisition_sha256=acquisition_sha, original_indices=[0, 2])
            manifest_path = root / 'source.manifest.json'
            manifest_path.write_bytes(canonical(provenance))
            source.with_suffix('.fidelity.json').write_bytes(canonical(dict(passed=True, source_sha256=source_sha,
                acquisition_sha256=acquisition_sha, selected_frames=2, verified_state_columns=13,
                verified_images=dict(side=2, depth=2, wrist=2))))
            # Independent small package fixture: genuine RRD supplies raw rows;
            # only the package entity inventory/checkpoint container is synthetic.
            package = root / 'package'; package.mkdir()
            files = []
            def put(name, value):
                raw = value if isinstance(value, bytes) else canonical(value)
                path = package / name; path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(raw)
                fid = len(files) + 1
                files.append(dict(id=fid, path=name, length=len(raw), sha256=hashlib.sha256(raw).hexdigest()))
                return fid
            end = hanoi.recording_tick(times[2, 0], times[0, 0])
            paths = ['/', '/world/cameras/side/rgb', '/panels/wrist/rgb'] + ['/robot/state/' + name for name in hanoi.CHANNELS]
            put('metadata/recording.json', dict(store_id='Recording:hanoi:fixture', application_id='hanoi-fixture',
                entities=[dict(entity_idx=i, path=path) for i, path in enumerate(paths)],
                timelines=[dict(name='recording_time', time_type='temporal', range=[0, end])]))
            state = canonical(dict(t=0, timeline_id='recording_time', next_ordinal=0, blueprint=dict(views=[]), scene=dict(entities=[]), provenance={}))
            state_id = put('timelines/0000/state-0000.pack', state)
            record = struct.pack('<qQIIQ', 0, 0, state_id, len(state), 0)
            checkpoint_id = put('timelines/0000/checkpoints.idx', struct.pack('<4sHHIIQQ', b'RXPK', 1, 3, 32, 32, 1, 0) + record)
            put('timelines/0000/directory.json', dict(timeline_id='recording_time', range=['0', str(end)],
                checkpoints=[dict(file_id=checkpoint_id, count=1, first='0', last='0')], transitions=[], steps=[]))
            # One stream already present in native plots must be verified and
            # enriched in place rather than duplicated by the specialist.
            samples = hanoi.state_rows(source, root, [0, 2])['/robot/state/joint_0']
            payloads = b''.join(struct.pack('<Id', 1, row['value']) for row in samples)
            payload_id = put('components/0000/rows.pack', payloads)
            records = b''.join(struct.pack('<q', int(row['recording_time_ns'])) + int(row['converted_rrd_row_id'], 16).to_bytes(16, 'little') + struct.pack('<IIQ', payload_id, 12, index * 12) for index, row in enumerate(samples))
            row_index_id = put('components/0000/rows.idx', struct.pack('<4sHHIIQQ', b'RXPK', 1, 6, 32, 40, 2, 0) + records)
            stream_directory = dict(timeline_id='recording_time', entity_idx=3, component='Scalars:scalars', encoding='f64', row_count=2,
                pages=[dict(file_id=row_index_id, count=2, first=dict(time=samples[0]['recording_time_ns'], row_id=samples[0]['converted_rrd_row_id']), last=dict(time=samples[1]['recording_time_ns'], row_id=samples[1]['converted_rrd_row_id']))])
            directory_id = put('components/0000/directory.json', stream_directory)
            put('queries/plots.json', dict(schema=1, sources=[], streams=[dict(timeline='recording_time', entity_idx=3, component='Scalars:scalars', encoding='f64', directory_file=directory_id)]))
            (package / 'manifest.json').write_bytes(canonical(dict(format='rerun-xr-package/1', major=1,
                source_sha256=source_sha, store_id='Recording:hanoi:fixture', complete=False, files=files)))
            output = root / 'semantic'
            receipt = hanoi.prepare(source, package, root, manifest_path, output)
            self.assertEqual(receipt['typed_streams'], 13)
            self.assertEqual(receipt['measurement_rows'], 26)
            self.assertFalse(receipt['movement_times_available'])
            with SemanticStore(output, package) as store:
                facts = list(store.db.execute("SELECT properties FROM evidence WHERE kind='publisher_episode_task_metadata'"))
                self.assertEqual(len(facts), 1)
                self.assertEqual(json.loads(facts[0]['properties'])['temporal_scope'], 'whole_episode')
                self.assertEqual(store.db.execute('SELECT COUNT(*) FROM trajectories').fetchone()[0], 0)
                first = store.measurement_streams()['streams'][0]
                self.assertEqual(len(store.query_measurements(first['ref'])['rows']), 2)

    def test_episode_scope_never_synthesizes_ring_movement_times(self):
        with tempfile.TemporaryDirectory() as directory:
            metadata, _, _ = self.episode(Path(directory))
            facts = hanoi.task_facts(metadata)
            self.assertEqual(facts['provenance'], 'publisher_episode_metadata')
            self.assertEqual(facts['temporal_scope'], 'whole_episode')
            self.assertFalse(facts['movement_times_available'])
            self.assertNotIn('start', facts)
            self.assertNotIn('end', facts)
            self.assertEqual(facts['solver_moves'], metadata['solver_moves'])
            changed = copy.deepcopy(metadata); changed['completed_moves'] = 2
            with self.assertRaisesRegex(ValueError, 'move count'):
                hanoi.task_facts(changed)
            changed = copy.deepcopy(metadata); changed['solver_moves'][0]['time'] = 1.5
            with self.assertRaisesRegex(ValueError, 'solver move'):
                hanoi.task_facts(changed)

    def test_source_snapshot_and_selected_indices_are_exact(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.episode(root)
            hashes = hanoi.source_files(root)
            acquisition = dict(indices=[0, 2], source_metadata={name: dict(local=name, sha256=sha, bytes=(root / name).stat().st_size) for name, sha in hashes.items()})
            provenance = dict(original_indices=[0, 2])
            fidelity = dict(selected_frames=2)
            self.assertEqual(hanoi.verify_source_snapshot(root, acquisition, provenance, fidelity), (hashes, [0, 2]))
            changed = copy.deepcopy(acquisition); changed['source_metadata']['timestamps.npy']['sha256'] = '0' * 64
            with self.assertRaisesRegex(ValueError, 'snapshot'):
                hanoi.verify_source_snapshot(root, changed, provenance, fidelity)
            changed = copy.deepcopy(provenance); changed['original_indices'] = [0, 1]
            with self.assertRaisesRegex(ValueError, 'sample proof'):
                hanoi.verify_source_snapshot(root, acquisition, changed, fidelity)

    def test_nonfinite_and_nonincreasing_source_values_rejected(self):
        import numpy as np
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            _, states, times = self.episode(root)
            hanoi.original_episode(root)
            states[0, 0] = np.nan
            np.save(root / 'robot_states.npy', states)
            with self.assertRaisesRegex(ValueError, 'shape'):
                hanoi.original_episode(root)
            self.episode(root)
            times[1, 0] = times[0, 0]
            np.save(root / 'timestamps.npy', times)
            with self.assertRaisesRegex(ValueError, 'increasing'):
                hanoi.original_episode(root)
            for seconds in (float('nan'), float('inf')):
                with self.assertRaisesRegex(ValueError, 'Nonfinite'):
                    hanoi.recording_tick(seconds, 0)


if __name__ == '__main__':
    unittest.main()

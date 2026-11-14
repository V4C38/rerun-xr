#!/usr/bin/env python3
"""Create independent SQLite/Python query oracles for the portable local provider."""
import argparse
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from assistant.semantic.bundle import SemanticStore
from assistant.semantic.mobile import recording_document
from assistant.semantic.package import SemanticError


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--recording', nargs=3, action='append', required=True)
    parser.add_argument('--resources', type=Path, default=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/AssistantKnowledge')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    registry = json.loads((args.resources/'Registry.json').read_text())
    results = []
    for example, bundle, package in args.recording:
        entry = next(row for row in registry['recordings'] if row['example_id'] == example)
        raw = (args.resources/(example+'.json')).read_bytes()
        assert len(raw) == entry['bytes'] and hashlib.sha256(raw).hexdigest() == entry['sha256']
        assert json.loads(raw) == recording_document(bundle, package)
        with SemanticStore(bundle, package) as store:
            cases = []
            def add(operation, arguments=None):
                arguments = arguments or {}
                try:
                    if operation == 'analyze':value = store.analyze(arguments['spec'])
                    else:value = getattr(store, operation)(**arguments)
                    value['binding'] = store._binding()
                    value['semantic_revision'] = store.identity
                    cases.append(dict(operation=operation, arguments=arguments, expected=value))
                except SemanticError as error:
                    cases.append(dict(operation=operation, arguments=arguments, expected_error=error.code))
            for operation in ('catalog','coverage','measurement_streams','anatomy_regions'):
                add(operation)
            terms = {'go2-moving': ('Go2','机器狗'), 'ur5-hanoi': ('RGB-D workbench','彩色深度工作台'), 'nuscenes': ('Car','汽车'), 'hocap': ('Right hand','右手'), 'openneuro-mri': ('t1','磁共振'), 'mast3r-slam': ('Estimated camera pose','估计相机位姿')}[example]
            for term in terms:add('search',dict(query=term,limit=8))
            if example=='go2-moving':add('search',dict(query='Is 931 recorded camera calibration?',limit=8))
            catalog = store.catalog()
            for row in catalog['entities']:add('inspect',dict(ref=row['ref']))
            valid = []
            for stream in catalog['streams']:
                add('query_measurements',dict(stream_ref=stream['ref'],limit=17))
                if stream['encoding'] in ('f32','f64'):
                    spec = dict(operation='scalar_statistics',stream_ref=stream['ref'])
                    try:
                        value = store.analyze(spec)
                        valid.append(stream['ref'])
                    except SemanticError:pass
                    add('analyze',dict(spec=spec))
            if valid:
                add('analyze',dict(spec=dict(operation='threshold_intervals',stream_ref=valid[0],comparison='ge',threshold=0,minimum_duration_ticks='0',maximum_gap_ticks='1000000000')))
            if len(valid) > 1:
                add('analyze',dict(spec=dict(operation='trajectory_xy',x_stream_ref=valid[0],y_stream_ref=valid[1],maximum_gap_ticks='1000000000')))
            regions = store.anatomy_regions()['regions']
            for region in regions:
                add('inspect',dict(ref=region['ref']))
                if region['properties'].get('surface_asset'):add('region_geometry',dict(ref=region['ref']))
            exists=store.db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='trajectories'").fetchone()
            trajectories=[] if not exists else [row[0] for row in store.db.execute('SELECT entity_ref FROM trajectories')]
            for reference in trajectories:
                add('trajectory',dict(entity_ref=reference))
                pose = store.trajectory(reference)
                add('trajectory',dict(entity_ref=reference,start=pose['vertices'][1]['time'],end=pose['vertices'][-2]['time'],maximum_gap_ticks='1'))
            results.append(dict(example_id=example,recording_id=entry['recording_id'],cases=cases))
    (args.output/'query-oracles.json').write_text(json.dumps({'recordings':results},ensure_ascii=False,separators=(',',':'))+'\n')
    report=dict(result='passed',source_binding_and_complete_export=True,recordings=len(results),independent_query_cases=sum(len(row['cases']) for row in results),paired_host_required=False,cloud_calls=0,local_bytes=sum(row['bytes'] for row in registry['recordings']))
    (args.output/'export-verification.json').write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(report,indent=2))


if __name__ == '__main__':main()

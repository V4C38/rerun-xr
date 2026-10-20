#!/usr/bin/env python3
"""Export independent original-CDR expectations for Unity ROS acceptance.

Imports only the independent Python oracle, never production extraction code.
Requires a passing current verify-ros-replay.py report to select proven cursors.
"""
import importlib.util
import json
import os
from pathlib import Path

root = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('ros_oracle', root/'verify-ros-replay.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
builds = Path(os.environ.get('RERUN_XR_BUILDS', '/Volumes/M2_EXT_1/Development/Builds'))
report = json.loads((builds/'ros/transport-verification.json').read_text())
assert report['result'] == 'passed'
markers = report['reports']['markers']
oracle = module.MarkerOracle(Path(markers['source']))
assert module.sha(Path(markers['source'])) == markers['sha256']
cases = []
for case in markers['cases']:
    expected = []
    for checked in case['verified']:
        event = oracle.source_at(checked['path'], checked['source_time'])
        matrix = oracle.matrix(event, case['cursor'])
        xyz = module.points(matrix, event['points']).tolist()
        colors = [module.color(c) for c in (event['colors'] or [event['color']]*len(xyz))]
        center = module.points(matrix, [[0, 0, -event['scale'][2]*.5 if event['kind'] == 3 else 0]])[0].tolist()
        expected.append(dict(path=checked['path'], kind=event['kind'], source_time=event['log_time'],
            source_sha256=event['sha256'], points=xyz, colors=colors, center=center,
            color=module.color(event['color']), matrix=matrix.tolist(), scale=event['scale'],
            text=event['text'], checks=checked['checks']))
    cases.append(dict(cursor=case['cursor'], expected=expected,
        invalid_source_diagnostics=case['invalid_source_diagnostics']))
result = dict(provenance='Independent Python CDR1 and original TF oracle; no production Rust/Unity imports',
    source=markers['source'], source_sha256=markers['sha256'], license=markers['license'],
    missing_authentic_evidence=markers['missing_authentic_evidence'], cases=cases)
out = builds/'ros/marker-unity-reference.json'
out.write_text(json.dumps(result, indent=2, allow_nan=False)+'\n')
print(out)

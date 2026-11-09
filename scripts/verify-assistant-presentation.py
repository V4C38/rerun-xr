#!/usr/bin/env python3
"""Run real Unity assistant render checks; never starts an emulator or calls OpenAI."""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--checks', default='narrator,authored,anatomy,go2-path,arkit-path')
    parser.add_argument('--examples-root', type=Path)
    parser.add_argument('--surface-root', type=Path)
    parser.add_argument('--path-assets-root', type=Path)
    args = parser.parse_args()
    selected = args.checks.split(',')
    if set(selected) - {'narrator', 'authored', 'anatomy', 'go2-path', 'arkit-path'}:
        parser.error('Unknown assistant presentation check')
    repository = Path(__file__).resolve().parents[1]
    os.chdir(repository)
    subprocess.run([sys.executable, str(repository/'scripts/prepare-authored-narration.py'), '--verify'],check=True)
    configuration = json.loads((Path.home()/'.config/rerun-xr/workspace.json').read_text())
    development = Path(os.environ['RERUN_XR_DEVELOPMENT_ROOT'])
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    editor = development/'Applications/Unity'/configuration['unity_version']/'Unity.app/Contents/MacOS/Unity'
    output = builds/'assistant-qualification'; output.mkdir(parents=True, exist_ok=True)
    examples = args.examples_root or development/'Builds/standalone/ui-usability-20261024'
    surfaces = args.surface_root or builds/'mri/surfaces'
    trajectories = args.path_assets_root or builds/'semantic-assets'
    spec = importlib.util.spec_from_file_location('assistant_runtime_identity', repository/'scripts/create-review.py')
    media = importlib.util.module_from_spec(spec); spec.loader.exec_module(media)
    initial = media.runtime_identity(repository/'clients/unity')
    report = {'scope': 'actual Unity software renders; explicitly marked fixtures; no emulator, OpenAI or headset claim',
              'runtime_sha256': hashlib.sha256(json.dumps(initial, sort_keys=True).encode()).hexdigest(), 'requested_checks': selected, 'checks': []}
    for name in selected:
        environment = dict(os.environ)
        environment.pop('RERUN_XR_TOKEN', None)
        environment.pop('RERUN_XR_CONNECT_CODE', None)
        method = {'narrator': 'AssistantNarratorVerification', 'authored': 'AuthoredNarrationVerification', 'anatomy': 'AssistantAnatomyVerification',
                  'go2-path': 'AssistantTrajectoryVerification', 'arkit-path': 'AssistantTrajectoryVerification'}[name]
        if name == 'anatomy':
            environment.update(RERUN_XR_TEST_PACKAGE=str(examples/'dicom-mri-full'), RERUN_XR_ANATOMY_ROOT=str(surfaces))
        if name.endswith('-path'):
            kind = name.split('-')[0]
            environment.update(RERUN_XR_TEST_PACKAGE=str(examples/('go2-moving' if kind=='go2' else 'arkit-scenes')),
                RERUN_XR_TRAJECTORY_NAME=kind,
                RERUN_XR_TRAJECTORY_ARTIFACT=str(trajectories/('go2-trajectory.json' if kind=='go2' else 'arkit-camera-trajectory.json')))
        log = output/(name+'.log')
        command = [str(editor), '-batchmode', '-projectPath', str(repository/'clients/unity'), '-buildTarget', 'Android',
                   '-burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.'+method+'.Run', '-logFile', str(log)]
        if name == 'narrator': command.insert(2, '-quit')
        report['result'] = 'running'
        report['current_check'] = name
        (output/'verification.json').write_text(json.dumps(report, indent=2)+'\n')
        font_root=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Fonts'
        font_snapshot={path:path.read_bytes() for path in font_root.glob('*.asset') if b'm_AtlasPopulationMode: 1' in path.read_bytes()}
        try:
            completed = subprocess.run(command, env=environment, timeout=660)
        except subprocess.TimeoutExpired:
            report['result'] = 'failed'
            report['error'] = 'Unity qualification deadline exceeded'
            (output/'verification.json').write_text(json.dumps(report, indent=2)+'\n')
            return 1
        finally:
            restored=[]
            for path,original in font_snapshot.items():
                changed=path.read_bytes()!=original
                if changed:path.write_bytes(original)
                restored.append({'path':str(path.relative_to(repository)),'restored_dynamic_cache':changed,
                                 'source_sha256':hashlib.sha256(original).hexdigest()})
            report['dynamic_font_source_restoration']=restored
        report['checks'].append({'name': name, 'exit_code': completed.returncode, 'log': str(log)})
        report['runtime_unchanged'] = media.runtime_identity(repository/'clients/unity') == initial
        report['result'] = 'passed' if completed.returncode == 0 and report['runtime_unchanged'] else 'failed'
        (output/'verification.json').write_text(json.dumps(report, indent=2)+'\n')
        if report['result'] != 'passed':
            print(log.read_text(errors='replace')[-12000:])
            return completed.returncode or 1
        print('PASS', name, flush=True)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())

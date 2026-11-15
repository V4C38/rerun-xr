#!/usr/bin/env python3
"""Run Python unit discovery once per exact source and Python environment."""
import argparse
import hashlib
import importlib.metadata
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
# These are output locations only. The runner supplies its own disposable values.
OUTPUT_ENV = {'RERUN_XR_BUILDS', 'RERUN_XR_PACKAGE_TEST_ROOT', 'RUNNER_TEMP',
              'TMPDIR', 'TMP', 'TEMP', 'PWD', 'OLDPWD', 'SHLVL', '_'}

def verification_python():
    development = os.environ.get('RERUN_XR_DEVELOPMENT_ROOT')
    preferred = Path(development) / 'Caches/python/rgbd-verification/bin/python' if development else None
    return str(preferred) if preferred and preferred.is_file() else sys.executable

def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()

def file_digest(path):
    result = hashlib.sha256()
    with Path(path).open('rb') as source:
        for block in iter(lambda: source.read(1024 * 1024), b''):
            result.update(block)
    return result.hexdigest()

def fingerprint(root=ROOT, environment=None):
    root = Path(root)
    environment = dict(os.environ if environment is None else environment)
    # Include untracked source as well as tracked files; ignored build outputs are excluded.
    paths = subprocess.check_output(['git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], cwd=root).split(b'\0')
    sources = {}
    for encoded in sorted(set(paths)):
        if not encoded:
            continue
        relative = os.fsdecode(encoded)
        path = root / relative
        sources[relative] = file_digest(path) if path.is_file() else 'missing'
    dependencies = []
    for distribution in importlib.metadata.distributions():
        # Hash actual installed files, not just version strings or a stale RECORD.
        files = []
        for relative in distribution.files or []:
            path = Path(distribution.locate_file(relative))
            if path.is_file() and path.suffix != '.pyc':
                files.append((str(relative), file_digest(path)))
        dependencies.append((distribution.metadata.get('Name', ''), distribution.version, sorted(files)))
    environment['RERUN_ANALYTICS_ENABLED'] = 'false'
    environment.setdefault('RERUN_XR_PRIVATE_OPENAI', '0')
    environment['RERUN_XR_AUDIO_WORKER_SOURCE'] = str(root / 'server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs')
    return digest({'schema': 1, 'sources': sources, 'python': {
        'executable': sys.executable, 'executable_sha256': file_digest(sys.executable),
        'version': sys.version, 'prefix': sys.prefix, 'path': sys.path,
        'dependencies': sorted(dependencies)},
        # Values are hashed into the key and never written to the receipt.
        'environment': {key: value for key, value in environment.items() if key not in OUTPUT_ENV}})

def reusable(receipt, identity):
    return (receipt.get('schema') == 1 and receipt.get('result') == 'passed'
            and receipt.get('input_sha256') == identity
            and type(receipt.get('tests_run')) is int and receipt['tests_run'] > 0
            and type(receipt.get('skipped')) is int)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--receipt', type=Path)
    parser.add_argument('--execute', type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.execute:
        # Running this file directly puts scripts/, rather than the repository,
        # on sys.path. Match `python -m unittest` for source-package imports.
        sys.path.insert(0, str(ROOT))
        suite = unittest.defaultTestLoader.discover(str(ROOT / 'tests'), top_level_dir=str(ROOT / 'tests'))
        result = unittest.TextTestRunner(verbosity=2).run(suite)
        args.execute.write_text(json.dumps({'result': 'passed' if result.wasSuccessful() else 'failed',
            'tests_run': result.testsRun, 'skipped': len(result.skipped),
            'failures': len(result.failures), 'errors': len(result.errors)}))
        return 0 if result.wasSuccessful() else 1
    if not args.receipt:
        parser.error('--receipt is required')
    python = verification_python()
    if os.path.abspath(sys.executable) != os.path.abspath(python):
        return subprocess.call([python, str(Path(__file__).resolve()), *sys.argv[1:]], cwd=ROOT)
    identity = fingerprint()
    try:
        previous = json.loads(args.receipt.read_text())
    except (OSError, ValueError):
        previous = {}
    if reusable(previous, identity):
        print(f"PASS: reusing exact-input Python unit result ({previous['tests_run']} tests, {previous['skipped']} skipped); {args.receipt}", flush=True)
        return 0
    with tempfile.TemporaryDirectory(prefix='rerun-xr-python-unit-', dir=os.environ.get('RUNNER_TEMP')) as scratch:
        temporary = Path(scratch)
        environment = dict(os.environ, RERUN_XR_PACKAGE_TEST_ROOT=str(temporary / 'packages'),
            RERUN_XR_BUILDS=str(temporary / 'builds'), RERUN_ANALYTICS_ENABLED='false',
            RERUN_XR_AUDIO_WORKER_SOURCE=str(ROOT / 'server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs'))
        environment.setdefault('RERUN_XR_PRIVATE_OPENAI', '0')
        for name in ('packages', 'builds'):
            (temporary / name).mkdir()
        result_path = temporary / 'result.json'
        completed = subprocess.run([sys.executable, str(Path(__file__).resolve()), '--execute', str(result_path)], cwd=ROOT, env=environment)
        result = json.loads(result_path.read_text()) if result_path.exists() else {'result': 'failed', 'tests_run': 0, 'skipped': 0}
        unchanged = identity == fingerprint()
        result.update(schema=1, input_sha256=identity, source_inputs_unchanged=unchanged,
                      python=sys.executable, reused=False)
        if not unchanged or completed.returncode:
            result['result'] = 'failed'
        args.receipt.parent.mkdir(parents=True, exist_ok=True)
        staging = args.receipt.with_suffix('.tmp')
        staging.write_text(json.dumps(result, indent=2) + '\n')
        staging.replace(args.receipt)
        return completed.returncode or (0 if unchanged else 1)

if __name__ == '__main__':
    raise SystemExit(main())

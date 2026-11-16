#!/usr/bin/env python3
"""Run Python unit discovery once per exact source and Python environment."""
import argparse
import hashlib
import importlib.metadata
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
# These are output locations only. The runner supplies its own disposable values.
OUTPUT_ENV = {'RERUN_XR_BUILDS', 'RERUN_XR_PACKAGE_TEST_ROOT', 'RUNNER_TEMP',
              'TMPDIR', 'TMP', 'TEMP', 'PWD', 'OLDPWD', 'SHLVL', '_'}
EXECUTION_ENV = {'CODEX_TOOL_CALL_ID', 'CODEX_THREAD_ID', 'CODEX_SESSION_ID'}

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

def fingerprint_data(root=ROOT, environment=None):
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
    environment.setdefault('RERUN_XR_VERIFY_EXISTING_APK', '0')
    environment['RERUN_XR_AUDIO_WORKER_SOURCE'] = str(root / 'server/crates/rerun-xr-server/src/bin/rerun-xr-audio-worker.rs')
    return {'schema': 1, 'sources': sources, 'python': {
        'executable': sys.executable, 'executable_sha256': file_digest(sys.executable),
        'version': sys.version, 'prefix': sys.prefix, 'path': sys.path,
        'dependencies': sorted(dependencies)},
        # Values are hashed into the key and never written to the receipt.
        'environment': {key: value for key, value in environment.items() if key not in OUTPUT_ENV | EXECUTION_ENV}}


def fingerprint(root=ROOT, environment=None):
    return digest(fingerprint_data(root, environment))


def fingerprint_details():
    value = fingerprint_data()
    return dict(input_sha256=digest(value), sources=value['sources'],
                context_sha256=digest({key: item for key, item in value.items() if key != 'sources'}))


def case_ids(suite):
    for case in suite:
        if isinstance(case, unittest.TestSuite):
            yield from case_ids(case)
        else:
            yield case.id()


def result_document(result):
    return dict(result='passed' if result.wasSuccessful() else 'failed', tests_run=result.testsRun,
                skipped=len(result.skipped), failures=len(result.failures), errors=len(result.errors),
                failure_ids=[case.id() for case, _ in result.failures],
                error_ids=[case.id() for case, _ in result.errors])


def validate_repair_coverage(specification, current):
    """Compose retained results explicitly; never turn them into a fresh whole-suite pass."""
    def read(path): return json.loads(Path(path).read_text())
    if (specification.get('schema') != 1 or
            specification.get('snapshot_capture') != 'after_completed_suite_before_repairs' or
            specification.get('source_snapshot_reviewed_unchanged_from_suite') is not True):
        raise ValueError('Repair coverage requires an explicit reviewed pre-repair source snapshot')
    for field in ('original_result', 'original_log', 'source_snapshot'):
        if file_digest(specification[field]) != specification.get(field + '_sha256'):
            raise ValueError('Repair evidence checksum differs: ' + field)
    previous = read(specification['original_result'])
    snapshot = read(specification['source_snapshot'])
    if (previous.get('schema') != 1 or previous.get('result') != 'failed' or
            previous.get('source_inputs_unchanged') is not True or previous.get('tests_run', 0) < 1 or
            snapshot.get('failed_run_input_sha256') != previous.get('input_sha256')):
        raise ValueError('Repair evidence does not bind a stable completed failed suite')
    log = Path(specification['original_log']).read_text(errors='replace')
    failed = set(re.findall(r'^(?:FAIL|ERROR): [^\n]*\(([^()\n]+)\)\s*$', log, re.MULTILINE))
    if (len(failed) != previous.get('failures', 0) + previous.get('errors', 0) or not failed or
            not re.search(r'^Ran ' + str(previous['tests_run']) + r' tests? in ', log, re.MULTILINE)):
        raise ValueError('Completed suite log and failure/count evidence differ')
    before, after = snapshot.get('sources', {}), current['sources']
    if not before:
        raise ValueError('Pre-repair source snapshot is empty')
    changed = {path for path in before.keys() | after.keys() if before.get(path) != after.get(path)}
    allowed = set(specification.get('allow_changed_paths', []))
    if changed != allowed:
        raise ValueError('Changed paths differ from the explicit repair allowlist: ' + ', '.join(sorted(changed ^ allowed)))
    executed, covered, evidence = set(), set(), []
    for repair in specification.get('repairs', []):
        if file_digest(repair['receipt']) != repair.get('receipt_sha256'):
            raise ValueError('Targeted repair receipt checksum differs')
        receipt = read(repair['receipt'])
        paths = set(repair.get('covered_paths', []))
        if (receipt.get('result') != 'passed' or receipt.get('source_inputs_unchanged') is not True or
                not receipt.get('executed_test_ids') or receipt.get('tests_run') != len(receipt['executed_test_ids'])):
            raise ValueError('Targeted repair did not pass on the exact current inputs')
        if receipt.get('input_sha256') != current['input_sha256']:
            # A later unrelated repair need not restart already passing affected tests.
            source_path = repair.get('source_snapshot')
            if not source_path or file_digest(source_path) != repair.get('source_snapshot_sha256'):
                raise ValueError('Targeted repair did not pass on the exact current inputs')
            tested = read(source_path)
            if (tested.get('input_sha256') != receipt.get('input_sha256') or
                    tested.get('context_sha256') != current.get('context_sha256') or
                    any(tested.get('sources', {}).get(path) != after.get(path) for path in paths)):
                raise ValueError('Retained targeted repair inputs changed in its covered paths or environment')
        if not paths <= changed:
            raise ValueError('Targeted repair claims paths outside the changed set')
        covered |= paths; executed.update(receipt['executed_test_ids'])
        evidence.append(dict(receipt=repair['receipt'], receipt_sha256=repair['receipt_sha256'],
                             executed_test_ids=receipt['executed_test_ids'], covered_paths=sorted(paths),
                             source_snapshot=repair.get('source_snapshot'), source_snapshot_sha256=repair.get('source_snapshot_sha256')))
    for repair in specification.get('unity_compile_repairs', []):
        if file_digest(repair['receipt']) != repair.get('receipt_sha256'):
            raise ValueError('Unity repair receipt checksum differs')
        receipt = read(repair['receipt']); hashes = receipt.get('covered_source_hashes', {})
        if (receipt.get('kind') != 'unity_compile_repair' or receipt.get('result') != 'passed' or
                receipt.get('returncode') != 0 or receipt.get('source_inputs_unchanged') is not True or
                not hashes or not set(hashes) <= changed or any(after.get(path) != value for path, value in hashes.items()) or
                file_digest(receipt['log']) != receipt.get('log_sha256') or
                re.search(r'\berror\s+CS\d+\b|\b(?:shader|compute shader)(?: compiler)? error in\b', Path(receipt['log']).read_text(errors='replace'), re.IGNORECASE)):
            raise ValueError('Unity compile repair did not pass on its exact covered sources')
        covered.update(hashes)
        evidence.append(dict(kind='unity_compile_repair', receipt=repair['receipt'],
                             receipt_sha256=repair['receipt_sha256'], covered_paths=sorted(hashes)))
    if not failed <= executed or covered != changed:
        raise ValueError('Targeted repair coverage omits failed tests or changed paths')
    return dict(schema=1, result='passed_with_targeted_repairs',
                current_input_sha256=current['input_sha256'],
                legacy_full_suite_input_sha256=previous['input_sha256'],
                original_tests_run=previous['tests_run'], original_skipped=previous['skipped'],
                original_failed_test_ids=sorted(failed), changed_paths=sorted(changed),
                source_snapshot_capture=specification['snapshot_capture'],
                source_snapshot_reviewed_unchanged_from_suite=True, repairs=evidence,
                scope='Completed full suite plus explicit affected-test repairs; not a new full-suite execution')

def reusable(receipt, identity):
    return (receipt.get('schema') == 1 and receipt.get('result') == 'passed'
            and receipt.get('input_sha256') == identity
            and type(receipt.get('tests_run')) is int and receipt['tests_run'] > 0
            and type(receipt.get('skipped')) is int)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--receipt', type=Path)
    parser.add_argument('--execute', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--execute-targeted', type=Path, help='Run only named affected cases and retain exact-input repair evidence')
    parser.add_argument('--targeted-child', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--tests', nargs='+', help='unittest module/class/case names for --execute-targeted')
    parser.add_argument('--repair-coverage', type=Path, help='Validate explicit full-suite-plus-targeted-repair evidence instead of rerunning discovery')
    args = parser.parse_args()
    if args.execute:
        # Running this file directly puts scripts/, rather than the repository,
        # on sys.path. Match `python -m unittest` for source-package imports.
        sys.path.insert(0, str(ROOT))
        suite = unittest.defaultTestLoader.discover(str(ROOT / 'tests'), top_level_dir=str(ROOT / 'tests'))
        result = unittest.TextTestRunner(verbosity=2).run(suite)
        args.execute.write_text(json.dumps(result_document(result)))
        return 0 if result.wasSuccessful() else 1
    if args.targeted_child:
        sys.path.insert(0, str(ROOT / 'tests')); sys.path.insert(0, str(ROOT))
        suite = unittest.defaultTestLoader.loadTestsFromNames(args.tests)
        selected = list(case_ids(suite))
        result = unittest.TextTestRunner(verbosity=2).run(suite)
        document = result_document(result); document['executed_test_ids'] = selected
        args.targeted_child.write_text(json.dumps(document))
        return 0 if result.wasSuccessful() else 1
    if args.execute_targeted:
        if not args.tests: parser.error('--execute-targeted requires --tests')
        python = verification_python()
        if os.path.abspath(sys.executable) != os.path.abspath(python):
            return subprocess.call([python, str(Path(__file__).resolve()), *sys.argv[1:]], cwd=ROOT)
        before = fingerprint_details()
        with tempfile.TemporaryDirectory(prefix='rerun-xr-targeted-repair-', dir=os.environ.get('RUNNER_TEMP')) as scratch:
            temporary = Path(scratch); result_path = temporary/'result.json'
            environment = dict(os.environ, RERUN_XR_PACKAGE_TEST_ROOT=str(temporary/'packages'), RERUN_XR_BUILDS=str(temporary/'builds'))
            for name in ('packages','builds'): (temporary/name).mkdir()
            subprocess.run([sys.executable, str(Path(__file__).resolve()), '--targeted-child', str(result_path), '--tests', *args.tests], env=environment, cwd=ROOT)
            document = json.loads(result_path.read_text())
        after = fingerprint_details()
        document.update(schema=1, input_sha256=before['input_sha256'],
                        selected_test_names=args.tests, source_inputs_unchanged=before == after)
        if before != after: document['result'] = 'failed'
        args.execute_targeted.parent.mkdir(parents=True, exist_ok=True)
        args.execute_targeted.write_text(json.dumps(document, indent=2)+'\n')
        return 0 if document['result'] == 'passed' else 1
    if not args.receipt:
        parser.error('--receipt is required')
    python = verification_python()
    if os.path.abspath(sys.executable) != os.path.abspath(python):
        return subprocess.call([python, str(Path(__file__).resolve()), *sys.argv[1:]], cwd=ROOT)
    if args.repair_coverage:
        report = validate_repair_coverage(json.loads(args.repair_coverage.read_text()), fingerprint_details())
        target = args.receipt.with_name(args.receipt.stem + '.repaired.json')
        target.write_text(json.dumps(report, indent=2)+'\n')
        print('PASS: retained completed Python suite + explicit targeted repairs; not a fresh full run; ' + str(target), flush=True)
        return 0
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

"""Only passed Python suites with unchanged source and dependencies may be reused."""
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('python_unit_receipt', ROOT / 'scripts/python-unit-receipt.py')
receipt = importlib.util.module_from_spec(spec)
spec.loader.exec_module(receipt)


class ReceiptTests(unittest.TestCase):
    def test_direct_script_discovery_can_import_repository_packages(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            (root / 'assistant').mkdir()
            (root / 'assistant/__init__.py').write_text('VALUE = 42\n')
            (root / 'tests').mkdir()
            (root / 'tests/test_import.py').write_text('import unittest\nfrom assistant import VALUE\nclass ImportTest(unittest.TestCase):\n def test_value(self): self.assertEqual(VALUE, 42)\n')
            result = root / 'result.json'
            program = ('import importlib.util, pathlib, sys; '
                'spec=importlib.util.spec_from_file_location("receipt",sys.argv[1]); '
                'module=importlib.util.module_from_spec(spec); spec.loader.exec_module(module); '
                'module.ROOT=pathlib.Path(sys.argv[2]); '
                'sys.argv=[sys.argv[1],"--execute",sys.argv[3]]; raise SystemExit(module.main())')
            environment = dict(receipt.os.environ)
            environment.pop('PYTHONPATH', None)
            completed = subprocess.run([sys.executable, '-I', '-c', program,
                str(ROOT / 'scripts/python-unit-receipt.py'), str(root), str(result)],
                cwd=root, env=environment, capture_output=True, text=True)
            self.assertEqual(completed.returncode, 0, completed.stdout + completed.stderr)
            self.assertEqual(json.loads(result.read_text())['tests_run'], 1)

    def test_only_success_with_nonempty_test_counts_is_reusable(self):
        value = dict(schema=1, result='passed', input_sha256='expected', tests_run=12, skipped=2)
        self.assertTrue(receipt.reusable(value, 'expected'))
        for changes in ({'result': 'failed'}, {'input_sha256': 'stale'}, {'tests_run': 0}, {'skipped': None}):
            self.assertFalse(receipt.reusable(dict(value, **changes), 'expected'))

    def test_source_dependency_and_environment_changes_invalidate(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            source = root / 'test.py';source.write_text('source-v1')
            dependency = root / 'dependency.py';dependency.write_text('dependency-v1')
            class Distribution:
                metadata = {'Name': 'fixture'}
                version = '1'
                files = ['dependency.py']
                def locate_file(self, relative):return root / relative
            with patch.object(receipt.subprocess, 'check_output', return_value=b'test.py\0'), patch.object(receipt.importlib.metadata, 'distributions', return_value=[Distribution()]):
                before = receipt.fingerprint(root, {'FEATURE': 'on', 'RERUN_XR_BUILDS': '/output/a'})
                self.assertEqual(before, receipt.fingerprint(root, {'FEATURE': 'on', 'RERUN_XR_BUILDS': '/output/b'}))
                self.assertEqual(before, receipt.fingerprint(root, {'FEATURE': 'on', 'RERUN_XR_PRIVATE_OPENAI': '0'}))
                self.assertNotEqual(before, receipt.fingerprint(root, {'FEATURE': 'off'}))
                source.write_text('source-v2')
                self.assertNotEqual(before, receipt.fingerprint(root, {'FEATURE': 'on'}))
                source.write_text('source-v1');dependency.write_text('dependency-v2')
                self.assertNotEqual(before, receipt.fingerprint(root, {'FEATURE': 'on'}))

    def test_preferred_python_is_shared_when_installed(self):
        with tempfile.TemporaryDirectory() as scratch:
            python = Path(scratch) / 'Caches/python/rgbd-verification/bin/python'
            python.parent.mkdir(parents=True);python.write_text('fixture')
            with patch.dict(receipt.os.environ, {'RERUN_XR_DEVELOPMENT_ROOT': scratch}):
                self.assertEqual(receipt.verification_python(), str(python))

    def test_execution_ids_do_not_invalidate_but_configuration_does(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            with patch.object(receipt.subprocess, 'check_output', return_value=b''), patch.object(receipt.importlib.metadata, 'distributions', return_value=[]):
                before = receipt.fingerprint(root, {'FEATURE': 'on', 'CODEX_TOOL_CALL_ID': 'first', 'CODEX_THREAD_ID': 'root'})
                self.assertEqual(before, receipt.fingerprint(root, {'FEATURE': 'on', 'CODEX_TOOL_CALL_ID': 'second', 'CODEX_THREAD_ID': 'child'}))
                self.assertNotEqual(before, receipt.fingerprint(root, {'FEATURE': 'off'}))

    def repair_fixture(self, root):
        def save(name, value):
            path = root/name
            path.write_text(json.dumps(value))
            return str(path)
        case = 'fake_module.Example.test_case'
        original = save('original.json', dict(schema=1, result='failed', source_inputs_unchanged=True,
            tests_run=3, skipped=0, failures=1, errors=0, input_sha256='legacy'))
        snapshot = save('snapshot.json', dict(failed_run_input_sha256='legacy', sources={'source.py': 'old'}))
        log = root/'original.log';log.write_text('FAIL: test_case ('+case+')\nRan 3 tests in 1.0s\nFAILED (failures=1)\n')
        targeted = save('targeted.json', dict(result='passed', source_inputs_unchanged=True,
            input_sha256='current', tests_run=1, executed_test_ids=[case]))
        specification = dict(schema=1, snapshot_capture='after_completed_suite_before_repairs',
            source_snapshot_reviewed_unchanged_from_suite=True, original_result=original,
            original_log=str(log), source_snapshot=snapshot, allow_changed_paths=['source.py'],
            repairs=[dict(receipt=targeted, receipt_sha256=receipt.file_digest(targeted), covered_paths=['source.py'])])
        for field in ('original_result','original_log','source_snapshot'):
            specification[field+'_sha256'] = receipt.file_digest(specification[field])
        return specification, dict(input_sha256='current', sources={'source.py': 'new'})

    def test_composite_preserves_legacy_failure_and_describes_actual_scope(self):
        with tempfile.TemporaryDirectory() as scratch:
            specification, current = self.repair_fixture(Path(scratch))
            result = receipt.validate_repair_coverage(specification, current)
            self.assertEqual(result['result'], 'passed_with_targeted_repairs')
            self.assertEqual(result['legacy_full_suite_input_sha256'], 'legacy')
            self.assertEqual(result['original_tests_run'], 3)
            self.assertFalse(receipt.reusable(result, 'current'))

    def test_composite_rejects_unreviewed_snapshot_changes_and_stale_repairs(self):
        with tempfile.TemporaryDirectory() as scratch:
            specification, current = self.repair_fixture(Path(scratch))
            for alteration in ({'source_snapshot_reviewed_unchanged_from_suite': False}, {'allow_changed_paths': []}):
                with self.assertRaises(ValueError): receipt.validate_repair_coverage(dict(specification, **alteration), current)
            with self.assertRaisesRegex(ValueError, 'exact current inputs'):
                receipt.validate_repair_coverage(specification, dict(current, input_sha256='changed'))
            Path(specification['original_log']).write_text('altered evidence')
            with self.assertRaisesRegex(ValueError, 'checksum'):
                receipt.validate_repair_coverage(specification, current)

    def test_composite_rejects_omitted_failure_and_uncovered_changes(self):
        with tempfile.TemporaryDirectory() as scratch:
            specification, current = self.repair_fixture(Path(scratch))
            target = Path(specification['repairs'][0]['receipt'])
            value = json.loads(target.read_text());value['executed_test_ids'] = ['other.Test.test_case']
            target.write_text(json.dumps(value));specification['repairs'][0]['receipt_sha256'] = receipt.file_digest(target)
            with self.assertRaisesRegex(ValueError, 'omits failed tests'):
                receipt.validate_repair_coverage(specification, current)

    def test_retained_targeted_pass_requires_unchanged_covered_source_and_context(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch); specification, current = self.repair_fixture(root)
            current['input_sha256'] = 'later'; current['context_sha256'] = 'environment'
            snapshot = root/'tested-inputs.json'
            snapshot.write_text(json.dumps(dict(input_sha256='current', context_sha256='environment', sources={'source.py':'new'})))
            row = specification['repairs'][0]
            row.update(source_snapshot=str(snapshot), source_snapshot_sha256=receipt.file_digest(snapshot))
            self.assertEqual(receipt.validate_repair_coverage(specification,current)['result'], 'passed_with_targeted_repairs')
            with self.assertRaisesRegex(ValueError, 'covered paths or environment'):
                receipt.validate_repair_coverage(specification,dict(current,context_sha256='changed'))

    def test_unity_compile_evidence_covers_only_unchanged_compiled_sources(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch); specification, current = self.repair_fixture(root)
            current['sources']['probe.cs'] = 'compiled-source'; specification['allow_changed_paths'].append('probe.cs')
            log = root/'unity.log';log.write_text('Localization prepared\nExiting batchmode successfully now!\n')
            repair = root/'unity.json'
            repair.write_text(json.dumps(dict(kind='unity_compile_repair', result='passed', returncode=0,
                source_inputs_unchanged=True, covered_source_hashes={'probe.cs':'compiled-source'},
                log=str(log), log_sha256=receipt.file_digest(log))))
            specification['unity_compile_repairs'] = [dict(receipt=str(repair),receipt_sha256=receipt.file_digest(repair))]
            self.assertEqual(receipt.validate_repair_coverage(specification,current)['result'],'passed_with_targeted_repairs')
            current['sources']['probe.cs'] = 'changed-after-compile'
            with self.assertRaisesRegex(ValueError, 'exact covered sources'):
                receipt.validate_repair_coverage(specification,current)

if __name__ == '__main__':
    unittest.main()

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

if __name__ == '__main__':
    unittest.main()

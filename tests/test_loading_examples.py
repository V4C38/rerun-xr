"""Pinned retained inputs survive repeated delivery materialization without relabeling facts."""
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('prepare_loading_examples', ROOT / 'scripts/prepare-loading-examples.py')
loading = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(loading)


class RetainedLoadingInputs(unittest.TestCase):
    def environment(self, temporary):
        root = Path(temporary)
        resources = root / 'resources'
        (resources / 'Examples').mkdir(parents=True)
        (resources / 'AssistantKnowledge').mkdir()
        index = resources / 'Examples/index.json'
        index.write_text(json.dumps({'recordings': [{'id': 'example', 'manifest_sha256': 'a' * 64}]}))
        snapshot = resources / 'AssistantKnowledge/example.json'
        snapshot.write_text(json.dumps({'facts': 'retained source evidence'}))
        recipe = dict(input_index_sha256=loading.digest(index), recordings=[dict(
            id='example', input_manifest_sha256='a' * 64, portable_sha256=loading.digest(snapshot))])
        return resources, SimpleNamespace(output=root / 'output'), recipe

    def test_reopening_after_publication_uses_frozen_original_inputs(self):
        with tempfile.TemporaryDirectory() as temporary:
            resources, args, recipe = self.environment(temporary)
            with patch.object(loading, 'RESOURCES', resources):
                original = loading.baseline(args, recipe)
                (resources / 'Examples/index.json').write_text('{"recordings":[]}')
                (resources / 'AssistantKnowledge/example.json').write_text('{"facts":"new binding"}')
                self.assertEqual(loading.baseline(args, recipe), original)
                self.assertEqual(loading.read(args.output / 'inputs/knowledge/example.json'),
                                 {'facts': 'retained source evidence'})

    def test_damaged_frozen_input_is_rejected_instead_of_replaced(self):
        with tempfile.TemporaryDirectory() as temporary:
            resources, args, recipe = self.environment(temporary)
            with patch.object(loading, 'RESOURCES', resources):
                loading.baseline(args, recipe)
                frozen = args.output / 'inputs/knowledge/example.json'
                frozen.write_bytes(b'corrupt')
                with self.assertRaisesRegex(ValueError, 'Pinned input'):
                    loading.baseline(args, recipe)
                self.assertEqual(frozen.read_bytes(), b'corrupt')

    def test_changed_package_manifest_never_admitted_as_original(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            package = root / 'example'
            package.mkdir()
            manifest = package / 'manifest.json'
            manifest.write_bytes(b'new package')
            row = dict(id='example', input_manifest_sha256=hashlib.sha256(b'old package').hexdigest())
            with self.assertRaisesRegex(ValueError, 'Pinned input'):
                loading.source_package(dict(input_packages=str(root)), row)

    def test_native_receipt_accepts_pretty_json_and_binds_executable(self):
        with tempfile.TemporaryDirectory() as temporary:
            tool = Path(temporary) / 'tool'
            tool.write_bytes(b'fixed executable identity')
            args = SimpleNamespace(tool=tool)
            result = SimpleNamespace(stdout=json.dumps({'result': 'passed', 'checked_boundaries': 7}, indent=2))
            with patch.object(loading.subprocess, 'run', return_value=result):
                receipt = loading.run_tool(args, 'verify', Path('input'), Path('output'), 'lossless')
            self.assertEqual(receipt['checked_boundaries'], 7)
            self.assertEqual(receipt['native_tool_sha256'], loading.digest(tool))

    def test_executable_replacement_during_verification_invalidates_receipt(self):
        with tempfile.TemporaryDirectory() as temporary:
            tool = Path(temporary) / 'tool'
            tool.write_bytes(b'original executable')
            def replaced(*args, **kwargs):
                tool.write_bytes(b'replacement executable')
                return SimpleNamespace(stdout='{"result":"passed"}')
            with patch.object(loading.subprocess, 'run', side_effect=replaced):
                with self.assertRaisesRegex(ValueError, 'tool changed'):
                    loading.run_tool(SimpleNamespace(tool=tool), 'verify', Path('input'), Path('output'), 'lossless')


if __name__ == '__main__':
    unittest.main()

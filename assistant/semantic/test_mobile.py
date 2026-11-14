"""Portable derivatives retain exact source identity and original observations."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from . import SemanticError, prepare_semantics
from .mobile import export_recording
from .package import digest
from .test_semantic import fixture


class MobileTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name)
        self.package, self.bundle = self.root / 'package', self.root / 'semantic'
        self.lo, self.hi = fixture(self.package)
        prepare_semantics(self.package, self.bundle)
        self.output = self.root / 'recording.local.json'

    def tearDown(self):
        self.temporary.cleanup()

    def test_original_payload_clocks_and_binding_survive_portable_export(self):
        identity = digest(self.bundle / 'manifest.json')
        result = export_recording(self.bundle, self.package, self.output)
        value = json.loads(self.output.read_bytes())
        self.assertEqual(value['format'], 'rerun-xr-local-recording/1')
        self.assertEqual(value['semantic_revision'], identity)
        self.assertEqual(value['binding']['source_sha256'], 'a' * 64)
        self.assertEqual(value['binding']['replay_manifest_sha256'], digest(self.package / 'manifest.json'))
        self.assertEqual(result['sha256'], digest(self.output))
        stream = next(iter(value['measurements'].values()))
        self.assertEqual([row['time'] for row in stream['rows']],
                         [str(self.lo), str(self.lo), str(self.lo + 10), str(self.hi)])
        self.assertEqual(stream['rows'][1]['row_id'], '0' * 31 + '2')
        self.assertEqual(stream['rows'][-1]['values'], [{'nonfinite': 'nan'}])
        self.assertEqual(len(bytes.fromhex(stream['rows'][-1]['original_payload_hex'])), 12)
        self.assertEqual(digest(self.bundle / 'manifest.json'), identity)

    def test_limited_knowledge_search_has_same_order_as_portable_data(self):
        from .bundle import SemanticStore
        from .mobile import recording_document
        from .preparation_specialists import SpecialistRegistry
        class Knowledge:
            name='fixture_knowledge'
            def prepare(self,context,artifact):
                for reference in ('z-last','a-first'):
                    context.database.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',
                        (reference,'Car','Car track','汽车轨迹','fixture','publisher'))
        bundle=self.root/'ordered-knowledge'
        prepare_semantics(self.package,bundle,specialist_registry=SpecialistRegistry((Knowledge(),),revision='fixture/1'),specialist_inputs={'fixture_knowledge':'fixture'})
        with SemanticStore(bundle,self.package) as store:
            expected=store.search('Car',limit=1)['knowledge']
        portable=recording_document(bundle,self.package)
        self.assertEqual(expected,[portable['knowledge'][0]])
        self.assertEqual(expected[0]['ref'],'a-first')

    def test_repeat_export_reuses_bytes_and_does_not_replace_other_recording(self):
        first = export_recording(self.bundle, self.package, self.output)
        before = self.output.stat().st_mtime_ns
        self.assertEqual(first, export_recording(self.bundle, self.package, self.output))
        self.assertEqual(before, self.output.stat().st_mtime_ns)
        with self.assertRaises(SemanticError) as caught:
            export_recording(self.bundle, self.package, self.output, recording_id='another-recording')
        self.assertEqual(caught.exception.code, 'output_exists')
        self.assertEqual(first['sha256'], digest(self.output))

    def test_size_limit_never_publishes_truncated_or_partial_data(self):
        with patch('assistant.semantic.mobile.MAX_BYTES', 1):
            with self.assertRaises(SemanticError) as caught:
                export_recording(self.bundle, self.package, self.output)
        self.assertEqual(caught.exception.code, 'size_limit')
        self.assertFalse(self.output.exists())
        self.assertEqual(list(self.root.glob('.portable-*')), [])

    def test_changed_package_cannot_be_bound_to_existing_companion(self):
        path = self.package / 'manifest.json'
        path.write_bytes(path.read_bytes() + b'\n')
        with self.assertRaises(SemanticError) as caught:
            export_recording(self.bundle, self.package, self.output)
        self.assertEqual(caught.exception.code, 'source_mismatch')
        self.assertFalse(self.output.exists())

    def test_installed_module_entrypoint_exports_real_verified_data(self):
        result = subprocess.run([sys.executable, '-B', '-m', 'assistant.semantic', 'mobile',
            '--bundle', str(self.bundle), '--package', str(self.package), '--output', str(self.output)],
            cwd=Path(__file__).resolve().parents[2], capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout)['sha256'], digest(self.output))


if __name__ == '__main__':
    unittest.main()

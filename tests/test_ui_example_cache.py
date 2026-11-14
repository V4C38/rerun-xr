"""Isolated UI gates and immutable bundling must keep shared example inputs intact."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
from types import SimpleNamespace
import tempfile
import unittest
from unittest import mock


ROOT = Path(__file__).resolve().parents[1]


def script(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), ROOT/'scripts'/name)
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


class UiExampleCacheTests(unittest.TestCase):
    def test_ui_replay_and_apk_checks_use_configured_isolated_cache(self):
        ui = script('verify-ui.py')
        with mock.patch.dict(os.environ, {'RERUN_XR_BUILDS':'/isolated/builds',
                                          'RERUN_XR_DEVELOPMENT_ROOT':'/shared/development'}):
            self.assertEqual(ui.example_root(), Path('/isolated/builds/standalone/ui-usability-20261024'))

    def test_immutable_bundle_rejects_changed_manifest_before_mutation(self):
        bundler = script('prepare-bundled-examples.py')
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            package = root/'cache/arkit-scenes'
            package.mkdir(parents=True)
            manifest = package/'manifest.json'
            manifest.write_text('{"changed":true}')
            recipe = root/'assistant/semantic/bundled-local-inputs.json'
            recipe.parent.mkdir(parents=True)
            recipe.write_text(json.dumps({'format':'rerun-xr-bundled-local-inputs/1','recordings':[{'example_id':'arkit-scenes',
                'binding':{'replay_manifest_sha256':'0'*64}}]}))
            before = {str(p):p.read_bytes() for p in root.rglob('*') if p.is_file()}
            args = SimpleNamespace(repository=root,output=package.parent,
                                   preserve_package_presentation=True,semantic_mode='auto')
            with mock.patch.object(bundler,'EXAMPLES',({'id':'arkit-scenes'},)), \
                    mock.patch.object(bundler.subprocess,'run') as run, \
                    mock.patch.object(bundler,'attach_arkit_presentation') as attach:
                with self.assertRaisesRegex(ValueError,'differs from pinned recipe'):
                    bundler.bundle(args)
                run.assert_not_called()
                attach.assert_not_called()
            self.assertEqual(before,{str(p):p.read_bytes() for p in root.rglob('*') if p.is_file()})

    def test_immutable_companion_requires_exact_binding_and_revision(self):
        bundler = script('prepare-bundled-examples.py')
        import assistant.semantic
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            package = root/'package';package.mkdir()
            manifest = package/'manifest.json';manifest.write_text('{}')
            binding={'replay_manifest_sha256':hashlib.sha256(manifest.read_bytes()).hexdigest()}
            recipe = root/'assistant/semantic/bundled-local-inputs.json'
            recipe.parent.mkdir(parents=True)
            recipe.write_text(json.dumps({'format':'rerun-xr-bundled-local-inputs/1','recordings':[{'example_id':'go2-moving',
                'binding':binding,'semantic_revision':'a'*64,'semantic_bundle':'semantic/go2'}]}))
            store = mock.MagicMock()
            store.__enter__.return_value=store
            store._binding.return_value=binding
            store.identity='b'*64
            args=SimpleNamespace(repository=root,semantic_mode='auto')
            with mock.patch.dict(os.environ,{'RERUN_XR_BUILDS':str(root)}), \
                    mock.patch.object(assistant.semantic,'SemanticStore',return_value=store):
                with self.assertRaisesRegex(ValueError,'semantic companion differs'):
                    bundler.pinned_companion(args,{'id':'go2-moving'},package)
                store.identity='a'*64
                store.manifest={'semantic_status':'complete','profile':'pinned','source_verified':True}
                result=bundler.pinned_companion(args,{'id':'go2-moving'},package)
                self.assertEqual(result['semantic_manifest_sha256'],'a'*64)
                self.assertTrue(result['semantic_source_verified'])
                store.manifest['source_verified']=False
                with self.assertRaisesRegex(ValueError,'lacks original-source verification'):
                    bundler.pinned_companion(args,{'id':'go2-moving'},package)
                args.semantic_mode='off'
                with self.assertRaisesRegex(ValueError,'requires its verified semantic companion'):
                    bundler.pinned_companion(args,{'id':'go2-moving'},package)


if __name__ == '__main__':
    unittest.main()

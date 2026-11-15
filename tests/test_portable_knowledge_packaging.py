"""The real packaging CLI accepts pinned snapshots without reconstructing SQLite."""
import importlib.util
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch
from assistant.semantic.bundle import prepare_semantics
from assistant.semantic.mobile import export_recording, export_snapshot_derivative
from assistant.semantic.package import canonical, SemanticError
from assistant.semantic.test_semantic import fixture

ROOT=Path(__file__).resolve().parents[1]

class PortableKnowledgePackagingTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
        self.old=self.root/'old';fixture(self.old);self.bundle=self.root/'bundle';prepare_semantics(self.old,self.bundle)
        self.snapshot=self.root/'snapshot.json';self.receipt=export_recording(self.bundle,self.old,self.snapshot)
        shutil.rmtree(self.bundle)
        spec=importlib.util.spec_from_file_location('portable_packaging_cli',ROOT/'scripts/prepare-assistant-knowledge.py')
        self.cli=importlib.util.module_from_spec(spec);spec.loader.exec_module(self.cli);self.cli.ROOT=self.root
        self.output=self.root/'resources';self.recipe=self.root/'recipe.json'

    def run_cli(self,row):
        self.recipe.write_bytes(canonical({'format':'rerun-xr-bundled-local-inputs/1','recordings':[dict(example_id='example',**row)]}))
        with patch.object(sys,'argv',['prepare-assistant-knowledge.py','--recipe',str(self.recipe),'--builds',str(self.root),'--output',str(self.output)]):self.cli.main()

    def test_retained_snapshot_is_byte_identical_and_reuses_existing_output(self):
        row={**self.receipt,'portable_snapshot':{'path':'snapshot.json'},'playback_package':'old'}
        self.run_cli(row);target=self.output/'example.json';before=target.stat().st_mtime_ns
        self.assertEqual(target.read_bytes(),self.snapshot.read_bytes());self.run_cli(row)
        self.assertEqual(target.stat().st_mtime_ns,before)
        (self.output/'Registry.json').unlink();self.snapshot.write_bytes(self.snapshot.read_bytes()+b' ')
        with self.assertRaisesRegex(SemanticError,'pinned SHA256'):self.run_cli(row)
        self.assertFalse((self.output/'Registry.json').exists())

    def test_derivative_uses_shared_validation_and_standard_atomic_export(self):
        new=self.root/'new';fixture(new);manifest=new/'manifest.json';value=json.loads(manifest.read_bytes());value['presentation_revision']=2;manifest.write_bytes(canonical(value))
        receipt=export_snapshot_derivative(self.snapshot,self.old,new,self.root/'derived.json',expected_snapshot_sha256=self.receipt['sha256'])
        row={**receipt,'portable_snapshot_derivative':{'snapshot':'snapshot.json','old_package':'old','artifact':'derived.json','expected_snapshot_sha256':self.receipt['sha256']},'playback_package':'new'}
        self.run_cli(row)
        self.assertEqual((self.output/'example.json').read_bytes(),(self.root/'derived.json').read_bytes())
        registered=json.loads((self.output/'Registry.json').read_bytes())['recordings'][0]
        self.assertEqual(registered['binding'],receipt['binding']);self.assertEqual(registered['semantic_revision'],receipt['semantic_revision'])

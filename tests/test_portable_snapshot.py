"""Portable snapshot recovery retains facts and rejects untrusted rebinding."""
import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from assistant.semantic.bundle import prepare_semantics
from assistant.semantic.mobile import export_recording, export_snapshot_derivative, pinned_recording_document, export_pinned_recording
from assistant.semantic.package import SemanticError, canonical
from assistant.semantic.test_semantic import fixture


class SnapshotDerivativeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.old, self.new = self.root/'old', self.root/'new'
        fixture(self.old)
        fixture(self.new)
        # A manifest-only presentation metadata change keeps source inventories.
        path = self.new/'manifest.json'
        value = json.loads(path.read_bytes()); value['presentation_revision'] = 2
        path.write_bytes(canonical(value))
        self.snapshot = self.root/'snapshot.json'
        prepare_semantics(self.old, self.root/'semantic')
        export_recording(self.root/'semantic', self.old, self.snapshot)
        self.pin = hashlib.sha256(self.snapshot.read_bytes()).hexdigest()

    def derive(self):
        return export_snapshot_derivative(self.snapshot, self.old, self.new, self.root/'derived.json',
                                          expected_snapshot_sha256=self.pin)

    def test_preserves_observations_and_records_honest_derivation(self):
        original = json.loads(self.snapshot.read_bytes()); receipt = self.derive()
        derived = json.loads((self.root/'derived.json').read_bytes())
        for key in ('measurements', 'knowledge', 'aliases', 'search_text'):
            self.assertEqual(original[key], derived[key])
        self.assertNotEqual(original['semantic_revision'], derived['semantic_revision'])
        self.assertEqual(receipt['derivation']['snapshot_sha256'], self.pin)
        self.assertEqual(derived['catalog']['binding'], derived['binding'])
        self.assertEqual(derived['provenance']['retained_snapshot_provenance'], original['provenance'])
        self.assertIn('no SQLite reconstruction', derived['provenance']['method'])
        self.assertEqual(receipt, self.derive())

    def test_tampered_facts_rejected_by_independent_snapshot_pin(self):
        value = json.loads(self.snapshot.read_bytes()); value['knowledge'].append({'text':'invented'})
        self.snapshot.write_bytes(canonical(value))
        with self.assertRaisesRegex(SemanticError, 'pinned SHA256'):
            self.derive()

    def test_changed_source_rejected(self):
        path = self.new/'manifest.json'; value = json.loads(path.read_bytes())
        value['source_sha256'] = 'b'*64; path.write_bytes(canonical(value))
        with self.assertRaisesRegex(SemanticError, 'changes source'):
            self.derive()

    def test_stale_old_binding_rejected_even_with_pinned_bytes(self):
        value = json.loads(self.snapshot.read_bytes()); value['catalog']['binding']['replay_manifest_sha256'] = 'c'*64
        self.snapshot.write_bytes(canonical(value)); self.pin = hashlib.sha256(self.snapshot.read_bytes()).hexdigest()
        with self.assertRaisesRegex(SemanticError, 'catalog differs'):
            self.derive()

    def test_source_properties_named_like_metadata_are_untouched(self):
        value = json.loads(self.snapshot.read_bytes())
        value['knowledge'].append({'binding': {'publisher': 'original'}, 'semantic_revision': 'source revision'})
        self.snapshot.write_bytes(canonical(value)); self.pin = hashlib.sha256(self.snapshot.read_bytes()).hexdigest()
        self.derive()
        derived = json.loads((self.root/'derived.json').read_bytes())
        self.assertEqual(derived['knowledge'], value['knowledge'])

    def test_shared_loader_admits_unchanged_pinned_snapshot_and_rejects_stale_package(self):
        value = json.loads(self.snapshot.read_bytes())
        row = {'portable_snapshot': {'path': 'snapshot.json'}, 'sha256': self.pin,
               'bytes': self.snapshot.stat().st_size, 'semantic_revision': value['semantic_revision']}
        self.assertEqual(pinned_recording_document(row, self.root, self.old), value)
        exported = self.root/'exported.json'
        receipt = export_pinned_recording(row, self.root, self.old, exported)
        self.assertEqual(exported.read_bytes(), self.snapshot.read_bytes())
        self.assertEqual(receipt['sha256'], self.pin)
        with self.assertRaisesRegex(SemanticError, 'stale replay binding'):
            pinned_recording_document(row, self.root, self.new)

    def test_shared_loader_derivative_verifies_final_receipt(self):
        receipt = self.derive()
        row = {**receipt, 'portable_snapshot_derivative': {
            'snapshot': 'snapshot.json', 'old_package': 'old', 'artifact': 'derived.json',
            'expected_snapshot_sha256': self.pin}}
        value = pinned_recording_document(row, self.root, self.new)
        self.assertEqual(value['semantic_revision'], receipt['semantic_revision'])
        row['sha256'] = 'f'*64
        with self.assertRaisesRegex(SemanticError, 'pinned SHA256'):
            pinned_recording_document(row, self.root, self.new)

    def remove_plot_query(self, package):
        path = package/'manifest.json'; manifest = json.loads(path.read_bytes())
        manifest['files'] = [row for row in manifest['files'] if row['path'] != 'queries/plots.json']
        path.write_bytes(canonical(manifest))

    def refresh_snapshot(self):
        # Query inventory changes require an honestly re-exported source snapshot.
        import shutil
        shutil.rmtree(self.root/'semantic')
        prepare_semantics(self.old, self.root/'semantic')
        export_recording(self.root/'semantic', self.old, self.snapshot, replace=True)
        self.pin = hashlib.sha256(self.snapshot.read_bytes()).hexdigest()

    def test_packages_without_declared_query_inventory_are_admissible(self):
        self.remove_plot_query(self.old); self.remove_plot_query(self.new)
        self.refresh_snapshot()
        self.derive()

    def test_asymmetric_declared_query_inventory_rejected(self):
        self.remove_plot_query(self.new)
        with self.assertRaisesRegex(SemanticError, 'semantic inventory'):
            self.derive()

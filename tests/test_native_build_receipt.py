"""Exact native build receipts reject stale sources and substituted executables."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

SPEC=importlib.util.spec_from_file_location('qualified_native_build',Path(__file__).resolve().parents[1]/'scripts/qualified-native-build.py')
identity=importlib.util.module_from_spec(SPEC);SPEC.loader.exec_module(identity)


class NativeBuildReceiptTests(unittest.TestCase):
    def setUp(self):
        scratch=tempfile.TemporaryDirectory();self.addCleanup(scratch.cleanup)
        self.root=Path(scratch.name)
        (self.root/'server/src').mkdir(parents=True)
        (self.root/'server/src/lib.rs').write_text('fn original() {}')
        (self.root/'server/Cargo.lock').write_text('original locked dependencies')
        (self.root/'rust-toolchain.toml').write_text('[toolchain]\nchannel="1.96.0"\n')
        self.binary=self.root/'host';self.binary.write_bytes(b'compiled host')
        self.inputs=identity.source_inputs(self.root)
        self.receipt=self.root/'BUILD.json'
        self.receipt.write_text(json.dumps(identity.receipt_fields(self.root,self.binary,self.inputs,['cargo','build','--locked'])))

    def test_packaged_build_and_different_install_path_accept_identical_binary(self):
        installed=self.root/'installed';installed.write_bytes(self.binary.read_bytes())
        value=identity.validate(self.root,installed,self.receipt)
        self.assertEqual(value['native_build_scope'],'successful compilation; test evidence is separate')

    def test_source_or_cargo_lock_change_cannot_use_old_build(self):
        (self.root/'server/Cargo.lock').write_text('changed dependency source')
        with self.assertRaisesRegex(AssertionError,'Native source differs'):
            identity.validate(self.root,self.binary,self.receipt)
        with self.assertRaisesRegex(AssertionError,'changed while Cargo'):
            identity.receipt_fields(self.root,self.binary,self.inputs,['cargo','build'])

    def test_changed_executable_cannot_inherit_receipt(self):
        self.binary.write_bytes(b'unqualified host')
        with self.assertRaisesRegex(AssertionError,'executable differs'):
            identity.validate(self.root,self.binary,self.receipt)

    def test_generated_outputs_and_documentation_do_not_change_compilation_identity(self):
        before=identity.source_inputs(self.root)
        (self.root/'server/target').mkdir();(self.root/'server/target/binary').write_bytes(b'cache')
        (self.root/'server/README.md').write_text('documentation-only edit')
        self.assertEqual(identity.source_inputs(self.root),before)


if __name__=='__main__':unittest.main()

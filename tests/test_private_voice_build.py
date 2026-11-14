"""Private APK verification checks artifact bytes without recording credentials."""
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import zipfile

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('private_key_verifier',ROOT/'scripts/verify-private-review-key.py')
verifier=importlib.util.module_from_spec(spec);spec.loader.exec_module(verifier)

class PrivateVoiceBuildTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix='rerunxr-private-build-');self.addCleanup(self.temp.cleanup)
        self.folder=Path(self.temp.name);self.repo=self.folder/'repo';self.repo.mkdir()
        subprocess.run(['git','init','-q',str(self.repo)],check=True,capture_output=True)
        self.key=b'fake-private-voice-fixture-credential-0123456789';self.key_file=self.folder/'key';self.key_file.write_bytes(self.key)
        self.apk=self.folder/'app.apk';self.log=self.folder/'build.log';self.log.write_text('RERUN_XR_PRIVATE_ASSISTANT_PACKED Assets/Resources/RerunXRPrivate/OpenAI.json\n')
    def package(self,key=None,entry='assets/bin/Data/resources.assets'):
        payload=json.dumps(dict(format='rerun-xr-private-openai/1',api_key=(key or self.key).decode(),model='gpt-6.1-sol'),separators=(',',':')).encode()
        with zipfile.ZipFile(self.apk,'w') as archive:archive.writestr(entry,b'\0'*65520+payload)
    def verify(self):return verifier.verify(self.repo,self.key_file,self.apk,self.log)
    def test_exact_payload_crossing_read_boundary_is_qualified_without_secret_receipt(self):
        self.package();result=self.verify()
        self.assertEqual(result['result'],'passed');self.assertTrue(result['runtime_resource_path_verified'])
        self.assertEqual(result['apk_sha256'],hashlib.sha256(self.apk.read_bytes()).hexdigest())
        encoded=json.dumps(result);self.assertNotIn(self.key.decode(),encoded);self.assertNotIn(hashlib.sha256(self.key).hexdigest(),encoded)
    def test_wrong_or_managed_only_credential_is_rejected(self):
        self.package(b'wrong-key-which-is-long-enough-0123456789');self.assertEqual(self.verify()['result'],'failed')
        self.package(entry='assets/bin/Data/Managed/Metadata/global-metadata.dat');self.assertEqual(self.verify()['result'],'failed')
    def test_packaged_resource_path_and_source_cleanup_are_required(self):
        self.package();self.log.write_text('Build succeeded, no private resource proof');self.assertEqual(self.verify()['result'],'failed')
        self.log.write_text('RERUN_XR_PRIVATE_ASSISTANT_PACKED Assets/Resources/RerunXRPrivate/OpenAI.json')
        private=self.repo/'clients/unity/Assets/Resources/RerunXRPrivate/OpenAI.json';private.parent.mkdir(parents=True);private.write_bytes(self.key)
        result=self.verify();self.assertFalse(result['transient_source_removed']);self.assertEqual(result['result'],'failed')
    def test_key_file_override_is_actual_verification_input(self):
        self.package();other=self.folder/'other-key';other.write_bytes(b'another-private-voice-credential-0123456789')
        self.assertEqual(verifier.verify(self.repo,other,self.apk,self.log)['result'],'failed')
        self.key_file.write_bytes(b'');
        with self.assertRaisesRegex(RuntimeError,'unavailable'):self.verify()
    def test_index_scan_uses_the_trimmed_packaged_credential(self):
        self.package();tracked=self.repo/'tracked.txt';tracked.write_bytes(self.key)
        subprocess.run(['git','add','tracked.txt'],cwd=self.repo,check=True,capture_output=True)
        tracked.write_text('working copy no longer contains it');self.key_file.write_bytes(b'  '+self.key+b'\n')
        result=self.verify();self.assertFalse(result['git_index_clean']);self.assertTrue(result['working_source_clean']);self.assertEqual(result['result'],'failed')

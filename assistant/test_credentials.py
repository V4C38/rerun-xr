import os
from pathlib import Path
import stat
import tempfile
import unittest

from assistant.credentials import load_api_key
from assistant.errors import BrokerError


class CredentialTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.path = Path(self.temporary.name) / 'credential'
        self.path.write_text('fixture-file-key\n')
        self.path.chmod(0o600)

    def test_private_file_and_environment_precedence(self):
        self.assertEqual(load_api_key({}, default_path=self.path), 'fixture-file-key')
        self.assertEqual(load_api_key({'OPENAI_API_KEY': 'fixture-env-key'}, default_path=self.path), 'fixture-env-key')
        self.assertEqual(load_api_key({'OPENAI_API_KEY': ''}, default_path=self.path), '')

    def test_file_override_empty_optout_and_missing_fixture(self):
        self.assertEqual(load_api_key({'RERUN_XR_ASSISTANT_API_KEY_FILE': str(self.path)}), 'fixture-file-key')
        self.assertEqual(load_api_key({'RERUN_XR_ASSISTANT_API_KEY_FILE': ''}, default_path=self.path), '')
        self.assertEqual(load_api_key({}, default_path=self.path.with_name('missing')), '')
        self.assertEqual(load_api_key({'RERUN_XR_ASSISTANT_API_KEY_FILE': str(self.path.with_name('missing'))}), '')

    @unittest.skipUnless(os.name == 'posix', 'POSIX credential ownership/mode policy')
    def test_rejects_shared_file_and_symbolic_link(self):
        self.path.chmod(0o644)
        with self.assertRaises(BrokerError) as found:
            load_api_key({}, default_path=self.path)
        self.assertEqual(found.exception.code, 'api_key_file_not_private')
        self.path.chmod(0o600)
        link = self.path.with_name('link')
        link.symlink_to(self.path)
        with self.assertRaises(BrokerError) as found:
            load_api_key({}, default_path=link)
        self.assertEqual(found.exception.code, 'api_key_file_unreadable')

    def test_invalid_content_never_formats_secret(self):
        for raw in (b'fixture-secret\ninternal-line', b'\xff', b'x' * 4097):
            with self.subTest(size=len(raw)):
                self.path.write_bytes(raw)
                with self.assertRaises(BrokerError) as found:
                    load_api_key({}, default_path=self.path)
                self.assertNotIn('fixture-secret', str(found.exception))
        with self.assertRaises(BrokerError):
            load_api_key({'OPENAI_API_KEY': 'fixture-secret\ninternal-line'})

    def test_explicit_empty_key_never_inspects_insecure_default(self):
        self.path.chmod(0o644)
        self.assertEqual(load_api_key({'OPENAI_API_KEY': ''}, default_path=self.path), '')


if __name__ == '__main__':
    unittest.main()

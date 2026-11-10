"""The shipped authored voice pack verifies without importing inference packages."""
import copy
import importlib.util
import json
from pathlib import Path
import shutil
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('authored', ROOT / 'scripts/prepare-authored-narration.py')
authored = importlib.util.module_from_spec(spec)
spec.loader.exec_module(authored)


class AuthoredNarrationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.catalogue = json.loads((authored.ASSETS / 'Catalogue.json').read_text())
        cls.manifest = json.loads((authored.ASSETS / 'Manifest.json').read_text())

    def test_complete_real_pcm_inventory(self):
        result = authored.verify(self.catalogue, self.manifest)
        self.assertEqual(result['result'], 'passed')
        self.assertEqual(result['lines'], 72)
        english={r['id'] for r in self.catalogue['lines'] if r['language']=='en'}
        chinese={r['id'][:-3] for r in self.catalogue['lines'] if r['language']=='zh'}
        self.assertEqual(english,chinese)
        self.assertLess(result['wav_bytes'], 16 * 1024 * 1024)
        for example in ['go2-moving', 'arkit-scenes', 'urdf', 'dicom-mri', 'local']:
            for kind in ['title', 'transition']:
                self.assertIn('example.' + example + '.' + kind, {r['id'] for r in self.catalogue['lines']})

    def test_selected_cedar_profile_matches_live_and_authored_settings(self):
        profile=json.loads(authored.VOICE_PROFILE.read_text())
        self.assertEqual(profile['voice'],'cedar')
        self.assertEqual(profile['speed'],1.0)
        self.assertEqual(self.manifest['voice_identity'],profile)
        self.assertEqual(self.manifest['voice_profile_sha256'],authored.sha(authored.VOICE_PROFILE.read_bytes()))
        for key in ('model','voice','speed','instructions'):
            self.assertEqual(self.manifest['generator'][key],profile[key])

    def test_synthesis_words_and_policy_cannot_be_changed_by_hash_alone(self):
        modified = copy.deepcopy(self.manifest)
        modified['clips'][0]['synthesis_text'] = 'Different words.'
        modified['clips'][0]['synthesis_text_sha256'] = authored.sha(b'Different words.')
        with self.assertRaisesRegex(ValueError, 'Actual API input'):
            authored.verify(self.catalogue, modified)
        modified = copy.deepcopy(self.manifest)
        modified['synthesis_normalization_policy'] = 'unverified'
        with self.assertRaisesRegex(ValueError, 'speech policy'):
            authored.verify(self.catalogue, modified)

    def test_missing_line_and_wrong_copy_are_rejected(self):
        incomplete = copy.deepcopy(self.manifest)
        incomplete['clips'].pop()
        with self.assertRaisesRegex(ValueError, 'narration'):
            authored.verify(self.catalogue, incomplete)
        wrong = copy.deepcopy(self.manifest)
        wrong['clips'][0]['text_sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'Text binding'):
            authored.verify(self.catalogue, wrong)

    def test_modified_voice_and_profile_are_rejected(self):
        for key in ['voice_profile_sha256']:
            modified = copy.deepcopy(self.manifest)
            modified[key] = '0' * 64
            with self.assertRaises(ValueError):
                authored.verify(self.catalogue, modified)
        modified = copy.deepcopy(self.manifest)
        modified['voice_identity']['voice'] = 'Different voice'
        with self.assertRaisesRegex(ValueError, 'Voice profile'):
            authored.verify(self.catalogue, modified)
        modified = copy.deepcopy(self.manifest)
        modified['generator']['instructions'] = 'Different delivery'
        with self.assertRaisesRegex(ValueError, 'Generator differs'):
            authored.verify(self.catalogue, modified)

    def test_modified_pcm_is_rejected(self):
        original = authored.ASSETS
        with tempfile.TemporaryDirectory(prefix='rerunxr-authored-integrity-') as folder:
            authored.ASSETS = Path(folder) / 'Narration'
            shutil.copytree(original, authored.ASSETS)
            try:
                path = authored.ASSETS / 'Clips' / (self.manifest['clips'][0]['id'] + '.wav')
                audio = bytearray(path.read_bytes())
                audio[-150] ^= 1
                path.write_bytes(audio)
                with self.assertRaisesRegex(ValueError, 'PCM differs'):
                    authored.verify(self.catalogue, self.manifest)
            finally:
                authored.ASSETS = original


if __name__ == '__main__':
    unittest.main()

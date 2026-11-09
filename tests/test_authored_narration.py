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
        self.assertEqual(result['lines'], 33)
        self.assertLess(result['wav_bytes'], 3 * 1024 * 1024)
        for example in ['go2-moving', 'arkit-scenes', 'urdf', 'dicom-mri', 'local']:
            for kind in ['title', 'transition']:
                self.assertIn('example.' + example + '.' + kind, {r['id'] for r in self.catalogue['lines']})

    def test_male_profile_matches_dynamic_and_bundled_voice(self):
        pack_path = ROOT / 'assistant/speech/manifest.en-zh-v4-onyx-g2p.json'
        pack = json.loads(pack_path.read_text())
        expected = authored.sha(pack_path.read_bytes())
        runtime = json.loads((ROOT / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/SpeechPack.json').read_text())
        self.assertEqual(runtime['manifest_sha256'], expected)
        self.assertEqual(self.manifest['voice_pack_sha256'], expected)
        self.assertEqual((pack['tts']['en_voice'], pack['tts']['en_speaker']), ('am_onyx', 17))
        self.assertEqual((pack['tts']['zh_voice'], pack['tts']['zh_speaker']), ('zm_yunxi', 50))
        self.assertEqual(self.manifest['speaker'], pack['tts']['en_speaker'])
        self.assertEqual(self.manifest['speed'], pack['tts']['speed'])

    def test_shared_terminal_normalization_vectors(self):
        fixture = json.loads(authored.NORMALIZATION_VECTORS.read_text())
        self.assertEqual(fixture['policy'], authored.NORMALIZATION_POLICY)
        for row in fixture['vectors']:
            with self.subTest(row=row):
                self.assertEqual(authored.normalize_terminal(row['input'], row['language']), row['expected'])

    def test_csharp_production_normalization_vectors(self):
        from csharp_harness import execute
        fixture = json.loads(authored.NORMALIZATION_VECTORS.read_text())
        source = (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Runtime/SpeechSynthesisText.cs').read_text()
        statements = []
        for index, row in enumerate(fixture['vectors']):
            literal = lambda text: json.dumps(text, ensure_ascii=True)
            statements.append('if(RerunXR.Presentation.SpeechSynthesisText.Terminal(' + literal(row['input']) + ',' + literal(row['language']) + ')!=' + literal(row['expected']) + ')throw new System.Exception("normalization vector ' + str(index) + '");')
        execute(source + '\nclass Program {static void Main(){' + ''.join(statements) + 'System.Console.WriteLine("PASS21 C# synthesis normalization vectors");}}')

    def test_synthesis_words_and_policy_cannot_be_changed_by_hash_alone(self):
        modified = copy.deepcopy(self.manifest)
        modified['clips'][0]['synthesis_text'] = 'Different words.'
        modified['clips'][0]['synthesis_text_sha256'] = authored.sha(b'Different words.')
        with self.assertRaisesRegex(ValueError, 'normalization provenance'):
            authored.verify(self.catalogue, modified)
        modified = copy.deepcopy(self.manifest)
        modified['synthesis_normalization_policy'] = 'unverified'
        with self.assertRaisesRegex(ValueError, 'normalization policy'):
            authored.verify(self.catalogue, modified)

    def test_missing_line_and_wrong_copy_are_rejected(self):
        incomplete = copy.deepcopy(self.manifest)
        incomplete['clips'].pop()
        with self.assertRaisesRegex(ValueError, 'coverage'):
            authored.verify(self.catalogue, incomplete)
        wrong = copy.deepcopy(self.manifest)
        wrong['clips'][0]['text_sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'text identity'):
            authored.verify(self.catalogue, wrong)

    def test_modified_voice_and_pronunciations_are_rejected(self):
        for key in ['voice_pack_sha256', 'pronunciations_sha256']:
            modified = copy.deepcopy(self.manifest)
            modified[key] = '0' * 64
            with self.assertRaises(ValueError):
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
                with self.assertRaisesRegex(ValueError, 'audio identity'):
                    authored.verify(self.catalogue, self.manifest)
            finally:
                authored.ASSETS = original


if __name__ == '__main__':
    unittest.main()

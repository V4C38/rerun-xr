"""The shipped authored voice pack verifies without importing inference packages."""
import copy
import importlib.util
import io
import json
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('authored', ROOT / 'scripts/prepare-authored-narration.py')
authored = importlib.util.module_from_spec(spec)
spec.loader.exec_module(authored)
package_spec = importlib.util.spec_from_file_location('speech_package', ROOT / 'scripts/verify-speech-package.py')
speech_package = importlib.util.module_from_spec(package_spec)
package_spec.loader.exec_module(speech_package)


class AuthoredNarrationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.catalogue = json.loads((authored.ASSETS / 'Catalogue.json').read_text())
        cls.manifest = json.loads((authored.ASSETS / 'Manifest.json').read_text())

    def test_complete_real_pcm_inventory(self):
        result = authored.verify(self.catalogue, self.manifest)
        self.assertEqual(result['result'], 'passed')
        self.assertEqual(result['lines'], len(self.catalogue['lines']))
        self.assertGreaterEqual(result['lines'], 24)
        english={r['id'] for r in self.catalogue['lines'] if r['language']=='en'}
        chinese={r['id'][:-3] for r in self.catalogue['lines'] if r['language']=='zh'}
        self.assertEqual(english,chinese)
        self.assertLess(result['wav_bytes'], 16 * 1024 * 1024)
        for example in ['go2-moving', 'ur5-hanoi', 'nuscenes', 'hocap', 'openneuro-mri', 'mast3r-slam', 'local']:
            for kind in ['title', 'transition']:
                self.assertIn('example.' + example + '.' + kind, {r['id'] for r in self.catalogue['lines']})

    def test_selected_alloy_audition_matches_live_and_authored_settings(self):
        profile=json.loads(authored.VOICE_PROFILE.read_text())
        expected={
            'model':'gpt-4o-mini-tts',
            'voice':'alloy',
            'instructions':'Read the text naturally in English. Rerun XR is pronounced ree-run ex ar; Go2 is pronounced go two.',
            'speed':1.0,
        }
        self.assertEqual({key:profile[key] for key in expected},expected)
        self.assertEqual(profile['speed'],1.0)
        self.assertEqual(self.manifest['voice_identity'],profile)
        self.assertEqual(self.manifest['voice_profile_sha256'],authored.sha(authored.VOICE_PROFILE.read_bytes()))
        for key in ('model','voice','speed','instructions'):
            self.assertEqual(self.manifest['generator'][key],profile[key])

    def test_versioned_speaker_retains_approved_reference_and_truthful_generation(self):
        profile=json.loads(authored.VOICE_PROFILE.read_text())
        self.assertEqual(profile['id'],'openai-alloy-round2-v2')
        self.assertEqual(profile['reference']['sha256'],'088650e53a1769ba2f8c20d2748c622b0b14a510241ba5728eb13e33bec9416f')
        self.assertFalse(self.manifest['generation']['reference_audio_conditioning'])
        for clip in self.manifest['clips']:
            generation=clip['generation']
            self.assertEqual(generation['provider'],'OpenAI')
            self.assertFalse(generation['reference_audio_conditioning'])
            self.assertTrue(generation['created_at'])
            settings={key:profile[key] for key in ('model','voice','speed','instructions')}
            settings['response_format']='wav'
            request=dict(settings,input=clip['synthesis_text'])
            self.assertEqual(generation['request_sha256'],authored.sha(json.dumps(request).encode()))

    def test_tutorial_explains_both_hands_and_enables_map(self):
        lines={row['id']:row['text'] for row in self.catalogue['lines']}
        self.assertIn('both hands',lines['guidance.scale'])
        self.assertIn('apart or together',lines['guidance.scale'])
        self.assertEqual(lines['guidance.accumulated-map'],'Try enabling the accumulated LiDAR map.')

    def test_short_go2_intro_and_wrist_instruction_match_authored_captions(self):
        lines={row['id']:row['text'] for row in self.catalogue['lines']}
        self.assertEqual(lines['example.go2-moving.transition'],'The robot explores an office in Hong Kong, recording its movement and surroundings.')
        self.assertEqual(lines['example.go2-moving.transition.zh'],'机器人正在探索香港的一间办公室，记录自身运动和周围环境。')
        self.assertEqual(lines['guidance.wrist'],'Open the main menu by clicking the button on your wrist.')
        self.assertEqual(lines['guidance.wrist.zh'],'点击手腕上的按钮，打开主菜单。')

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


class CompiledVoiceProfileTests(unittest.TestCase):
    @staticmethod
    def archive(profile, prefix=48):
        payload=bytearray(prefix)+profile+bytearray(64)
        struct.pack_into('>I',payload,8,22)
        struct.pack_into('>I',payload,20,8)
        struct.pack_into('>Q',payload,24,len(payload))
        struct.pack_into('>Q',payload,32,48)
        buffer=io.BytesIO()
        with zipfile.ZipFile(buffer,'w') as archive:
            archive.writestr('assets/bin/Data/resources.assets',payload)
        buffer.seek(0)
        return zipfile.ZipFile(buffer)

    def test_package_reports_exact_selected_profile_across_read_boundary(self):
        selected=authored.VOICE_PROFILE.read_bytes()
        profile=json.loads(selected)
        with self.archive(selected,48+1024*1024-len(selected)//2) as archive:
            receipt=speech_package.compiled_voice_profile(archive)
        for key in ('model','voice','instructions','speed'):
            self.assertEqual(receipt[key],profile[key])
        self.assertEqual(receipt['voice_profile_sha256'],authored.sha(selected))
        self.assertEqual(receipt['profile_entries'],['assets/bin/Data/resources.assets'])

    def test_package_rejects_unselected_voice(self):
        profile=json.loads(authored.VOICE_PROFILE.read_bytes())
        profile['voice']='unselected'
        with self.archive(json.dumps(profile).encode()) as archive:
            with self.assertRaisesRegex(ValueError,'Selected OpenAI voice profile is missing'):
                speech_package.compiled_voice_profile(archive)


if __name__ == '__main__':
    unittest.main()

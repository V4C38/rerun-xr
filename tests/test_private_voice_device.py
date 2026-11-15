"""Human speech qualification must never accept a silence/generated-utterance smoke."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('private_voice_device', ROOT/'scripts/verify-private-voice-device.py')
device = importlib.util.module_from_spec(spec)
spec.loader.exec_module(device)


class PrivateVoiceDeviceTests(unittest.TestCase):
    def test_sample_only_default_cannot_qualify_spoken_capture(self):
        result = dict(result='passed', playback_completed=True, microphone_samples=12000)
        self.assertTrue(device.qualify_runtime(result))
        with self.assertRaisesRegex(RuntimeError, 'canonical WAV/transcription'):
            device.qualify_runtime(result, True)

    def test_every_spoken_proof_is_required(self):
        result = dict(result='passed', playback_completed=True, microphone_samples=32000,
                      spoken_capture_requested=True, microphone_recording_event=True,
                      canonical_capture_path_admitted=True, capture_configuration_generation_owned=True,
                      captured_wav_validated=True, api_chain=dict(captured_wav_transcribed=True))
        self.assertTrue(device.qualify_runtime(result, True))
        for key in ('spoken_capture_requested', 'microphone_recording_event',
                    'canonical_capture_path_admitted', 'capture_configuration_generation_owned',
                    'captured_wav_validated', 'api_chain'):
            incomplete = dict(result)
            incomplete.pop(key)
            with self.subTest(key=key), self.assertRaises(RuntimeError):
                device.qualify_runtime(incomplete, True)

    def test_failed_or_incomplete_playback_cannot_pass(self):
        for result in (dict(result='failed', stage='awaiting_spoken_capture', reason='spoken_recording_required'),
                       dict(result='passed', microphone_samples=16000),
                       dict(result='passed', playback_completed=True, microphone_samples=0)):
            with self.subTest(result=result), self.assertRaises(RuntimeError):
                device.qualify_runtime(result)


class NormalVoiceFlowTests(unittest.TestCase):
    @staticmethod
    def complete():
        return dict(result='passed', normal_flow_requested=True, normal_ui_observation=True,
                    sphere_activated=True, listening_observed=True, capture_admitted=True,
                    transcript_received=True, thinking_observed=True, status_caption_observed=True,
                    user_caption_observed=True, agent_response_started=True, agent_caption_observed=True,
                    agent_response_completed=True, same_turn_evidence=True, caption_line_limit=2)

    def test_normal_route_requires_every_same_turn_proof(self):
        result=self.complete()
        self.assertTrue(device.qualify_runtime(result, normal_flow=True))
        for key in result:
            if key=='result':continue
            incomplete=dict(result);incomplete.pop(key)
            with self.subTest(key=key),self.assertRaisesRegex(RuntimeError,'same-turn'):
                device.qualify_runtime(incomplete,normal_flow=True)

    def test_transport_success_cannot_qualify_normal_ui(self):
        transport=dict(result='passed', playback_completed=True, microphone_samples=32000,
                       spoken_capture_requested=True, microphone_recording_event=True,
                       canonical_capture_path_admitted=True, capture_configuration_generation_owned=True,
                       captured_wav_validated=True, api_chain=dict(captured_wav_transcribed=True))
        self.assertTrue(device.qualify_runtime(transport,spoken_capture=True))
        with self.assertRaisesRegex(RuntimeError,'same-turn'):
            device.qualify_runtime(transport,normal_flow=True)

    def test_caption_limit_and_failed_response_are_rejected(self):
        for update in (dict(caption_line_limit=3),dict(agent_response_completed=False),
                       dict(same_turn_evidence=False),dict(user_caption_observed=False)):
            result=self.complete();result.update(update)
            with self.subTest(update=update),self.assertRaises(RuntimeError):
                device.qualify_runtime(result,normal_flow=True)

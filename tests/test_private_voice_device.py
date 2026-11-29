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
                    transcript_received=True, thinking_observed=True, model_response_received=True, status_caption_observed=True,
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

    def test_thinking_followed_by_fallback_audio_does_not_qualify_model_answer(self):
        result=self.complete();result['model_response_received']=False
        with self.assertRaisesRegex(RuntimeError,'same-turn'):
            device.qualify_runtime(result,normal_flow=True)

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

class VoiceReportReaderTests(unittest.TestCase):
    def test_pico_permission_denial_uses_exact_external_report_fallback(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        package='com.rerunxr.client'
        for filename in ('normal-voice-observation.json', 'private-voice-smoke.json'):
            report=f'/sdcard/Android/data/{package}/files/{filename}'
            denied=SimpleNamespace(returncode=1,stdout='',stderr='cat: Permission denied')
            success=SimpleNamespace(returncode=0,stdout='{"run_id":"fixture"}',stderr='')
            with patch.object(device, 'command', side_effect=[denied,success]) as command:
                self.assertIs(device.read_voice_report('headset',package,report),success)
                self.assertEqual(command.call_args_list[1].args,('headset','shell','cat',report))

    def test_missing_report_does_not_bypass_run_as(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        missing=SimpleNamespace(returncode=1,stdout='',stderr='No such file or directory')
        with patch.object(device,'command',return_value=missing) as command:
            result=device.read_voice_report('headset','com.rerunxr.client','/sdcard/Android/data/com.rerunxr.client/files/normal-voice-observation.json')
            self.assertIs(result,missing)
            command.assert_called_once()

    def test_arbitrary_path_and_package_are_rejected_before_device_access(self):
        from unittest.mock import patch
        with patch.object(device,'command') as command:
            for package,path in [('com.rerunxr.client','/sdcard/private-file.json'),
                                 ('com.rerunxr.client','/sdcard/Android/data/com.rerunxr.client/files/../private-file.json'),
                                 ('com.rerunxr.client;echo','/sdcard/Android/data/com.rerunxr.client/files/normal-voice-observation.json')]:
                with self.subTest(package=package,path=path),self.assertRaises(RuntimeError):
                    device.read_voice_report('headset',package,path)
            command.assert_not_called()


class AdbPortTests(unittest.TestCase):
    def test_selected_server_and_serial_reach_device_subprocess(self):
        from unittest.mock import patch
        with patch.object(device.subprocess, 'run') as run:
            device.command('headset', 'install', '-r', '/tmp/review.apk', adb_port=5038, timeout=180)
        self.assertEqual(run.call_args.args[0], ['adb', '-P', '5038', '-s', 'headset', 'install', '-r', '/tmp/review.apk'])
        self.assertEqual(run.call_args.kwargs['timeout'], 180)
        self.assertEqual(device.adb_command('headset','exec-out','cat','/data/app/base.apk',adb_port=5038),
                         ['adb','-P','5038','-s','headset','exec-out','cat','/data/app/base.apk'])

    def test_report_permission_fallback_retains_selected_server(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        denied=SimpleNamespace(returncode=1,stdout='',stderr='Permission denied')
        success=SimpleNamespace(returncode=0,stdout='{}',stderr='')
        report='/sdcard/Android/data/com.rerunxr.client/files/normal-voice-observation.json'
        with patch.object(device,'command',side_effect=[denied,success]) as command:
            device.read_voice_report('headset','com.rerunxr.client',report,adb_port=5038)
        self.assertEqual(len(command.call_args_list),2)
        self.assertTrue(all(call.kwargs['adb_port']==5038 for call in command.call_args_list))

    def test_invalid_port_rejected_before_subprocess(self):
        from unittest.mock import patch
        with patch.object(device.subprocess,'run') as run:
            for port in (0,65536):
                with self.subTest(port=port),self.assertRaises(ValueError):
                    device.command('headset','devices',adb_port=port)
            run.assert_not_called()


class VoiceStartupReadinessTests(unittest.TestCase):
    def test_android_zero_exit_rejection_is_not_a_successful_launch(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        for text in ('Warning: Activity not started because the current activity is being kept for the user.',
                     'Error: Activity class does not exist.'):
            with self.subTest(text=text),patch.object(device,'command',side_effect=[SimpleNamespace(),SimpleNamespace(stdout=text,stderr='')]) as command:
                with self.assertRaisesRegex(RuntimeError,'system rejected'):
                    device.launch_voice_diagnostic('headset','app/Activity',[],adb_port=5038)
                self.assertEqual(command.call_args_list[0].args,('headset','shell','input','keyevent','224'))
                self.assertTrue(all(call.kwargs['adb_port']==5038 for call in command.call_args_list))

    def test_readiness_requires_current_process_and_same_run_report(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        process=SimpleNamespace(returncode=0,stdout='12345\n',stderr='')
        old=SimpleNamespace(returncode=0,stdout='{"run_id":"old","result":"passed"}',stderr='')
        current=SimpleNamespace(returncode=0,stdout='{"run_id":"current","result":"running"}',stderr='')
        with patch.object(device,'command',return_value=process),patch.object(device,'read_voice_report',side_effect=[old,current]) as read,patch.object(device.time,'sleep'):
            value=device.await_voice_ready('headset','app','report','current',adb_port=5038)
        self.assertEqual(value['run_id'],'current')
        self.assertTrue(all(call.kwargs['adb_port']==5038 for call in read.call_args_list))

    def test_no_process_cannot_announce_readiness_from_a_stale_file(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        with patch.object(device,'command',return_value=SimpleNamespace(returncode=1,stdout='')),patch.object(device,'read_voice_report') as read,patch.object(device.time,'monotonic',side_effect=[0,0,46]),patch.object(device.time,'sleep'):
            with self.assertRaisesRegex(RuntimeError,'running app and a matching runtime report'):
                device.await_voice_ready('headset','app','report','current')
            read.assert_not_called()

    def test_failed_runtime_startup_is_reported_without_ready(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        report=SimpleNamespace(returncode=0,stdout='{"run_id":"current","result":"failed","stage":"permission","reason":"microphone_permission_missing"}')
        with patch.object(device,'command',return_value=SimpleNamespace(returncode=0,stdout='123')),patch.object(device,'read_voice_report',return_value=report):
            with self.assertRaisesRegex(RuntimeError,'startup failed: permission microphone_permission_missing'):
                device.await_voice_ready('headset','app','report','current')

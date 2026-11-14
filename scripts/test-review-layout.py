#!/usr/bin/env python3
"""Synthetic metadata/provenance fixtures; never bind a real commit or render media."""
import importlib.util
import json
import hashlib
from pathlib import Path
import tempfile
import unittest
from unittest import mock

spec=importlib.util.spec_from_file_location('create_review',Path(__file__).with_name('create-review.py'))
review=importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)


class ReviewLayoutFixtures(unittest.TestCase):
    def setUp(self):
        self.temporary=tempfile.TemporaryDirectory()
        self.root=Path(self.temporary.name).resolve()
        self.output=self.root/'review'
        self.output.mkdir()
        self.project=self.root/'project'
        self.source=self.project/'Assets/RerunXRUnityClient/Runtime/Fixture.cs'
        self.source.parent.mkdir(parents=True)
        self.source.write_text('// Synthetic identity fixture; no Unity execution.\n')
        self.recorder=self.project/'Assets/RerunXRUnityClient/Editor'
        self.recorder.mkdir(parents=True)
        for name in ('ReviewWalkthroughCapture','ReviewFrameEncoder','ReviewCaptureClock','ReviewNarrationAudit','PreferenceVerificationScope'):
            for suffix in ('.cs','.cs.meta'):
                (self.recorder/(name+suffix)).write_text('Synthetic recorder identity: '+name+suffix)
        for suffix in ('.cs','.cs.meta'):
            (self.source.parent/('PresentationTime'+suffix)).write_text('Synthetic presentation identity:'+suffix)

    def tearDown(self):
        self.temporary.cleanup()

    def fixture(self, organized=True, apk=False, short=False):
        names=review.review_names(short)
        metadata=self.output/'metadata' if organized else self.output
        metadata.mkdir(exist_ok=True)
        images=self.output/'screenshots' if organized else self.output
        images.mkdir(exist_ok=True)
        (images/'01-launch.png').write_bytes(b'synthetic screenshot identity fixture')
        (self.output/names['video']).write_bytes(('synthetic '+names['video']+' identity fixture, not playable footage').encode())
        (metadata/names['capture.json']).write_text('{"fixture":"capture metadata only"}\n')
        (metadata/names['narration.json']).write_text('{"fixture":"narration metadata only"}\n')
        (metadata/names['narration-stem.f32']).write_bytes(b'synthetic PCM identity fixture, not speech')
        identity=review.runtime_identity(self.project)
        for name in ('captured-runtime.json','qualified-runtime.json'):
            (metadata/name).write_text(json.dumps(identity))
        (metadata/names['runtime']).write_text(json.dumps(identity))
        value=dict(video_only=not apk,commit_bound=False,video_sha256=review.digest(self.output/names['video']),
                   screenshots=[dict(file='01-launch.png',caption='Synthetic screenshot fixture')],
                   recorder_sources=review.walkthrough_recorder_identity(self.project))
        if short:value['capture_profile']='paced-complete-tutorial/1'
        if apk:
            package=self.root/'fixture.apk';package.write_bytes(b'synthetic APK identity fixture')
            source_map=self.root/'qualified-source-identity.json';source_map.write_text(json.dumps({'files':{str(self.project/name):value for name,value in identity.items()}}))
            value.update(apk=str(package),apk_sha256=review.digest(package),runtime_code_matches_qualified_apk=True,apk_source_identity=str(source_map),apk_source_identity_sha256=review.digest(source_map))
        (metadata/names['review']).write_text(json.dumps(value))
        proof=dict(result='passed',video_sha256=value['video_sha256'],speech_stem_sha256=review.digest(metadata/names['narration-stem.f32']),
                   capture_sha256=review.digest(metadata/names['capture.json']),narration_sha256=review.digest(metadata/names['narration.json']),
                   verifier_sha256=review.digest(Path(__file__).with_name('verify-walkthrough-narration.py')))
        (metadata/names['narration-verification.json']).write_text(json.dumps(proof))
        return metadata

    def test_tutorial_names_and_proof_do_not_replace_extended_media(self):
        metadata=self.fixture()
        before={path.relative_to(self.output):review.digest(path) for path in self.output.rglob('*') if path.is_file()}
        self.fixture(short=True)
        self.assertEqual(before,{path:review.digest(self.output/path) for path in before})
        tutorial=review.load_review_for_binding(self.output,self.project,True)
        extended=json.loads((metadata/'review.json').read_text())
        extended['tutorial_video_sha256']=tutorial['video_sha256']
        (metadata/'review.json').write_text(json.dumps(extended))
        review.load_review_for_binding(self.output,self.project)
        for path in (self.output/'tutorial-walkthrough.mp4',metadata/'tutorial-walkthrough-narration-stem.f32'):
            original=path.read_bytes();path.write_bytes(original+b' changed')
            with self.assertRaises(AssertionError):review.load_review_for_binding(self.output,self.project)
            path.write_bytes(original)
        review.write_review_index(self.output)
        markup=(self.output/'index.html').read_text()
        self.assertIn('src="tutorial-walkthrough.mp4"',markup)
        self.assertIn('src="walkthrough.mp4"',markup)
        self.assertIn('Complete tutorial',markup)
        self.assertIn('Extended walkthrough',markup)

    def test_pair_reuses_only_an_unchanged_verified_tutorial(self):
        self.fixture(short=True)
        with mock.patch.object(review.subprocess,'run') as command:
            review.ensure_tutorial_review(self.output,self.project)
            command.assert_not_called()
        (self.output/'tutorial-walkthrough.mp4').write_bytes(b'changed capture')
        with mock.patch.object(review.subprocess,'run',side_effect=lambda *args,**kwargs:self.fixture(short=True)) as command:
            review.ensure_tutorial_review(self.output,self.project)
            self.assertIn('--short',command.call_args.args[0])
            self.assertIn('--keep-staging',command.call_args.args[0])

    def test_encoder_change_cannot_reuse_or_bind_a_recording_with_unchanged_runtime(self):
        self.fixture();self.fixture(short=True)
        original_runtime=review.runtime_identity(self.project)
        for suffix in ('.cs','.cs.meta'):
            source=self.recorder/('ReviewFrameEncoder'+suffix);original=source.read_bytes()
            source.write_text('Changed encoder code or asset identity')
            self.assertEqual(original_runtime,review.runtime_identity(self.project))
            for short in (False,True):
                with self.assertRaisesRegex(AssertionError,'Recorder sources differ'):
                    review.load_review_for_binding(self.output,self.project,short)
            source.write_bytes(original)

    def test_apk_binding_requires_valid_narrow_editor_equivalence(self):
        relative=review.EDITOR_CAPTURE_PATH
        source=self.project/relative
        old=b'before\nqualified Android getter\nafter\n'
        current=b'before\n#if UNITY_EDITOR\nEditor getter\n#else\nqualified Android getter\n#endif\nafter\n'
        source.write_bytes(current)
        metadata=self.fixture(apk=True)
        path=metadata/'review.json';value=json.loads(path.read_text())
        source_map=Path(value['apk_source_identity']);qualified=json.loads(source_map.read_text())
        qualified['files'][str(source)]=hashlib.sha256(old).hexdigest()
        source_map.write_text(json.dumps(qualified));value['apk_source_identity_sha256']=review.digest(source_map)
        path.write_text(json.dumps(value))
        with self.assertRaisesRegex(AssertionError,'APK runtime differs'):
            review.load_review_for_binding(self.output,self.project)
        proof=dict(schema=1,path=relative,qualified_source_utf8=old.decode(),editor_source_utf8=current.decode(),
            qualified_raw_sha256=hashlib.sha256(old).hexdigest(),editor_raw_sha256=review.digest(source),
            android_source_sha256=hashlib.sha256(old).hexdigest(),android_byte_identical=True,
            qualified_source_identity=str(source_map),qualified_source_identity_sha256=review.digest(source_map))
        value['editor_capture_equivalence']=proof;path.write_text(json.dumps(value))
        review.load_review_for_binding(self.output,self.project)
        proof['path']='Assets/RerunXRUnityClient/Runtime/Fixture.cs';path.write_text(json.dumps(value))
        with self.assertRaisesRegex(AssertionError,'equivalence scope'):
            review.load_review_for_binding(self.output,self.project)

    def test_compact_capture_requires_all_stages_natural_motion_and_hidden_external_button(self):
        steps=list(review.REQUIRED_TUTORIAL_STEPS)
        frames=[dict(step=step,menu_stage=-1,external_menu_visible=False) for step in steps]
        frames.extend(dict(step='Done',menu_stage=0,menu_page='home',external_menu_visible=False) for _ in range(90))
        capture=dict(result='passed',tutorial_completed=True,normal_menu_completed=True,short_preview=True,
                     natural_motion=True,external_menu_hidden_for_capture=True,tutorial_steps=steps,frames=frames,
                     chapters=[dict(title=name) for name in ('Startup / launch screen','Complete tutorial','Main menu outside tutorial')])
        review.validate_tutorial_capture(capture,True)
        self.assertEqual(steps[-2:],['Assistant','Done'])
        capture['frames']=[frame for frame in frames if frame['step']!='Assistant']
        with self.assertRaisesRegex(AssertionError,'Assistant'):review.validate_tutorial_capture(capture,True)
        capture['frames']=frames
        frames[0]['external_menu_visible']=True
        with self.assertRaisesRegex(AssertionError,'External Menu'):review.validate_tutorial_capture(capture,True)
        frames[0]['external_menu_visible']=False
        capture['natural_motion']=False
        with self.assertRaisesRegex(AssertionError,'paced motion'):review.validate_tutorial_capture(capture,True)

    def test_apk_association_includes_native_backend_and_authored_pcm_sources(self):
        paths=('Assets/Plugins/Android/RerunXRSpeech.androidlib/src/Voice.java',
               'Assets/Plugins/Android/rerunxr-onnxruntime.aar',
               'Assets/RerunXRUnityClient/Resources/Narration/voice.wav')
        identity={path:'fixture-hash' for path in paths}
        qualified={str(self.project/path):value for path,value in identity.items()}
        review.assert_qualified_runtime(self.project,identity,qualified)
        for path in paths:
            with self.subTest(path=path):
                changed=dict(qualified);changed[str(self.project/path)]='different-qualified-hash'
                with self.assertRaisesRegex(AssertionError,'APK runtime differs'):
                    review.assert_qualified_runtime(self.project,identity,changed)

    def test_organized_binding_gate_is_read_only_and_normalizes_moved_screenshots(self):
        self.fixture()
        before={path.relative_to(self.output):review.digest(path) for path in self.output.rglob('*') if path.is_file()}
        value=review.load_review_for_binding(self.output,self.project)
        self.assertFalse(value['commit_bound'])
        self.assertEqual(value['screenshots'][0]['file'],'screenshots/01-launch.png')
        after={path.relative_to(self.output):review.digest(path) for path in self.output.rglob('*') if path.is_file()}
        self.assertEqual(before,after)

    def test_legacy_flat_provenance_and_partially_moved_screenshot_remain_readable(self):
        self.fixture(organized=False)
        self.assertEqual(review.load_review_for_binding(self.output,self.project)['screenshots'][0]['file'],'01-launch.png')
        (self.output/'screenshots').mkdir()
        (self.output/'01-launch.png').rename(self.output/'screenshots/01-launch.png')
        self.assertEqual(review.load_review_for_binding(self.output,self.project)['screenshots'][0]['file'],'screenshots/01-launch.png')

    def test_metadata_reads_prefer_organized_and_new_writes_never_overwrite_flat_proof(self):
        old=self.output/'source-restoration.json';old.write_text('{"legacy":true}')
        self.assertEqual(review.review_meta_path(self.output,old.name),old)
        review.write_review_json(self.output,old.name,dict(original_files_preserved=True))
        self.assertEqual(review.review_meta_path(self.output,old.name),self.output/'metadata'/old.name)
        self.assertEqual(old.read_text(),'{"legacy":true}')

    def test_binding_gate_rejects_changed_video_stem_capture_narration_and_runtime(self):
        metadata=self.fixture()
        for path in (self.output/'walkthrough.mp4',metadata/'narration-stem.f32',metadata/'capture.json',metadata/'narration.json',self.source):
            with self.subTest(path=path.name):
                original=path.read_bytes();path.write_bytes(original+b' changed')
                with self.assertRaises(AssertionError):
                    review.load_review_for_binding(self.output,self.project)
                path.write_bytes(original)

    def test_binding_gate_checks_qualified_apk_using_nested_runtime_metadata(self):
        self.fixture(apk=True)
        value=review.load_review_for_binding(self.output,self.project)
        package=Path(value['apk']);package.write_bytes(b'changed package')
        with self.assertRaisesRegex(AssertionError,'APK changed'):
            review.load_review_for_binding(self.output,self.project)

    def test_binding_gate_rejects_changed_openxr_camera_enable_configuration(self):
        settings=self.project/'Assets/XR/Settings/OpenXRPackageSettings.asset'
        settings.parent.mkdir(parents=True)
        settings.write_text('CameraCaptureFeature Android\nm_enabled: 1\nversion: 1.1.0\n')
        asset_meta=Path(str(settings)+'.meta');asset_meta.write_text('guid: original-camera-settings-guid\n')
        self.fixture(apk=True)
        review.load_review_for_binding(self.output,self.project)
        for path in (settings,asset_meta):
            with self.subTest(source=path.name):
                original=path.read_bytes();path.write_bytes(original+b' changed')
                with self.assertRaisesRegex(AssertionError,'Runtime differs'):
                    review.load_review_for_binding(self.output,self.project)
                path.write_bytes(original)

    def test_new_screenshot_schema_and_audio_html_are_review_root_relative(self):
        image=review.screenshot_path(self.output,'01-launch.png');image.write_bytes(b'fixture')
        self.assertEqual(image,self.output/'screenshots/01-launch.png')
        self.assertEqual(review.screenshot_reference(image.name),'screenshots/01-launch.png')
        (self.output/'voice').mkdir()
        for name in ('supertonic3-F1-preview.wav','supertonic3-F3-preview.wav','kitten80m-Bella-preview.wav','kitten80m-Luna-preview.wav'):
            (self.output/'voice'/name).write_bytes(b'audio link fixture')
        review.write_review_json(self.output,'voice-auditions.json',dict(fixture=True))
        markup=review.voice_auditions_html(self.output)
        self.assertIn('src="voice/supertonic3-F1-preview.wav"',markup)
        self.assertIn('src="voice/supertonic3-F3-preview.wav"',markup)
        self.assertIn('src="voice/kitten80m-Bella-preview.wav"',markup)
        self.assertIn('src="voice/kitten80m-Luna-preview.wav"',markup)
        self.assertIn('href="metadata/voice-auditions.json"',markup)
        self.assertEqual(review.review_layout(self.output)['media_paths_relative_to'],'review_root')

    def test_cleanup_preserves_organized_proof_voice_soundscape_draft_and_current_preview(self):
        metadata=self.fixture()
        for name in ('voice','soundscape'):
            directory=self.output/name;directory.mkdir();(directory/'review.json').write_text('{"preserve":true}')
        (metadata/'voice-auditions.json').write_text('{"preserve":true}')
        (metadata/'narrator-preview-runtime.json').write_text(json.dumps(review.runtime_identity(self.project)))
        draft=self.output/'tutorial-preview-draft.mp4';draft.write_bytes(b'preserved before-fix draft')
        preview=self.output/'narrator-preview.mp4';preview.write_bytes(b'current shared preview')
        stale=self.output/'screenshots/02-old.png';stale.write_bytes(b'obsolete generated image')
        unrelated=self.output/'screenshots/user-image.png';unrelated.write_bytes(b'unrelated image')
        with mock.patch.object(review,'runtime_identity',return_value=review.runtime_identity(self.project)):
            candidates=review.review_cleanup_candidates(self.output,['screenshots/01-launch.png'],True)
        self.assertEqual(candidates,[stale])
        self.assertTrue(draft.exists() and preview.exists() and unrelated.exists())


if __name__=='__main__':
    unittest.main()

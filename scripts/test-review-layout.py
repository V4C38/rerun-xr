#!/usr/bin/env python3
"""Synthetic metadata/provenance fixtures; never bind a real commit or render media."""
import importlib.util
import json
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
        self.root=Path(self.temporary.name)
        self.output=self.root/'review'
        self.output.mkdir()
        self.project=self.root/'project'
        self.source=self.project/'Assets/RerunXRUnityClient/Runtime/Fixture.cs'
        self.source.parent.mkdir(parents=True)
        self.source.write_text('// Synthetic identity fixture; no Unity execution.\n')

    def tearDown(self):
        self.temporary.cleanup()

    def fixture(self, organized=True, apk=False):
        metadata=self.output/'metadata' if organized else self.output
        metadata.mkdir(exist_ok=True)
        images=self.output/'screenshots' if organized else self.output
        images.mkdir(exist_ok=True)
        (images/'01-launch.png').write_bytes(b'synthetic screenshot identity fixture')
        (self.output/'walkthrough.mp4').write_bytes(b'synthetic video identity fixture, not playable footage')
        (metadata/'capture.json').write_text('{"fixture":"capture metadata only"}\n')
        (metadata/'narration.json').write_text('{"fixture":"narration metadata only"}\n')
        (metadata/'narration-stem.f32').write_bytes(b'synthetic PCM identity fixture, not speech')
        identity=review.runtime_identity(self.project)
        for name in ('captured-runtime.json','qualified-runtime.json'):
            (metadata/name).write_text(json.dumps(identity))
        value=dict(video_only=not apk,commit_bound=False,video_sha256=review.digest(self.output/'walkthrough.mp4'),
                   screenshots=[dict(file='01-launch.png',caption='Synthetic screenshot fixture')])
        if apk:
            package=self.root/'fixture.apk';package.write_bytes(b'synthetic APK identity fixture')
            value.update(apk=str(package),apk_sha256=review.digest(package),runtime_code_matches_qualified_apk=True)
        (metadata/'review.json').write_text(json.dumps(value))
        proof=dict(result='passed',video_sha256=value['video_sha256'],speech_stem_sha256=review.digest(metadata/'narration-stem.f32'),
                   capture_sha256=review.digest(metadata/'capture.json'),narration_sha256=review.digest(metadata/'narration.json'))
        (metadata/'narration-verification.json').write_text(json.dumps(proof))
        return metadata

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

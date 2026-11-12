import importlib.util
from pathlib import Path
import sys
import types
import unittest

class NarrationResumeTests(unittest.TestCase):
    def load(self):
        old=sys.modules.get('numpy')
        if old is None:sys.modules['numpy']=types.ModuleType('numpy')
        try:
            spec=importlib.util.spec_from_file_location('narration_resume',Path(__file__).resolve().parents[1]/'scripts/verify-walkthrough-narration.py')
            module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);return module
        finally:
            if old is None:sys.modules.pop('numpy',None)
    def inputs(self):
        return dict(capture_sha256='capture',narration_sha256='audit',video_sha256='video',speech_stem_sha256='audio',authored_manifest_sha256='catalogue',recognition_policy=dict(model='gpt-transcribe',expected_text_conditioning=False))
    def previous(self):
        return dict(self.inputs(),cues=[dict(cue_id='cue',recognizer_selected='gpt-transcribe',stem=dict(passed=True,actual_transcript='hello'),encoded_mixed_track=dict(passed=True,actual_transcript='hello'))])
    def test_identical_media_can_resume(self):
        self.assertIn('cue',self.load().reusable_cues(self.previous(),self.inputs()))
    def test_each_changed_binding_invalidates_resume(self):
        module=self.load()
        for key in self.inputs():
            changed=self.inputs();changed[key]='changed'
            self.assertEqual(module.reusable_cues(self.previous(),changed),{},key)
    def test_failed_pair_is_not_reused(self):
        before=self.previous();before['cues'][0]['encoded_mixed_track']['passed']=False
        self.assertEqual(self.load().reusable_cues(before,self.inputs()),{})

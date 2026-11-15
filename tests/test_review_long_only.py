"""Long reviews keep historical tutorial media outside the current binding."""
import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('long_review',ROOT/'scripts/create-review.py')
review=importlib.util.module_from_spec(spec);spec.loader.exec_module(review)

class LongOnlyReviewTests(unittest.TestCase):
    def test_long_only_skips_tutorial_child_but_still_requires_qualified_apk(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);(root/'review-capture').mkdir()
            with patch.dict(os.environ,{'RERUN_XR_DEVELOPMENT_ROOT':str(root),'RERUN_XR_BUILDS':str(root)}),patch.object(sys,'argv',['create-review.py','--long-only']),patch.object(review.subprocess,'run'),patch.object(review.importlib.util,'find_spec',return_value=object()),patch.object(review,'runtime_identity',return_value={}),patch.object(review,'qualified_apk',return_value=(root/'app.apk',{'apk_sha256':'qualified'})) as gate,patch.object(review,'ensure_tutorial_review') as tutorial:
                with self.assertRaisesRegex(RuntimeError,'Capture staging already exists'):review.main()
            gate.assert_called_once();tutorial.assert_not_called()

    def test_default_still_prepares_paired_tutorial(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);(root/'review-capture').mkdir()
            with patch.dict(os.environ,{'RERUN_XR_DEVELOPMENT_ROOT':str(root),'RERUN_XR_BUILDS':str(root)}),patch.object(sys,'argv',['create-review.py','--video-only']),patch.object(review.subprocess,'run'),patch.object(review.importlib.util,'find_spec',return_value=object()),patch.object(review,'ensure_tutorial_review',return_value={'video_sha256':'tutorial'}) as tutorial:
                with self.assertRaisesRegex(RuntimeError,'Capture staging already exists'):review.main()
            tutorial.assert_called_once()

    def test_index_makes_long_current_and_tutorial_previous_without_mutating_it(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory)
            for short in (True,False):
                names=review.review_names(short);(root/names['video']).write_bytes(b'video')
                item={'long_only':not short,'video_sha256':'old' if short else 'current','apk':'/old.apk' if short else '/current.apk','apk_sha256':'oldapk' if short else 'currentapk'}
                review.write_review_json(root,names['review'],item)
            old=review.review_meta_path(root,review.review_names(True)['review']);before=old.read_bytes()
            review.write_review_index(root);index=(root/'index.html').read_text()
            self.assertLess(index.index('Current full walkthrough'),index.index('Previous tutorial recording'))
            self.assertIn('not bound to the current walkthrough',index);self.assertIn('currentapk',index)
            self.assertNotIn('oldapk',index);self.assertEqual(old.read_bytes(),before)

    def test_long_binding_checks_own_hashes_without_loading_historical_pair(self):
        with tempfile.TemporaryDirectory() as directory:
            root=Path(directory);names=review.review_names(False);video=root/names['video'];video.write_bytes(b'current video');apk=root/'current.apk';apk.write_bytes(b'current apk')
            stem=review.review_meta_path(root,names['narration-stem.f32'],write=True);stem.write_bytes(b'pcm')
            review.write_review_json(root,'qualified-runtime.json',{'runtime':'current'})
            item={'long_only':True,'video_only':False,'runtime_code_matches_qualified_apk':True,'apk':str(apk),'apk_sha256':review.digest(apk),'video_sha256':review.digest(video),'recorder_sources':{'recorder':'current'},'tutorial_video_sha256':'historical-unused'}
            review.write_review_json(root,names['review'],item)
            review.write_review_json(root,names['narration-verification.json'],{'result':'passed','video_sha256':review.digest(video),'speech_stem_sha256':review.digest(stem),'verifier_sha256':review.digest(ROOT/'scripts/verify-walkthrough-narration.py')})
            with patch.object(review,'runtime_identity',return_value={'runtime':'current'}),patch.object(review,'walkthrough_recorder_identity',return_value={'recorder':'current'}):
                self.assertTrue(review.load_review_for_binding(root,root)['long_only'])
                apk.write_bytes(b'changed apk')
                with self.assertRaisesRegex(AssertionError,'APK changed'):review.load_review_for_binding(root,root)
            with patch.object(review,'runtime_identity',return_value={'runtime':'current'}),patch.object(review,'walkthrough_recorder_identity',return_value={'recorder':'changed'}):
                with self.assertRaisesRegex(AssertionError,'Recorder sources differ'):review.load_review_for_binding(root,root)

if __name__=='__main__':unittest.main()

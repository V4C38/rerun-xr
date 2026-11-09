#!/usr/bin/env python3
"""Metadata-only regression tests for the recorded speech matching policy."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('walkthrough_narration', Path(__file__).with_name('verify-walkthrough-narration.py'))
audit = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audit)


class PersistentOrbEvidence(unittest.TestCase):
    def test_head_turn_can_leave_active_persistent_orb_outside_view(self):
        for visible in (True,False):
            audit.validate_orb_frame(dict(sphere_instance_id=42,rendering_ready=True,in_view=visible),42,7)

    def test_hidden_replaced_or_unobserved_renderer_is_rejected(self):
        for orb in (dict(sphere_instance_id=43,rendering_ready=True,in_view=True),
                    dict(sphere_instance_id=42,rendering_ready=False,in_view=False),
                    dict(sphere_instance_id=42,rendering_ready=True)):
            with self.subTest(orb=orb), self.assertRaises(ValueError):
                audit.validate_orb_frame(orb,42,7)


class RecordedBrandNormalization(unittest.TestCase):
    expected = 'This is an iPad Pro with LiDAR.'

    def test_correct_brand_spellings_keep_raw_and_normalized_text(self):
        actual = 'THIS IS AN IPAD PRO WITH LIDAR'
        result = audit.recognition(self.expected, actual)
        self.assertTrue(result['passed'])
        self.assertEqual(result['actual_transcript'], actual)
        self.assertEqual(result['observed_normalized'], actual)
        self.assertEqual(result['phonetic_brand_aliases'], [])
        self.assertEqual(result['required_matches'], 2)

    def test_recorded_phonetic_spellings_are_explicit_and_keep_two_words(self):
        actual = 'THIS IS AN EYEPAD PRO WITH LIE DAR'
        result = audit.recognition(self.expected, actual)
        self.assertTrue(result['passed'])
        self.assertEqual(result['actual_transcript'], actual)
        self.assertEqual(result['observed_normalized'], 'THIS IS AN iPad PRO WITH LiDAR')
        self.assertEqual(result['phonetic_brand_aliases'], [dict(observed='EYEPAD', canonical='iPad'), dict(observed='LIE DAR', canonical='LiDAR')])
        self.assertEqual(result['required_matches'], 2)
        self.assertEqual(result['matched_content_words'], ['ipad', 'lidar', 'pro'])

    def test_each_recorded_alias_also_works_with_the_other_correct_brand(self):
        for actual in ('THIS IS AN EYEPAD PRO WITH LIDAR', 'THIS IS AN IPAD PRO WITH LIE DAR', 'this is an eyepad pro with lie dar'):
            with self.subTest(actual=actual):
                self.assertTrue(audit.recognition(self.expected, actual)['passed'])

    def test_ambient_and_generic_one_word_transcripts_fail(self):
        for actual in ('AMBIENT MUSIC', 'THIS IS PRO', 'THIS IS', ''):
            with self.subTest(actual=actual):
                result = audit.recognition(self.expected, actual)
                self.assertFalse(result['passed'])
                self.assertEqual(result['required_matches'], 2)
                self.assertEqual(result['phonetic_brand_aliases'], [])

    def test_unrelated_words_and_fragments_are_not_mapped(self):
        for actual in ('EYEPADS PRO LIE DARLING', 'THE EYE PAD IS LYING IN THE DARK', 'THIS IS PRO WITH RADAR'):
            with self.subTest(actual=actual):
                result = audit.recognition(self.expected, actual)
                self.assertEqual(result['phonetic_brand_aliases'], [])
                self.assertEqual(result['observed_normalized'], actual)
                self.assertFalse(result['passed'])

    def test_aliases_do_not_apply_when_the_brands_are_not_expected(self):
        actual = 'EYEPAD LIE DAR'
        result = audit.recognition('Explore your recording.', actual)
        self.assertEqual(result['phonetic_brand_aliases'], [])
        self.assertEqual(result['observed_normalized'], actual)
        self.assertFalse(result['passed'])


class RecordedRecognizerPairSelection(unittest.TestCase):
    expected = 'This is an iPad Pro with LiDAR.'

    def pair(self, stem, mixed):
        return dict(stem=audit.recognition(self.expected,stem),
                    encoded_mixed_track=audit.recognition(self.expected,mixed))

    def test_complete_english_pair_can_qualify_after_primary_stem_misses_words(self):
        baseline=self.pair('WITH LIDAR',self.expected)
        english=self.pair(self.expected,self.expected)
        selected,accepted=audit.select_recognition_pair(baseline,english)
        self.assertEqual(selected,'whisper_tiny_en')
        self.assertIs(accepted,english)
        self.assertFalse(baseline['stem']['passed'])
        self.assertEqual(english['stem']['required_matches'],2)

    def test_complementary_incomplete_pairs_cannot_be_combined(self):
        for baseline,english in ((self.pair('WITH LIDAR',self.expected),self.pair(self.expected,'THIS IS PRO')),
                                 (self.pair(self.expected,'WITH LIDAR'),self.pair('THIS IS PRO',self.expected))):
            with self.subTest(baseline=baseline,english=english):
                self.assertEqual(audit.select_recognition_pair(baseline,english),(None,None))

    def test_incomplete_ambient_and_generic_fallback_tracks_still_fail(self):
        for transcript in ('WITH LIDAR','THIS IS PRO','AMBIENT MUSIC','THIS IS',''):
            with self.subTest(transcript=transcript):
                english=self.pair(transcript,self.expected)
                self.assertFalse(english['stem']['passed'])
                self.assertEqual(audit.select_recognition_pair(self.pair('',''),english),(None,None))

    def test_primary_pair_remains_preferred_and_raw_failed_fallback_is_not_substituted(self):
        baseline=self.pair(self.expected,self.expected)
        selected,accepted=audit.select_recognition_pair(baseline,self.pair('',''))
        self.assertEqual(selected,'zipformer')
        self.assertIs(accepted,baseline)


if __name__ == '__main__':
    unittest.main()

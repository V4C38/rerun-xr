#!/usr/bin/env python3
"""Metadata-only regression tests for the recorded speech matching policy."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('walkthrough_narration', Path(__file__).with_name('verify-walkthrough-narration.py'))
audit = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audit)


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


if __name__ == '__main__':
    unittest.main()

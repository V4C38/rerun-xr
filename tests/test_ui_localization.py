"""Locale selection, translated format arguments, explicit call-site coverage and paired speech."""
import json
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / 'clients/unity/Assets/RerunXRUnityClient'


class UiLocalizationTests(unittest.TestCase):
    def test_catalogue_coverage_and_format_arguments(self):
        base = APP / 'Resources/RerunXR/Localization'
        en = json.loads((base / 'en.json').read_text())
        zh = json.loads((base / 'zh-Hans.json').read_text())
        self.assertEqual(en.keys(), zh.keys())
        for key, source in en.items():
            self.assertEqual(key, source)
            self.assertTrue(zh[key].strip(), key)
            self.assertEqual(sorted(re.findall(r'\{[0-9]+[^{}]*\}', source)),
                             sorted(re.findall(r'\{[0-9]+[^{}]*\}', zh[key])), key)
        for path in (APP / 'Runtime').rglob('*.cs'):
            for literal in re.findall(r'UiLocalization\.(?:Text|Format)\(("(?:[^"\\]|\\.)*")', path.read_text()):
                self.assertIn(json.loads(literal), en, str(path))

    def test_real_locale_resolver(self):
        from csharp_harness import execute
        source = (APP / 'Runtime/UiLocalization.cs').read_text()
        method = re.search(r'public static bool ChineseLocale\([^\n]+', source).group()
        execute('''using System;
static class Program {
''' + method + '''
static int Main(){
foreach(var language in new[]{"zh","zh-CN","zh-Hans-CN","ZH-tw","zh_HK"})
 if(!ChineseLocale(language))throw new Exception("Expected Chinese: "+language);
foreach(var language in new[]{null,"","en","en-US","ja-JP","zhx","zho","fr"})
 if(ChineseLocale(language))throw new Exception("Expected English fallback: "+language);
Console.WriteLine("PASS HMD locale selection and English fallback");return 0;
}}
''')

    def test_speech_has_a_chinese_recording_for_every_english_line(self):
        root = APP / 'Resources/RerunXR/Narration'
        lines = json.loads((root / 'Catalogue.json').read_text())['lines']
        by_id = {line['id']: line for line in lines}
        clips = {clip['id']: clip for clip in json.loads((root / 'Manifest.json').read_text())['clips']}
        for line in lines:
            if line['language'] != 'en':
                continue
            counterpart = by_id[line['id'] + '.zh']
            self.assertEqual(counterpart['language'], 'zh')
            self.assertEqual(clips[counterpart['id']]['spoken_text'], counterpart['text'])
            self.assertTrue((root / 'Clips' / (counterpart['id'] + '.wav')).is_file())

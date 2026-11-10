"""Real-audio recognition must check Chinese content as well as English content."""
import importlib.util
from pathlib import Path
import sys
import types
import unittest


class MandarinNarrationRecognitionTests(unittest.TestCase):
    def test_mandarin_content_is_required(self):
        # Pure matching functions do not use NumPy. Keep the portable test suite
        # independent of the audio-analysis environment required by the CLI.
        source = Path(__file__).resolve().parents[1] / 'scripts/verify-walkthrough-narration.py'
        old = sys.modules.get('numpy')
        if old is None:
            sys.modules['numpy'] = types.ModuleType('numpy')
        try:
            spec = importlib.util.spec_from_file_location('mandarin_recognition', source)
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
        finally:
            if old is None:
                sys.modules.pop('numpy', None)
        self.assertTrue(module.recognition('这是录制的摄像头画面。', '这是录制的摄像头画面')['passed'])
        self.assertFalse(module.recognition('这是录制的摄像头画面。', '这是一台机器人。')['passed'])
        self.assertTrue(module.recognition('激光雷达', '激光雷达')['passed'])
        self.assertFalse(module.recognition('激光雷达', 'hello')['passed'])
        if sys.platform == 'darwin':
            self.assertTrue(module.recognition('这是一台宇树 Go2 机器人。', '這是一台語速 GoTo 機器人。')['passed'])
            self.assertFalse(module.recognition('这是录制的摄像头画面。', '這是一台機器人。')['passed'])
        self.assertTrue(module.recognition('This is what it captured …', 'This is what it captured')['passed'])
        self.assertFalse(module.recognition('This is what it captured …', 'This is how it moves')['passed'])

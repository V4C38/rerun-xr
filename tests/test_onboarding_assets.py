"""Admission and surround coverage of the actual packaged introduction assets."""
import hashlib
import json
import math
from pathlib import Path
import struct
import unittest
import wave

BRAND = Path(__file__).resolve().parents[1] / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'


class OnboardingAssets(unittest.TestCase):
    def test_animated_surround_excerpt(self):
        provenance = json.loads((BRAND / 'go2-moving-intro-provenance.json').read_text())
        self.assertEqual((provenance['source_start_seconds'], provenance['duration_seconds'], provenance['fps']), (12, 6, 10))
        hashes = set()
        with (BRAND / 'go2-moving-intro.bytes').open('rb') as stream:
            magic, frames = struct.unpack('<II', stream.read(8))
            self.assertEqual((magic, frames), (0x31525854, 60))
            for _ in range(frames):
                count, indices = struct.unpack('<II', stream.read(8))
                self.assertTrue(20000 <= count <= 50000)
                self.assertEqual(indices, 0)
                vertices = stream.read(count * 12)
                colors = stream.read(count * 4)
                self.assertEqual(len(colors), count * 4)
                sectors = [0] * 8
                for x, y, z in struct.iter_unpack('<fff', vertices):
                    self.assertTrue(all(math.isfinite(v) for v in (x, y, z)))
                    if y > .25 and .4 < math.hypot(x, z) < 8:
                        sectors[min(7, int((math.atan2(x, z) + math.pi) / (math.pi / 4)))] += 1
                self.assertGreater(min(sectors), 100, sectors)
                hashes.add(hashlib.sha256(vertices + colors).digest())
            self.assertFalse(stream.read(1))
        self.assertGreater(len(hashes), 20, 'Excerpt must animate authentic changing scans; repeated source samples are valid')

    def test_individually_revealed_startup_points(self):
        data = (BRAND / 'StartupPoints.bytes').read_bytes()
        count, = struct.unpack_from('<I', data)
        self.assertEqual(count, 1280)
        points = list(struct.iter_unpack('<ffff', data[4:]))
        self.assertEqual(len(points), count)
        self.assertGreater(len({round(p[3], 5) for p in points}), 1200)
        self.assertGreater(max(p[2] for p in points) - min(p[2] for p in points), .9)

    def test_soft_original_audio(self):
        with wave.open(str(BRAND / 'Startup.wav')) as stream:
            self.assertEqual((stream.getnchannels(), stream.getsampwidth(), stream.getframerate()), (2, 2, 48000))
            self.assertAlmostEqual(stream.getnframes() / stream.getframerate(), 3.5)
            samples = [sample[0] for sample in struct.iter_unpack('<h', stream.readframes(stream.getnframes()))]
        self.assertLess(max(abs(v) for v in samples), 12000)
        self.assertLess(abs(sum(samples) / len(samples)), 10)

    def test_official_go2_model_and_illustration(self):
        provenance = json.loads((BRAND / 'Go2Robot-provenance.json').read_text())
        data = (BRAND / 'Go2Robot.bytes').read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(), provenance['output_sha256'])
        magic, frames, vertices, indices = struct.unpack_from('<IIII', data)
        self.assertEqual((magic, frames), (0x31525854, 1))
        self.assertTrue(10000 < vertices < 600000)
        self.assertEqual(indices, vertices)
        self.assertEqual(len(data), 16 + vertices * 16 + indices * 4)
        for index, in struct.iter_unpack('<I', data[16 + vertices * 16:]):
            self.assertLess(index, vertices)
        self.assertIn('BSD 3-Clause', (BRAND / 'Go2Robot-LICENSE.txt').read_text())
        illustration = (BRAND / 'Go2RobotIllustration.png').read_bytes()
        self.assertEqual(illustration[:8], b'\x89PNG\r\n\x1a\n')
        self.assertEqual(struct.unpack_from('>II', illustration, 16), (1024, 640))

"""Permanent ABI checks against independent IMG fixtures and generated maximum-size PNG."""
import ctypes
import json
from pathlib import Path
import struct
import unittest
import zlib

ROOT = Path(__file__).resolve().parents[1]

class NativeImageChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.lib = ctypes.CDLL(str(ROOT / 'clients/unity/Assets/Plugins/macOS/librerun_image_decoder.dylib'))
        cls.decode = cls.lib.rx_decode
        cls.decode.argtypes = [ctypes.c_void_p, ctypes.c_size_t, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_void_p, ctypes.c_size_t]
        cls.decode.restype = ctypes.c_int
        cls.fixture = json.loads((ROOT / 'tests/fixtures/encoded-images.json').read_text())

    def call(self, data, fmt=2, width=2, height=2, capacity=None):
        size = width * height * 4 if capacity is None else capacity
        out = (ctypes.c_ubyte * (size + 16))(*([77] * (size + 16)))
        result = self.decode(data, len(data), fmt, width, height, out, size)
        self.assertEqual(bytes(out[size:]), bytes([77] * 16), 'output overrun')
        return result, bytes(out[:size])

    def test_golden_png_orientation_alpha_and_jpeg(self):
        result, pixels = self.call(bytes.fromhex(self.fixture['png_frame_hex'])[32:])
        self.assertEqual(result, 0)
        self.assertEqual(pixels, bytes([255,0,0,255,0,255,0,128,0,0,255,255,255,255,255,0]))
        result, pixels = self.call(bytes.fromhex(self.fixture['jpeg_frame_hex'])[32:], 1)
        self.assertEqual(result, 0)
        self.assertEqual(pixels[3::4], bytes([255]*4))

    def test_truncation_size_mismatch_and_output_capacity(self):
        for key, fmt in [('png_frame_hex',2), ('jpeg_frame_hex',1)]:
            data = bytes.fromhex(self.fixture[key])[32:]
            self.assertNotEqual(self.call(data, fmt, 1, 1)[0], 0)
            self.assertNotEqual(self.call(data, fmt, capacity=15)[0], 0)
            for length in range(len(data)):
                self.assertNotEqual(self.call(data[:length],fmt)[0],0, f'{key}: {length}')

    def test_maximum_image_and_limits(self):
        def chunk(name, data):
            return struct.pack('>I',len(data))+name+data+struct.pack('>I',zlib.crc32(name+data))
        data = b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',1280,720,8,6,0,0,0))
        data += chunk(b'IDAT',zlib.compress((b'\0'+bytes([12,34,56,78])*1280)*720))+chunk(b'IEND',b'')
        result, pixels = self.call(data,2,1280,720)
        self.assertEqual(result,0)
        self.assertEqual(pixels,bytes([12,34,56,78])*921600)
        self.assertNotEqual(self.call(data,2,1280,721)[0],0)

if __name__ == '__main__':
    unittest.main()

#!/usr/bin/env python3
"""Independent Python struct oracle; no product encoder imports."""
import json
from pathlib import Path
import struct as s


def frame(kind, payload):
    return (s.pack('<4sHHQII', kind.encode(), 0, 0, 18446744073709551600, 7, len(payload)) + payload).hex()


pose = s.pack('<10f', 1, -2, 3, 0, 0, 0, 1, 2, -3, 0)
series = s.pack('<II', 9, 2)
series += s.pack('<III2q4f', 4, 2, 0, -9223372036854775808, 1700000000000000001, -2, 1, 0, 3)
series += s.pack('<IIIq4f', 8, 1, 1, 9223372036854775807, 4, 6, 3, 7)
fixtures = {
    'INST': frame('INST', s.pack('<B3xI', 4, 1) + pose + bytes([255, 128, 0, 64])),
    'POSE': frame('POSE', s.pack('<I', 1) + pose),
    'SERS': frame('SERS', series),
    'VSMP': frame('VSMP', s.pack('<IBB2xq', 17, 0, 1, -1700000000000000001) + bytes.fromhex('00000001658884')),
}
Path('tests/fixtures/m2-wire.json').write_text(json.dumps(fixtures, indent=2) + '\n')

"""Independent Python standard-library producer for negotiated affine POSE."""
import json
import pathlib
import struct
values = [1., 0., 0., .5, 1., 0., 0., 0., 0., -3., 4., 5.]
body = struct.pack('<II12f', 0x80000001, 1, *values)
result = {'definition':'minor1 count high bit marks affine; flags1; column-major f32 3x4. Singular/shear retained.', 'affine':values, 'affine_hex':body.hex()}
pathlib.Path(__file__).with_name('golden.json').write_text(json.dumps(result, indent=2)+'\n')

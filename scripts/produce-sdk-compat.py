#!/usr/bin/env python3
"""Author a small, explicitly synthetic compatibility recording using the selected real SDK."""
import argparse
import hashlib
import json
from pathlib import Path
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--expected-version', required=True)
parser.add_argument('--file', type=Path)
parser.add_argument('--grpc')
parser.add_argument('--reference', type=Path, required=True)
args = parser.parse_args()
assert bool(args.file) != bool(args.grpc), 'Choose one actual SDK sink'
import rerun as rr
import numpy as np
assert rr.__version__ == args.expected_version, (rr.__version__, args.expected_version)
mode = 'file' if args.file else 'grpc'
recording_id = str(uuid.uuid5(uuid.NAMESPACE_URL, f'rerun-xr-compat/{rr.__version__}/{mode}'))
rr.init('rerun-xr-sdk-compat', recording_id=recording_id, spawn=False)
if args.file:
    args.file.parent.mkdir(parents=True, exist_ok=True)
    assert not args.file.exists(), 'Preserve prior recording evidence'
    rr.save(str(args.file))
else:
    rr.connect_grpc(args.grpc)
rr.log('/', rr.ViewCoordinates.RFU, static=True)
rr.log('/reference', rr.Points3D([[0, 0, 0]], colors=[[255, 255, 255]], radii=.01), static=True)
base = 9007199254741001
rows = []
for frame in [0, 1, 2, 3]:
    rr.set_time('compat_tick', sequence=base + frame * 30)
    if frame == 2:
        rr.log('/compat', rr.Clear.recursive())
        rows.append(dict(t=base + frame * 30, cleared=True))
        continue
    points = [[frame, 1, 2], [frame + .5, -1, 3]]
    colors = [[255, 0, 0], [0, 255, 0]]
    pixels = [[[255, 0, frame], [0, 255, frame]], [[0, 0, 255], [255, 255, 255]]]
    rr.log('/compat', rr.Transform3D(translation=[10, 0, 0]))
    rr.log('/compat/points', rr.Points3D(points, colors=colors, radii=.01))
    rr.log('/compat/image', rr.Image(np.asarray(pixels, dtype=np.uint8)))
    rr.log('/compat/document', rr.TextDocument(f'SDK compatibility frame {frame}'))
    rr.log('/compat/scalar', rr.Scalars(frame * 2 + .5))
    rows.append(dict(t=base + frame * 30, points=points, colors=colors, pixels=pixels,
                     document=f'SDK compatibility frame {frame}', scalar=frame * 2 + .5))
rr.get_global_data_recording().flush()
rr.disconnect()
reference = dict(synthetic=True, sdk_version=rr.__version__, sdk_recording_id=recording_id,
                 application_id='rerun-xr-sdk-compat', mode=mode, timeline='compat_tick',
                 source_transform=[10, 0, 0], rows=rows,
                 seek_order=[base, base + 30, base + 60, base + 90, base + 30, base + 60, base])
if args.file:
    reference.update(recording=str(args.file), sha256=hashlib.sha256(args.file.read_bytes()).hexdigest())
args.reference.parent.mkdir(parents=True, exist_ok=True)
args.reference.write_text(json.dumps(reference, indent=2) + '\n')
print(json.dumps(dict(result='produced', sdk_version=rr.__version__, mode=mode, recording_id=recording_id)))

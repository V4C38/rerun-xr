#!/usr/bin/env python3
"""Author an explicitly synthetic, native SDK mixed-archetype regression on the SSD.

Run with rerun-sdk==0.32.0 and numpy. The recording is supplemental software
coverage, never evidence of a real robot/RGB-D/ROS demo.
"""
import argparse
import hashlib
import json
from pathlib import Path
import uuid

import numpy as np
import rerun as rr
import rerun.blueprint as bp


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--reference', type=Path, required=True)
    args = parser.parse_args()
    if rr.__version__ != '0.32.0':
        raise RuntimeError('Use the documented rerun-sdk0.32.0 producer')
    if args.output.exists():
        raise FileExistsError('Refusing to overwrite an existing recording: ' + str(args.output))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.reference.parent.mkdir(parents=True, exist_ok=True)
    application = 'rerun-xr-mixed-archetype-regression'
    identity = uuid.uuid4()
    layout = bp.Horizontal(
        bp.Spatial3DView(name='Shared geometry', origin='/', contents=['/shared']),
        bp.Spatial2DView(name='Shared image', origin='/', contents=['/shared']),
        bp.Vertical(
            bp.TextDocumentView(name='Shared document', origin='/', contents=['/shared']),
            bp.TimeSeriesView(name='Shared scalar', origin='/', contents=['/shared']),
            row_shares=[1, 1],
        ),
        column_shares=[1, 1, 1],
    )
    rr.init(application, recording_id=identity, spawn=False, strict=True)
    rr.save(args.output, default_blueprint=layout)
    rr.log('/', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
    rows = []
    for frame in [0, 5, 10, 14, 20, 25]:
        rr.set_time('frame', sequence=frame)
        if frame == 10:
            rr.log('/shared', rr.Clear.flat())
            rows.append(dict(frame=frame, clear=True))
            continue
        text = f'Shared source document at frame {frame}'
        scalar = frame * 2 + 0.5
        rr.log('/shared', rr.TextDocument(text))
        rr.log('/shared', rr.Scalars([scalar]))
        row = dict(frame=frame, text=text, scalar=scalar)
        if frame in (0, 20):
            rgba = [[255, 0, frame, 255], [0, 255, frame, 255],
                    [frame, 0, 255, 255], [255, 255, frame, 128]]
            points = [[-0.5, frame / 20, 0], [0.5, frame / 20, 0]]
            rr.log('/shared', rr.Image(np.array(rgba, dtype=np.uint8).reshape(2, 2, 4)))
            rr.log('/shared', rr.Points3D(points, colors=[[255, 80, 0], [0, 180, 255]], radii=0.08))
            row.update(rgba=rgba, points=points)
        rows.append(row)
    rr.get_global_data_recording().flush()
    rr.disconnect()
    args.reference.write_text(json.dumps(dict(
        synthetic=True, application_id=application, recording_uuid=str(identity),
        source_path='/shared', timeline='frame', sdk=rr.__version__, rows=rows,
        seek_order=[0, 5, 10, 14, 20, 25, 5, 14, 0, 20],
        rrd_sha256=hashlib.sha256(args.output.read_bytes()).hexdigest(),
        note='Original authored SDK rows; no generated replacement for real-demo evidence.',
    ), indent=2) + '\n')
    print(f'Wrote explicitly synthetic mixed-archetype corpus: {args.output}')


if __name__ == '__main__':
    main()

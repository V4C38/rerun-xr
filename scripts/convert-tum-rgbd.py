#!/usr/bin/env python3
"""Convert authentic TUM fr3 registered RGB-D without synthesizing any samples.

Retains all RGB/depth timestamps. Logs fr3's published undistorted RGB calibration
and depth meter 5000. Camera trajectory is omitted: this verifies camera-local
registration. Run with the adjacent DimOS Python environment through scripts/dev.
"""
import argparse
from decimal import Decimal
import heapq
from importlib import import_module
import json
import os
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).parent))
sha256 = import_module("recording-corpus").sha256


def rows(root, name):
    for line in (root / (name + ".txt")).read_text().splitlines():
        if line.strip() and not line.lstrip().startswith("#"):
            timestamp, relative = line.split()
            yield Decimal(timestamp), name, root / relative


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    source, output = args.source.resolve(), args.output.resolve()
    if not source.name.startswith("rgbd_dataset_freiburg3_"):
        parser.error("Only fr3 undistorted calibration is supported")
    root = Path(os.environ["RERUN_XR_DATASETS"]).resolve()
    if not output.is_relative_to(root) or output.exists():
        parser.error("Supply a new output under RERUN_XR_DATASETS")
    import rerun as rr
    import numpy as np
    from PIL import Image
    rr.init("rerun-xr-tum-fr3-recording", spawn=False)
    rr.save(str(output))
    # TUM optical-camera coordinates are right/down/forward. Declare that root frame
    # explicitly instead of inheriting the viewer's unrelated scene-axis fallback.
    rr.log("/", rr.ViewCoordinates.RDF, static=True)
    rr.log("/camera", rr.Pinhole(focal_length=[535.4,539.2], principal_point=[320.1,247.6],
                                 resolution=[640,480], image_plane_distance=.5), static=True)
    streams, files = {}, []
    for ts, name, path in heapq.merge(rows(source,"rgb"), rows(source,"depth"), key=lambda r: (r[0],r[1])):
        # numpy datetime64 preserves nanoseconds instead of a float epoch round trip.
        rr.set_time("recording", timestamp=np.datetime64(int(ts * 1_000_000_000), 'ns'))
        if name == "rgb":
            rr.log("/camera/rgb", rr.EncodedImage(path=path))
        else:
            with Image.open(path) as image:
                data = np.asarray(image, dtype=np.uint16)
            rr.log("/camera/depth", rr.DepthImage(data, meter=5000))
        info = streams.setdefault(name, dict(count=0, first_timestamp=str(ts)))
        info.update(count=info['count']+1, last_timestamp=str(ts))
        files.append(dict(path=str(path.relative_to(source)), sha256=sha256(path)))
    rr.get_global_data_recording().flush()
    rr.disconnect()
    report = dict(source=str(source), source_archive_sha256=sha256(source.with_suffix('.tgz')),
                  output_sha256=sha256(output), rerun_sdk=rr.__version__, streams=streams,
                  calibration=dict(fx=535.4, fy=539.2, cx=320.1, cy=247.6, meter=5000,
                                   resolution=[640,480], registered=True, distortion=[0,0,0,0,0], camera_local_axes="RDF"),
                  calibration_source="https://cvg.cit.tum.de/data/datasets/rgbd-dataset/file_formats",
                  license="CC-BY-4.0", attribution="Sturm, Engelhard, Endres, Burgard, Cremers. A Benchmark for the Evaluation of RGB-D SLAM Systems. IROS 2012.",
                  files=files, acceptance="not_run", trajectory="omitted; camera-local rendering")
    output.with_suffix('.provenance.json').write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(streams))


if __name__ == '__main__':
    main()

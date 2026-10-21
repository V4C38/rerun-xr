#!/usr/bin/env python3
"""Analytical oracle for the explicit synthetic SDK pose recording.

No server output, transform resolver, asset importer or production geometry code
is used to compute these expected positions. This is regression evidence only.
"""
import argparse
import hashlib
import json
from pathlib import Path

IDENTITY = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]
POSES = [IDENTITY, [0, 0, 1, .25, 1, 0, 1, 0, 0, 3, 0, 0]]
NODES = [
    [.5, 0, 0, 0, .5, 0, 0, 0, .5, -2, 0, 0],
    [-.5, 0, 0, .15, .5, 0, 0, 0, .5, 0, 0, 0],
    [.5, 0, 0, 0, .5, 0, 0, 0, 0, 2, 0, 0],
]
TRIANGLE = [[0, 0, 0], [1, 0, 0], [0, 1, 0]]
POINTS = [[0, 0, 0], [.5, 0, 0], [0, .5, 0]]
BASE = 1_700_000_000_000_000_001
STEP = 100_000_000


def compose(a, b):
    return [sum(a[k * 3 + r] * b[c * 3 + k] for k in range(3))
            + (a[9 + r] if c == 3 else 0)
            for c in range(4) for r in range(3)]


def point(a, p):
    return [sum(a[k * 3 + r] * p[k] for k in range(3)) + a[9 + r]
            for r in range(3)]


def translate(x, y, z):
    return IDENTITY[:9] + [x, y, z]


def world(frame):
    if frame in (0, 30):
        return [0, 1, 0, -1, 0, 0, 0, 0, 1, 10, 0, 0]
    if frame == 5:
        return [1, 0, 0, .5, 1, 0, 0, 0, 1, 20, 0, 0]
    return [0, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0]


def snapshot(frame):
    w = world(frame)
    poses = POSES if frame < 10 or frame == 30 else [IDENTITY]
    if frame == 20:
        return dict(frame=frame, time_ns=BASE + frame * STEP, cleared=True,
                    world=w, poses=[], points=[], raw_meshes=[], assets=[])
    clouds = [dict(pose_index=i, positions=[point(compose(w, p), v) for v in POINTS],
                   rgba=[[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255]])
              for i, p in enumerate(poses)]
    meshes = [dict(pose_index=i, affine=compose(w, p),
                   positions=[point(compose(w, p), v) for v in TRIANGLE])
              for i, p in enumerate(poses)]
    assets = []
    for index, kind in enumerate(("glb", "gltf", "obj", "stl")):
        root = compose(w, translate(0, index * 2.5, 2))
        for pose_index, pose in enumerate(poses):
            for node_index, node in enumerate(NODES if index < 2 else [IDENTITY]):
                affine = compose(compose(root, pose), node)
                assets.append(dict(path=f"/world/assets/{kind}", pose_index=pose_index,
                                   node_index=node_index, root=root, node=node,
                                   affine=affine, positions=[point(affine, p) for p in TRIANGLE]))
    boxes, capsules = [], []
    for i in range(3):
        wp = compose(w, poses[min(i, len(poses) - 1)])
        local = compose(wp, translate(0, i, 0))
        half = .1 if i == 0 else .2
        corners = [point(local, [half if n & (1 << a) else -half for a in range(3)])
                   for n in range(8)]
        boxes.append(dict(source_instance=i, affine=local, half_size=half,
                          bounds_min=[min(p[a] for p in corners) for a in range(3)],
                          bounds_max=[max(p[a] for p in corners) for a in range(3)]))
        capsules.append(dict(source_instance=i, affine=local, radius=.25,
                             length=1 if i == 0 else 2, length_ratio=4 if i == 0 else 8))
    first = compose(w, poses[0])
    return dict(frame=frame, time_ns=BASE + frame * STEP, cleared=False,
                pose_override=frame != 12, world=w, poses=poses, points=clouds,
                raw_meshes=meshes, assets=assets, boxes=boxes, capsules=capsules,
                first_pose_line=[point(first, p) for p in [[0, 0, 0], [0, 1, 0]]])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("recording", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    recording = args.recording.resolve(strict=True)
    if not str(args.output.resolve()).startswith("/Volumes/"):
        parser.error("write the oracle to the external SSD")
    source = Path(__file__).resolve().parents[1] / "server/crates/rerun_xr_ingest/src/pose_fixture.rs"
    result = dict(schema=1, synthetic=True, authentic_demo_evidence=False,
                  oracle="independent analytical affine composition; no production decoder",
                  source=str(recording), source_sha256=hashlib.sha256(recording.read_bytes()).hexdigest(),
                  fixture_sha256=hashlib.sha256(source.read_bytes()).hexdigest(),
                  snapshots=[snapshot(f) for f in (0, 5, 8, 10, 12, 20, 30)])
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n")
    print(args.output)


if __name__ == "__main__":
    main()

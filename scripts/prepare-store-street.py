#!/usr/bin/env python3
"""Export an eight-second CC BY 4.0 PandaSet lane crossing for the store reel.

Run with Python 3 and rerun-sdk==0.39.0, pandas==2.3.3. The source is a
revision-pinned mirror of PandaSet by Hesai and Scale AI (Xiao et al., ITSC 2021).
https://arxiv.org/abs/2112.12610
https://creativecommons.org/licenses/by/4.0/
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import gzip
import hashlib
import io
import json
from pathlib import Path
import pickle
import struct
from urllib.request import Request, urlopen
import zipfile
import zlib

import numpy as np
import rerun as rr

SOURCE = ("https://huggingface.co/datasets/georghess/pandaset/resolve/"
          "53f4a13073719592d42a4fbf991e673be2f7cf1e/pandaset.zip")
LIDAR = "pandaset/001/lidar/"
CUBOIDS = "pandaset/001/annotations/cuboids/"
ALLOWED_PICKLE_GLOBALS = {
    ("builtins", "slice"),
    ("numpy", "ndarray"),
    ("numpy", "dtype"),
    ("numpy.core.multiarray", "_reconstruct"),
    ("pandas.core.frame", "DataFrame"),
    ("pandas.core.internals.managers", "BlockManager"),
    ("pandas.core.indexes.base", "_new_Index"),
    ("pandas.core.indexes.base", "Index"),
    ("pandas.core.indexes.range", "RangeIndex"),
}


class ScanUnpickler(pickle.Unpickler):
    def find_class(self, module, name):
        if (module, name) not in ALLOWED_PICKLE_GLOBALS:
            raise pickle.UnpicklingError(f"Unexpected PandaSet class {module}.{name}")
        return super().find_class(module, name)


class ArchiveDirectory(io.RawIOBase):
    """Supply only the ZIP directory and trailer to zipfile."""

    def __init__(self):
        self.start = 44_511_438_146
        self.end = 44_520_528_730
        self.offset = 0
        self.tail = fetch(self.start, self.end)

    def seek(self, offset, whence=0):
        base = {0: 0, 1: self.offset, 2: self.end + 1}[whence]
        self.offset = base + offset
        return self.offset

    def tell(self):
        return self.offset

    def read(self, size=-1):
        if self.offset < self.start:
            raise ValueError("PandaSet archive directory has moved")
        start = self.offset - self.start
        end = len(self.tail) if size < 0 else start + size
        data = self.tail[start:end]
        self.offset += len(data)
        return data


def fetch(start, end):
    request = Request(f"{SOURCE}?slice={start}-{end}", headers={"Range": f"bytes={start}-{end}"})
    for attempt in range(3):
        try:
            with urlopen(request, timeout=45) as response:
                if response.status != 206:
                    raise IOError("PandaSet mirror did not honor the byte range")
                payload = response.read(end - start + 2)
                if len(payload) != end - start + 1:
                    raise IOError("Incomplete PandaSet byte range")
                return payload
        except OSError:
            if attempt == 2:
                raise


def extract(info, raw):
    target = raw / Path(info.filename).name
    if target.is_file() and zlib.crc32(target.read_bytes()) == info.CRC:
        return target
    start = info.header_offset
    data = fetch(start, start + info.compress_size + 1024)
    signature, *_, name_length, extra_length = struct.unpack_from("<4s5H3I2H", data)
    if signature != b"PK\x03\x04" or data[30:30 + name_length].decode() != info.filename:
        raise ValueError(f"Unexpected PandaSet ZIP header for {info.filename}")
    payload_start = 30 + name_length + extra_length
    compressed = data[payload_start:payload_start + info.compress_size]
    if info.compress_type == zipfile.ZIP_STORED:
        value = compressed
    elif info.compress_type == zipfile.ZIP_DEFLATED:
        value = zlib.decompress(compressed, -15)
    else:
        raise ValueError(f"Unsupported PandaSet ZIP compression for {info.filename}")
    if len(value) != info.file_size or zlib.crc32(value) != info.CRC:
        raise ValueError(f"Corrupt PandaSet archive entry {info.filename}")
    target.write_bytes(value)
    return target


def scan_points(path, anchor, radius):
    with gzip.open(path, "rb") as scan:
        columns = ScanUnpickler(scan).load()
    xyz = columns[["x", "y", "z"]].to_numpy() - anchor
    keep = (np.linalg.norm(xyz[:, :2], axis=1) < radius) & (np.abs(xyz[:, 2]) < 11)
    return xyz[keep].astype(np.float32)


def height_colors(xyz):
    weight = np.clip((xyz[:, 2] + 1.8) / 5, 0, 1)[:, None]
    return np.array([91, 168, 206]) + weight * np.array([153, 29, -57])


def recurring_returns(scans):
    """Keep voxels seen at separate instants so the live scans have a fixed reference."""
    cell = .23
    observations = []
    for xyz in scans[::4]:
        pos = np.floor(xyz / cell).astype(np.int32) + 256
        key = (pos[:, 0] << 18) | (pos[:, 1] << 9) | pos[:, 2]
        observations.append(np.unique(key))
    key, count = np.unique(np.concatenate(observations), return_counts=True)
    key = key[count >= 6]
    voxel = np.stack([key >> 18, (key >> 9) & 511, key & 511], axis=1)
    return ((voxel - 255.5) * cell).astype(np.float32)


def write_vehicle_track(destination, raw, archive, poses, timestamps):
    """Export the recording LiDAR trajectory and nearby measured object bounds."""
    cuboid_cache = raw / "cuboids"
    cuboid_cache.mkdir(exist_ok=True)
    frames = range(27, 73)
    entries = [archive.getinfo(f"{CUBOIDS}{frame:02}.pkl.gz") for frame in frames]
    with ThreadPoolExecutor(max_workers=12) as pool:
        files = list(pool.map(lambda entry: extract(entry, cuboid_cache), entries))
    anchor = np.array([poses[40]["position"][axis] for axis in "xyz"])
    cursor = []
    lidar_origin = []
    objects = {}
    for frame, path in zip(frames, files):
        with gzip.open(path, "rb") as stream:
            cuboids = ScanUnpickler(stream).load()
        position = np.array([poses[frame]["position"][axis] for axis in "xyz"]) - anchor
        cursor.append(round((timestamps[frame] - timestamps[0]) * 1e9))
        lidar_origin.append(dict(zip("xyz", position.tolist())))
        for _, box in cuboids[cuboids["cuboids.sensor_id"] == -1].iterrows():
            if box["label"] not in {"Car", "Truck", "Pickup Truck", "Bus", "Motorcycle", "Pedestrian"}:
                continue
            center = np.array([box[f"position.{axis}"] for axis in "xyz"]) - anchor
            if np.linalg.norm(center[:2]) > 43 or np.linalg.norm(center[:2] - position[:2]) > 50:
                continue
            item = objects.setdefault(box["uuid"], {"cursor": [], "center": [], "size": [], "yaw": []})
            item["cursor"].append(cursor[-1])
            item["center"].append(dict(zip("xyz", center.tolist())))
            item["size"].append({axis: float(box[f"dimensions.{axis}"]) for axis in "xyz"})
            item["yaw"].append(float(box["yaw"]))
    reference = 20
    candidates = [track for track in objects.values()
                  if all(value in track["cursor"] for value in cursor[reference:37])]
    def distance_to_lidar(track):
        point = track["center"][track["cursor"].index(cursor[reference])]
        return sum((point[axis] - lidar_origin[reference][axis]) ** 2 for axis in "xy")
    boxes = sorted(candidates, key=distance_to_lidar)[:14]
    if len(boxes) < 8:
        raise ValueError("Insufficient nearby PandaSet cuboids for the annotated pullback")
    result = {"source": SOURCE, "sequence": "001", "trajectory": "lidar/poses.json",
              "cursor": cursor, "lidarOrigin": lidar_origin, "boxes": boxes}
    (destination / "vehicle-track.json").write_text(json.dumps(result, indent=2) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--raw-cache", type=Path, help="Reuse cached PandaSet sequence 001 members")
    parser.add_argument("--reference-map", action="store_true",
                        help="Add repeatedly measured LiDAR returns as a dim reference map")
    parser.add_argument("--vehicle-track-only", action="store_true",
                        help="Write the LiDAR source track and object bounds beside an existing replay package")
    options = parser.parse_args()
    raw = options.raw_cache or options.destination / "raw"
    options.destination.mkdir(parents=True, exist_ok=True)
    raw.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(ArchiveDirectory()) as archive:
        license_path = extract(archive.getinfo("pandaset/001/LICENSE.txt"), options.destination)
        if "Creative Commons Attribution 4.0" not in license_path.read_text():
            raise ValueError("PandaSet sequence 001 is missing its expected attribution license")
        scans = [archive.getinfo(f"{LIDAR}{frame:02}.pkl.gz") for frame in range(80)]
        poses, timestamps = [extract(archive.getinfo(f"{LIDAR}{name}.json"), raw)
                             for name in ("poses", "timestamps")]
        poses = json.loads(poses.read_text())
        timestamps = json.loads(timestamps.read_text())
        if options.vehicle_track_only:
            write_vehicle_track(options.destination, raw, archive, poses, timestamps)
            return
    anchor = np.array([poses[40]["position"][axis] for axis in "xyz"])
    rr.init("pandaset-001-store-reel")
    rr.save(options.destination / "street.rrd")
    rr.log("world", rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
    with ThreadPoolExecutor(max_workers=8) as pool:
        files = list(pool.map(lambda info: extract(info, raw), scans))
    crop = 43 if options.reference_map else 26
    clouds = [scan_points(path, anchor, crop) for path in files]
    if options.reference_map:
        mapped = recurring_returns(clouds)
        rr.log("world/reference_map",
               rr.Points3D(mapped, colors=(height_colors(mapped) * .48).astype(np.uint8), radii=.066),
               static=True)
    for frame, xyz in enumerate(clouds):
        rr.set_time("recording", duration=timestamps[frame] - timestamps[0])
        rr.log("world/lidar", rr.Points3D(xyz, colors=height_colors(xyz).astype(np.uint8), radii=.044))
    stream = rr.get_global_data_recording()
    stream.flush()
    stream.disconnect()
    with (options.destination / "street.rrd").open("rb") as recording:
        recording_sha256 = hashlib.file_digest(recording, "sha256").hexdigest()
    provenance = {
        "source": SOURCE,
        "credits": "PandaSet © Scale AI, Inc. and Hesai Photonics Technology Co., Ltd.",
        "license_file": license_path.name,
        "sequence": "001",
        "changes": ["translated coordinates", f"cropped to {crop} m", "height coloring"]
                   + (["static reference map from repeated returns"] if options.reference_map else []),
        "rrd_sha256": recording_sha256,
    }
    (options.destination / "source.json").write_text(json.dumps(provenance, indent=2) + "\n")


if __name__ == "__main__":
    main()

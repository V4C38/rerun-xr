"""Owned, bounded detector subprocess. stdout is exclusively the wire protocol.

Input: u32 little-endian JSON length, JSON metadata, width*height grayscale bytes.
Output: u32 little-endian JSON length, JSON. One request at a time.
Transforms use row-major T_A_B (B -> A), OpenXR room axes and OpenCV optical axes.
"""
from __future__ import annotations

import contextlib
import json
import math
import struct
import sys

MAX_HEADER = 4096
MAX_PIXELS = 4 * 1024 * 1024


def read_exact(stream, count):
    chunks = bytearray()
    while len(chunks) < count:
        block = stream.read(count - len(chunks))
        if not block:
            raise EOFError("detector input closed")
        chunks.extend(block)
    return bytes(chunks)


def write_message(stream, value):
    encoded = json.dumps(value, allow_nan=False, separators=(",", ":")).encode()
    if len(encoded) > MAX_HEADER:
        raise ValueError("detector reply exceeds bound")
    stream.write(struct.pack("<I", len(encoded)))
    stream.write(encoded)
    stream.flush()


def validate_header(header):
    width, height = header.get("width"), header.get("height")
    if (type(width) is not int or type(height) is not int or not 1 <= width <= 2048
            or not 1 <= height <= 2048 or width * height > MAX_PIXELS):
        raise ValueError("invalid detector image dimensions")
    return width, height


class Detector:
    def __init__(self):
        import cv2
        import numpy as np
        from dimos.perception.fiducial.marker_pose import (
            create_aruco_detector, estimate_marker_pose, marker_reprojection_error,
        )
        from dimos.ar.robot.profiles.unitree_go2 import UNITREE_GO2_PROFILE
        self.cv2, self.np = cv2, np
        self.estimate, self.reprojection = estimate_marker_pose, marker_reprojection_error
        self.profile = UNITREE_GO2_PROFILE
        self.mount = next(m for m in self.profile.fiducial_marker_mounts if m.marker_id == 0)
        if self.profile.fiducial_dictionary != "DICT_APRILTAG_36h11" or abs(self.mount.size_m - .056) > 1e-9:
            raise ValueError("installed Go2 marker profile differs from showcase contract")
        self.detector = create_aruco_detector(self.profile.fiducial_dictionary)
        parameters = self.detector.getDetectorParameters()
        parameters.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
        self.detector.setDetectorParameters(parameters)
        self.base_from_marker = np.asarray(self.mount.T_base_marker, dtype=np.float64)
        import hashlib
        self.profile_hash = hashlib.sha256(json.dumps({
            "dictionary": self.profile.fiducial_dictionary, "marker_id": 0,
            "size_m": self.mount.size_m, "base_from_marker": self.base_from_marker.reshape(-1).tolist(),
        }, sort_keys=True, separators=(",", ":")).encode()).hexdigest()

    def ready(self):
        return {"type": "ready", "version": 1, "dictionary": self.profile.fiducial_dictionary,
                "marker_id": 0, "size_m": self.mount.size_m, "profile_hash": self.profile_hash,
                "base_from_marker": self.base_from_marker.reshape(-1).tolist()}

    def detect(self, header, gray):
        np, cv2 = self.np, self.cv2
        width, height = validate_header(header)
        if len(gray) != width * height:
            raise ValueError("detector payload size differs from dimensions")
        k = np.asarray(header["intrinsics"], dtype=np.float64)
        transform = np.asarray(header["room_from_optical"], dtype=np.float64)
        if k.shape != (4,) or transform.shape != (16,) or not np.isfinite(k).all() or not np.isfinite(transform).all():
            raise ValueError("invalid camera calibration shape or values")
        fx, fy, cx, cy = k
        if fx <= 0 or fy <= 0 or not 0 <= cx < width or not 0 <= cy < height:
            raise ValueError("invalid camera pinhole parameters")
        transform = transform.reshape(4, 4)
        if (not np.allclose(transform[3], [0, 0, 0, 1], atol=1e-6)
                or not np.allclose(transform[:3, :3].T @ transform[:3, :3], np.eye(3), atol=1e-4)
                or abs(np.linalg.det(transform[:3, :3]) - 1) > 1e-4):
            raise ValueError("camera transform must be proper rigid RH optical-to-room")
        result = {"type": "observation", "capture_id": header["capture_id"],
                  "qualified": False, "profile_hash": self.profile_hash}
        for key in ("capture_time_ns", "camera_generation", "calibration_generation",
                    "tracking_generation", "reacquisition_generation", "session_generation"):
            if key in header:
                result[key] = header[key]
        def miss(reason, **quality):
            return {**result, "reason": reason, **quality}
        corners, ids, _ = self.detector.detectMarkers(np.frombuffer(gray, dtype=np.uint8).reshape(height, width))
        if ids is None:
            return miss("no_marker")
        selected = [corner for corner, marker_id in zip(corners, ids.reshape(-1)) if marker_id == 0]
        if len(selected) != 1:
            return miss("duplicate_marker" if selected else "wrong_marker")
        corner = np.asarray(selected[0], dtype=np.float32).reshape(4, 2)
        if np.any(corner < 1) or np.any(corner[:, 0] > width - 2) or np.any(corner[:, 1] > height - 2):
            return miss("clipped_marker")
        edge = float(np.min(np.linalg.norm(corner - np.roll(corner, 1, axis=0), axis=1)))
        if edge < 24:
            return miss("marker_too_small", shortest_edge_px=edge)
        matrix = np.array([[fx, 0, cx], [0, fy, cy], [0, 0, 1]], dtype=np.float64)
        distortion = np.zeros((0, 1), dtype=np.float64)
        pose = self.estimate(corner, self.mount.size_m, matrix, distortion)
        if pose is None:
            return miss("pnp_failed")
        rvec, tvec = pose
        rotation, _ = cv2.Rodrigues(rvec)
        optical_from_marker = np.eye(4)
        optical_from_marker[:3, :3], optical_from_marker[:3, 3] = rotation, tvec.reshape(3)
        if not np.isfinite(optical_from_marker).all() or float(tvec.reshape(3)[2]) <= 0:
            return miss("invalid_pose")
        reprojection = float(self.reprojection(corner, self.mount.size_m, matrix, distortion, rvec, tvec))
        if not math.isfinite(reprojection) or reprojection > 3:
            return miss("reprojection", reprojection_px=reprojection if math.isfinite(reprojection) else None)
        room_from_marker = transform @ optical_from_marker
        room_from_base = room_from_marker @ np.linalg.inv(self.base_from_marker)
        up = np.array([0., 1., 0.])
        tilt = math.acos(float(np.clip(np.dot(room_from_base[:3, 2], up), -1, 1)))
        if tilt > math.radians(20):
            return miss("gravity_tilt", tilt_rad=tilt)
        forward = room_from_base[:3, 0].copy()
        forward[1] = 0
        if np.linalg.norm(forward) < 1e-6:
            return miss("invalid_heading")
        forward /= np.linalg.norm(forward)
        leveled = np.column_stack((forward, np.cross(up, forward), up))
        room_from_base[:3, :3] = leveled
        room_from_base[:3, 3] = room_from_marker[:3, 3] - leveled @ self.base_from_marker[:3, 3]
        return {**result, "qualified": True, "room_from_base": room_from_base.reshape(-1).tolist(),
                "reprojection_px": reprojection, "shortest_edge_px": edge, "tilt_rad": tilt,
                "distance_m": float(np.linalg.norm(tvec)), "corners": corner.reshape(-1).tolist()}


def main():
    output = sys.stdout.buffer
    # Installed modules may log during import. Never corrupt the framing stream.
    with contextlib.redirect_stdout(sys.stderr):
        detector = Detector()
    write_message(output, detector.ready())
    while True:
        try:
            length_bytes = read_exact(sys.stdin.buffer, 4)
        except EOFError:
            return
        length, = struct.unpack("<I", length_bytes)
        if not 1 <= length <= MAX_HEADER:
            raise ValueError("detector header exceeds bound")
        header = json.loads(read_exact(sys.stdin.buffer, length))
        width, height = validate_header(header)
        gray = read_exact(sys.stdin.buffer, width * height)
        with contextlib.redirect_stdout(sys.stderr):
            reply = detector.detect(header, gray)
        write_message(output, reply)


if __name__ == "__main__":
    main()

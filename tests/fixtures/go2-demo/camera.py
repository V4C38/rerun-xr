"""Calibrated actual AprilTag raster fixture; no detection outcomes are injected."""
import cv2
import numpy as np

def synthetic_frame(*, marker_id=0, distance=1., capture=1, translation=(.2, .33, -1.3), view_rotation_deg=(0., 0., 0.)):
    """A real rasterized tag with off-centre K and exact room/camera/mount chain."""
    from dimos.ar.robot.profiles.unitree_go2 import UNITREE_GO2_PROFILE
    mount = next(m for m in UNITREE_GO2_PROFILE.fiducial_marker_mounts if m.marker_id == 0)
    base_from_marker = np.asarray(mount.T_base_marker, dtype=np.float64)
    k = np.array([[1100., 0., 610.], [0., 1070., 450.], [0., 0., 1.]])
    base = np.eye(4)
    base[:3, :3] = np.array([[0., -1., 0.], [0., 0., 1.], [-1., 0., 0.]])
    base[:3, 3] = translation
    optical_marker = np.eye(4)
    view_rotation, _ = cv2.Rodrigues(np.radians(np.asarray(view_rotation_deg, dtype=np.float64)))
    optical_marker[:3, :3] = view_rotation @ np.diag([1., -1., -1.])
    optical_marker[:3, 3] = [.02, -.01, distance]
    room_optical = base @ base_from_marker @ np.linalg.inv(optical_marker)
    half = .056 / 2
    object_points = np.array([[-half, half, 0], [half, half, 0], [half, -half, 0], [-half, -half, 0]], dtype=np.float32)
    rvec, _ = cv2.Rodrigues(optical_marker[:3, :3])
    corners, _ = cv2.projectPoints(object_points, rvec, optical_marker[:3, 3], k, None)
    tag = cv2.aruco.generateImageMarker(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_APRILTAG_36h11), marker_id, 256)
    source = np.array([[0, 0], [255, 0], [255, 255], [0, 255]], dtype=np.float32)
    image = cv2.warpPerspective(tag, cv2.getPerspectiveTransform(source, corners.reshape(4, 2)), (1280, 960), flags=cv2.INTER_NEAREST, borderValue=255)
    header = dict(capture_id=capture, capture_time_ns=10**12 + capture * 200000000,
                  camera_generation=2, calibration_generation=2, tracking_generation=3,
                  reacquisition_generation=4, session_generation=5, width=1280, height=960,
                  intrinsics=[1100., 1070., 610., 450.], room_from_optical=room_optical.reshape(-1).tolist())
    return header, image.tobytes(), base

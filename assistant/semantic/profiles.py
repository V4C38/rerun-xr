"""Dataset-specific vocabulary and capability requirements, never invented data."""
from __future__ import annotations

PINS = {
    "go2": "af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864",
    "arkit": "3460e6d41abaf6f65800d93b99cd9c78f86256f66a4a124acaa9c3275f9222a0",
    "urdf": "8dd5357c769256f3090ff783556ff3177192c2a529d179277b03efc46726859d",
    "mri": "2708bcd418de378be401f97d2b6c41b7956bb672e1f9a61775ccf1e9f4e4233a",
}

SO100_URDF_SHA = "e27681a5f1bd286d896b1a5ad58a63969d1e4792e83d97266ddf4e596606c83a"
UPSTREAM = "https://github.com/rerun-io/rerun/tree/b86ce2e/examples/"

VOCABULARY = {
    "lidar": ("LiDAR", "激光雷达", "laser scanner", "激光扫描", "point cloud", "点云"),
    "robot_body": ("robot", "robot body", "机器人", "机器狗", "Go2"),
    "base_link": ("robot base frame", "机器人坐标系"),
    "color_image": ("camera", "RGB camera", "相机", "摄像头"),
    "global_map": ("global map", "地图", "全局地图"),
    "global_costmap": ("cost map", "navigation cost map", "代价地图"),
    "path": ("recorded path", "路径", "轨迹"),
    "goal": ("goal", "目标"),
    "linear_x": ("commanded forward velocity", "commanded speed", "指令速度"),
    "angular_z": ("commanded turn rate", "转向指令"),
    "x": ("odometry x", "里程计 X"),
    "y": ("odometry y", "里程计 Y"),
    "bed": ("bed", "床"),
    "cabinet": ("cabinet", "柜子", "橱柜"),
    "tv_monitor": ("TV", "monitor", "television", "显示器", "电视"),
    "shelf": ("shelf", "架子", "书架"),
    "table": ("table", "桌子"),
    "chair": ("chair", "椅子"),
    "gripper": ("gripper", "夹爪"),
    "jaw": ("moving jaw", "夹爪活动端"),
    "shoulder": ("shoulder", "肩部"),
    "upper_arm": ("upper arm", "上臂"),
    "lower_arm": ("lower arm", "前臂"),
    "wrist": ("wrist", "腕部"),
    "base": ("base", "底座"),
    "volume": ("MRI volume", "MRI scan", "brain scan", "磁共振", "脑部扫描", "体数据"),
}

KNOWLEDGE = {
    "go2": [
        ("lidar", "LiDAR uses laser measurements to estimate distances. The recorded point cloud is sensor data; it does not establish which objects the robot recognized.",
         "激光雷达使用激光测量估计距离。记录的点云不代表机器人已经识别了其中的物体。",
         "https://www.unitree.com/go2/"),
        ("motion_commands", "Motion commands describe requested movement. Odometry describes estimated observed movement. A difference can indicate poor progress, but does not by itself prove a cause.",
         "运动指令表示期望的运动，里程计表示估计的实际运动。两者不同可能说明进展不足，但不能单独证明原因。",
         "https://docs.ros.org/en/rolling/p/geometry_msgs/msg/Twist.html"),
    ],
    "arkit": [
        ("annotations", "The example contains recorded furniture bounding boxes. A bounding box is an annotation region, not an exact segmentation of every mesh triangle.",
         "此示例包含家具的标注包围框。包围框不等于物体网格的精确分割。",
         "https://github.com/apple-aiml-research/ARKitScenes"),
    ],
    "urdf": [
        ("urdf", "URDF describes robot links and joints. This pinned SO-ARM100 example uses authored synthetic joint animation, not a measured physical grasp.",
         "URDF 描述机器人的连杆和关节。这个固定版本的 SO-ARM100 示例使用合成关节动画，不是实际抓取测量。",
         UPSTREAM + "python/animated_urdf/animated_urdf.py"),
    ],
    "mri": [
        ("volume", "The original scan contains voxel intensities and a spatial transform. Anatomical names require an aligned segmentation; this volume alone does not provide hippocampus labels.",
         "原始扫描包含体素强度和空间变换。解剖名称需要对齐的分割结果；原始体数据本身没有海马标签。",
         UPSTREAM + "python/dicom_mri/dicom_mri.py"),
    ],
}


def identify(source_sha: str, application_id: str, paths, requested="auto"):
    if requested not in ("auto", "generic", *PINS):
        raise ValueError("Unknown semantic specialist profile")
    pinned = next((name for name, sha in PINS.items() if sha == source_sha), None)
    if requested != "auto":
        return requested, pinned == requested
    if pinned:
        return pinned, True
    # Template choice is declared as inferred; it never certifies model identity.
    paths = set(paths)
    if "/world/lidar" in paths and "/plots/odom/x" in paths:
        return "go2", False
    if any("/annotations/box-" in p for p in paths):
        return "arkit", False
    if any("/visual_geometries/" in p for p in paths):
        return "urdf", False
    if "/volume" in paths and "mri" in application_id.lower():
        return "mri", False
    return "generic", False


def aliases(path, profile, *, pinned=True):
    leaf = path.rsplit("/", 1)[-1]
    names = [path, leaf.replace("_", " ")]
    if profile == "arkit" and "/annotations/box-" in path:
        leaf = leaf.rsplit("-", 1)[-1]
    elif profile == "urdf" and "/visual_geometries/" in path:
        leaf = path.split("/visual_geometries/", 1)[1].split("/", 1)[0]
    if profile != "generic":
        names += VOCABULARY.get(leaf, ())
    if not pinned:
        names = [name for name in names if name not in ("brain scan", "脑部扫描")]
    return list(dict.fromkeys(names))


def knowledge(profile, pinned):
    # Authored animation provenance is a fact of the exact pinned example.
    return () if profile == "urdf" and not pinned else KNOWLEDGE.get(profile, ())

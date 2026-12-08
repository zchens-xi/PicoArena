"""Calibrate a fixed sideline camera from the arena's flat origin marker."""

import math

from camera_calibrator import basis_to_euler, build_dashboard_matrix
from room_scan import ScanError, decode_jpeg, vision
from aruco_field import settings, check_field


DICTIONARIES = {"4x4": "DICT_4X4_50", "5x5": "DICT_5X5_50", "6x6": "DICT_6X6_50"}


def calibrate(marker_id, dictionary, size_mm, horizontal_fov, frames, profile=None):
    if profile is not None:
        size_mm, horizontal_fov = settings(profile, marker_id, dictionary)
    if not isinstance(dictionary, str) or dictionary not in DICTIONARIES or not 0 <= marker_id < 50:
        raise ScanError("请选择标定纸上的字典。首版支持打印页上的 0–49 号码。")
    if not isinstance(size_mm, (float, int)) or not 50 <= size_mm <= 2000:
        raise ScanError("请输入黑框外边长（50–2000 毫米）。")
    if not isinstance(horizontal_fov, (float, int)) or not 20 <= horizontal_fov <= 130:
        raise ScanError("请输入当前分辨率和焦段对应的水平视场角（20–130°）。")
    if not isinstance(frames, list) or len(frames) != 3:
        raise ScanError("需要三帧相机画面，请重试。")

    cv2, np = vision()
    if not hasattr(getattr(cv2, "aruco", None), "ArucoDetector"):
        raise ScanError("服务端需要支持 ArUco 的 OpenCV，请按部署文档安装依赖。")
    params = cv2.aruco.DetectorParameters()
    params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
    detector = cv2.aruco.ArucoDetector(
        cv2.aruco.getPredefinedDictionary(getattr(cv2.aruco, DICTIONARIES[dictionary])), params)
    samples, observations = [], []
    shape = None
    for frame in frames:
        image = decode_jpeg(frame, max_width=4096, max_height=4096)
        if shape is not None and shape != image.shape:
            raise ScanError("采集期间分辨率改变，请重试。")
        shape = image.shape
        corners, ids, _ = detector.detectMarkers(image)
        observations.append((corners, ids))
        matches = np.flatnonzero(ids.ravel() == marker_id) if ids is not None else []
        if len(matches) != 1:
            raise ScanError(f"未能稳定识别唯一的 ArUco {marker_id}。请核对编号、字典和纸的可见度。")
        samples.append(corners[matches[0]].reshape(4, 2))

    points = np.median(samples, axis=0).astype(np.float64)
    shortest_edge = float(np.linalg.norm(points - np.roll(points, 1, axis=0), axis=1).min())
    if shortest_edge < 24:
        raise ScanError(f"标定码在画面里太小（最短边 {shortest_edge:.0f} 像素）。请在原位置换大码。")
    if np.linalg.norm(np.asarray(samples) - points, axis=2).max() > 2:
        raise ScanError("三帧里的码角位置不稳定。请固定机位和标定纸后重试。")

    height, width = shape
    focal = width / (2 * math.tan(math.radians(horizontal_fov) / 2))
    vertical_fov = math.degrees(2 * math.atan(height / (2 * focal)))
    if vertical_fov < 15:
        raise ScanError("当前画幅对应的垂直视场角过小。")
    intrinsics = np.array([[focal, 0, width / 2], [0, focal, height / 2], [0, 0, 1.]])
    half = size_mm / 2000
    # OpenCV object coordinates are (arena X, arena Z, arena Y).
    # The top of the print follows arena +Z, and the origin is the black square's center.
    square = np.array([[-half, half, 0], [half, half, 0], [half, -half, 0], [-half, -half, 0]])
    _, rotations, translations, _ = cv2.solvePnPGeneric(
        square, points, intrinsics, None, flags=cv2.SOLVEPNP_IPPE_SQUARE)
    candidates = []
    for rvec, tvec in zip(rotations, translations):
        rotation = cv2.Rodrigues(rvec)[0]
        center = -rotation.T @ tvec.ravel()
        depths = (square @ rotation.T + tvec.ravel())[:, 2]
        if center[2] <= 0 or depths.min() <= 0:
            continue
        projected, _ = cv2.projectPoints(square, rvec, tvec, intrinsics, None)
        rms = float(np.sqrt(np.mean(np.sum((projected.reshape(4, 2) - points) ** 2, axis=1))))
        if math.isfinite(rms):
            candidates.append((rms, center, rotation))
    candidates.sort(key=lambda candidate: candidate[0])
    if not candidates or candidates[0][0] > 2:
        raise ScanError("无法得到可信机位。请核对视场角，确认纸平贴地面、镜头未使用鱼眼模式。")
    rms, center, rotation = candidates[0]
    if len(candidates) > 1:
        other_rms, other_center, _ = candidates[1]
        if other_rms - rms < .25 and np.linalg.norm(other_center - center) > .15:
            raise ScanError("这个码的画面不足以区分两个机位解。请在原位置换大码后重试。")

    pos = center[[0, 2, 1]].tolist()
    right, down, forward = rotation[:, [0, 2, 1]]
    pitch, yaw, roll = basis_to_euler(right, -down, forward)
    result = {
        "ok": True, "method": "aruco-origin", "width": width, "height": height,
        "matrix": build_dashboard_matrix(pos, pitch, yaw, roll, vertical_fov, width / height),
        "unity": dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll", "fov"),
                          [*pos, pitch, yaw, roll, vertical_fov])),
        "rmsPx": rms, "markerEdgePx": shortest_edge,
    }
    verification = check_field(result, profile, observations, np)
    return {**result, "verification": verification, "deployable": verification["status"] == "verified",
            "quality": "FIELD_VERIFIED" if verification["status"] == "verified" else "PREVIEW_ONLY"}

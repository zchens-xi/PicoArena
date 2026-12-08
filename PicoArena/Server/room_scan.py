"""Find a fixed camera in the arena using photos with PICO-tracked camera poses."""

from __future__ import annotations

import base64
import binascii
import math
from dataclasses import dataclass, field
from functools import lru_cache
from itertools import combinations
from typing import Any
from uuid import uuid4

from camera_calibrator import basis_to_euler, build_dashboard_matrix


MAX_KEYFRAMES = 36
MIN_KEYFRAMES = 4
MAX_IMAGE_BYTES = 384 * 1024


class ScanError(ValueError):
    pass


@lru_cache(maxsize=1)
def vision():
    try:
        import cv2
        import numpy as np
    except ImportError as exc:
        raise ScanError("扫场标定需要 OpenCV，请按部署文档安装可选依赖。") from exc
    return cv2, np


@dataclass(frozen=True)
class Features:
    width: int
    height: int
    points: Any
    descriptors: Any


@dataclass(frozen=True)
class Keyframe:
    features: Features
    camera: Any
    rotation: Any
    center: Any
    projection: Any


@dataclass(frozen=True)
class RoomMap:
    points: Any
    descriptors: Any
    views: Any
    map_id: str = field(default_factory=lambda: uuid4().hex)


def _number_array(value, size, name):
    _, np = vision()
    if not isinstance(value, list) or len(value) != size:
        raise ScanError(f"无效的{name}。")
    try:
        array = np.asarray(value, dtype=np.float64)
    except (TypeError, ValueError, OverflowError) as exc:
        raise ScanError(f"无效的{name}。") from exc
    if array.shape != (size,) or not np.isfinite(array).all():
        raise ScanError(f"无效的{name}。")
    return array


def decode_jpeg(encoded, max_width=1600, max_height=1200):
    cv2, np = vision()
    if not isinstance(encoded, str) or len(encoded) > (MAX_IMAGE_BYTES * 4 // 3 + 4):
        raise ScanError("扫场图像必须为 384 KB 以内的 JPEG。")
    try:
        jpeg = base64.b64decode(encoded, validate=True)
    except (ValueError, binascii.Error) as exc:
        raise ScanError("无效的扫场 JPEG。") from exc
    if len(jpeg) > MAX_IMAGE_BYTES or not jpeg.startswith(b"\xff\xd8"):
        raise ScanError("无效的扫场 JPEG。")

    # Check the JPEG dimensions before decoding, so a small request cannot allocate a huge image.
    cursor = 2
    while cursor + 4 <= len(jpeg) and jpeg[cursor] == 0xff:
        marker = jpeg[cursor + 1]
        length = int.from_bytes(jpeg[cursor + 2:cursor + 4], "big")
        if length < 2 or cursor + 2 + length > len(jpeg):
            break
        if marker in (0xc0, 0xc1, 0xc2):
            height = int.from_bytes(jpeg[cursor + 5:cursor + 7], "big")
            width = int.from_bytes(jpeg[cursor + 7:cursor + 9], "big")
            if length < 8 or not (160 <= width <= max_width and 120 <= height <= max_height):
                raise ScanError("扫场 JPEG 尺寸不受支持。")
            break
        if marker == 0xda:
            raise ScanError("缺少 JPEG 尺寸。")
        cursor += 2 + length
    else:
        raise ScanError("缺少 JPEG 尺寸。")
    if marker not in (0xc0, 0xc1, 0xc2):
        raise ScanError("缺少 JPEG 尺寸。")
    image = cv2.imdecode(np.frombuffer(jpeg, dtype=np.uint8), cv2.IMREAD_GRAYSCALE | cv2.IMREAD_IGNORE_ORIENTATION)
    if image is None or image.shape != (height, width):
        raise ScanError("无法解码扫场 JPEG。")
    return image


def _features(encoded):
    cv2, _ = vision()
    image = decode_jpeg(encoded)
    height, width = image.shape
    keypoints, descriptors = cv2.SIFT_create(nfeatures=1500).detectAndCompute(image, None)
    if descriptors is None or len(keypoints) < 45:
        raise ScanError("画面特征太少，请对准有清晰纹理的固定物体，避开纯白墙或运动物体。")
    return Features(width, height, np.array([keypoint.pt for keypoint in keypoints]), descriptors)


def make_keyframe(body):
    cv2, np = vision()
    center = _number_array(body.get("position"), 3, "相机位置")
    quaternion = _number_array(body.get("rotation"), 4, "相机朝向")
    fx, fy, cx, cy = _number_array(body.get("intrinsics"), 4, "相机内参")
    norm = np.linalg.norm(quaternion)
    if not .97 < norm < 1.03 or np.linalg.norm(center) > 150:
        raise ScanError("头显相机位姿不可靠。")
    features = _features(body.get("image"))
    if not (.20 * features.width < fx < 3 * features.width
            and .20 * features.height < fy < 5 * features.height
            and 0 <= cx <= features.width and 0 <= cy <= features.height):
        raise ScanError("头显相机内参与图像尺寸不匹配。")

    qx, qy, qz, qw = quaternion / norm
    angle = 2 * math.atan2(np.linalg.norm([qx, qy, qz]), qw)
    axis = np.array([qx, qy, qz])
    axis_norm = np.linalg.norm(axis)
    camera_to_arena = cv2.Rodrigues(axis * (angle / axis_norm) if axis_norm > 1e-8 else axis)[0]
    # Unity uses Y-up in world and camera space. OpenCV is Y-down in both.
    flip_y = np.diag([1., -1., 1.])
    center = flip_y @ center
    rotation = flip_y @ camera_to_arena.T @ flip_y
    camera = np.array([[fx, 0., cx], [0., fy, cy], [0., 0., 1.]])
    projection = camera @ np.column_stack((rotation, -rotation @ center))
    return Keyframe(features, camera, rotation, center, projection)


def can_finish(frames):
    _, np = vision()
    return len(frames) >= MIN_KEYFRAMES and max(
        (np.linalg.norm(a.center - b.center) for a, b in combinations(frames, 2)), default=0
    ) >= .45


def _matched_tracks(target, frames):
    cv2, _ = vision()
    matcher = cv2.BFMatcher(cv2.NORM_L2)
    tracks = {}
    for index, frame in enumerate(frames):
        candidates = matcher.knnMatch(target.descriptors, frame.features.descriptors, k=2)
        reverse = {match.queryIdx: match.trainIdx
                   for match in matcher.match(frame.features.descriptors, target.descriptors)}
        for pair in candidates:
            if len(pair) != 2:
                continue
            first, second = pair
            if first.distance >= .74 * second.distance or reverse.get(first.trainIdx) != first.queryIdx:
                continue
            tracks.setdefault(first.queryIdx, []).append((index, frame.features.points[first.trainIdx]))
    return tracks


def _triangulate(track, frames):
    cv2, np = vision()
    pairs = []
    for (i, point_a), (j, point_b) in combinations(track, 2):
        frame_a, frame_b = frames[i], frames[j]
        baseline = float(np.linalg.norm(frame_a.center - frame_b.center))
        if .20 <= baseline <= 6:
            pairs.append((baseline, i, j, point_a, point_b))
    for _, i, j, point_a, point_b in sorted(pairs, key=lambda pair: pair[0], reverse=True)[:4]:
        a, b = frames[i], frames[j]
        homogeneous = cv2.triangulatePoints(a.projection, b.projection, point_a.reshape(2, 1),
                                            point_b.reshape(2, 1))[:, 0]
        if abs(homogeneous[3]) < 1e-8:
            continue
        point = homogeneous[:3] / homogeneous[3]
        ra, rb = point - a.center, point - b.center
        if np.linalg.norm(np.cross(ra, rb)) < .020 * np.linalg.norm(ra) * np.linalg.norm(rb):
            continue
        support = 0
        for index, uv in track:
            projection = frames[index].projection @ np.append(point, 1.)
            if .25 < projection[2] < 25 and np.linalg.norm(projection[:2] / projection[2] - uv) < 4:
                support += 1
        if support >= max(3, math.ceil(len(track) * .6)):
            return point
    return None


def build_map(frames):
    _, np = vision()
    if not can_finish(frames):
        raise ScanError("请继续从不同站位扫场，需要至少约半米的移动。")

    # A new reference every three frames covers rooms with little overlap between distant views.
    landmarks = {}
    for index in range(0, len(frames), 3):
        reference = frames[index].features
        first = max(0, index - 4)
        neighbors = frames[first:min(len(frames), index + 5)]
        tracks = _matched_tracks(reference, neighbors)
        for feature, track in tracks.items():
            if len(track) < 3:
                continue
            point = _triangulate(track, neighbors)
            if point is None:
                continue
            cell = tuple(np.rint(point / .035).astype(int))
            previous = landmarks.get(cell)
            if previous is None or len(track) > previous[0]:
                landmarks[cell] = (len(track), point, reference.descriptors[feature])
    if len(landmarks) < 32:
        raise ScanError("可重建的固定特征不足。请从不同位置重复扫到同一片墙角、门框或固定物体。")
    selected = sorted(landmarks.values(), key=lambda item: -item[0])[:6000]
    _, points, descriptors = zip(*selected)
    return RoomMap(np.asarray(points), np.asarray(descriptors), np.array([frame.center for frame in frames]))


def import_spatial_mesh(points, views):
    _, np = vision()
    if not isinstance(points, list) or len(points) % 3 or not 96 <= len(points) <= 18000:
        raise ScanError("空间网格点数不足或超出范围，请继续扫场。")
    if not isinstance(views, list) or len(views) % 3 or not 3 <= len(views) <= 240:
        raise ScanError("缺少有效的头显采集位置。")
    vertices = _number_array(points, len(points), "空间网格").reshape(-1, 3)
    positions = _number_array(views, len(views), "采集位置").reshape(-1, 3)
    if np.max(np.abs(vertices)) > 150 or np.max(np.abs(positions)) > 150:
        raise ScanError("空间网格超出场地坐标范围。")
    return RoomMap(vertices * [1, -1, 1], None, positions * [1, -1, 1])


def _intrinsics(width, height, focal):
    _, np = vision()
    return np.array([[focal, 0., width / 2], [0., focal, height / 2], [0., 0., 1.]])


def _project(points, rvec, tvec, camera):
    cv2, _ = vision()
    return cv2.projectPoints(points, rvec, tvec, camera, None)[0].reshape(-1, 2)


def _fit_fixed_camera(points, pixels, width, height):
    cv2, np = vision()
    threshold = max(3., width / 260)
    rng = np.random.default_rng(397)
    permutation = rng.permutation(len(points))
    validation = permutation[::4]
    train = permutation[np.arange(len(permutation)) % 4 != 0]
    x, y = points[train], pixels[train]
    best = None
    for ratio in np.geomspace(.38, 2.2, 14):
        focal = float(width * ratio)
        camera = _intrinsics(width, height, focal)
        ok, rvec, tvec, matches = cv2.solvePnPRansac(x, y, camera, None, iterationsCount=240,
                                                     reprojectionError=threshold, flags=cv2.SOLVEPNP_EPNP)
        if not ok or matches is None or len(matches) < 18:
            continue
        inliers = matches[:, 0]
        rvec, tvec = cv2.solvePnPRefineLM(x[inliers], y[inliers], camera, None, rvec, tvec)
        errors = np.linalg.norm(_project(x, rvec, tvec, camera) - y, axis=1)
        key = (np.count_nonzero(errors <= threshold), -float(np.median(errors)))
        if best is None or key > best[0]:
            best = key, focal, rvec, tvec, errors
    if best is None:
        raise ScanError("没有找到足够一致的机位匹配。请补扫摄像机能看见的墙角、门框或固定物体。")

    _, focal, rvec, tvec, errors = best
    # Refine one centered focal length without adding distortion parameters the renderer cannot represent.
    for step in (.08, .04, .02, .01, .005, .002):
        inliers = np.flatnonzero(errors <= threshold * 1.15)
        if len(inliers) < 18:
            break
        candidates = []
        for factor in (1 - step, 1., 1 + step):
            test_focal = focal * factor
            camera = _intrinsics(width, height, test_focal)
            r, t = cv2.solvePnPRefineLM(x[inliers], y[inliers], camera, None, rvec.copy(), tvec.copy())
            e = np.linalg.norm(_project(x, r, t, camera) - y, axis=1)
            loss = np.mean(np.minimum(e, threshold * 1.6) ** 2)
            candidates.append((loss, test_focal, r, t, e))
        _, focal, rvec, tvec, errors = min(candidates, key=lambda item: item[0])

    camera = _intrinsics(width, height, focal)
    rotation = cv2.Rodrigues(rvec)[0]
    depths = (points @ rotation.T + tvec.reshape(3))[:, 2]
    errors = np.linalg.norm(_project(points, rvec, tvec, camera) - pixels, axis=1)
    valid = (errors <= threshold * 1.5) & (depths > .15)
    holdout = valid[validation]
    if np.count_nonzero(valid) < 24 or np.mean(valid) < .46 or np.count_nonzero(holdout) < 7 or np.mean(holdout) < .52:
        raise ScanError("独立核对点误差过大，未采用该机位。请确保摄像机镜头固定并补扫重合区域。")
    accepted_points = points[valid]
    spread = np.linalg.svd(accepted_points - accepted_points.mean(axis=0), compute_uv=False) / math.sqrt(len(accepted_points))
    extent = np.ptp(pixels[valid], axis=0)
    if min(extent / [width, height]) < .20 or spread[-1] < .055:
        raise ScanError("匹配点太集中或都在同一面墙上。请补扫带深度差的墙角、门框或固定物体。")
    verification = errors[validation][holdout]
    rms = float(np.sqrt(np.mean(verification**2)))
    return rotation, tvec.reshape(3), focal, int(np.count_nonzero(valid)), len(verification), rms


def locate_camera(encoded, room_map):
    if room_map.descriptors is None:
        raise ScanError("当前地图只有空间网格。场边画面自动对齐还需要头显 RGB 特征。")
    cv2, np = vision()
    target = _features(encoded)
    matcher = cv2.BFMatcher(cv2.NORM_L2)
    candidates = matcher.knnMatch(target.descriptors, room_map.descriptors, k=2)
    reverse = {match.queryIdx: match.trainIdx
               for match in matcher.match(room_map.descriptors, target.descriptors)}
    pairs = [(room_map.points[pair[0].trainIdx], target.points[pair[0].queryIdx])
             for pair in candidates if len(pair) == 2 and pair[0].distance < .78 * pair[1].distance
             and reverse.get(pair[0].trainIdx) == pair[0].queryIdx]
    if len(pairs) < 32:
        raise ScanError("共同的有效 3D 特征不足。请从不同站位补扫摄像机画面里的固定结构。")
    points, pixels = (np.asarray(items, dtype=np.float64) for items in zip(*pairs))
    rotation, translation, focal, count, checked, rms = _fit_fixed_camera(points, pixels, target.width, target.height)
    return _camera_solution(rotation, translation, focal, target.width, target.height, count, checked, rms)


def _fit_marked_camera(points, pixels, width, height):
    cv2, np = vision()

    def evaluate(focal):
        intrinsics = _intrinsics(width, height, focal)
        try:
            ok, rvec, tvec = cv2.solvePnP(points, pixels, intrinsics, None, flags=cv2.SOLVEPNP_SQPNP)
            if not ok:
                return None
            rvec, tvec = cv2.solvePnPRefineLM(points, pixels, intrinsics, None, rvec, tvec)
        except cv2.error:
            return None
        rotation = cv2.Rodrigues(rvec)[0]
        if np.min((points @ rotation.T + tvec.reshape(3))[:, 2]) <= .1:
            return None
        errors = _project(points, rvec, tvec, intrinsics) - pixels
        return float(np.mean(np.sum(errors ** 2, axis=1))), focal, rvec, tvec

    best = None
    for ratios in (np.geomspace(.32, 2.5, 19), (.94, .97, 1., 1.03, 1.06), (.985, 1., 1.015), (.995, 1., 1.005)):
        base = width if best is None else best[1]
        for ratio in ratios:
            trial = evaluate(float(base * ratio))
            if trial and (best is None or trial[0] < best[0]):
                best = trial
        if best is None:
            raise ScanError("选点无法解算机位。请核对对应关系并选取不同深度的结构。")
    return best


def locate_marked_camera(body, room_map):
    cv2, np = vision()
    width, height = body.get("width"), body.get("height")
    indices, pixels = body.get("indices"), body.get("pixels")
    if type(width) is not int or type(height) is not int or not (160 <= width <= 1920 and 120 <= height <= 1440):
        raise ScanError("标定画面尺寸无效。")
    if (not isinstance(indices, list) or not 8 <= len(indices) <= 18
            or any(type(i) is not int or not 0 <= i < len(room_map.points) for i in indices)
            or len(set(indices)) != len(indices) or not isinstance(pixels, list) or len(pixels) != len(indices)):
        raise ScanError("请选取 8–18 对不同的点云点和画面点。")
    points = room_map.points[indices].astype(np.float64)
    pixels = np.asarray([_number_array(p, 2, "画面点") for p in pixels])
    if np.any(pixels < 0.) or np.any(pixels > [width, height]) or len(np.unique(pixels, axis=0)) != len(pixels):
        raise ScanError("请把标定点选在画面范围内，每个位置只选一次。")
    spread = np.linalg.svd(points - points.mean(axis=0), compute_uv=False) / math.sqrt(len(points))
    if spread[-1] < .05 or min(np.ptp(pixels, axis=0) / [width, height]) < .23:
        raise ScanError("选点集中在小区域或同一平面。请加入近处和远处、不同高度的固定角点。")

    errors = []
    for index in range(len(points)):
        keep = np.arange(len(points)) != index
        _, focal, rvec, tvec = _fit_marked_camera(points[keep], pixels[keep], width, height)
        estimated = _project(points[index:index + 1], rvec, tvec, _intrinsics(width, height, focal))[0]
        errors.append(float(np.linalg.norm(estimated - pixels[index])))
    holdout = math.sqrt(sum(value * value for value in errors) / len(errors))
    mse, focal, rvec, tvec = _fit_marked_camera(points, pixels, width, height)
    worst = int(np.argmax(errors)) + 1
    if holdout > max(7, width * .016) or max(errors) > max(12, width * .032) or math.sqrt(mse) > max(4, width * .010):
        raise ScanError(f"第 {worst} 对点的复核误差最大（{errors[worst - 1]:.1f} px）。请核对选点和画面焦段。")
    result = _camera_solution(cv2.Rodrigues(rvec)[0], tvec.reshape(3), focal, width, height,
                              len(points), len(errors), holdout)
    result["method"] = "pico-room-marked"
    result["projected"] = _project(points, rvec, tvec, _intrinsics(width, height, focal)).round(2).tolist()
    return result


def _camera_solution(rotation, translation, focal, width, height, count, checked, rms):
    _, np = vision()
    flip_y = np.diag([1., -1., 1.])
    center = flip_y @ (-rotation.T @ translation)
    axes = flip_y @ rotation.T @ flip_y
    pitch, yaw, roll = basis_to_euler(*[tuple(axes[:, i]) for i in range(3)])
    fov = math.degrees(2 * math.atan(height / (2 * focal)))
    if not (12 <= fov <= 110 and np.linalg.norm(center) < 150):
        raise ScanError("解出的镜头参数超出可用范围。请用普通广角镜头，避免鱼眼或数字变焦。")
    matrix = build_dashboard_matrix(tuple(center), pitch, yaw, roll, fov, width / height)
    return {
        "ok": True,
        "method": "pico-room-scan",
        "width": width,
        "height": height,
        "matrix": matrix,
        "cameraToArena": np.column_stack((axes, center)).tolist(),
        "horizontalFov": math.degrees(2 * math.atan(width / (2 * focal))),
        "unity": dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll", "fov"),
                          [float(v) for v in center] + [pitch, yaw, roll, fov])),
        "quality": "GOOD",
        "roomScanPoints": count,
        "roomScanCheckPoints": checked,
        "rmsPx": round(rms, 2),
    }

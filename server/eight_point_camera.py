"""Metric manual eight-point camera calibration for the sideline dashboard.

Four measured (X,Z) floor positions in Unity metres define the reference frame.
Each upper mark has its corresponding floor X,Z and one common measured Y.
The two sets of image observations must be picked independently from the camera
image. The operator supplies horizontal FOV for this unchanged video mode.
"""
from __future__ import annotations

import math
import itertools

from camera_calibrator import (
    _cross3, _dot3, _norm3, _solve_linear_system, _unit3, basis_to_euler,
    build_dashboard_matrix, euler_to_basis, project_pinhole,
)

METHOD = "8-point-shared-height"


class CalibrationError(ValueError):
    """ValueError carrying machine-readable hints for the dashboard."""

    def __init__(self, message, detail=None):
        super().__init__(message)
        self.detail = detail or {}


def _number(value, lower, upper, message):
    if type(value) not in (int, float) or not lower <= value <= upper:
        raise ValueError(message)
    return float(value)


def _pairs(value, lower, upper, label):
    if not isinstance(value, list) or len(value) != 4:
        raise ValueError(f"{label}必须包含四组坐标。")
    points = []
    for pair in value:
        if not isinstance(pair, list) or len(pair) != 2:
            raise ValueError(f"{label}必须包含四组二维坐标。")
        points.append(tuple(_number(v, lower, upper, f"{label}坐标超出范围。") for v in pair))
    return points


def _check_quad(points, min_edge, min_turn, label):
    edges = [(b[0] - a[0], b[1] - a[1]) for a, b in zip(points, points[1:] + points[:1])]
    lengths = [math.hypot(*edge) for edge in edges]
    turns = [(a[0] * b[1] - a[1] * b[0]) / max(1e-12, la * lb)
             for a, b, la, lb in zip(edges, edges[1:] + edges[:1], lengths, lengths[1:] + lengths[:1])]
    if min(lengths) < min_edge or not (min(turns) > min_turn or max(turns) < -min_turn):
        raise ValueError(f"{label}过近、接近共线或顺序交叉，请按 A、B、C、D 绕场顺序重选。")
    return 1 if turns[0] > 0 else -1


def _floor_pose(world, image, fx, fy):
    """Initialize a Unity pose from a physically scaled, calibrated floor homography."""
    cx = sum(p[0] for p in world) / 4
    cz = sum(p[1] for p in world) / 4
    rows, vals = [], []
    for (x, z), (u, v) in zip(world, image):
        x, z = x - cx, z - cz
        a, b = (u - .5) / fx, (v - .5) / fy
        rows.extend([[x, z, 1., 0., 0., 0., -a*x, -a*z],
                     [0., 0., 0., x, z, 1., -b*x, -b*z]])
        vals.extend([a, b])
    h = _solve_linear_system(rows, vals)
    if h is None:
        return None
    col_x = (h[0], h[3], h[6])
    col_z = (h[1], h[4], h[7])
    scale = (_norm3(col_x) + _norm3(col_z)) / 2
    if scale < 1e-9:
        return None
    vx = _unit3(col_x)
    along_x = _dot3(vx, col_z)
    vz = _unit3(tuple(a - along_x*b for a, b in zip(col_z, vx)))
    if _norm3(vz) < .5:
        return None
    # Camera coordinates used by the homography are right/down/forward
    # (left-handed in Unity transform space), so Y-column is X × Z.
    vy = _cross3(vx, vz)
    right = (vx[0], vy[0], vz[0])
    up = (-vx[1], -vy[1], -vz[1])
    forward = (vx[2], vy[2], vz[2])
    translation = (h[2]/scale, h[5]/scale, 1./scale)
    pos = (cx - _dot3(vx, translation), -_dot3(vy, translation), cz - _dot3(vz, translation))
    return [*pos, *basis_to_euler(right, up, forward)]


def _refine(init, corners, observed, fx, fy, width, height):
    """Six-DoF Levenberg damping with fixed lens model and all observations weighted equally."""
    def evaluate(pose):
        basis = euler_to_basis(*pose[3:])
        projected = [project_pinhole(p, pose[:3], *basis, fx, fy) for p in corners]
        if any(p is None for p in projected):
            return None, None
        errors = []
        for (u, v, _), (x, y) in zip(projected, observed):
            errors.extend(((u - x) * width, (v - y) * height))
        return errors, projected

    fit = init
    err, projected = evaluate(fit)
    if err is None:
        return None
    score = sum(e * e for e in err)
    damping = .01
    steps = [1e-5] * 3 + [1e-4] * 3
    for _ in range(50):
        if score < 1e-14:
            break
        jac = []
        for i, step in enumerate(steps):
            perturbed = fit[:]
            perturbed[i] += step
            nxt, _ = evaluate(perturbed)
            if nxt is None:
                return None
            jac.append([(a - b) / step for a, b in zip(nxt, err)])
        normal = [[sum(a * b for a, b in zip(x, y)) for y in jac] for x in jac]
        rhs = [-sum(a * b for a, b in zip(x, err)) for x in jac]
        for i in range(6):
            normal[i][i] += damping * max(1., normal[i][i])
        delta = _solve_linear_system(normal, rhs)
        if delta is None:
            break
        trial = [a + b for a, b in zip(fit, delta)]
        if all(math.isfinite(v) and abs(v) < 3600 for v in trial) and trial[1] > .03:
            nxt, pts = evaluate(trial)
            if nxt is not None:
                cost = sum(e * e for e in nxt)
                if cost < score:
                    converged = score - cost < 1e-10
                    fit, err, projected, score = trial, nxt, pts, cost
                    damping = max(1e-9, damping * .3)
                    if converged:
                        break
                    continue
        damping *= 8
        if damping > 1e8:
            break
    return fit, projected, [math.hypot(err[i], err[i+1]) for i in range(0, len(err), 2)]


def _height_seed(pose, hfov, aspect, floor, top, width):
    """Estimate the common marker height from the upper clicks for one lens guess."""
    fx = .5 / math.tan(math.radians(hfov) / 2)
    fy = fx * aspect
    right, up, forward = euler_to_basis(*pose[3:6])
    pos = pose[:3]
    heights = []
    for (x, z), (u, v) in zip(floor, top):
        dx, dz = x - pos[0], z - pos[2]
        ay = dx * up[0] - pos[1] * up[1] + dz * up[2]
        az = dx * forward[0] - pos[1] * forward[1] + dz * forward[2]
        q = (0.5 - v) / fy
        den = up[1] - q * forward[1]
        if abs(den) < 1e-9:
            continue
        height = (q * az - ay) / den
        if not math.isfinite(height) or not .15 <= height <= 5:
            continue
        projected = project_pinhole((x, height, z), pos, right, up, forward, fx, fy)
        if projected is None or abs(projected[0] - u) * width > max(24.0, width * .06):
            continue
        heights.append(height)
    if not heights:
        return 1.5
    heights.sort()
    return heights[len(heights) // 2]


def _refine_free(init, floor, observed, width, height, aspect, *, omit=None):
    """Jointly refine pose, horizontal FOV and shared marker height."""
    fit = list(init)

    def evaluate(pose):
        hfov, marker_height = pose[6], pose[7]
        if not 20. <= hfov <= 125. or not .15 <= marker_height <= 5.:
            return None, None
        basis = euler_to_basis(*pose[3:6])
        fx = .5 / math.tan(math.radians(hfov) / 2)
        fy = fx * aspect
        corners = [(x, 0., z) for x, z in floor] + [(x, marker_height, z) for x, z in floor]
        projected = [project_pinhole(p, pose[:3], *basis, fx, fy) for p in corners]
        if any(p is None for p in projected):
            return None, None
        errors = []
        for (u, v, _), (x, y) in zip(projected, observed):
            errors.extend(((u - x) * width, (v - y) * height))
        if omit is not None:
            # Diagnostic fits only. Never save a seven-point solution.
            errors[2*omit:2*omit+2] = [0., 0.]
        return errors, projected

    err, projected = evaluate(fit)
    if err is None:
        return None
    score = sum(e * e for e in err)
    damping = .01
    steps = [1e-5] * 3 + [1e-4] * 3 + [1e-4, 1e-4]
    for _ in range(60):
        if score < 1e-14:
            break
        jac = []
        for i, step in enumerate(steps):
            perturbed = fit[:]
            perturbed[i] += step
            nxt, _ = evaluate(perturbed)
            if nxt is None:
                return None
            jac.append([(a - b) / step for a, b in zip(nxt, err)])
        normal = [[sum(a * b for a, b in zip(x, y)) for y in jac] for x in jac]
        rhs = [-sum(a * b for a, b in zip(x, err)) for x in jac]
        for i in range(8):
            normal[i][i] += damping * max(1., normal[i][i])
        delta = _solve_linear_system(normal, rhs)
        if delta is None:
            break
        trial = [a + b for a, b in zip(fit, delta)]
        if all(math.isfinite(v) and abs(v) < 3600 for v in trial) and trial[1] > .03:
            nxt, pts = evaluate(trial)
            if nxt is not None:
                cost = sum(e * e for e in nxt)
                if cost < score:
                    converged = score - cost < 1e-10
                    fit, err, projected, score = trial, nxt, pts, cost
                    damping = max(1e-9, damping * .3)
                    if converged:
                        break
                    continue
        damping *= 8
        if damping > 1e8:
            break
    return fit, projected, [math.hypot(err[i], err[i + 1]) for i in range(0, len(err), 2)]


def _solve_auto(floor, bottom, top, width, height, aspect):
    """Find pose, focal length and marker height using only the eight clicks."""
    best = None
    best_rms = float("inf")
    # Ground corners alone cannot pin the lens; the upper clicks disambiguate it.
    for hfov in (25., 32., 39., 46., 53., 60., 67., 74., 81., 88., 95., 102., 109., 116., 123.):
        fx = .5 / math.tan(math.radians(hfov) / 2)
        fy = fx * aspect
        seed = _floor_pose(floor, bottom, fx, fy)
        if seed is None or not all(math.isfinite(v) for v in seed):
            continue
        if seed[1] <= .03 or abs(seed[0]) > 60 or abs(seed[2]) > 60 or seed[1] > 25:
            continue
        marker_height = _height_seed(seed, hfov, aspect, floor, top, width)
        refined = _refine_free([*seed, hfov, marker_height], floor, bottom + top, width, height, aspect)
        if refined is None:
            continue
        pose, projection, errs = refined
        rms = math.sqrt(sum(e * e for e in errs) / len(errs))
        if rms < best_rms:
            best_rms = rms
            best = (pose[:6], projection, errs, pose[6], pose[7])
    return best


def _diagnose_fit(initial, floor, observed, order, errs, width, height, rms, rms_limit, max_limit):
    """Compare leave-one-out fits with pairing fixed, reporting original click indices."""
    top_errors = [0.] * 4
    for corner, click in enumerate(order):
        top_errors[click] = errs[4 + corner]
    result = dict(bottomPx=[round(v, 2) for v in errs[:4]],
                  topPx=[round(v, 2) for v in top_errors], topClickByCorner=list(order),
                  badBottom=[], badTop=[], reason="joint_mismatch")
    candidates = []
    for i in range(8):
        trial = _refine_free(initial, floor, observed, width, height, width / height, omit=i)
        if trial is not None:
            residuals = trial[2]
            candidates.append((math.sqrt(sum(v*v for v in residuals) / 7), max(residuals), i))
    # A large residual can be caused by another point. Suggest an individual edit
    # only if one omission clearly stands out and the other seven are consistent.
    if len(candidates) == 8:
        candidates.sort()
        best, worst, i = candidates[0]
        if (best <= rms_limit and worst <= max_limit and best < .5*rms
                and best < .65*candidates[1][0]):
            result["reason"] = "single_point"
            if i < 4:
                result["badBottom"] = [i]
            else:
                result["badTop"] = [order[i - 4]]
    return result


def solve_eight_point(body):
    """Return trusted server-produced projection or raise ValueError for a bad capture."""
    width = _number(body.get("width"), 64, 4096, "视频宽度无效。")
    height = _number(body.get("height"), 64, 4096, "视频高度无效。")
    aspect = width / height
    if width != int(width) or height != int(height) or not .25 <= aspect <= 5:
        raise ValueError("视频尺寸无效。")
    auto_solve = body.get("horizontalFovDeg") is None or body.get("heightM") is None
    hfov = None if auto_solve else _number(body.get("horizontalFovDeg"), 20., 125.,
                                           "请填写当前摄像头模式的水平视场角（20°–125°）。")
    height_m = None if auto_solve else _number(body.get("heightM"), .15, 5.,
                                               "请输入四个竖直标记统一的实测高度（0.15–5 米）。")
    floor = _pairs(body.get("floorXZ"), -60., 60., "场地地面点")
    bottom = _pairs(body.get("bottomUV"), 0., 1., "画面地面点")
    top = _pairs(body.get("topUV"), 0., 1., "画面上层点")
    _check_quad(floor, .18, .06, "场地地面点")
    pixels = lambda a: [(u * width, v * height) for u, v in a]
    _check_quad(pixels(bottom), min(width, height) * .018, .025, "画面地面点")
    order = None
    if auto_solve:
        best = None
        for permutation in itertools.permutations(range(4)):
            ordered_top = [top[i] for i in permutation]
            try:
                _check_quad(pixels(ordered_top), min(width, height) * .018, .025, "画面上层点")
            except ValueError:
                continue
            if min(math.hypot((u-a)*width, (v-b)*height)
                   for (u, v), (a, b) in zip(ordered_top, bottom)) < min(width, height) * .01:
                continue
            result = _solve_auto(floor, bottom, ordered_top, width, height, aspect)
            if result is None:
                continue
            pose_candidate, projection, errs, hfov_candidate, height_candidate = result
            rms_candidate = math.sqrt(sum(e * e for e in errs) / len(errs))
            if best is None or rms_candidate < best[0]:
                best = (rms_candidate, permutation, ordered_top, pose_candidate, projection,
                        errs, hfov_candidate, height_candidate)
        if best is None:
            raise CalibrationError(
                "算不出相机位置：确认四个顶部点都点了，而且没有挤在一起或排成一条线。",
                {"reason": "no_solution", "badTop": []})
        _, order, top, pose, projection, errs, hfov, height_m = best
        fx = .5 / math.tan(math.radians(hfov) / 2)
        fy = fx * aspect
        vfov = math.degrees(2 * math.atan(.5 / fy))
        if not 15 <= vfov <= 130:
            raise ValueError("视频宽高比和镜头视场角不匹配。")
    else:
        _check_quad(pixels(top), min(width, height) * .018, .025, "画面上层点")
        if min(math.hypot((u-a)*width, (v-b)*height)
               for (u, v), (a, b) in zip(top, bottom)) < min(width, height) * .01:
            raise ValueError("上下对应参考点太近；请拉开高度或调整相机。")
        fx = .5 / math.tan(math.radians(hfov) / 2)
        fy = fx * aspect
        vfov = math.degrees(2 * math.atan(.5 / fy))
        if not 15 <= vfov <= 130:
            raise ValueError("视频宽高比和镜头视场角不匹配。")
        # A fixed lens, physical reference geometry, and positive depths are
        # enforced. There is no automatic lens distortion or independent validation.
        seed = _floor_pose(floor, bottom, fx, fy)
        corners = [(x, y, z) for y in (0., height_m) for x, z in floor]
        fit = _refine(seed, corners, bottom + top, fx, fy, width, height) if seed is not None and seed[1] > .03 else None
        if fit is None:
            raise ValueError("无法求出相机姿态，请核对场地点位顺序和视场角。")
        pose, projection, errs = fit
    rms = math.sqrt(sum(e*e for e in errs) / 8)
    largest = max(errs)
    rms_limit = max(2.5, math.hypot(width, height) * .003)
    max_limit = max(5., math.hypot(width, height) * .006)
    warning = rms > rms_limit or largest > max_limit
    diagnostics = None
    if warning and auto_solve:
        diagnostics = _diagnose_fit([*pose, hfov, height_m], floor, bottom + top, order,
                                    errs, width, height, rms, rms_limit, max_limit)
        diagnostics.update(rmsPx=round(rms, 2), maxPx=round(largest, 2),
                           rmsLimitPx=round(rms_limit, 2), maxLimitPx=round(max_limit, 2))
    if not all(abs(v) <= 60 for v in pose[:3]) or not .08 <= pose[1] <= 25 or abs(pose[3]) >= 88:
        raise ValueError("相机位置或朝向不符合场边机位，请检查实测坐标和点位顺序。")
    camera = (*pose, vfov)
    unity = dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll", "fov"), camera))
    measurement = {"version": 1, "floorXZ": floor, "bottomUV": bottom, "topUV": top,
                   "heightM": height_m, "horizontalFovDeg": hfov}
    result = {"ok": True, "method": METHOD, "width": int(width), "height": int(height),
              "matrix": build_dashboard_matrix(pose[:3], *camera[3:], aspect), "unity": unity,
              "rms": rms, "rmsPx": rms, "maxPx": largest,
              "quality": "WARN" if warning else "GOOD",
              "warning": "像素误差超过提示值，请在预监核对叠加" if warning else "",
              "measurement": measurement, "projected": [p[:2] for p in projection]}
    if diagnostics is not None:
        result["diagnostics"] = diagnostics
    return result

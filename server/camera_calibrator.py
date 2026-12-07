#!/usr/bin/env python3
"""
Pure-Python Markerless 6DoF Sideline Camera Calibration Solver for PicoArena.

Solves physical pinhole camera pose (posX, posY, posZ, yaw, pitch, roll, fov)
and capture/streaming video latency (delayMs) directly from:
  1. 3D player head trajectories (from PICO 4 Ultra Enterprise via arena_server.py), and
  2. 2D person silhouette anchors (head-crown + foot-contact extracted by YOLO11n-seg
     on the sideline camera feed).

Zero third-party Python dependencies (standard library only).
Outputs BOTH:
  - The exact 3x4 projective matrix used by dashboard.html (`sidelineCalibration`), and
  - Unity Left-Handed 6DoF + vertical FOV parameters used by ArenaDirectorMonitor.cs (`SidelineAR`).
"""

from __future__ import annotations

import math
import random
from typing import Any, Dict, List, Optional, Sequence, Tuple

# Arena normalization used by dashboard.html calibrationPoint([x, y, z]):
#   [x / 3, (y - 0.75) / 3, (z - 1.25) / 3, 1]
CAL_ORIGIN = (0.0, 0.75, 1.25)
CAL_SCALE = 3.0

DEFAULT_CROWN_OFFSET_M = 0.11
MIN_CROWN_OFFSET_M = 0.05
MAX_CROWN_OFFSET_M = 0.20


def _clamp(v: float, lo: float, hi: float) -> float:
    return lo if v < lo else (hi if v > hi else v)


def _dot3(a: Tuple[float, float, float], b: Tuple[float, float, float]) -> float:
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _cross3(a: Tuple[float, float, float], b: Tuple[float, float, float]) -> Tuple[float, float, float]:
    return (
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    )


def _norm3(a: Tuple[float, float, float]) -> float:
    return math.sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2])


def _unit3(a: Tuple[float, float, float]) -> Tuple[float, float, float]:
    n = _norm3(a)
    if n < 1e-12:
        return (0.0, 0.0, 1.0)
    return (a[0] / n, a[1] / n, a[2] / n)


def _sub3(a: Tuple[float, float, float], b: Tuple[float, float, float]) -> Tuple[float, float, float]:
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def euler_to_basis(
    pitch_deg: float, yaw_deg: float, roll_deg: float
) -> Tuple[Tuple[float, float, float], Tuple[float, float, float], Tuple[float, float, float]]:
    """
    Exact Unity Left-Handed Quaternion.Euler(pitch, yaw, roll) camera basis vectors:
    returns (right, up, forward) as world-space unit 3-tuples.

    Rotation order matches Unity: R = Ry(yaw) * Rx(pitch) * Rz(roll).
    Positive yaw turns right (+Z -> +X), positive pitch looks down (+Z -> -Y),
    positive roll tilts camera CCW around +Z (+X -> +Y).
    """
    p = math.radians(pitch_deg)
    y = math.radians(yaw_deg)
    r = math.radians(roll_deg)
    cp, sp = math.cos(p), math.sin(p)
    cy, sy = math.cos(y), math.sin(y)
    cr, sr = math.cos(r), math.sin(r)

    # Columns of R = Ry(yaw) * Rx(pitch) * Rz(roll)
    right = (
        cy * cr + sy * sp * sr,
        cp * sr,
        -sy * cr + cy * sp * sr,
    )
    up = (
        -cy * sr + sy * sp * cr,
        cp * cr,
        sy * sr + cy * sp * cr,
    )
    forward = (
        sy * cp,
        -sp,
        cy * cp,
    )
    return right, up, forward


def basis_to_euler(
    right: Tuple[float, float, float],
    up: Tuple[float, float, float],
    forward: Tuple[float, float, float],
) -> Tuple[float, float, float]:
    """Inverse of euler_to_basis: returns (pitch_deg, yaw_deg, roll_deg)."""
    pitch = math.degrees(math.asin(_clamp(-forward[1], -1.0, 1.0)))
    if abs(forward[1]) < 0.9995:
        yaw = math.degrees(math.atan2(forward[0], forward[2]))
        roll = math.degrees(math.atan2(right[1], up[1]))
    else:
        yaw = math.degrees(math.atan2(-right[2], right[0]))
        roll = 0.0
    return pitch, yaw, roll


def build_dashboard_matrix(
    pos: Tuple[float, float, float],
    pitch_deg: float,
    yaw_deg: float,
    roll_deg: float,
    fov_deg: float,
    aspect: float,
) -> List[List[float]]:
    """
    Construct the exact 3x4 projection matrix consumed by dashboard.html's
    `cameraCoordinates(matrix, point)` where:
      calPt = [x/3, (y - 0.75)/3, (z - 1.25)/3, 1]
      [u, v, depth] = matrix * calPt
      screen_u = u / depth + 0.5, screen_v = v / depth + 0.5
    Depth is exact metric camera-space Z in meters.
    """
    right, up, forward = euler_to_basis(pitch_deg, yaw_deg, roll_deg)
    fy = 0.5 / math.tan(math.radians(_clamp(fov_deg, 15.0, 130.0)) * 0.5)
    fx = fy / max(0.25, aspect)
    d0 = _sub3(CAL_ORIGIN, pos)

    row0 = [
        CAL_SCALE * fx * right[0],
        CAL_SCALE * fx * right[1],
        CAL_SCALE * fx * right[2],
        fx * _dot3(d0, right),
    ]
    row1 = [
        -CAL_SCALE * fy * up[0],
        -CAL_SCALE * fy * up[1],
        -CAL_SCALE * fy * up[2],
        -fy * _dot3(d0, up),
    ]
    row2 = [
        CAL_SCALE * forward[0],
        CAL_SCALE * forward[1],
        CAL_SCALE * forward[2],
        _dot3(d0, forward),
    ]
    return [row0, row1, row2]


def project_pinhole(
    point: Tuple[float, float, float],
    pos: Tuple[float, float, float],
    right: Tuple[float, float, float],
    up: Tuple[float, float, float],
    forward: Tuple[float, float, float],
    fx: float,
    fy: float,
) -> Optional[Tuple[float, float, float]]:
    """Project 3D arena point to normalized image coords (u, v in [0,1]) and depth Z (m)."""
    dx = point[0] - pos[0]
    dy = point[1] - pos[1]
    dz = point[2] - pos[2]
    zc = dx * forward[0] + dy * forward[1] + dz * forward[2]
    if zc <= 0.08:
        return None
    xc = dx * right[0] + dy * right[1] + dz * right[2]
    yc = dx * up[0] + dy * up[1] + dz * up[2]
    return (0.5 + fx * (xc / zc), 0.5 - fy * (yc / zc), zc)


def _solve_linear_system(a: List[List[float]], b: List[float]) -> Optional[List[float]]:
    """Gaussian elimination with partial pivoting for small dense systems."""
    n = len(b)
    m = [row[:] + [b[i]] for i, row in enumerate(a)]
    for col in range(n):
        piv = col
        best = abs(m[col][col])
        for row in range(col + 1, n):
            val = abs(m[row][col])
            if val > best:
                best = val
                piv = row
        if best < 1e-12:
            return None
        if piv != col:
            m[col], m[piv] = m[piv], m[col]
        diag = m[col][col]
        for j in range(col, n + 1):
            m[col][j] /= diag
        for row in range(n):
            if row == col:
                continue
            factor = m[row][col]
            if factor == 0.0:
                continue
            for j in range(col, n + 1):
                m[row][j] -= factor * m[col][j]
    return [m[i][n] for i in range(n)]


def _solve_qr_ls(rows: List[List[float]], values: List[float]) -> Optional[List[float]]:
    """Modified Gram-Schmidt least squares (matches dashboard.html solveCalibration)."""
    m_rows = len(rows)
    if m_rows == 0:
        return None
    n_cols = len(rows[0])
    if m_rows < n_cols:
        return None
    basis: List[List[float]] = []
    upper = [[0.0] * n_cols for _ in range(n_cols)]
    for j in range(n_cols):
        col = [rows[k][j] for k in range(m_rows)]
        for i in range(j):
            bi = basis[i]
            rij = sum(bi[k] * col[k] for k in range(m_rows))
            upper[i][j] = rij
            for k in range(m_rows):
                col[k] -= rij * bi[k]
        norm = math.sqrt(sum(v * v for v in col))
        if norm < 1e-8 or not math.isfinite(norm):
            return None
        upper[j][j] = norm
        inv = 1.0 / norm
        basis.append([v * inv for v in col])
    ans = [sum(basis[i][k] * values[k] for k in range(m_rows)) for i in range(n_cols)]
    for i in range(n_cols - 1, -1, -1):
        for j in range(i + 1, n_cols):
            ans[i] -= upper[i][j] * ans[j]
        ans[i] /= upper[i][i]
    if not all(math.isfinite(x) for x in ans):
        return None
    return ans


def _invert_3x3(m: List[List[float]]) -> Optional[List[List[float]]]:
    a, b, c = m[0]
    d, e, f = m[1]
    g, h, i = m[2]
    det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g)
    if abs(det) < 1e-11:
        return None
    inv = 1.0 / det
    return [
        [(e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv],
        [(f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv],
        [(d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv],
    ]


def _fit_dlt(
    pairs: Sequence[Tuple[Tuple[float, float, float], float, float]]
) -> Optional[List[List[float]]]:
    """Fit 3x4 normalized DLT matrix from (world_3d, u, v) pairs."""
    if len(pairs) < 6:
        return None
    rows: List[List[float]] = []
    values: List[float] = []
    for (x, y, z), u, v in pairs:
        px = (x - CAL_ORIGIN[0]) / CAL_SCALE
        py = (y - CAL_ORIGIN[1]) / CAL_SCALE
        pz = (z - CAL_ORIGIN[2]) / CAL_SCALE
        uc = u - 0.5
        vc = v - 0.5
        rows.append([px, py, pz, 1.0, 0.0, 0.0, 0.0, 0.0, -uc * px, -uc * py, -uc * pz])
        rows.append([0.0, 0.0, 0.0, 0.0, px, py, pz, 1.0, -vc * px, -vc * py, -vc * pz])
        values.append(uc)
        values.append(vc)
    coef = _solve_qr_ls(rows, values)
    if coef is None:
        return None
    return [
        coef[0:4],
        coef[4:8],
        [coef[8], coef[9], coef[10], 1.0],
    ]


def decompose_dashboard_matrix(
    matrix: List[List[float]],
    aspect: float,
    ref_point: Tuple[float, float, float] = (0.0, 1.0, 1.25),
) -> Optional[Tuple[Tuple[float, float, float], float, float, float, float]]:
    """
    Decompose a 3x4 dashboard.html matrix into physical Unity camera parameters:
      (pos, pitch_deg, yaw_deg, roll_deg, fov_deg).
    """
    # Convert from normalized calPt coordinates back to world coordinates:
    # calPt = (P - CAL_ORIGIN) / CAL_SCALE
    a_world = [
        [matrix[r][0] / CAL_SCALE, matrix[r][1] / CAL_SCALE, matrix[r][2] / CAL_SCALE]
        for r in range(3)
    ]
    b_world = [
        matrix[r][3] - sum(a_world[r][c] * CAL_ORIGIN[c] for c in range(3))
        for r in range(3)
    ]

    # Ensure reference scene point has positive depth
    ref_depth = sum(a_world[2][c] * ref_point[c] for c in range(3)) + b_world[2]
    if ref_depth < 0.0:
        a_world = [[-v for v in row] for row in a_world]
        b_world = [-v for v in b_world]

    inv_a = _invert_3x3(a_world)
    if inv_a is None:
        return None
    pos = (
        -(inv_a[0][0] * b_world[0] + inv_a[0][1] * b_world[1] + inv_a[0][2] * b_world[2]),
        -(inv_a[1][0] * b_world[0] + inv_a[1][1] * b_world[1] + inv_a[1][2] * b_world[2]),
        -(inv_a[2][0] * b_world[0] + inv_a[2][1] * b_world[1] + inv_a[2][2] * b_world[2]),
    )
    if any(not math.isfinite(c) or abs(c) > 60.0 for c in pos):
        return None

    a0 = (a_world[0][0], a_world[0][1], a_world[0][2])
    a1 = (a_world[1][0], a_world[1][1], a_world[1][2])
    a2 = (a_world[2][0], a_world[2][1], a_world[2][2])
    scale_z = _norm3(a2)
    if scale_z < 1e-8:
        return None

    forward = (a2[0] / scale_z, a2[1] / scale_z, a2[2] / scale_z)
    # Row 1 corresponds to -fy * up + cy_off * forward
    a1_dot_f = _dot3(a1, forward)
    a1_perp = (
        a1[0] - a1_dot_f * forward[0],
        a1[1] - a1_dot_f * forward[1],
        a1[2] - a1_dot_f * forward[2],
    )
    fy_norm = _norm3(a1_perp)
    if fy_norm < 1e-8:
        return None
    up = (-a1_perp[0] / fy_norm, -a1_perp[1] / fy_norm, -a1_perp[2] / fy_norm)
    fy = fy_norm / scale_z

    # Unity LH orthonormal right = up x forward
    right = _unit3(_cross3(up, forward))
    # Re-orthogonalize up = forward x right
    up = _unit3(_cross3(forward, right))

    a0_dot_f = _dot3(a0, forward)
    a0_perp = (
        a0[0] - a0_dot_f * forward[0],
        a0[1] - a0_dot_f * forward[1],
        a0[2] - a0_dot_f * forward[2],
    )
    fx = abs(_dot3(a0_perp, right)) / scale_z
    f_eff = 0.5 * (fy + fx * max(0.25, aspect)) if fx > 1e-5 else fy
    if f_eff < 0.15 or f_eff > 8.0:
        return None

    fov_deg = _clamp(math.degrees(2.0 * math.atan(0.5 / f_eff)), 20.0, 115.0)
    pitch_deg, yaw_deg, roll_deg = basis_to_euler(right, up, forward)
    return pos, pitch_deg, yaw_deg, roll_deg, fov_deg


def _eval_dlt_errors_px(
    matrix: List[List[float]],
    pairs: Sequence[Tuple[Tuple[float, float, float], float, float]],
    width: float,
    height: float,
) -> List[float]:
    errs: List[float] = []
    for (x, y, z), u, v in pairs:
        px = (x - CAL_ORIGIN[0]) / CAL_SCALE
        py = (y - CAL_ORIGIN[1]) / CAL_SCALE
        pz = (z - CAL_ORIGIN[2]) / CAL_SCALE
        r0, r1, r2 = matrix
        uu = r0[0] * px + r0[1] * py + r0[2] * pz + r0[3]
        vv = r1[0] * px + r1[1] * py + r1[2] * pz + r1[3]
        zz = r2[0] * px + r2[1] * py + r2[2] * pz + r2[3]
        if zz <= 0.05:
            errs.append(1e6)
            continue
        du = (uu / zz + 0.5 - u) * width
        dv = (vv / zz + 0.5 - v) * height
        errs.append(math.hypot(du, dv))
    return errs


def _ransac_dlt_init(
    pairs: Sequence[Tuple[Tuple[float, float, float], float, float]],
    width: float,
    height: float,
    aspect: float,
    seed: int = 2026,
) -> Optional[Tuple[Tuple[float, float, float], float, float, float, float]]:
    """Find a robust physical camera initialization via RANSAC DLT + RQ decomposition."""
    n = len(pairs)
    if n < 8:
        return None

    mean_p = (
        sum(p[0][0] for p in pairs) / n,
        sum(p[0][1] for p in pairs) / n,
        sum(p[0][2] for p in pairs) / n,
    )
    inlier_thresh = max(18.0, math.hypot(width, height) * 0.022)
    rng = random.Random(seed)
    best_score = -1.0
    best_params: Optional[Tuple[Tuple[float, float, float], float, float, float, float]] = None

    # Include full-set fit plus randomized 8-point subsets
    candidates: List[Sequence[Tuple[Tuple[float, float, float], float, float]]] = [pairs]
    trials = min(72, max(24, n))
    sample_k = min(10, n)
    for _ in range(trials):
        candidates.append(rng.sample(pairs, sample_k))

    for subset in candidates:
        mat = _fit_dlt(subset)
        if mat is None:
            continue
        decomp = decompose_dashboard_matrix(mat, aspect, ref_point=mean_p)
        if decomp is None:
            continue
        pos, pitch, yaw, roll, fov = decomp
        # Reject absurd underground or extreme-altitude camera guesses
        if pos[1] < -0.5 or pos[1] > 18.0 or abs(roll) > 45.0:
            continue
        right, up, forward = euler_to_basis(pitch, yaw, roll)
        fy = 0.5 / math.tan(math.radians(fov) * 0.5)
        fx = fy / max(0.25, aspect)

        score = 0.0
        for pt3, u, v in pairs:
            proj = project_pinhole(pt3, pos, right, up, forward, fx, fy)
            if proj is None:
                continue
            err = math.hypot((proj[0] - u) * width, (proj[1] - v) * height)
            if err < inlier_thresh:
                score += 1.0 - (err / inlier_thresh) ** 2
        if score > best_score:
            best_score = score
            best_params = decomp

    return best_params


def _interpolate_pose(
    pose_track: Sequence[Tuple[float, Tuple[float, float, float]]],
    target_t_ms: float,
    max_gap_ms: float = 220.0,
) -> Optional[Tuple[float, float, float]]:
    """Linearly interpolate 3D head position at target_t_ms from sorted pose track."""
    n = len(pose_track)
    if n == 0:
        return None
    if target_t_ms < pose_track[0][0] - 40.0 or target_t_ms > pose_track[-1][0] + 40.0:
        return None

    lo, hi = 0, n - 1
    while lo < hi:
        mid = (lo + hi) // 2
        if pose_track[mid][0] < target_t_ms:
            lo = mid + 1
        else:
            hi = mid

    if lo == 0:
        if abs(pose_track[0][0] - target_t_ms) > max_gap_ms:
            return None
        return pose_track[0][1]

    t0, p0 = pose_track[lo - 1]
    t1, p1 = pose_track[lo]
    dt = t1 - t0
    if dt <= 1e-6:
        return p1
    if dt > max_gap_ms:
        return None
    alpha = _clamp((target_t_ms - t0) / dt, 0.0, 1.0)
    return (
        p0[0] + (p1[0] - p0[0]) * alpha,
        p0[1] + (p1[1] - p0[1]) * alpha,
        p0[2] + (p1[2] - p0[2]) * alpha,
    )


def _build_correspondences(
    pose_track: Sequence[Tuple[float, Tuple[float, float, float]]],
    observations: Sequence[Dict[str, Any]],
    delay_ms: float,
) -> List[Tuple[Tuple[float, float, float], float, float, float, str]]:
    """
    Build weighted 3D-2D correspondences for a candidate video delay (ms).
    Each entry is: (base_head_pos, u, v, weight, kind) where kind in {"crown", "foot"}.
    """
    out: List[Tuple[Tuple[float, float, float], float, float, float, str]] = []
    for obs in observations:
        t_obs = float(obs.get("tMs", 0.0))
        head = _interpolate_pose(pose_track, t_obs - delay_ms)
        if head is None:
            continue
        conf = _clamp(float(obs.get("conf", 0.85)), 0.25, 1.0)
        crown = obs.get("crown")
        if isinstance(crown, (list, tuple)) and len(crown) >= 2:
            u, v = float(crown[0]), float(crown[1])
            if 0.02 <= u <= 0.98 and 0.025 <= v <= 0.97:
                out.append((head, u, v, 1.0 * conf, "crown"))
        foot = obs.get("foot")
        if isinstance(foot, (list, tuple)) and len(foot) >= 2:
            u, v = float(foot[0]), float(foot[1])
            # Ignore feet clipped by bottom border of camera frame
            if 0.02 <= u <= 0.98 and 0.05 <= v <= 0.965:
                out.append((head, u, v, 0.72 * conf, "foot"))
    return out


def _lm_refine_pinhole(
    correspondences: Sequence[Tuple[Tuple[float, float, float], float, float, float, str]],
    init_params: Tuple[Tuple[float, float, float], float, float, float, float],
    width: float,
    height: float,
    aspect: float,
    max_iters: int = 28,
    huber_px: float = 12.0,
    initial_crown_offset: float = DEFAULT_CROWN_OFFSET_M,
) -> Tuple[List[float], float, List[float]]:
    """
    Refine 8 physical parameters:
      theta = [posX, posY, posZ, pitch, yaw, roll, fov, crownOffset]
    using damped Gauss-Newton (Levenberg-Marquardt) with Huber IRLS loss.
    """
    pos0, pitch0, yaw0, roll0, fov0 = init_params
    theta = [
        pos0[0],
        pos0[1],
        pos0[2],
        pitch0,
        yaw0,
        roll0,
        fov0,
        _clamp(initial_crown_offset, MIN_CROWN_OFFSET_M, MAX_CROWN_OFFSET_M),
    ]
    eps_steps = [1e-4, 1e-4, 1e-4, 1e-3, 1e-3, 1e-3, 1e-3, 1e-4]

    def eval_residuals(th: List[float]) -> Tuple[List[Tuple[float, float, float]], float]:
        pos = (th[0], th[1], th[2])
        right, up, forward = euler_to_basis(th[3], th[4], th[5])
        fy = 0.5 / math.tan(math.radians(_clamp(th[6], 18.0, 120.0)) * 0.5)
        fx = fy / max(0.25, aspect)
        crown_off = _clamp(th[7], MIN_CROWN_OFFSET_M, MAX_CROWN_OFFSET_M)

        res_list: List[Tuple[float, float, float]] = []
        cost = 0.0
        for head, u_obs, v_obs, base_w, kind in correspondences:
            if kind == "crown":
                pt3 = (head[0], head[1] + crown_off, head[2])
            else:
                pt3 = (head[0], 0.0, head[2])
            proj = project_pinhole(pt3, pos, right, up, forward, fx, fy)
            if proj is None:
                ru, rv = 250.0, 250.0
            else:
                ru = (proj[0] - u_obs) * width
                rv = (proj[1] - v_obs) * height
            mag = math.hypot(ru, rv)
            huber_w = 1.0 if mag <= huber_px else (huber_px / max(mag, 1e-6))
            eff_w = base_w * huber_w
            res_list.append((ru, rv, eff_w))
            if mag <= huber_px:
                cost += 0.5 * base_w * (mag * mag)
            else:
                cost += base_w * huber_px * (mag - 0.5 * huber_px)

        # Gentle prior keeping crownOffset physical (~0.11 m)
        crown_prior = (crown_off - DEFAULT_CROWN_OFFSET_M) * 80.0
        cost += 0.5 * crown_prior * crown_prior
        return res_list, cost

    lam = 1e-2
    res_cur, cost_cur = eval_residuals(theta)

    for _ in range(max_iters):
        # Build 8x8 normal equations J^T W J and J^T W r
        jtj = [[0.0] * 8 for _ in range(8)]
        jtr = [0.0] * 8

        # Precompute finite-difference residual columns
        j_cols: List[List[Tuple[float, float]]] = []
        for p_idx in range(8):
            th_p = theta[:]
            th_p[p_idx] += eps_steps[p_idx]
            res_p, _ = eval_residuals(th_p)
            inv_e = 1.0 / eps_steps[p_idx]
            j_cols.append([
                ((res_p[k][0] - res_cur[k][0]) * inv_e, (res_p[k][1] - res_cur[k][1]) * inv_e)
                for k in range(len(res_cur))
            ])

        for k, (ru, rv, w) in enumerate(res_cur):
            for i in range(8):
                jui, jvi = j_cols[i][k]
                jtr[i] += w * (jui * ru + jvi * rv)
                for j in range(i, 8):
                    juj, jvj = j_cols[j][k]
                    jtj[i][j] += w * (jui * juj + jvi * jvj)

        # Symmetrize + add soft crownOffset prior (index 7)
        for i in range(8):
            for j in range(i):
                jtj[i][j] = jtj[j][i]
        prior_scale = 80.0
        jtj[7][7] += prior_scale * prior_scale
        jtr[7] += prior_scale * prior_scale * (theta[7] - DEFAULT_CROWN_OFFSET_M)

        # Damped LM solve
        a_damp = [row[:] for row in jtj]
        for i in range(8):
            a_damp[i][i] += lam * max(1.0, jtj[i][i])
        delta = _solve_linear_system(a_damp, [-v for v in jtr])
        if delta is None:
            lam *= 10.0
            if lam > 1e8:
                break
            continue

        cand = [theta[i] + delta[i] for i in range(8)]
        cand[3] = _clamp(cand[3], -80.0, 80.0)
        cand[5] = _clamp(cand[5], -35.0, 35.0)
        cand[6] = _clamp(cand[6], 20.0, 115.0)
        cand[7] = _clamp(cand[7], MIN_CROWN_OFFSET_M, MAX_CROWN_OFFSET_M)
        # Normalize yaw to [-180, 180]
        cand[4] = ((cand[4] + 180.0) % 360.0) - 180.0

        res_cand, cost_cand = eval_residuals(cand)
        if cost_cand < cost_cur:
            rel_imp = (cost_cur - cost_cand) / max(1.0, cost_cur)
            theta = cand
            res_cur = res_cand
            cost_cur = cost_cand
            lam = max(1e-5, lam * 0.35)
            if rel_imp < 1e-6:
                break
        else:
            lam *= 5.0
            if lam > 1e8:
                break

    errors_px = [math.hypot(ru, rv) for ru, rv, _ in res_cur]
    return theta, cost_cur, errors_px


def solve_markerless_camera_calibration(
    pose_track: Sequence[Dict[str, Any]],
    observations: Sequence[Dict[str, Any]],
    width: int,
    height: int,
    min_delay_ms: int = 0,
    max_delay_ms: int = 420,
    verify_scan: bool = False,
) -> Dict[str, Any]:
    """
    End-to-end markerless YOLO-Seg sideline camera calibration solver.

    Args:
        pose_track: list of {"tMs": float, "headPos": [x, y, z]} recorded on browser clock.
        observations: list of {"tMs": float, "crown": [u, v] | None, "foot": [u, v] | None, "conf": float}.
        width, height: sideline video resolution in pixels.
        min_delay_ms, max_delay_ms: capture/WebRTC latency search window.

    Returns:
        Dict with `ok`, `matrix` (3x4), `unity` (6DoF+FOV), `delayMs`, `rmsPx`,
        `medianPx`, `p90Px`, `inlierRatio`, `quality`, and human-readable status message.
    """
    w = max(64.0, float(width or 1280))
    h = max(64.0, float(height or 720))
    aspect = w / h

    parsed_poses: List[Tuple[float, Tuple[float, float, float]]] = []
    for item in pose_track or []:
        try:
            t_ms = float(item["tMs"])
            hp = item["headPos"]
            if len(hp) >= 3 and all(math.isfinite(float(c)) for c in hp[:3]):
                parsed_poses.append((t_ms, (float(hp[0]), float(hp[1]), float(hp[2]))))
        except (KeyError, TypeError, ValueError):
            continue
    parsed_poses.sort(key=lambda pair: pair[0])

    if len(parsed_poses) < 12:
        return {"ok": False, "error": "玩家 3D 轨迹样本不足（请确保所选头显在线并走动 5~8 秒）。"}
    if not observations or len(observations) < 10:
        return {"ok": False, "error": "YOLO 人像采样帧不足（请确保画面中仅 1 名目标玩家完整出镜）。"}

    holdout = []
    if verify_scan:
        ordered = [obs for obs in observations if isinstance(obs, dict)
                   and isinstance(obs.get("tMs"), (int, float)) and math.isfinite(obs["tMs"])]
        holdout = ordered[1::4]
        observations = [obs for index, obs in enumerate(ordered) if index % 4 != 1]

    # Check spatial spread of player walk to warn against standing still
    xs = [p[1][0] for p in parsed_poses]
    zs = [p[1][2] for p in parsed_poses]
    span_x = max(xs) - min(xs)
    span_z = max(zs) - min(zs)
    if math.hypot(span_x, span_z) < 1.0:
        return {
            "ok": False,
            "error": f"玩家走动范围过小（仅 {math.hypot(span_x, span_z):.2f} m），请绕场走过前后左右至少 1.5 m 以上。",
        }

    # Stage 1: Coarse latency search + RANSAC DLT initialization
    min_d = int(max(-60, min_delay_ms))
    max_d = int(min(600, max_delay_ms))
    coarse_delays = list(range(min_d, max_d + 1, 40))
    if 0 not in coarse_delays and min_d <= 0 <= max_d:
        coarse_delays.append(0)
        coarse_delays.sort()

    best_coarse_cost = float("inf")
    best_coarse_delay = 0.0
    best_coarse_theta: Optional[List[float]] = None

    for delay in coarse_delays:
        corrs = _build_correspondences(parsed_poses, observations, float(delay))
        if len(corrs) < 12:
            continue
        dlt_pairs = [
            (
                (hpos[0], hpos[1] + DEFAULT_CROWN_OFFSET_M, hpos[2]) if kind == "crown" else (hpos[0], 0.0, hpos[2]),
                u,
                v,
            )
            for hpos, u, v, _, kind in corrs
        ]
        init = _ransac_dlt_init(dlt_pairs, w, h, aspect, seed=2026 + delay)
        if init is None:
            continue
        theta, cost, _ = _lm_refine_pinhole(corrs, init, w, h, aspect, max_iters=16, huber_px=14.0)
        norm_cost = cost / max(1, len(corrs))
        if norm_cost < best_coarse_cost:
            best_coarse_cost = norm_cost
            best_coarse_delay = float(delay)
            best_coarse_theta = theta

    if best_coarse_theta is None:
        return {
            "ok": False,
            "error": "未能收敛到稳定的相机位姿。请确认头显已完成地面码对齐、画面中仅 1 人走动且走遍场地四角。",
        }

    # Stage 2: Fine latency search around best coarse delay (10 ms step)
    fine_lo = max(min_d, int(best_coarse_delay) - 40)
    fine_hi = min(max_d, int(best_coarse_delay) + 40)
    best_final: Optional[Tuple[float, List[float], List[float], int]] = None
    best_final_norm_cost = float("inf")

    seed_init = (
        (best_coarse_theta[0], best_coarse_theta[1], best_coarse_theta[2]),
        best_coarse_theta[3],
        best_coarse_theta[4],
        best_coarse_theta[5],
        best_coarse_theta[6],
    )
    for delay in range(fine_lo, fine_hi + 1, 10):
        corrs = _build_correspondences(parsed_poses, observations, float(delay))
        if len(corrs) < 12:
            continue
        theta, cost, errs = _lm_refine_pinhole(
            corrs,
            seed_init,
            w,
            h,
            aspect,
            max_iters=28,
            huber_px=10.0,
            initial_crown_offset=best_coarse_theta[7],
        )
        norm_cost = cost / max(1, len(corrs))
        if norm_cost < best_final_norm_cost:
            best_final_norm_cost = norm_cost
            best_final = (float(delay), theta, errs, len(corrs))

    if best_final is None:
        return {"ok": False, "error": "精标定阶段样本不足，请重试。"}

    delay_ms, theta, errors_px, total_pts = best_final
    pos = (theta[0], theta[1], theta[2])
    pitch_deg, yaw_deg, roll_deg, fov_deg, crown_off = theta[3], theta[4], theta[5], theta[6], theta[7]

    # Compute robust error statistics
    sorted_errs = sorted(errors_px)
    inlier_thresh = max(18.0, math.hypot(w, h) * 0.020)
    inliers = [e for e in sorted_errs if e <= inlier_thresh]
    inlier_ratio = len(inliers) / max(1, total_pts)
    eval_set = inliers if len(inliers) >= 8 else sorted_errs
    rms_px = math.sqrt(sum(e * e for e in eval_set) / max(1, len(eval_set)))
    median_px = sorted_errs[len(sorted_errs) // 2]
    p90_px = sorted_errs[min(len(sorted_errs) - 1, int(len(sorted_errs) * 0.9))]

    max_accept_rms = max(32.0, math.hypot(w, h) * 0.028)
    if inlier_ratio < 0.45 or rms_px > max_accept_rms:
        return {
            "ok": False,
            "error": f"标定误差过大（RMS {rms_px:.1f} px，内点率 {inlier_ratio * 100:.0f}%）。请确认仅 1 人出镜、头显已完成场地码对齐，并慢走绕场一圈。",
            "rmsPx": round(rms_px, 2),
            "inlierRatio": round(inlier_ratio, 3),
        }

    matrix = build_dashboard_matrix(pos, pitch_deg, yaw_deg, roll_deg, fov_deg, aspect)
    coverage = _clamp(min(span_x / 3.0, 1.0) * 0.5 + min(span_z / 4.0, 1.0) * 0.5, 0.0, 1.0)

    if rms_px <= 9.0 and inlier_ratio >= 0.78:
        quality = "EXCELLENT"
    elif rms_px <= 16.0 and inlier_ratio >= 0.65:
        quality = "GOOD"
    else:
        quality = "FAIR"

    holdout_count = 0
    holdout_rms = None
    if verify_scan:
        right, up, forward = euler_to_basis(pitch_deg, yaw_deg, roll_deg)
        fy = .5 / math.tan(math.radians(fov_deg) * .5)
        verification = []
        for head, u, v, _, kind in _build_correspondences(parsed_poses, holdout, delay_ms):
            point = (head[0], head[1] + crown_off if kind == "crown" else 0., head[2])
            projected = project_pinhole(point, pos, right, up, forward, fy / aspect, fy)
            if projected is not None:
                verification.append(math.hypot((projected[0] - u) * w, (projected[1] - v) * h))
        holdout_count = len(verification)
        if holdout_count < 8:
            return {"ok": False, "error": "用于复核的同步画面不足，请保持全身入镜并重新扫场。"}
        holdout_rms = round(math.sqrt(sum(error * error for error in verification) / holdout_count), 2)
        if holdout_rms > max(18., math.hypot(w, h) * .015) or quality == "FAIR":
            return {"ok": False, "error": f"留出的画面帧误差过大（{holdout_rms:.1f} px），机位未保存。"}

    return {
        "ok": True,
        "method": "yolo-seg-markerless",
        "width": int(round(w)),
        "height": int(round(h)),
        "matrix": [[round(v, 6) for v in row] for row in matrix],
        "unity": {
            "posX": round(pos[0], 4),
            "posY": round(pos[1], 4),
            "posZ": round(pos[2], 4),
            "pitch": round(pitch_deg, 2),
            "yaw": round(yaw_deg, 2),
            "roll": round(roll_deg, 2),
            "fov": round(fov_deg, 2),
        },
        "delayMs": int(round(max(0.0, delay_ms))),
        "crownOffsetM": round(crown_off, 3),
        "rms": round(rms_px, 2),
        "rmsPx": round(rms_px, 2),
        "medianPx": round(median_px, 2),
        "p90Px": round(p90_px, 2),
        "inlierCount": len(inliers),
        "totalPoints": total_pts,
        "inlierRatio": round(inlier_ratio, 3),
        "coverage": round(coverage, 3),
        "quality": quality,
        **({"holdoutRmsPx": holdout_rms, "holdoutPoints": holdout_count} if verify_scan else {}),
    }

"""Pure 3D quaternion and spatial math matching Unity's left-handed Y-up convention."""

from __future__ import annotations

import math
from typing import List, Tuple

from .protocol import clamp


def quat_mul(a: Tuple[float, float, float, float], b: Tuple[float, float, float, float]) -> List[float]:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ]


def quat_from_yaw_pitch(yaw_rad: float, pitch_rad: float) -> List[float]:
    """Unity left-handed Y-up Euler(pitch, yaw, 0): q_y * q_x."""
    hy = yaw_rad * 0.5
    hp = pitch_rad * 0.5
    qy = (0.0, math.sin(hy), 0.0, math.cos(hy))
    qx = (math.sin(hp), 0.0, 0.0, math.cos(hp))
    return quat_mul(qy, qx)


def quat_from_look_dir(dx: float, dy: float, dz: float) -> List[float]:
    horiz = math.hypot(dx, dz)
    if horiz < 1e-5 and abs(dy) < 1e-5:
        return [0.0, 0.0, 0.0, 1.0]
    yaw = math.atan2(dx, dz)
    pitch = -math.atan2(dy, max(horiz, 1e-5))
    pitch = clamp(pitch, -1.1, 1.1)
    return quat_from_yaw_pitch(yaw, pitch)


def quat_rotate_vec(q: List[float], v: Tuple[float, float, float]) -> List[float]:
    qx, qy, qz, qw = q
    vx, vy, vz = v
    tx = 2.0 * (qy * vz - qz * vy)
    ty = 2.0 * (qz * vx - qx * vz)
    tz = 2.0 * (qx * vy - qy * vx)
    return [
        vx + qw * tx + (qy * tz - qz * ty),
        vy + qw * ty + (qz * tx - qx * tz),
        vz + qw * tz + (qx * ty - qy * tx),
    ]

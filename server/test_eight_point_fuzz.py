"""Randomized eight-point camera calibration regression tests.

Run: python3 -m unittest test_eight_point_fuzz -v
"""
from __future__ import annotations

import math
import random
import unittest

from eight_point_camera import METHOD, solve_eight_point


class TestEightPointFuzz(unittest.TestCase):
    def _scene(self, rng, noise_px=0.75):
        """Render a random camera pose looking at a metric rectangular court."""
        width, height = 1920, 1080
        hfov = rng.uniform(50.0, 90.0)
        shared = rng.uniform(1.0, 2.0)
        location = (rng.uniform(-2.5, 2.5), rng.uniform(1.4, 2.6), rng.uniform(-9.0, -5.5))
        pitch, yaw, roll = rng.uniform(10.0, 25.0), rng.uniform(-18.0, 18.0), rng.uniform(-5.0, 5.0)
        w, l = rng.uniform(2.5, 5.0), rng.uniform(3.0, 6.0)
        floor = [[-w / 2, -l / 2], [w / 2, -l / 2], [w / 2, l / 2], [-w / 2, l / 2]]
        a, b, c = map(math.radians, (pitch, yaw, roll))
        focal_px = width / (2 * math.tan(math.radians(hfov) / 2))

        def image(y):
            uv = []
            for x, z in floor:
                dx, dy, dz = (x - location[0], y - location[1], z - location[2])
                vx = math.cos(b) * dx - math.sin(b) * dz
                vz = math.sin(b) * dx + math.cos(b) * dz
                vy = math.cos(a) * dy + math.sin(a) * vz
                depth = -math.sin(a) * dy + math.cos(a) * vz
                right = math.cos(c) * vx + math.sin(c) * vy
                up = -math.sin(c) * vx + math.cos(c) * vy
                if depth <= 0.2:
                    return None
                uv.append([0.5 + (right * focal_px / depth + rng.uniform(-noise_px, noise_px)) / width,
                           0.5 + (-up * focal_px / depth + rng.uniform(-noise_px, noise_px)) / height])
            return uv

        bottom, top = image(0.0), image(shared)
        if bottom is None or top is None:
            return None
        if any(not (0.02 <= u <= 0.98 and 0.02 <= v <= 0.98) for u, v in bottom + top):
            return None
        body = {
            "method": METHOD, "width": width, "height": height, "floorXZ": floor,
            "bottomUV": bottom, "topUV": top,
        }
        expected = dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll"),
                            (*location, pitch, yaw, roll)))
        return body, expected, hfov, shared

    def test_random_camera_poses_recover_within_tolerance(self):
        rng = random.Random(20261217)
        cases = 0
        while cases < 3:
            scene = self._scene(rng)
            if scene is None:
                continue
            body, expected, hfov, shared = scene
            with self.subTest(case=cases):
                result = solve_eight_point(body)
                pos_err = math.dist([result["unity"][k] for k in ("posX", "posY", "posZ")],
                                    [expected[k] for k in ("posX", "posY", "posZ")])
                self.assertLess(pos_err, 0.15)
                for key in ("pitch", "yaw", "roll"):
                    self.assertAlmostEqual(result["unity"][key], expected[key], delta=2.0)
                self.assertAlmostEqual(result["measurement"]["horizontalFovDeg"], hfov, delta=3.0)
                self.assertAlmostEqual(result["measurement"]["heightM"], shared, delta=0.08)
                self.assertLess(result["rmsPx"], 4.0)
            cases += 1

    def test_random_top_click_order_matches_original_pairs(self):
        rng = random.Random(7)
        while True:
            scene = self._scene(rng)
            if scene is not None:
                break
        body, _, _, _ = scene
        original_top = [list(p) for p in body["topUV"]]
        order = list(range(4))
        rng.shuffle(order)
        shuffled = {**body, "topUV": [original_top[i] for i in order]}
        result = solve_eight_point(shuffled)
        for actual, wanted in zip(result["measurement"]["topUV"], original_top):
            self.assertLess(math.hypot(actual[0] - wanted[0], actual[1] - wanted[1]), 1e-5)


if __name__ == "__main__":
    unittest.main()

import copy
import json
import math
from pathlib import Path
import random
import tempfile
import unittest

from eight_point_camera import METHOD, solve_eight_point


def measured_scene(noise_px=0.):
    width, height = 1920, 1080
    location = (2.25, 2.9, -7.4)
    pitch, yaw, roll = (14., -12., 4.)
    hfov, shared_height = 67., 1.52
    floor = [[-2., -1.5], [2., -1.7], [1.8, 4.], [-2.2, 3.8]]
    # Independent renderer: apply inverse yaw, pitch, then roll in world
    # metres, map camera coordinates to a square-pixel sensor, and add pick noise.
    a, b, c = map(math.radians, (pitch, yaw, roll))
    focal_px = width / (2 * math.tan(math.radians(hfov) / 2))
    rng = random.Random(43)

    def image(y):
        uv = []
        for x, z in floor:
            dx, dy, dz = (x-location[0], y-location[1], z-location[2])
            vx = math.cos(b)*dx - math.sin(b)*dz
            vz = math.sin(b)*dx + math.cos(b)*dz
            vy = math.cos(a)*dy + math.sin(a)*vz
            depth = -math.sin(a)*dy + math.cos(a)*vz
            right = math.cos(c)*vx + math.sin(c)*vy
            up = -math.sin(c)*vx + math.cos(c)*vy
            uv.append([.5 + (right*focal_px/depth + rng.uniform(-noise_px, noise_px))/width,
                       .5 + (-up*focal_px/depth + rng.uniform(-noise_px, noise_px))/height])
        return uv

    payload = {
        "method": METHOD, "width": width, "height": height,
        "floorXZ": floor, "bottomUV": image(0.), "topUV": image(shared_height),
        "heightM": shared_height, "horizontalFovDeg": hfov,
        "roomCode": "4829", "anchorId": "marker:0", "cameraKey": "camera-test", "delayMs": 57,
    }
    expected = dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll"),
                        (*location, pitch, yaw, roll)))
    return payload, expected


class TestEightPointPose(unittest.TestCase):
    def assertPose(self, result, expected, metres, degrees):
        self.assertLess(math.dist([result["unity"][key] for key in ("posX", "posY", "posZ")],
                                  [expected[key] for key in ("posX", "posY", "posZ")]), metres)
        for key in ("pitch", "yaw", "roll"):
            self.assertAlmostEqual(result["unity"][key], expected[key], delta=degrees)

    def test_irregular_floor_exact_pose_and_renderer_projection(self):
        payload, expected = measured_scene()
        result = solve_eight_point(payload)
        self.assertPose(result, expected, 1e-7, 1e-6)
        self.assertLess(result["rmsPx"], 1e-8)
        projection = result["matrix"]
        for y, observed in ((0, payload["bottomUV"]), (payload["heightM"], payload["topUV"])):
            for (x, z), (u, v) in zip(payload["floorXZ"], observed):
                basis = (x / 3, (y - .75) / 3, (z - 1.25) / 3, 1)
                a, b, depth = (sum(c * f for c, f in zip(row, basis)) for row in projection)
                self.assertGreater(depth, .08)
                self.assertAlmostEqual(.5 + a/depth, u, places=8)
                self.assertAlmostEqual(.5 + b/depth, v, places=8)

    def test_pick_noise(self):
        payload, expected = measured_scene(noise_px=2)
        result = solve_eight_point(payload)
        self.assertPose(result, expected, .065, .55)
        self.assertLess(result["rmsPx"], 2.5)

    def test_auto_lens_and_height_from_eight_clicks_only(self):
        payload, expected = measured_scene()
        auto = {k: v for k, v in payload.items() if k not in ("heightM", "horizontalFovDeg")}
        result = solve_eight_point(auto)
        self.assertPose(result, expected, 1e-5, 1e-4)
        self.assertLess(result["rmsPx"], 1e-5)
        self.assertAlmostEqual(result["measurement"]["horizontalFovDeg"], 67., delta=.05)
        self.assertAlmostEqual(result["measurement"]["heightM"], 1.52, delta=.01)

    def test_auto_lens_and_height_survive_pick_noise(self):
        payload, expected = measured_scene(noise_px=2)
        auto = {k: v for k, v in payload.items() if k not in ("heightM", "horizontalFovDeg")}
        result = solve_eight_point(auto)
        self.assertPose(result, expected, .12, .9)
        self.assertAlmostEqual(result["measurement"]["horizontalFovDeg"], 67., delta=2.)
        self.assertAlmostEqual(result["measurement"]["heightM"], 1.52, delta=.05)

    def test_auto_top_clicks_can_arrive_in_any_order(self):
        payload, expected = measured_scene()
        auto = {k: v for k, v in payload.items() if k not in ("heightM", "horizontalFovDeg")}
        auto["topUV"] = [auto["topUV"][2], auto["topUV"][0], auto["topUV"][3], auto["topUV"][1]]
        result = solve_eight_point(auto)
        self.assertPose(result, expected, 1e-4, 1e-3)
        for actual, wanted in zip(result["measurement"]["topUV"], payload["topUV"]):
            self.assertLess(math.hypot(actual[0] - wanted[0], actual[1] - wanted[1]), 1e-6)

    def test_bad_top_click_returns_warning_but_keeps_solution(self):
        for bad in range(4):
            payload, _ = measured_scene()
            auto = {k: v for k, v in payload.items() if k not in ("heightM", "horizontalFovDeg")}
            auto["topUV"] = [list(p) for p in auto["topUV"]]
            auto["topUV"][bad][0] += .04
            auto["topUV"][bad][1] += .03
            result = solve_eight_point(auto)
            self.assertTrue(result["ok"])
            self.assertEqual(result["quality"], "WARN")
            self.assertTrue(result["warning"])

    def test_multiple_residuals_report_warning_without_rejecting(self):
        def uv(points):
            return [[(x - 389.55) / 805.903, (y + 66.719) / 453.316] for x, y in points]
        body = dict(width=1920, height=1080,
                    floorXZ=[[-1.554, -.109], [1.554, -.109], [1.554, 3.209], [-1.554, 3.209]],
                    bottomUV=uv([(1166, 371), (921, 231), (626, 218), (436, 344)]))
        for points in ([(1183, 201), (925, 164), (629, 146), (438, 172)],
                       [(1181.45, 203.54), (925.36, 162.33), (628.14, 148.12), (437.68, 169.17)]):
            result = solve_eight_point(dict(body, topUV=uv(points)))
            detail = result["diagnostics"]
            self.assertTrue(result["ok"])
            self.assertEqual(result["quality"], "WARN")
            self.assertEqual(detail["badTop"], [])
            self.assertEqual(detail["badBottom"], [])
            self.assertGreater(result["rmsPx"], detail["rmsLimitPx"])
            self.assertEqual(len(detail["bottomPx"]), 4)
            self.assertEqual(len(detail["topPx"]), 4)

    def test_independent_floor_and_shuffled_upper_click_diagnostics(self):
        scene, _ = measured_scene()
        body = {k: v for k, v in scene.items() if k not in ("heightM", "horizontalFovDeg")}
        body["topUV"] = [body["topUV"][i] for i in [1, 2, 0, 3]]
        body["bottomUV"] = [list(point) for point in body["bottomUV"]]
        body["bottomUV"][0][0] += .04
        body["bottomUV"][0][1] += .03
        result = solve_eight_point(body)
        detail = result["diagnostics"]
        self.assertTrue(result["ok"])
        self.assertEqual(result["quality"], "WARN")
        self.assertEqual(detail["topClickByCorner"], [2, 0, 1, 3])
        self.assertEqual(detail["badBottom"], [0])
        self.assertEqual(detail["badTop"], [])

    def test_wrong_height_fov_or_order_reports_or_rejects(self):
        payload, _ = measured_scene()
        for changed in ({"heightM": 1.92}, {"horizontalFovDeg": 80}):
            result = solve_eight_point({**payload, **changed})
            self.assertTrue(result["ok"])
        with self.assertRaises(ValueError):
            solve_eight_point({**payload, "topUV": payload["bottomUV"]})

    def test_malformed_and_degenerate_geometry(self):
        payload, _ = measured_scene()
        for changed in ({"heightM": True}, {"horizontalFovDeg": math.nan},
                        {"width": True}, {"height": 1024.2},
                        {"floorXZ": [[0, 0], [1, 0], [2, 0], [3, 0]]},
                        {"floorXZ": [[0, 0], [1, 1], [0, 1], [1, 0]]},
                        {"bottomUV": [[.4, .4]] * 4}, {"topUV": [[-1, .5]] * 4}, {"topUV": []}):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                solve_eight_point({**payload, **changed})

    def test_random_pose_sweep_recovers_exact_camera_pose(self):
        rng = random.Random(20261217)
        floor = [[-2., -1.5], [2., -1.7], [1.8, 4.], [-2.2, 3.8]]
        for case in range(12):
            width, height = 1280, 720
            for _attempt in range(200):
                location = (2.25 + rng.uniform(-1, 1), 2.9 + rng.uniform(-.6, .6),
                            -7.4 + rng.uniform(-1, 1))
                pitch = 14 + rng.uniform(-4, 4)
                yaw = -12 + rng.uniform(-8, 8)
                roll = 4 + rng.uniform(-2, 2)
                hfov = 67 + rng.uniform(-5, 5)
                shared_height = 1.52 + rng.uniform(-.25, .25)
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
                        uv.append([.5 + right * focal_px / depth / width,
                                   .5 - up * focal_px / depth / height])
                    return uv

                bottom, top = image(0.), image(shared_height)
                def min_edge(pts):
                    return min(math.hypot((pts[(i + 1) % 4][0] - pts[i][0]) * width,
                                          (pts[(i + 1) % 4][1] - pts[i][1]) * height)
                               for i in range(4))

                if (all(.02 <= u <= .98 and .02 <= v <= .98 for u, v in bottom + top)
                        and min_edge(bottom) > 30 and min_edge(top) > 30):
                    break
            else:
                self.fail(f"could not generate an in-frame scene for case {case}")

            payload = {
                "method": METHOD, "width": width, "height": height,
                "floorXZ": floor, "bottomUV": bottom, "topUV": top,
                "heightM": shared_height, "horizontalFovDeg": hfov,
                "roomCode": "4829", "anchorId": "marker:0", "cameraKey": f"camera-{case}",
            }
            result = solve_eight_point(payload)
            expected = dict(zip(("posX", "posY", "posZ", "pitch", "yaw", "roll"),
                                (*location, pitch, yaw, roll)))
            with self.subTest(case=case):
                self.assertLess(math.dist(
                    [result["unity"][key] for key in ("posX", "posY", "posZ")],
                    [expected[key] for key in ("posX", "posY", "posZ")]), 1e-5)
                for key in ("pitch", "yaw", "roll"):
                    self.assertAlmostEqual(result["unity"][key], expected[key], delta=1e-4)
                self.assertLess(result["rmsPx"], 1e-6)


class TestEightPointHTTP(unittest.TestCase):
    def setUp(self):
        from test_server import TestArenaServerV2
        self.fx = TestArenaServerV2("test_wire_struct_exact_offsets")
        self.fx.setUp()
        self.addCleanup(self.fx.tearDown)
        self.scratch = tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        self.server = self.fx.server
        self.save_path = Path(self.scratch.name) / "calibration.json"
        self.server.sideline_calib_path = self.save_path
        self.server.get_room("4829").anchor_id = "marker:0"
        self.payload, self.expected = measured_scene(noise_px=1.0)

    def request(self, method, body=None):
        code, _, response = self.fx.http_req(method, "/api/sideline/calibration", body)
        return code, json.loads(response)

    def test_preview_save_get_and_disk_reload(self):
        original = self.server.get_sideline_calibration()
        forged = {**self.payload, "matrix": [[99.] * 4] * 3, "unity": {"fov": 42}, "rms": 0}
        code, res = self.request("POST", {**forged, "preview": True})
        self.assertEqual(code, 200)
        self.assertEqual(self.server.get_sideline_calibration(), original)
        self.assertFalse(self.save_path.exists())
        code, res = self.request("POST", forged)
        self.assertEqual(code, 200)
        cal = res["calibration"]
        self.assertNotEqual(cal["matrix"], forged["matrix"])
        self.assertEqual(cal["delayMs"], 57)
        self.assertAlmostEqual(cal["unity"]["posY"], self.expected["posY"], delta=.04)
        self.assertEqual(self.request("GET")[1]["calibration"], cal)
        self.assertEqual(json.loads(json.dumps(self.server._load_sideline_calibration())), cal)
        tampered = copy.deepcopy(cal)
        tampered["matrix"] = forged["matrix"]
        self.save_path.write_text(json.dumps(tampered))
        self.assertEqual(json.loads(json.dumps(self.server._load_sideline_calibration())), cal)
        tampered["measurement"]["topUV"] = []
        self.save_path.write_text(json.dumps(tampered))
        self.assertIsNone(self.server._load_sideline_calibration())

    def test_invalid_or_unwritable_leaves_active_untouched(self):
        self.assertEqual(self.request("POST", self.payload)[0], 200)
        prev = self.save_path.read_bytes()
        state = self.request("GET")[1]["calibration"]
        for mutated in ({"topUV": []}, {"anchorId": "marker:1"},
                        {"roomCode": "0000"}, {"cameraKey": ""}):
            self.assertEqual(self.request("POST", {**self.payload, **mutated})[0], 400)
            self.assertEqual(self.save_path.read_bytes(), prev)
        self.server.sideline_calib_path = self.save_path.parent / "no-dir" / "calibration.json"
        self.assertEqual(self.request("POST", self.payload)[0], 500)
        self.assertEqual(self.request("GET")[1]["calibration"], state)
        self.assertEqual(self.save_path.read_bytes(), prev)

    def test_bad_top_click_returns_dashboard_detail(self):
        auto = {k: v for k, v in self.payload.items() if k not in ("heightM", "horizontalFovDeg")}
        auto["topUV"] = [list(p) for p in auto["topUV"]]
        auto["topUV"][1][0] += .05
        auto["topUV"][1][1] += .04
        code, res = self.request("POST", auto)
        self.assertEqual(code, 200)
        self.assertEqual(res["calibration"]["quality"], "WARN")
        self.assertTrue(res["calibration"]["warning"])


if __name__ == "__main__":
    unittest.main()

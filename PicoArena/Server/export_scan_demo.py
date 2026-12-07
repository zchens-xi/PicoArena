#!/usr/bin/env python3
"""Package a saved scan, its calibrated camera and original JPEG as one offline page."""
from argparse import ArgumentParser
from base64 import b64encode
import json
import math
from pathlib import Path
import tempfile

def build_demo(snapshot, fit, jpeg, template, projection_jpeg=None):
    room = fit.get("roomCode")
    points = snapshot.get("points", [])
    views = snapshot.get("views", [])
    pose = fit.get("cameraToArena", [])
    fov = [fit.get("horizontalFov"), fit.get("verticalFov")]
    distortion = fit.get("radialDistortion", {}).get("k1", 0)
    matrix = fit.get("pinholeApproximationMatrix", [])
    if snapshot.get("status") != "ready" or snapshot.get("roomCode") != room or not points:
        raise ValueError("请提供来自同一房间的已完成扫场快照和机位参数。")
    if any(not len(row) == 3 or not all(math.isfinite(v) for v in row) for row in points + views):
        raise ValueError("扫场点云包含无效坐标。")
    if (len(pose) != 3 or any(len(row) != 4 or not all(math.isfinite(v) for v in row) for row in pose)
            or not all(isinstance(v, (int, float)) and 1 < v < 175 for v in fov)
            or not math.isfinite(distortion)):
        raise ValueError("机位参数无效。")
    if len(matrix) != 3 or any(len(row) != 4 or not all(math.isfinite(v) for v in row) for row in matrix):
        raise ValueError("机位文件缺少场边投影矩阵。")
    if not jpeg.startswith(b"\xff\xd8") or not jpeg.endswith(b"\xff\xd9"):
        raise ValueError("请提供完整的 JPEG 照片。")

    # Use the same quantized endpoints as the map viewer to bind the camera to this snapshot.
    endpoints = [math.floor(value * 10000 + .5) for point in (points[0], points[-1]) for value in point]
    map_key = ",".join(map(str, [snapshot.get("anchorId") or "", len(points), *endpoints]))
    payload = {
        "room": room,
        "map": snapshot,
        "camera": {"room": room, "mapKey": map_key, "pose": pose, "hfov": fov[0], "vfov": fov[1], "k1": distortion},
        "matrix": matrix,
        "photo": "data:image/jpeg;base64," + b64encode(jpeg).decode("ascii"),
    }
    if projection_jpeg is not None:
        if not projection_jpeg.startswith(b"\xff\xd8") or not projection_jpeg.endswith(b"\xff\xd9"):
            raise ValueError("请提供与机位矩阵配套的去畸变 JPEG。")
        payload["projectionPhoto"] = "data:image/jpeg;base64," + b64encode(projection_jpeg).decode("ascii")
    elif distortion == 0:
        payload["projectionPhoto"] = payload["photo"]
    marker = '<script type="application/json" id="scanDemoData">'
    if template.count(marker) != 1:
        raise ValueError("扫场地图模板缺少演示数据入口。")
    safe_data = json.dumps(payload, separators=(",", ":"), allow_nan=False).replace("<", "\\u003c")
    return template.replace(marker, marker + safe_data, 1)


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--map", type=Path, required=True, help="Room map API snapshot JSON with roomCode")
    parser.add_argument("--camera", type=Path, required=True, help="Calibrated camera JSON")
    parser.add_argument("--photo", type=Path, required=True, help="JPEG used to calculate the camera")
    parser.add_argument("--projection-photo", type=Path, help="The same JPEG corrected for the fitted lens distortion")
    parser.add_argument("--output", type=Path, required=True, help="Self-contained HTML file")
    args = parser.parse_args()
    template = Path(__file__).with_name("scan_map.html").read_text(encoding="utf-8")
    html = build_demo(json.loads(args.map.read_text(encoding="utf-8")),
                      json.loads(args.camera.read_text(encoding="utf-8")),
                      args.photo.read_bytes(), template,
                      args.projection_photo.read_bytes() if args.projection_photo else None)
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=args.output.parent, delete=False) as temp:
        temp.write(html)
    Path(temp.name).replace(args.output)


if __name__ == "__main__":
    main()

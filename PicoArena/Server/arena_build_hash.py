"""Build identity shared by the Unity clients and the LAN server."""

import hashlib
from pathlib import Path
import re


# Keep these source inputs and the record format in sync with ArenaBuildHashSources.cs.
FILES = (
    "Packages/manifest.json", "Server/arena_build_hash.py", "Server/arena_server.py",
    "Server/camera_calibrator.py", "Server/eight_point_camera.py", "Server/room_codes.py", "Server/room_scan.py",
)
FOLDERS = ("Assets/Scripts", "Assets/Shaders", "Assets/Resources/Models", "Assets/Resources/Practice")
TEXT_EXTENSIONS = {".asmdef", ".cs", ".hlsl", ".json", ".py", ".shader"}
PACKET_MARKER = b"\xfa"
STAMP_NAME = "arena-build-hash.txt"


def load_build_hash(stamp=None):
    root = Path(__file__).resolve().parent.parent
    packaged_stamp = Path(__file__).resolve().with_name(STAMP_NAME)
    if stamp is not None or packaged_stamp.is_file():
        value = Path(stamp or packaged_stamp).read_text(encoding="utf-8").strip()
        if not re.fullmatch(r"[0-9a-f]{64}", value):
            raise ValueError("Invalid LAN build hash in build stamp")
        return value

    # The GitHub mirror also exposes the server at the repository root.
    mirrored_project = root / "PicoArena"
    if (mirrored_project / "Server" / Path(__file__).name).is_file():
        root = mirrored_project

    if not all((root / folder).is_dir() for folder in FOLDERS):
        raise ValueError(f"Server-only deployment requires {STAMP_NAME} from the matching client build")
    paths = list(FILES)
    for folder in FOLDERS:
        paths.extend(
            file.relative_to(root).as_posix()
            for file in (root / folder).rglob("*")
            if file.is_file() and (file.suffix in TEXT_EXTENSIONS or file.suffix == ".fbx")
        )
    bundle = hashlib.sha256()
    for name in sorted(paths, key=lambda name: name.encode("utf-16-be")):
        path = root / name
        content = path.read_bytes()
        if path.suffix in TEXT_EXTENSIONS:
            content = content.replace(b"\r\n", b"\n")
        bundle.update(f"{hashlib.sha256(content).hexdigest()}  {name}\n".encode("utf-8"))
    return bundle.hexdigest()


def packet_header(build_hash):
    return PACKET_MARKER + bytes.fromhex(build_hash)

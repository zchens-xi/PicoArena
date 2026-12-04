"""PicoArena 云端房号分配。通过 HTTPS 反向代理对现场电脑提供服务。"""

import argparse
import hmac
import json
import os
import secrets
import sqlite3
import time
from contextlib import closing
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

FIRST_CODE = 1000
CODE_COUNT = 9000
LEASE_SECONDS = 24 * 60 * 60


def reserve_code(db_path: str) -> str | None:
    now = int(time.time())
    with closing(sqlite3.connect(db_path, timeout=5)) as db, db:
        db.execute("CREATE TABLE IF NOT EXISTS rooms (code INTEGER PRIMARY KEY, expires INTEGER NOT NULL)")
        db.execute("BEGIN IMMEDIATE")
        db.execute("DELETE FROM rooms WHERE expires <= ?", (now,))
        occupied = {row[0] for row in db.execute("SELECT code FROM rooms")}
        start = secrets.randbelow(CODE_COUNT)
        for offset in range(CODE_COUNT):
            code = FIRST_CODE + (start + offset) % CODE_COUNT
            if code not in occupied:
                db.execute("INSERT INTO rooms VALUES (?, ?)", (code, now + LEASE_SECONDS))
                return str(code)
    return None


def main() -> None:
    parser = argparse.ArgumentParser(description="PicoArena 云端房号服务")
    parser.add_argument("--port", type=int, default=8766)
    parser.add_argument("--db", default="room_codes.sqlite3")
    args = parser.parse_args()
    token = os.getenv("PICOARENA_ROOM_CODE_TOKEN", "")
    if len(token) < 24 or not token.isascii():
        parser.error("请通过 PICOARENA_ROOM_CODE_TOKEN 设置至少 24 位的随机令牌")

    class Handler(BaseHTTPRequestHandler):
        def send_json(self, status: HTTPStatus, data: dict) -> None:
            body = json.dumps(data, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_POST(self) -> None:
            if self.path != "/v1/room-codes":
                self.send_json(HTTPStatus.NOT_FOUND, {"error": "接口不存在"})
                return
            auth = self.headers.get("Authorization", "").encode("utf-8")
            if not hmac.compare_digest(auth, f"Bearer {token}".encode("ascii")):
                self.send_json(HTTPStatus.UNAUTHORIZED, {"error": "令牌无效"})
                return
            try:
                code = reserve_code(args.db)
            except sqlite3.Error:
                self.send_json(HTTPStatus.SERVICE_UNAVAILABLE, {"error": "房号暂不可用"})
                return
            if code is None:
                self.send_json(HTTPStatus.SERVICE_UNAVAILABLE, {"error": "今日可用房号已用完"})
                return
            self.send_json(HTTPStatus.CREATED, {"code": code, "leaseSeconds": LEASE_SECONDS})

    with ThreadingHTTPServer(("127.0.0.1", args.port), Handler) as server:
        server.serve_forever()


if __name__ == "__main__":
    main()

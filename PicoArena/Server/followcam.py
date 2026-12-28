"""Local camera rehearsal. Test rooms live only for this process."""
import argparse
import contextlib
import http.client
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import time
import webbrowser

from arena_server import ArenaServer, DEFAULT_DISCOVERY_PORT, DEFAULT_UDP_PORT

HERE = Path(__file__).resolve().parent
PHONE = "org.picoarena.camera"
PICO = "com.picoarena.phasebreak"
BOX = dict(face="plain", width=.21, depth=.40, height=.14, measureFloor=True)
ROOM = "4829"


def api(port, action="", body=None):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=4)
    try:
        if action:
            conn.request("POST", f"/api/rooms/{ROOM}/{action}", json.dumps(body or {}),
                         {"Content-Type": "application/json"})
        else:
            conn.request("GET", f"/api/state?code={ROOM}")
        response = conn.getresponse()
        data = json.loads(response.read())
        if response.status != 200:
            raise RuntimeError(data.get("error", str(response.status)))
        return data
    finally:
        conn.close()


class Rehearsal:
    def __init__(self, mode="solo", lan=False, http_port=0):
        self.mode = mode
        self.solo = mode == "solo"
        self.lan = lan or not self.solo
        self.server = ArenaServer(
            host="0.0.0.0" if self.lan else "127.0.0.1",
            http_port=http_port, udp_port=0 if self.solo else DEFAULT_UDP_PORT,
            discovery_port=0 if self.solo else DEFAULT_DISCOVERY_PORT,
            quiet=True, default_room=None, court_directory=None,
            enable_mediamtx=False, allow_port_fallback=False)
        if self.solo:
            self.server.broadcast_addrs = []
        self.server.create_room(code=ROOM, manual_court=True)
        self.rounds = 0
        self.finished = None
        self.last_live = None
        self.pin = None

    def start(self):
        self.server.start()
        self.port = self.server.http_port
        state = api(self.port)
        state = api(self.port, "anchor", dict(expectedAnchorId=state["anchorId"],
                    mode="box", width=3, length=4, box=BOX))
        self.anchor = state["anchorId"]
        self.pin = api(self.port, "camera-pin", dict(expectedAnchorId=self.anchor))["pin"]
        if self.solo:
            for team in (0, 1):
                api(self.port, "bots", dict(action="add", team=team))
        elif self.mode == "pico":
            api(self.port, "bots", dict(action="add", team=1))
        return f"http://127.0.0.1:{self.port}/" + (f"mobile?code={ROOM}" if self.solo else "")

    def tick(self):
        # Only drive the dedicated AI room. Never drive a match with players.
        if not self.solo:
            return
        with self.server.lock:
            room = self.server.get_room(ROOM)
            if not room or room.anchor_id != self.anchor or room.camera_pin != self.pin:
                return
            if len(room.players) != 2 or any(not p.is_bot for p in room.players.values()):
                return
            now = time.monotonic()
            live = bool(room.mobile_frame and now-room.mobile_frame[0] < 2)
            if live != self.last_live:
                print("电脑已收到手机画面" if live else "等待手机开始转播", flush=True)
                self.last_live = live
            if not live:
                if room.state in ("COUNTDOWN", "PLAYING"):
                    room.reset_match()
                return
            if room.state == "SUMMARY":
                if self.finished is None:
                    self.finished = now
                if now-self.finished < 4:
                    return
                room.reset_match()
            if room.state == "WAITING" and room.ready_to_play(now):
                room.start_match(countdown=2)
                self.finished = None
                self.rounds += 1
                print(f"AI 试拍第 {self.rounds} 局", flush=True)

    def stop(self):
        self.server.stop()


def adb_path():
    exe = "adb.exe" if os.name == "nt" else "adb"
    sdk = Path("unity/2022.3.62f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools")
    for path in [HERE.parent/"platform-tools"/exe] + [p/sdk/exe for p in HERE.parents[:5]]:
        if path.is_file():
            return str(path)
    if shutil.which(exe):
        return exe
    raise RuntimeError("未找到 Android platform-tools 中的 adb")


def adb(*args, timeout=15):
    result = subprocess.run([adb_path(), *args], capture_output=True, text=True,
                            errors="replace", timeout=timeout)
    if result.returncode:
        raise RuntimeError(result.stderr.strip() or "USB 设备无响应")
    return result.stdout.strip()


def devices():
    found = {}
    for line in adb("devices", "-l").splitlines():
        fields = line.split()
        if len(fields) < 3 or fields[1] != "device" or (not any(s.startswith("usb:") for s in fields) and (os.name!="nt" or ":" in fields[0])):
            continue
        model = next((s[6:] for s in fields if s.startswith("model:")), "")
        if model.upper().replace("-", "_") == "PGT_AN10":
            found[fields[0]] = "phone"
        elif model.upper().replace("_"," ") in ("A8110", "PICO 4"):
            found[fields[0]] = "pico"
    return found


def prepare(serial, kind, trial):
    def run(*args, **kw):
        return adb("-s", serial, *args, **kw)
    phone = kind == "phone"
    package = PHONE if phone else PICO
    name = "PicoArena-Camera.apk" if phone else "PicoArena-MR.apk"
    apk = HERE.parent / name
    if not apk.exists():
        apk = HERE.parent / ("Camera/build" if phone else "Builds") / name
    # Skip the exact build already present. Do not downgrade or clear app data.
    import hashlib
    digest = hashlib.sha256(apk.read_bytes()).hexdigest()
    def installed():
        try:
            raw = run("shell", "pm", "path", "--user", "0", package)
            path = next((s[8:] for s in raw.splitlines() if s.endswith("/base.apk")), "")
            if path and re.fullmatch(r"/[a-zA-Z0-9_./=+~-]+", path):
                return run("shell","sha256sum",path).split()[0]
        except (RuntimeError,IndexError):
            pass
        return None
    current = installed()
    if current != digest:
        if current and not phone:
            raise RuntimeError("头显装有其他构建，保留现有版本，请先核对头显版本")
        report = run("install","--no-incremental","--user","0","-r",str(apk),timeout=120)
        if "Success" not in report:
            raise RuntimeError(report)
    if not phone:
        run("shell","am","start","-W","-n",PICO+"/com.unity3d.player.UnityPlayerActivity")
        print("PICO 4 已启动 · 进入房间 "+ROOM,flush=True)
        return None
    reverse = None
    if trial.lan:
        network = run("shell","ip","-4","addr","show","wlan0")
        addr = re.search(r"inet (\d+\.\d+\.\d+\.\d+)/", network)
        if not addr:
            raise RuntimeError("请让手机与电脑连接同一 Wi-Fi")
        with socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as sock:
            sock.connect((addr[1], trial.port))
            host = sock.getsockname()[0] + ":" + str(trial.port)
    else:
        port = run("reverse","tcp:0",f"tcp:{trial.port}")
        if not port.isdigit():
            raise RuntimeError("USB 试拍端口建立失败")
        reverse = "tcp:"+port
        host = "127.0.0.1:"+port
    try:
        result = run("shell","am","start","-W","-S","-n",PHONE+"/.Main",
                     "--es","trialHost",host,"--es","trialRoom",ROOM,"--es","trialKey",trial.pin)
        if "Status: ok" not in result:
            raise RuntimeError("请解锁手机后重试")
    except Exception:
        if reverse:
            run("reverse","--remove",reverse)
        raise
    print("手机已预填试拍房间 · 点「连接并预览」",flush=True)
    return reverse


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--mode", choices=("solo","pico","match"), default="solo")
    p.add_argument("--lan",action="store_true",help="同一可信 Wi-Fi 下允许拔线跟拍")
    p.add_argument("--no-browser",action="store_true")
    p.add_argument("--no-device",action="store_true")
    p.add_argument("--http-port",type=int,default=0)
    p.add_argument("--wait",type=int,default=600,help="等待第一次连接的秒数")
    args = p.parse_args()
    trial = Rehearsal(args.mode,args.lan,args.http_port)
    done = {}
    opened = False
    def finish(*_):
        raise KeyboardInterrupt()
    signal.signal(signal.SIGTERM, finish)
    try:
        url = trial.start()
        print("PicoArena · 仅本次试拍有效",url,flush=True)
        if not args.no_device:
            print("等待已授权的荣耀手机 · 如果只有文件传输，请开启 USB 调试", flush=True)
        elif not args.no_browser:
            webbrowser.open(url)
        deadline = time.monotonic()+args.wait
        check = 0
        while True:
            trial.tick()
            if not args.no_device and time.monotonic()>=check:
                check = time.monotonic()+2
                for serial,kind in devices().items():
                    if serial in done or (trial.solo and kind!="phone"):
                        continue
                    done[serial] = prepare(serial, kind, trial)
                    if not args.no_browser and not opened:
                        opened = webbrowser.open(url)
                if not done and time.monotonic()>deadline:
                    raise RuntimeError("尚无已授权的手机连接，本次试拍已结束")
            time.sleep(.2)
    except KeyboardInterrupt:
        pass
    finally:
        for serial,port in done.items():
            if port:
                with contextlib.suppress(Exception):
                    adb("-s",serial,"reverse","--remove",port)
        trial.stop()


if __name__=="__main__":
    try:
        main()
    except (RuntimeError, OSError, ValueError) as e:
        raise SystemExit(str(e))
    except subprocess.TimeoutExpired:
        raise SystemExit("设备未响应，请检查手机上的 USB 提示")

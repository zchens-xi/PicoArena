"""普通版 PICO 4 游戏防休眠。需要 USB 调试授权和 Android platform-tools。"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
REMOTE = "/data/local/tmp/picoarena-awake"
ACTIVITY = "com.picoarena.phasebreak/com.unity3d.player.UnityPlayerActivity"


def find_adb():
    name = "adb.exe" if os.name == "nt" else "adb"
    candidates = [os.getenv("ADB"), HERE / "platform-tools" / name, HERE / name, shutil.which(name)]
    for key in ("ANDROID_SDK_ROOT", "ANDROID_HOME"):
        if os.getenv(key):
            candidates.append(Path(os.environ[key]) / "platform-tools" / name)
    for root in list(HERE.parents)[:3]:
        candidates.extend(root.glob("unity/*/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/" + name))
    for path in candidates:
        if path and Path(path).is_file():
            return str(path)
    raise RuntimeError("找不到 adb。请把 Android platform-tools 文件夹放到本工具旁，或指定 ADB 环境变量。")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["start", "arm", "status", "stop", "check"], nargs="?", default="start")
    parser.add_argument("-s", "--serial", help="多台设备连接时指定 adb 序列号")
    parser.add_argument("--seconds", type=int, default=30, help="check 连续检查时长，至少 15 秒")
    args = parser.parse_args()
    tool = [find_adb()]
    if args.serial:
        tool += ["-s", args.serial]

    def run(*command, timeout=20):
        result = subprocess.run(tool + list(command), capture_output=True, timeout=timeout,
                                encoding="utf-8", errors="replace")
        if result.returncode:
            raise RuntimeError((result.stdout + result.stderr).strip() or "ADB 命令失败")
        return result.stdout.strip()

    model = run("shell", "getprop", "ro.product.model")
    if model != "A8110":
        raise RuntimeError(f"型号为 {model}，此工具仅用于普通版 PICO 4（A8110），没有更改设置。")
    # Replace by rename so updating the helper cannot truncate a running script.
    run("shell", "mkdir", "-p", REMOTE)
    run("push", str(HERE / "pico_awake.sh"), REMOTE + "/new.sh")
    run("shell", "mv", REMOTE + "/new.sh", REMOTE + "/pico_awake.sh")

    def control(action):
        return run("shell", "sh", REMOTE + "/pico_awake.sh", action)

    if args.action == "arm":
        if not run("shell", "pm", "path", "com.picoarena.phasebreak").startswith("package:"):
            raise RuntimeError("请先安装配套 APK。")
        control("arm")
        status = control("status")
        if "ARMED" not in status.splitlines():
            raise RuntimeError("未确认自动防休眠助手运行。")
        print("本次开机已启用自动防休眠。请在头显中正常打开游戏，退出时自动恢复休眠。")
        print(status)
    elif args.action == "start":
        run("shell", "input", "keyevent", "KEYCODE_WAKEUP")
        launch = run("shell", "am", "start", "-W", "-n", ACTIVITY, timeout=45)
        if "Error:" in launch or "Error type" in launch:
            raise RuntimeError(launch)
        control("start")
        status = control("status")
        if not status.startswith("ACTIVE\n"):
            raise RuntimeError("未能在独立 ADB 会话确认生效。请检查游戏是否在前台。\n" + status)
        print("已读回防休眠开关。请摘下头显后运行 check 检查实际唤醒状态。")
        print(status)
    elif args.action == "check":
        print("请摘下头显，保持 USB 连接。此检查不发送唤醒指令。", flush=True)
        start = time.monotonic()
        while True:
            status = control("status")
            if not status.startswith("ACTIVE\n") or "mWakefulness=Awake" not in status or "state=OFF" in status:
                raise RuntimeError("防休眠未启用、系统未保持唤醒或无法读取状态。\n" + status)
            elapsed = int(time.monotonic() - start)
            print(f"{elapsed} 秒，系统处于唤醒状态", flush=True)
            if elapsed >= max(args.seconds, 15):
                break
            time.sleep(3)
        print("检查期间系统保持唤醒。请戴回核对地贴和比赛暂停状态。")
    else:
        print(control(args.action))


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, OSError, subprocess.TimeoutExpired) as exc:
        print(f"操作未完成。{exc}", file=sys.stderr)
        sys.exit(1)

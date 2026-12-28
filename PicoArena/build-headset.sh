#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
root="$(cd ../.. && pwd)"
mkdir -p "$root/logs/plain-box"
"$root/tools/unity.sh" -batchmode -nographics -quit -projectPath "$PWD" -buildTarget Android -executeMethod PicoArena.Editor.PicoArenaSetup.BuildAndroid -logFile "$root/logs/plain-box/android.log"

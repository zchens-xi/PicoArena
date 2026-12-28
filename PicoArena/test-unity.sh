#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
root="$(cd ../.. && pwd)"
log="$root/logs/plain-box"
mkdir -p "$log"
"$root/tools/unity.sh" -batchmode -nographics -projectPath "$PWD" -buildTarget Android -runTests -testPlatform EditMode -testResults "$log/edit.xml" -logFile "$log/edit.log"

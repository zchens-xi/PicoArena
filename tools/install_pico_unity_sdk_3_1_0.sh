#!/usr/bin/env bash
set -euo pipefail

sdk_dir="${RUNNER_TEMP:-/tmp}/pico-unity-integration-sdk-3.1.0"
target_dir="${1:-PicoArena/Packages/com.unity.xr.picoxr}"
sdk_commit="b8477bb17f2a8258b6eb90a5398bf8b0d1e296d2"

if [[ ! -d "$sdk_dir/.git" ]]; then
  git clone --filter=blob:none --sparse --no-checkout \
    https://github.com/Pico-Developer/PICO-Unity-Integration-SDK.git "$sdk_dir"
fi
git -C "$sdk_dir" fetch --depth=1 origin "$sdk_commit"
git -C "$sdk_dir" checkout --detach "$sdk_commit"
git -C "$sdk_dir" sparse-checkout set Assets Editor Enterprise Platform Runtime SpatialAudio

rm -rf -- "$target_dir"
mkdir -p -- "$target_dir"
cp -a "$sdk_dir"/Assets "$sdk_dir"/Assets.meta \
  "$sdk_dir"/Editor "$sdk_dir"/Editor.meta \
  "$sdk_dir"/Enterprise "$sdk_dir"/Enterprise.meta \
  "$sdk_dir"/Platform "$sdk_dir"/Platform.meta \
  "$sdk_dir"/Runtime "$sdk_dir"/Runtime.meta \
  "$sdk_dir"/SpatialAudio "$sdk_dir"/SpatialAudio.meta \
  "$sdk_dir"/LICENSE.md "$sdk_dir"/LICENSE.md.meta \
  "$sdk_dir"/README.md "$sdk_dir"/README.md.meta \
  "$sdk_dir"/package.json "$sdk_dir"/package.json.meta \
  "$target_dir"/

test "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version"])' "$target_dir/package.json")" = "3.1.2"
test -f "$target_dir/Runtime/Scripts/PXR_Manager.cs"
test -f "$target_dir/Runtime/Scripts/Features/PXR_MixedReality.cs"

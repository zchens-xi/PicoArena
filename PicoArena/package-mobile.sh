#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
root="$(cd ../.. && pwd)"
out="$root/Builds/plain-box"
mkdir -p "$out"
id=$(cd Server; python3 -c 'import arena_build_hash;print(arena_build_hash.load_build_hash())')
test "$id" = "$(cat Builds/PicoArena-MR.apk.arena-build-hash.txt)"
cp Builds/PicoArena-MR.apk* Camera/build/PicoArena-Camera.apk Server/移动机位使用说明.md Server/盒子标定说明.md 审核与测试.md "$out/"
python3 - "$out" "$id" <<'PY'
import zipfile,sys
from pathlib import Path
out=Path(sys.argv[1])
with zipfile.ZipFile(out/'PicoArena-Server.zip','w',zipfile.ZIP_DEFLATED) as z:
 for f in sorted(Path('Server').rglob('*')):
  if f.is_file() and (len(f.parts)==2 or f.parts[1]=='vendor') and not f.name.startswith(('check_','test_','make_','sideline_calibration','arena-build-hash')) and f.suffix not in {'.log','.pid'}:
   z.write(f)
 z.writestr('Server/arena-build-hash.txt',sys.argv[2]+'\n')
with zipfile.ZipFile(out/'PicoArena-PlainBox-Kit.zip','w',zipfile.ZIP_STORED) as z:
 for name in ('PicoArena-MR.apk','PicoArena-Camera.apk','PicoArena-Server.zip','盒子标定说明.md','Box-17-A4.pdf','Court-ABCD-A4.pdf','移动机位使用说明.md','审核与测试.md'):
  z.write(out/name,name)
PY
cd "$out"
sha256sum *.apk *.zip *.pdf > SHA256SUMS.txt

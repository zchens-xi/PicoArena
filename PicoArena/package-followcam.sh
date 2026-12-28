#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
root="$(cd ../.. && pwd)"
out="$root/Builds/followcam06"
mkdir -p "$out/Server"
id=$(cd Server; python3 -B -c 'import arena_build_hash;print(arena_build_hash.load_build_hash())')
test "$id" = "$(cat Builds/PicoArena-MR.apk.arena-build-hash.txt)"
cp Builds/PicoArena-MR.apk* Camera/build/PicoArena-Camera.apk 试拍说明.md 一键试拍.{cmd,sh} "$out/"
python3 - "$out" "$id" <<'PY'
from pathlib import Path
import zipfile,sys,shutil,hashlib
out=Path(sys.argv[1])
files=[Path(n) for n in ('一键试拍.sh','一键试拍.cmd','试拍说明.md','PicoArena-MR.apk','PicoArena-MR.apk.arena-build-hash.txt','PicoArena-Camera.apk')]
for f in sorted(Path('Server').rglob('*')):
    if not f.is_file():continue
    if not (f.parts[1]=='vendor' or (len(f.parts)==2 and f.suffix in {'.py','.js','.html','.md','.cmd','.sh','.txt'}
            and not f.name.startswith(('check_','test_','make_','arena-build-hash')))):continue
    (out/f).parent.mkdir(parents=True,exist_ok=True)
    shutil.copy2(f,out/f)
    files.append(f)
stamp=Path('Server/arena-build-hash.txt')
(out/stamp).write_text(sys.argv[2]+'\n')
files.append(stamp)
name=Path("PicoArena-FollowCam-0.6.zip")
with zipfile.ZipFile(out/name,'w',zipfile.ZIP_DEFLATED,compresslevel=5) as z:
    for f in files:z.write(out/f,str(f),compress_type=zipfile.ZIP_STORED if f.suffix=='.apk' else zipfile.ZIP_DEFLATED)
with zipfile.ZipFile(out/name) as z:
    assert not z.testzip()
    assert not any(s.endswith(('.jks','.log','.pid')) for s in z.namelist())
(out/'SHA256SUMS.txt').write_text(''.join(hashlib.sha256((out/f).read_bytes()).hexdigest()+'  '+str(f)+'\n' for f in files+[name]))
print(out/name)
PY

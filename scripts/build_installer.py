"""Build the per-user Inno Setup installer from the current VERSION."""
import io
import json
import os
import shutil
import struct
import subprocess
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
PARTS = VERSION.split(".")
VERSION4 = VERSION if len(PARTS) >= 4 else VERSION + ".0"

candidates = [
    os.environ.get("ISCC", ""),
    shutil.which("iscc") or "",
    r"D:\Programs\InnoSetup7\ISCC.exe",
    r"D:\InnoSetup7\ISCC.exe",
    r"D:\Programs\Inno Setup 7\ISCC.exe",
    r"C:\Program Files\Inno Setup 7\ISCC.exe",
    r"C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    r"C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    r"C:\Program Files\Inno Setup 6\ISCC.exe",
]
exe = next((p for p in candidates if p and Path(p).is_file()), "")
if not exe:
    raise SystemExit("ISCC.exe not found; set ISCC or install Inno Setup 7")

art = ROOT / "installer" / "art" / "wizard.bmp"
if not art.is_file():
    raise SystemExit("installer art missing; run: py installer/make_art.py")



def crx_version(path: Path) -> str:
    data = path.read_bytes()
    header = struct.unpack("<I", data[8:12])[0]
    with zipfile.ZipFile(io.BytesIO(data[12 + header:])) as z:
        return json.loads(z.read("manifest.json"))["version"]


ext_version = crx_version(ROOT / "installer" / "ext" / "Lensing.crx")

out = ROOT / "dist" / f"Lensing-{VERSION}-setup.exe"
out.parent.mkdir(parents=True, exist_ok=True)
cmd = [exe, f"/DAppVersion={VERSION}", f"/DAppVersion4={VERSION4}",
       f"/DExtVersion={ext_version}",
       str(ROOT / "installer" / "Lensing.iss")]
print("run:", " ".join(cmd))
subprocess.run(cmd, cwd=ROOT, check=True)
if not out.is_file():
    raise SystemExit(f"installer not produced: {out}")
print("installer:", out, out.stat().st_size, "bytes")

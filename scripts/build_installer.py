"""Build the per-user NSIS installer from the current VERSION."""
import os
import shutil
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
PARTS = VERSION.split(".")
VERSION4 = VERSION if len(PARTS) >= 4 else VERSION + ".0"

candidates = [
    os.environ.get("MAKENSIS", ""),
    shutil.which("makensis") or "",
    r"D:\Programs\w64devkit\bin\makensis.exe",
    "C:/msys64/mingw64/bin/makensis.exe",
    "C:/msys64/usr/bin/makensis.exe",
    r"C:\Program Files (x86)\NSIS\makensis.exe",
    r"C:\Program Files\NSIS\makensis.exe",
]
exe = next((p for p in candidates if p and Path(p).is_file()), "")
if not exe:
    raise SystemExit("makensis not found; set MAKENSIS or install NSIS")

out = ROOT / "dist" / f"TurboGet-{VERSION}-setup.exe"
out.parent.mkdir(parents=True, exist_ok=True)
cmd = [exe, f"-DAPP_VERSION={VERSION}", f"-DAPP_VERSION4={VERSION4}",
       str(ROOT / "installer" / "TurboGet.nsi")]
print("run:", " ".join(cmd))
subprocess.run(cmd, cwd=ROOT, check=True)
if not out.is_file():
    raise SystemExit(f"installer not produced: {out}")
print("installer:", out, out.stat().st_size, "bytes")

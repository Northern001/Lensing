"""Write SHA256SUMS.txt for the current release assets."""
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"
VERSION = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
# The extension keeps its own version while it is unchanged.
EXT_VERSION = json.loads(
    (ROOT / "browser-extension" / "manifest.json").read_text(encoding="utf-8"))["version"]

gui = DIST / f"app-{VERSION}" / "lensing-gui.exe"
if not gui.exists():
    gui = ROOT / "lensing-gui.exe"

assets = [
    DIST / f"Lensing-{VERSION}-setup.exe",
    DIST / f"Lensing-{VERSION}-setup-lite.exe",
    DIST / f"Lensing-{VERSION}-win64.zip",
    DIST / f"Lensing-extension-{EXT_VERSION}.zip",
    ROOT / "lensing.exe",
    gui,
]
missing = [p.name for p in assets if not p.is_file()]
if missing:
    raise SystemExit("missing release assets: " + ", ".join(missing))

lines = []
for p in assets:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    lines.append(f"{h.hexdigest()}  {p.name}")
out = DIST / "SHA256SUMS.txt"
out.write_text("\n".join(lines) + "\n", encoding="utf-8")
print(out)
print(out.read_text(encoding="utf-8"))

"""Build the portable Windows zip and SHA256SUMS.txt.

Usage:  py scripts/build_portable.py
Output: dist/Lensing-<version>-win64.zip
        dist/SHA256SUMS.txt
"""
import hashlib
import os
import shutil
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def main() -> None:
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    exe = ROOT / "lensing.exe"
    # 1.1+: the desktop app is the self-contained .NET publish output.
    gui = DIST / f"app-{version}" / "lensing-gui.exe"
    if not gui.exists():
        gui = ROOT / "lensing-gui.exe"
    if not exe.exists():
        raise SystemExit("lensing.exe not found; build app/Lensing.Cli first (copy dist/cli-<ver>/lensing.exe to the repo root)")
    if not gui.exists():
        raise SystemExit("lensing-gui.exe not found; run dotnet publish first")

    stage = DIST / "stage" / "Lensing"
    shutil.rmtree(DIST / "stage", ignore_errors=True)
    stage.mkdir(parents=True)

    shutil.copy2(exe, stage)
    shutil.copy2(gui, stage)
    shutil.copy2(ROOT / "start-server.bat", stage)
    shutil.copy2(ROOT / "README.md", stage)
    shutil.copy2(ROOT / "LICENSE", stage)
    shutil.copytree(ROOT / "browser-extension", stage / "browser-extension")
    crx = ROOT / "installer" / "ext" / "Lensing.crx"
    if crx.is_file():
        shutil.copy2(crx, stage / "Lensing-extension.crx")
    shutil.copytree(ROOT / "extractors", stage / "extractors",
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))

    quick = (ROOT / "docs" / "portable-quickstart.txt").read_text(encoding="utf-8")
    quick = quick.replace("{{VERSION}}", version)
    (stage / "快速开始.txt").write_text(quick, encoding="utf-8-sig")

    zip_path = DIST / f"Lensing-{version}-win64.zip"
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        for path in stage.parent.rglob("*"):
            if path.is_file():
                z.write(path, path.relative_to(DIST / "stage"))

    sums = DIST / "SHA256SUMS.txt"
    sums.write_text(
        f"{sha256(zip_path)}  {zip_path.name}\n"
        f"{sha256(exe)}  lensing.exe\n"
        f"{sha256(gui)}  lensing-gui.exe\n",
        encoding="utf-8",
    )
    print("zip:", zip_path, zip_path.stat().st_size, "bytes")
    print("sums:", sums)
    print(sums.read_text(encoding="utf-8"))


if __name__ == "__main__":
    main()

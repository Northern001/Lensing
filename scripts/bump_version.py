"""One-command version bump for Lensing.

Usage:  python scripts/bump_version.py X.Y.Z [--no-crx]

Mechanical edits (VERSION is the single source of truth):
  * VERSION
  * app/Lensing.App/Lensing.App.csproj   (Version / FileVersion / AssemblyVersion)
  * browser-extension/manifest.json      (version)
  * README.md                            (current-version mentions and dist paths)
  * installer/ext/Lensing.crx            (re-signed through scripts/build_extension_crx.py)

The CHANGELOG.md section for the new version must already exist: it is the
source of the GitHub Release notes (scripts/build_release_notes.py).  Write
``## [X.Y.Z] - YYYY-MM-DD`` first, then run this script.

Release runbook: docs/releasing.md
"""
import argparse
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def patch(path: Path, pairs, required=True):
    """Byte-level replace so line endings (LF/CRLF) stay untouched."""
    raw = path.read_bytes()
    hits = 0
    for old, new in pairs:
        b_old = old.encode("utf-8")
        b_new = new.encode("utf-8")
        n = raw.count(b_old)
        hits += n
        if n == 0 and required:
            sys.exit("bump: pattern not found in %s: %r" % (path.name, old))
        raw = raw.replace(b_old, b_new)
    path.write_bytes(raw)
    return hits


def main():
    ap = argparse.ArgumentParser(description="Bump the Lensing version everywhere.")
    ap.add_argument("version", help="new version, e.g. 1.3.2")
    ap.add_argument("--no-crx", action="store_true", help="skip re-signing installer/ext/Lensing.crx")
    args = ap.parse_args()

    new = args.version.strip().lstrip("v")
    if not re.fullmatch(r"\d+\.\d+\.\d+", new):
        sys.exit("bump: version must look like X.Y.Z")
    old = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    if old == new:
        sys.exit("bump: already at %s" % new)

    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    if not re.search(r"^## \[" + re.escape(new) + r"\] - \d{4}-\d{2}-\d{2}\s*$", changelog, re.M):
        sys.exit("bump: CHANGELOG.md needs a '## [%s] - YYYY-MM-DD' section first" % new)

    old4 = old if old.count(".") >= 3 else old + ".0"
    new4 = new if new.count(".") >= 3 else new + ".0"

    (ROOT / "VERSION").write_text(new + "\n", encoding="utf-8", newline="")

    for rel in ("app/Lensing.App/Lensing.App.csproj", "app/Lensing.Core/Lensing.Core.csproj",
                "app/Lensing.Cli/Lensing.Cli.csproj"):
        patch(ROOT / rel, [
            ("<Version>%s</Version>" % old, "<Version>%s</Version>" % new),
            ("<FileVersion>%s</FileVersion>" % old4, "<FileVersion>%s</FileVersion>" % new4),
            ("<AssemblyVersion>%s</AssemblyVersion>" % old4, "<AssemblyVersion>%s</AssemblyVersion>" % new4),
        ])

    patch(ROOT / "browser-extension" / "manifest.json", [
        ('"version": "%s"' % old, '"version": "%s"' % new),
    ])

    hits = patch(ROOT / "README.md", [
        ("当前版本 **%s**" % old, "当前版本 **%s**" % new),
        ("**桌面应用（%s）：**" % old, "**桌面应用（%s）：**" % new),
        ("dist/app-%s" % old, "dist/app-%s" % new),
        ("dist\\app-%s" % old, "dist\\app-%s" % new),
        ("Lensing-%s-setup.exe" % old, "Lensing-%s-setup.exe" % new),
        ("Lensing-%s-setup-lite.exe" % old, "Lensing-%s-setup-lite.exe" % new),
        ("Lensing-%s-win64.zip" % old, "Lensing-%s-win64.zip" % new),
        ("版本号单一来源（%s）" % old, "版本号单一来源（%s）" % new),
    ])

    crx_note = "skipped (--no-crx)"
    if not args.no_crx:
        print("bump: re-signing installer/ext/Lensing.crx ...")
        r = subprocess.run([sys.executable, str(ROOT / "scripts" / "build_extension_crx.py")])
        if r.returncode != 0:
            sys.exit("bump: build_extension_crx.py failed (private key missing? pass --no-crx and sign manually)")
        crx_note = "re-signed"

    print("bump: %s -> %s" % (old, new))
    print("  VERSION, 3 csproj (App/Core/Cli), manifest.json, README.md (%d README replacements)" % hits)
    print("  CRX: %s" % crx_note)
    print("  next: build/test, commit + push, then tag v%s (docs/releasing.md)" % new)


if __name__ == "__main__":
    main()

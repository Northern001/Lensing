"""Build dist/RELEASE_NOTES_<VERSION>.md from the CHANGELOG.md section.

Usage:  python scripts/build_release_notes.py [--allow-missing]

The release notes body is the ``## [X.Y.Z] - date`` section of CHANGELOG.md
followed by a download list (with file sizes) and the SHA-256 table from
dist/SHA256SUMS.txt.  CI runs this right before ``gh release create``; locally
it previews what will be published.

Needs the built assets in dist/ (setup.exe, win64.zip, extension zip,
SHA256SUMS.txt). With --allow-missing the size/sha block is left out.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"


def main():
    allow_missing = "--allow-missing" in sys.argv[1:]
    ver = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    ext = json.loads((ROOT / "browser-extension" / "manifest.json").read_text(encoding="utf-8"))["version"]

    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    m = re.search(r"^## \[" + re.escape(ver) + r"\] - \d{4}-\d{2}-\d{2}\s*$", changelog, re.M)
    if not m:
        sys.exit("release notes: CHANGELOG.md has no section for " + ver)
    rest = changelog[m.end():]
    nxt = re.search(r"^## \[", rest, re.M)
    body = (rest[:nxt.start()] if nxt else rest).strip()

    setup = DIST / ("Lensing-%s-setup.exe" % ver)
    lite = DIST / ("Lensing-%s-setup-lite.exe" % ver)
    portable = DIST / ("Lensing-%s-win64.zip" % ver)
    extzip = DIST / ("Lensing-extension-%s.zip" % ext)
    sums = DIST / "SHA256SUMS.txt"
    missing = [p.name for p in (setup, portable, extzip, sums) if not p.is_file()]
    if missing and not allow_missing:
        sys.exit("release notes: missing dist assets: " + ", ".join(missing))

    lines = ["# Lensing %s" % ver, "", body, "", "## 下载", ""]
    if setup.is_file():
        lines.append("- `%s`（%s B；Inno Setup 每用户安装，升级保留设置/任务/登录库/解析器）" % (setup.name, format(setup.stat().st_size, ",")))
    if lite.is_file():
        lines.append("- `%s`（%s B；精简版安装包，需 .NET 10 Desktop Runtime，缺运行时会提示打开官方下载页）" % (lite.name, format(lite.stat().st_size, ",")))
    if portable.is_file():
        lines.append("- `%s`（%s B，便携）" % (portable.name, format(portable.stat().st_size, ",")))
    if extzip.is_file():
        lines.append("- `%s`（%s B，扩展 %s）" % (extzip.name, format(extzip.stat().st_size, ","), ext))
    lines.append("- `SHA256SUMS.txt`")
    lines.append("")
    if sums.is_file():
        lines += ["## 校验（SHA-256）", "", "```text", sums.read_text(encoding="utf-8").strip(), "```", ""]
    out = DIST / ("RELEASE_NOTES_%s.md" % ver)
    out.write_text("\n".join(lines), encoding="utf-8")
    print(out)


if __name__ == "__main__":
    main()

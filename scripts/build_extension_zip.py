"""Build the store-ready extension zip (runtime files only)."""
import json
import os
import zipfile
import hashlib

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXT = os.path.join(BASE, "browser-extension")
DIST = os.path.join(BASE, "dist")

with open(os.path.join(EXT, "manifest.json"), encoding="utf-8") as f:
    version = json.load(f)["version"]

files = ["manifest.json", "background.js", "floating.js", "popup.html", "popup.css", "popup.js"]
for root, _, names in os.walk(os.path.join(EXT, "icons")):
    for n in sorted(names):
        files.append(os.path.relpath(os.path.join(root, n), EXT).replace("\\", "/"))

os.makedirs(DIST, exist_ok=True)
out = os.path.join(DIST, f"TurboGet-extension-{version}.zip")
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for rel in files:
        z.write(os.path.join(EXT, rel), rel)

h = hashlib.sha256(open(out, "rb").read()).hexdigest()
print("zip:", out, os.path.getsize(out), "bytes")
print("sha256:", h)

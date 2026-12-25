"""Pack browser-extension/ into a signed CRX3 for the Windows installer.

The extension ID is pinned by the ``key`` in browser-extension/manifest.json;
the matching RSA private key is NOT in the repository. Pass it with
``--key`` or ``LENSING_EXTENSION_KEY`` (default:
D:\\Downloads\\Qoderfile\\Lensing-extension-key.pem). The resulting .crx is a
public artifact and is committed at installer/ext/Lensing.crx so CI can put it
into the installer without seeing the private key.

Usage:  py -3 scripts/build_extension_crx.py [--key key.pem] [--out path.crx]
"""
import argparse
import base64
import hashlib
import io
import json
import os
import struct
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXT = ROOT / "browser-extension"
DEFAULT_OUT = ROOT / "installer" / "ext" / "Lensing.crx"
DEFAULT_KEY = r"D:\Downloads\Qoderfile\Lensing-extension-key.pem"

# Runtime files only (same list as build_extension_zip.py, plus the manifest key
# is kept because the CRX is self-hosted and its ID comes from this key).
FILES = ["manifest.json", "background.js", "chunk_setting.js", "pdf_sniff.js", "floating.js", "popup.html", "popup.css", "popup.js"]


def der_len(n: int) -> bytes:
    if n < 0x80:
        return bytes([n])
    b = n.to_bytes((n.bit_length() + 7) // 8, "big")
    return bytes([0x80 | len(b)]) + b


def pb_bytes(field: int, data: bytes) -> bytes:
    tag = field << 3 | 2
    out = bytearray()
    while True:
        byte = tag & 0x7F
        tag >>= 7
        out.append(byte | (0x80 if tag else 0))
        if not tag:
            break
    n = len(data)
    while True:
        byte = n & 0x7F
        n >>= 7
        out.append(byte | (0x80 if n else 0))
        if not n:
            break
    return bytes(out) + data


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--key", default=os.environ.get("LENSING_EXTENSION_KEY", DEFAULT_KEY))
    ap.add_argument("--out", default=str(DEFAULT_OUT))
    args = ap.parse_args()

    key_path = Path(args.key)
    if not key_path.is_file():
        raise SystemExit(f"private key not found: {key_path} (pass --key or set LENSING_EXTENSION_KEY)")
    openssl = os.environ.get("OPENSSL", "openssl")

    manifest = json.loads((EXT / "manifest.json").read_text(encoding="utf-8"))
    version = manifest["version"]

    # 1. Zip the runtime files.
    files = list(FILES)
    for root, _, names in os.walk(EXT / "icons"):
        for n in sorted(names):
            files.append(os.path.relpath(os.path.join(root, n), EXT).replace("\\", "/"))
    zbuf = io.BytesIO()
    with zipfile.ZipFile(zbuf, "w", zipfile.ZIP_DEFLATED) as z:
        for rel in files:
            z.write(EXT / rel, rel)
    zip_bytes = zbuf.getvalue()

    # 2. Public key (SubjectPublicKeyInfo DER) and crx_id.
    pub = subprocess.run([openssl, "pkey", "-in", str(key_path), "-pubout", "-outform", "DER"],
                         check=True, capture_output=True).stdout
    manifest_key = base64.b64decode(manifest["key"])
    if pub != manifest_key:
        raise SystemExit("private key does not match manifest key")
    crx_id = hashlib.sha256(pub).digest()[:16]
    ext_id = "".join(chr(ord("a") + (b >> 4)) + chr(ord("a") + (b & 0xF)) for b in crx_id)
    print("extension id:", ext_id, "version:", version)

    # 3. SignedData { crx_id = 1 } and its signature.
    signed_header_data = pb_bytes(1, crx_id)
    prefix = b"CRX3 SignedData\x00" + struct.pack("<I", len(signed_header_data)) + signed_header_data
    sig_fd, sig_name = tempfile.mkstemp(suffix=".sig")
    os.close(sig_fd)
    sig_path = Path(sig_name)
    subprocess.run([openssl, "dgst", "-sha256", "-sign", str(key_path), "-out", str(sig_path)],
                   input=prefix + zip_bytes, check=True, capture_output=True)
    signature = sig_path.read_bytes()
    sig_path.unlink()

    proof = pb_bytes(1, pub) + pb_bytes(2, signature)
    header = pb_bytes(2, proof) + pb_bytes(10000, signed_header_data)
    crx = b"Cr24" + struct.pack("<II", 3, len(header)) + header + zip_bytes

    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(crx)
    print(f"wrote {out} ({len(crx)} bytes) sha256={hashlib.sha256(crx).hexdigest()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

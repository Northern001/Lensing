"""Fake resolver used by tests/run_tests.py.

Protocol: argv[1] is a JSON file; stdout must start with OK / UNHANDLED / ERROR.
FILE lines carry url, filename, size, referer, cookie, userAgent (tab separated).
"""
import json
import os
import sys
from urllib.parse import parse_qs, urlparse


def main() -> int:
    req = json.load(open(sys.argv[1], encoding="utf-8"))
    url = req.get("url", "")
    cookie = req.get("cookie", "")
    password = req.get("password", "")
    parsed = urlparse(url)
    if parsed.hostname != "share.test":
        print("UNHANDLED")
        return 0
    if "/unhandled" in parsed.path:
        print("UNHANDLED")
        return 0
    if "sess=ok" not in cookie:
        print("ERROR\tcookie required")
        return 0
    if password != "pw":
        print("ERROR\tpassword required")
        return 0

    base = os.environ.get("FAKE_RESOLVE_BASE", "").rstrip("/") + "/"
    size_a = os.environ.get("FAKE_RESOLVE_SIZE_A", "0")
    size_b = os.environ.get("FAKE_RESOLVE_SIZE_B", "0")
    print("OK")
    print("FILE\t%sres_a.bin\ta.bin\t%s\t%s\t\tLensingTest/1.0" % (base, size_a, base))
    print("FILE\t%sprivate.res.bin\tb.bin\t%s\t%s\ttg_session=ok\t" % (base, size_b, base))
    print("NOTE\tfake resolver")
    return 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""Lensing resolver plugin template.

The core downloader calls this program with one argument: a JSON file path.

  {
    "url":       "https://pan.example.com/s/xxxx",
    "cookie":    "a=b; c=d",          # whatever the user passed with --cookie
    "password":  "share password",    # --password
    "userAgent": "Lensing/1.0.1"
  }

Print the protocol on stdout (one line per record, TAB separated):

  OK
  FILE<TAB>direct-url<TAB>filename<TAB>size<TAB>referer<TAB>cookie<TAB>user-agent
  NOTE<TAB>optional human note

  UNHANDLED                  # not a share link this plugin knows
  ERROR<TAB>message          # recognized, but failed

Rules:
  * Only http(s)/ftp(s) URLs, no tabs/newlines inside fields.
  * The FILE cookie/referer/UA override what the user passed for that file.
  * stderr is discarded by Lensing; write diagnostics you need to a file.
  * Never bundle cookies into the repository or print them in logs.

This is a clean-room template. Study the public behavior of a tool such as
YunX (AGPL-3.0) and implement the service calls yourself; do not copy its
source into this MIT project. Only download files you own or are authorized
to access, and respect each service's terms and rate limits.
"""
import json
import os
import sys
from urllib.parse import urlparse

# Recognized share hosts. Add the service you are working on.
SERVICES = {
    "pan.quark.cn": "quark",
    "drive.uc.cn": "uc",
    "pan.xunlei.com": "xunlei",
    "pan.baidu.com": "baidu",
    "yun.139.com": "caiyun",
    "www.123pan.com": "123pan",
    "115.com": "115",
    "www.ilanzou.com": "lanzou",
    "www.alipan.com": "aliyun",
}


def load_cookie(req: dict) -> str:
    """The cookie can come from --cookie or a private JSON file.

    Set LENSING_RESOLVER_COOKIES to a file like:
        {"pan.quark.cn": "SESS=...; ...", "pan.baidu.com": "BDUSS=...; ..."}
    and keep that file out of the repository.
    """
    cookie = req.get("cookie") or ""
    if cookie:
        return cookie
    path = os.environ.get("LENSING_RESOLVER_COOKIES", "")
    if path and os.path.isfile(path):
        cfg = json.load(open(path, encoding="utf-8"))
        host = urlparse(req.get("url", "")).hostname or ""
        return cfg.get(host, "")
    return ""


def resolve_quark(req: dict, cookie: str) -> list:
    """TODO: call Quark's share APIs with the user's own login.

    Typical flow (service APIs change; verify each step yourself):
      1. GET the share page, extract the share id / stoken.
      2. GET the file list (folder), pick file ids.
      3. POST the download request, receive a signed direct URL.
      4. Return [{"url":..., "filename":..., "size":...,
                 "referer":"https://pan.quark.cn/", "cookie":cookie}]
    """
    raise NotImplementedError("quark resolver not implemented")


def resolve_xunlei(req: dict, cookie: str) -> list:
    raise NotImplementedError("xunlei resolver not implemented")


def resolve_baidu(req: dict, cookie: str) -> list:
    # Warning: Baidu aggressively rate-limits non-official clients and can
    # restrict the account. Prefer the official client for large transfers.
    raise NotImplementedError("baidu resolver not implemented")


def main() -> int:
    if len(sys.argv) < 2:
        print("ERROR\tmissing input json path")
        return 0
    req = json.load(open(sys.argv[1], encoding="utf-8"))
    host = (urlparse(req.get("url", "")).hostname or "").lower()
    service = SERVICES.get(host)
    if not service:
        print("UNHANDLED")
        return 0
    cookie = load_cookie(req)
    if not cookie:
        print("ERROR\tmissing cookie for " + host)
        return 0

    try:
        if service == "quark":
            files = resolve_quark(req, cookie)
        elif service == "xunlei":
            files = resolve_xunlei(req, cookie)
        elif service == "baidu":
            files = resolve_baidu(req, cookie)
        else:
            print("UNHANDLED")
            return 0
    except NotImplementedError as exc:
        print("ERROR\t" + str(exc))
        return 0
    except Exception as exc:  # noqa: BLE001 - report, do not crash the app
        print("ERROR\t" + type(exc).__name__ + ": " + str(exc))
        return 0

    print("OK")
    for f in files:
        fields = [
            f.get("url", ""),
            f.get("filename", ""),
            str(f.get("size", 0) or 0),
            f.get("referer", ""),
            f.get("cookie", cookie),
            f.get("userAgent", req.get("userAgent", "")),
        ]
        if not fields[0] or "\t" in "".join(fields) or "\n" in "".join(fields):
            print("ERROR\tbad file record")
            return 0
        print("FILE\t" + "\t".join(fields))
    return 0


if __name__ == "__main__":
    sys.exit(main())

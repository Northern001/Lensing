"""End-to-end test suite for Lensing.

Scenarios covered:
  1. basic multi-connection segmented download, SHA-256 == source
  2. single connection correctness
  3. interrupt + resume (kill mid-transfer, restart continues, no re-download
     of finished chunks, torn state lines tolerated)
  4. server without Range support -> single-stream fallback
  5. Transfer-Encoding: chunked (unknown size) -> single-stream fallback
  6. zero-byte file
  7. 404 handling
  8. output-file conflict / --force
  9. --expect-sha256 mismatch detection
 10. flaky server: first attempt of some ranges is cut short -> retries recover
 11. filename derivation from URL (Chinese + space, percent-encoded)
 12. benchmark: throttled server, 1 vs 8 connections, expect real speedup

Run:  py tests/run_tests.py
"""
import hashlib
import io
import struct
import json
import os
import random
import re
import shutil
import socket
import subprocess
import sys
import threading
import time
import traceback
import urllib.error
import urllib.parse
import urllib.request
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import quote

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from range_server import Handler, Scenario  # noqa: E402
from proxy_server import ProxyServer  # noqa: E402

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VERSION = open(os.path.join(BASE, "VERSION"), encoding="utf-8").read().strip()
EXE = os.path.join(BASE, "lensing.exe")
WORK = os.path.join(BASE, "tests", "_work")
SRV = os.path.join(WORK, "srv")
OUT = os.path.join(WORK, "out")

BENCH = {}


class QuietServer(ThreadingHTTPServer):
    """ThreadingHTTPServer that swallows expected socket errors (clients are
    killed on purpose in the resume test, which is not an error worth a
    traceback)."""

    daemon_threads = True
    request_queue_size = 128  # allow 64 simultaneous connections in the threads-up-to-64 test

    def handle_error(self, request, client_address):
        exc = sys.exc_info()[1]
        if isinstance(exc, (ConnectionError, OSError)):
            return
        super().handle_error(request, client_address)


class ServerCtx:
    def __init__(self, root, mode="ranges", throttle=0, faults=(), host="127.0.0.1",
                 server_cls=None):
        self.sc = Scenario()
        self.sc.root = root
        self.sc.mode = mode
        self.sc.throttle = throttle
        self.sc.fault_ranges = set(faults)
        cls = server_cls or QuietServer
        self.httpd = cls((host, 0), Handler)
        self.httpd.scenario = self.sc
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)
        self.thread.start()
        shown = "[%s]" % host if ":" in host else host
        self.base = "http://%s:%d/" % (shown, self.httpd.server_address[1])

    def url(self, name):
        return self.base + quote(name)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.httpd.shutdown()
        self.httpd.server_close()
        return False


def make_file(name, size, seed):
    path = os.path.join(SRV, name)
    data = random.Random(seed).randbytes(size)
    with open(path, "wb") as f:
        f.write(data)
    return path, hashlib.sha256(data).hexdigest()


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def run(args, cwd=None, timeout=300, env=None):
    return subprocess.run(
        [EXE] + args, cwd=cwd, capture_output=True, text=True,
        encoding="utf-8", errors="replace", timeout=timeout, env=env)


def check(cond, msg):
    if not cond:
        raise AssertionError(msg)


# ---------------------------------------------------------------------------
def test_basic_segmented():
    _, src_hash = make_file("basic.bin", 8 << 20, 1)
    out = os.path.join(OUT, "basic_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("basic.bin"), "-o", out, "-t", "4", "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch")
    check("SHA-256: " + src_hash in r.stdout, "SHA-256 line missing")
    check(not os.path.exists(out + ".tgstate"), "state file left behind")


def test_single_connection():
    _, src_hash = make_file("one.bin", 4 << 20, 2)
    out = os.path.join(OUT, "one_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("one.bin"), "-o", out, "-t", "1", "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch")


def test_resume_after_kill():
    name = "resume.bin"
    _, src_hash = make_file(name, 6 << 20, 3)
    out = os.path.join(OUT, "resume_out.bin")
    state_dir = out + ".lensing"
    state = os.path.join(state_dir, "state.json")
    if os.path.isdir(state_dir):
        shutil.rmtree(state_dir)
    if os.path.exists(out):
        os.remove(out)

    srv = ServerCtx(SRV, throttle=300 * 1024)  # 2 conns -> ~600 KiB/s
    try:
        proc = subprocess.Popen(
            [EXE, srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
            encoding="utf-8", errors="replace")
        done_chunks = 0
        deadline = time.time() + 8.0
        while time.time() < deadline:
            try:
                done_chunks = len([f for f in os.listdir(state_dir)
                                   if f.startswith("part-") and f.endswith(".bin")
                                   and os.path.getsize(os.path.join(state_dir, f)) >= 512 * 1024])
            except OSError:
                done_chunks = 0
            if done_chunks >= 1:
                break
            time.sleep(0.1)
        proc.terminate()
        proc.wait(timeout=10)
        proc.stdout.close()
        proc.stderr.close()
    finally:
        srv.sc.throttle = 0

    check(os.path.exists(state), "state file missing after kill")
    check(done_chunks >= 1, "no chunk was completed before the kill")

    # A torn chunk file (junk appended past the part length) must be tolerated.
    parts = sorted(f for f in os.listdir(state_dir)
                   if f.startswith("part-") and f.endswith(".bin")
                   and os.path.getsize(os.path.join(state_dir, f)) >= 512 * 1024)
    with open(os.path.join(state_dir, parts[0]), "ab") as f:
        f.write(b"torn-tail")

    try:
        r = run([srv.url(name), "-o", out, "-t", "6", "-c", "512", "-q"])
    finally:
        srv.__exit__()
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check("Resume:" in r.stdout, "no resume indication in output")
    check(sha256_file(out) == src_hash, "file hash mismatch after resume")
    check(not os.path.exists(state_dir), "state dir not cleaned up")


def test_no_range_fallback():
    _, src_hash = make_file("norange.bin", 2 << 20, 4)
    out = os.path.join(OUT, "norange_out.bin")
    with ServerCtx(SRV, mode="norange") as srv:
        r = run([srv.url("norange.bin"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check("ranges not supported" in r.stdout, "missing range-unsupported notice")
    check("Fallback" in r.stdout, "missing fallback notice")
    check(sha256_file(out) == src_hash, "file hash mismatch")


def test_chunked_unknown_size():
    _, src_hash = make_file("chunked.bin", 2 << 20, 5)
    out = os.path.join(OUT, "chunked_out.bin")
    with ServerCtx(SRV, mode="chunked") as srv:
        r = run([srv.url("chunked.bin"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check("size unknown" in r.stdout, "missing unknown-size notice")
    check(sha256_file(out) == src_hash, "file hash mismatch")


def test_zero_byte():
    make_file("empty.bin", 0, 6)
    out = os.path.join(OUT, "empty_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("empty.bin"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(out) and os.path.getsize(out) == 0, "empty file wrong")
    check("Size: 0 bytes" in r.stdout, "missing size line")


def test_404():
    with ServerCtx(SRV) as srv:
        r = run([srv.url("does_not_exist.bin"), "-o", os.path.join(OUT, "nope.bin"), "-q"])
    check(r.returncode != 0, "404 should fail")
    check("404" in (r.stdout + r.stderr), "404 not reported")


def test_existing_output():
    _, src_hash = make_file("exists.bin", 1 << 20, 7)
    out = os.path.join(OUT, "exists_out.bin")
    with ServerCtx(SRV) as srv:
        r1 = run([srv.url("exists.bin"), "-o", out, "-q"])
        r2 = run([srv.url("exists.bin"), "-o", out, "-q"])
        r3 = run([srv.url("exists.bin"), "-o", out, "-q", "-f"])
    check(r1.returncode == 0, "first run failed")
    check(r2.returncode == 2, "second run should refuse (got %d)" % r2.returncode)
    check("already exists" in (r2.stdout + r2.stderr), "missing conflict message")
    check(r3.returncode == 0, "forced run failed")
    check(sha256_file(out) == src_hash, "hash mismatch after force")


def test_sha_guard():
    make_file("guard.bin", 1 << 20, 8)
    out = os.path.join(OUT, "guard_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("guard.bin"), "-o", out, "-q",
                 "--expect-sha256", "0" * 64])
    check(r.returncode == 3, "hash mismatch should exit 3 (got %d)" % r.returncode)
    check("mismatch" in (r.stdout + r.stderr).lower(), "no mismatch message")


def test_flaky_retry():
    _, src_hash = make_file("flaky.bin", 8 << 20, 9)
    faults = [1 << 20, 3 << 20, 5 << 20]  # chunk starts with 1 MiB chunks
    out = os.path.join(OUT, "flaky_out.bin")
    with ServerCtx(SRV, faults=faults) as srv:
        r = run([srv.url("flaky.bin"), "-o", out, "-t", "4", "-c", "1024", "-q", "--retries", "3"])
        attempts = dict(srv.sc.attempts)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch after retries")
    # 第一次请求每个故障起点时只发一半就断开；重试应从半截处继续（Range 起点前移），
    # 而不是重新请求同一个起点整片重来。
    check(sorted(attempts.keys()) == sorted(faults),
          "fault injection did not trigger: %s" % attempts)
    check(all(attempts.get(s) == 1 for s in faults),
          "retry should resume from the partial byte instead of re-requesting the start: %s" % attempts)


def test_url_filename():
    name = "数据 文件.bin"
    _, src_hash = make_file(name, 1 << 20, 10)
    outdir = os.path.join(WORK, "out_name")
    os.makedirs(outdir, exist_ok=True)
    target = os.path.join(outdir, name)
    if os.path.exists(target):
        os.remove(target)
    with ServerCtx(SRV) as srv:
        r = run([srv.url(name), "-q"], cwd=outdir)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(target), "derived file name wrong")
    check(sha256_file(target) == src_hash, "file hash mismatch")


def test_benchmark():
    _, src_hash = make_file("bench.bin", 16 << 20, 11)
    times = {}
    for threads in (1, 8):
        out = os.path.join(OUT, "bench_%d.bin" % threads)
        with ServerCtx(SRV, throttle=2 * 1024 * 1024) as srv:
            t0 = time.time()
            r = run([srv.url("bench.bin"), "-o", out, "-t", str(threads), "-c", "1024", "-q", "-f"])
            times[threads] = time.time() - t0
        check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
        check(sha256_file(out) == src_hash, "file hash mismatch")
    speedup = times[1] / times[8]
    BENCH["t1"] = times[1]
    BENCH["t8"] = times[8]
    BENCH["speedup"] = speedup
    BENCH["size_mb"] = 16
    BENCH["per_conn_mbps"] = 2
    print("    bench: 1 conn %.2fs, 8 conns %.2fs, speedup %.1fx"
          % (times[1], times[8], speedup))
    check(speedup >= 2.5, "speedup too small: %.2fx" % speedup)


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def test_api_server():
    name = "api.bin"
    _, src_hash = make_file(name, 4 << 20, 12)
    big = "api_big.bin"
    make_file(big, 8 << 20, 13)
    apidir = os.path.join(WORK, "api_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")
    try:
        ping = None
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                    ping = json.load(r)
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping is not None, "API server did not start")
        check(ping["ok"] and ping["version"] == VERSION,
              "unexpected version: %s" % ping)

        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({"url": srv.url(name), "threads": 4, "chunk": 512})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                j = json.load(r)
            check(j["ok"], j)
            tid = j["id"]
            task = None
            for _ in range(150):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] in ("done", "error", "cancelled"):
                    break
                time.sleep(0.1)
            check(task["state"] == "done", task)
            check(sha256_file(task["output"]) == src_hash, "API download hash mismatch")

        try:
            urllib.request.urlopen(base + "/api/download", timeout=5)
            raise AssertionError("missing url should return 400")
        except urllib.error.HTTPError as e:
            check(e.code == 400, "missing url returned %d" % e.code)

        with ServerCtx(SRV) as srv_cd:
            srv_cd.sc.disposition = 'attachment; filename="api-cd-name.bin"'
            qs = urllib.parse.urlencode({"url": srv_cd.url(name), "threads": 2, "chunk": 512})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = None
            for _ in range(150):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] in ("done", "error", "cancelled"):
                    break
                time.sleep(0.1)
            check(task["state"] == "done", task)
            check(task["output"].endswith("api-cd-name.bin"), task["output"])

        with ServerCtx(SRV, throttle=256 * 1024) as slow:
            qs = urllib.parse.urlencode({"url": slow.url(big), "threads": 2, "chunk": 1024})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = None
            for _ in range(80):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] == "running" and task["done"] > 0:
                    break
                time.sleep(0.1)
            check(task["state"] == "running" and task["done"] > 0, task)
            urllib.request.urlopen(base + "/api/tasks/%d/cancel" % tid, timeout=5).read()
            cancelled = False
            for _ in range(80):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] == "cancelled":
                    cancelled = True
                    break
                time.sleep(0.1)
            check(cancelled, task)
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def test_content_disposition_utf8():
    name = "cd_utf8.bin"
    _, src_hash = make_file(name, 2 << 20, 21)
    outdir = os.path.join(WORK, "out_cd_utf8")
    os.makedirs(outdir, exist_ok=True)
    expected = "报告 2026.bin"
    # Raw UTF-8 bytes in a header, exactly what many servers emit.
    cd = 'attachment; filename="' + expected.encode("utf-8").decode("latin-1") + '"'
    with ServerCtx(SRV) as srv:
        srv.sc.disposition = cd
        r = run([srv.url(name), "-q"], cwd=outdir)
        r2 = run([srv.url(name), "-q", "-o", os.path.join(outdir, "explicit.bin")], cwd=outdir)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    target = os.path.join(outdir, expected)
    check(os.path.exists(target), "Content-Disposition name not used")
    check(sha256_file(target) == src_hash, "hash mismatch")
    check(r2.returncode == 0, "explicit -o failed")
    check(sha256_file(os.path.join(outdir, "explicit.bin")) == src_hash, "-o should win")


def test_content_disposition_rfc5987():
    name = "cd_rfc.bin"
    _, src_hash = make_file(name, 2 << 20, 22)
    outdir = os.path.join(WORK, "out_cd_rfc")
    os.makedirs(outdir, exist_ok=True)
    expected = "测试 data.bin"
    with ServerCtx(SRV) as srv:
        srv.sc.disposition = "attachment; filename*=UTF-8''%E6%B5%8B%E8%AF%95%20data.bin"
        r = run([srv.url(name), "-q"], cwd=outdir)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    target = os.path.join(outdir, expected)
    check(os.path.exists(target), "RFC 5987 name not used")
    check(sha256_file(target) == src_hash, "hash mismatch")


def test_adaptive_chunk():
    name = "adaptive_test.bin"
    _, src_hash = make_file(name, 8 << 20, 31)
    out = os.path.join(OUT, "adaptive_out.bin")
    with ServerCtx(SRV, throttle=512 * 1024) as srv:
        r = run([srv.url(name), "-o", out, "-t", "4", "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch")
    check("(auto)" in r.stdout, "no auto-chunk indication")
    m = re.search(r"chunks x ([0-9.]+) (KB|MB)", r.stdout)
    check(m is not None, "plan line missing")
    size = float(m.group(1)) * (1024 if m.group(2) == "KB" else 1024 * 1024)
    check(256 * 1024 <= size <= 2 * 1024 * 1024, "unexpected auto chunk: %s" % m.group(0))


def test_hls_master_plain():
    segs = []
    for i in range(3):
        path, _ = make_file("hls_plain_%d.ts" % i, 64 << 10, 40 + i)
        with open(path, "rb") as f:
            segs.append(f.read())
    media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:0\n"
    for i in range(3):
        media += "#EXTINF:4.0,\nhls_plain_%d.ts\n" % i
    media += "#EXT-X-ENDLIST\n"
    with open(os.path.join(SRV, "hls_media.m3u8"), "w", newline="\n") as f:
        f.write(media)
    master = ("#EXTM3U\n"
              "#EXT-X-STREAM-INF:BANDWIDTH=1000000\nhls_media.m3u8\n"
              "#EXT-X-STREAM-INF:BANDWIDTH=5000000\nhls_media.m3u8\n")
    with open(os.path.join(SRV, "hls_master.m3u8"), "w", newline="\n") as f:
        f.write(master)
    expected = hashlib.sha256(b"".join(segs)).hexdigest()
    out = os.path.join(OUT, "hls_plain_out.ts")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("hls_master.m3u8"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "HLS output hash mismatch")


def test_hls_aes128():
    fixtures = os.path.join(BASE, "tests", "fixtures", "hls_aes")
    for name in ("hls_aes.m3u8", "hls_aes.key", "hls_aes_0.ts", "hls_aes_1.ts",
                 "hls_aes_2.ts"):
        shutil.copy2(os.path.join(fixtures, name), os.path.join(SRV, name))

    def plain(a, b):
        return bytes(((x * a + b) & 0xFF) for x in range(32768))

    expected = hashlib.sha256(plain(37, 11) + plain(53, 7) + plain(97, 3)).hexdigest()
    out = os.path.join(OUT, "hls_aes_out.ts")
    with ServerCtx(SRV) as srv:
        r = run([srv.url("hls_aes.m3u8"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "HLS AES-128 output hash mismatch")


def test_hls_concurrent():
    n = 8
    segs = []
    media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n"
    for i in range(n):
        path, _ = make_file("hls_cc_%d.ts" % i, 256 << 10, 200 + i)
        with open(path, "rb") as f:
            segs.append(f.read())
        media += "#EXTINF:4.0,\nhls_cc_%d.ts\n" % i
    media += "#EXT-X-ENDLIST\n"
    with open(os.path.join(SRV, "hls_cc.m3u8"), "w", newline="\n") as f:
        f.write(media)
    expected = hashlib.sha256(b"".join(segs)).hexdigest()
    out = os.path.join(OUT, "hls_cc_out.ts")
    with ServerCtx(SRV, throttle=256 * 1024) as srv:
        r = run([srv.url("hls_cc.m3u8"), "-o", out, "-t", "4", "-q"])
        peak = srv.sc.max_inflight
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "concurrent HLS hash mismatch")
    check(peak >= 2, "HLS segments were not fetched concurrently (peak %d)" % peak)
    check(not os.path.exists(out + ".parts"), "segment cache was not cleaned up")


def test_hls_resume():
    n = 12
    segs = []
    media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n"
    for i in range(n):
        path, _ = make_file("hls_rs_%d.ts" % i, 256 << 10, 300 + i)
        with open(path, "rb") as f:
            segs.append(f.read())
        media += "#EXTINF:4.0,\nhls_rs_%d.ts\n" % i
    media += "#EXT-X-ENDLIST\n"
    with open(os.path.join(SRV, "hls_rs.m3u8"), "w", newline="\n") as f:
        f.write(media)
    expected = hashlib.sha256(b"".join(segs)).hexdigest()
    out = os.path.join(OUT, "hls_rs_out.ts")
    parts = out + ".lensing-hls"
    for p in (out, out + ".tmp"):
        if os.path.exists(p):
            os.remove(p)
    if os.path.isdir(parts):
        shutil.rmtree(parts)

    srv = ServerCtx(SRV, throttle=192 * 1024)
    try:
        proc = subprocess.Popen(
            [EXE, srv.url("hls_rs.m3u8"), "-o", out, "-t", "1"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
            encoding="utf-8", errors="replace")
        got = 0
        deadline = time.time() + 15.0
        while time.time() < deadline:
            if os.path.isdir(parts):
                got = len([x for x in os.listdir(parts)
                           if x.startswith("seg-") and x.endswith(".bin")])
            if got >= 2:
                break
            if proc.poll() is not None:
                break
            time.sleep(0.1)
        proc.terminate()
        proc.wait(timeout=10)
        proc.stdout.close()
        proc.stderr.close()
    finally:
        srv.sc.throttle = 0
    check(got >= 1, "no segment was completed before the kill")
    check(os.path.isdir(parts), "segment cache missing after kill")

    try:
        r = run([srv.url("hls_rs.m3u8"), "-o", out, "-t", "4"])
    finally:
        srv.__exit__()
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "hash mismatch after resume")
    check("resumed" in r.stdout, "no resume indication: %s" % r.stdout[-300:])
    check(not os.path.exists(parts), "segment cache not cleaned up after resume")


def _write_text(name, text):
    with open(os.path.join(SRV, name), "w", newline="\n", encoding="utf-8") as f:
        f.write(text)


def test_dash_duration():
    def seg(name, size, seed):
        _, _ = make_file(name, size, seed)
        with open(os.path.join(SRV, name), "rb") as f:
            return f.read()

    v500 = [seg("v500-init.mp4", 4096, 400), seg("v500-00001.m4s", 64 << 10, 401),
            seg("v500-00002.m4s", 64 << 10, 402), seg("v500-00003.m4s", 64 << 10, 403)]
    v2000 = [seg("v2000-init.mp4", 4096, 410), seg("v2000-00001.m4s", 64 << 10, 411),
             seg("v2000-00002.m4s", 64 << 10, 412), seg("v2000-00003.m4s", 64 << 10, 413)]
    aud = [seg("a-init.mp4", 2048, 420), seg("a-1.m4s", 32 << 10, 421),
           seg("a-2.m4s", 32 << 10, 422), seg("a-3.m4s", 32 << 10, 423)]
    _write_text("dash_dur.mpd", """<?xml version="1.0" encoding="utf-8"?>
<MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT12S">
  <Period>
    <AdaptationSet contentType="video" mimeType="video/mp4">
      <SegmentTemplate initialization="v$RepresentationID$-init.mp4"
        media="v$RepresentationID$-$Number%05d$.m4s" duration="4000" timescale="1000" startNumber="1"/>
      <Representation id="500" bandwidth="500000" width="640" height="360"/>
      <Representation id="2000" bandwidth="2000000" width="1280" height="720"/>
    </AdaptationSet>
    <AdaptationSet contentType="audio" mimeType="audio/mp4">
      <SegmentTemplate initialization="a-init.mp4" media="a-$Number$.m4s"
        duration="4000" timescale="1000" startNumber="1"/>
      <Representation id="audio" bandwidth="128000"/>
    </AdaptationSet>
  </Period>
</MPD>
""")
    expected_video = hashlib.sha256(b"".join(v2000)).hexdigest()
    expected_audio = hashlib.sha256(b"".join(aud)).hexdigest()
    out = os.path.join(OUT, "dash_dur.mp4")
    audio_out = os.path.join(OUT, "dash_dur.audio.m4a")
    for p in (out, audio_out, out + ".video.mp4", out + ".audio.m4a"):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("dash_dur.mpd"), "-o", out, "-t", "2"])
        served = dict(srv.sc.served)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected_video, "DASH video hash mismatch")
    check(os.path.exists(audio_out), "DASH audio sidecar missing")
    check(sha256_file(audio_out) == expected_audio, "DASH audio hash mismatch")
    check(not any(k.startswith("v500") for k in served), "lower bandwidth representation used")
    check(all(("v2000-%05d.m4s" % i) in served for i in (1, 2, 3)),
          "best video segments were not fetched: %s" % sorted(served))
    check("Note:" in r.stdout, "missing no-ffmpeg/mux fallback note")


def test_dash_timeline():
    parts = [("dash_tl-init.mp4", 4096, 430), ("dash_tl-0.m4s", 64 << 10, 431),
             ("dash_tl-4000.m4s", 64 << 10, 432), ("dash_tl-8000.m4s", 64 << 10, 433)]
    blobs = []
    for name, size, seed in parts:
        make_file(name, size, seed)
        with open(os.path.join(SRV, name), "rb") as f:
            blobs.append(f.read())
    _write_text("dash_tl.mpd", """<?xml version="1.0"?>
<MPD type="static">
  <Period>
    <AdaptationSet contentType="video" mimeType="video/mp4">
      <Representation id="v" bandwidth="1000000">
        <SegmentTemplate initialization="dash_tl-init.mp4" media="dash_tl-$Time$.m4s" timescale="1000">
          <SegmentTimeline>
            <S t="0" d="4000" r="1"/>
            <S d="4000"/>
          </SegmentTimeline>
        </SegmentTemplate>
      </Representation>
    </AdaptationSet>
  </Period>
</MPD>
""")
    expected = hashlib.sha256(b"".join(blobs)).hexdigest()
    out = os.path.join(OUT, "dash_tl.mp4")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("dash_tl.mpd"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "DASH timeline hash mismatch")


def test_dash_segmentlist():
    parts = [("dash_sl_init.mp4", 4096, 440), ("dash_sl_1.m4s", 48 << 10, 441),
             ("dash_sl_2.m4s", 48 << 10, 442)]
    blobs = []
    for name, size, seed in parts:
        make_file(name, size, seed)
        with open(os.path.join(SRV, name), "rb") as f:
            blobs.append(f.read())
    _write_text("dash_sl.mpd", """<?xml version="1.0"?>
<MPD type="static" mediaPresentationDuration="PT8S">
  <Period>
    <AdaptationSet contentType="video" mimeType="video/mp4">
      <Representation id="v" bandwidth="800000">
        <BaseURL>sub/</BaseURL>
        <SegmentList>
          <Initialization sourceURL="dash_sl_init.mp4"/>
          <SegmentURL media="dash_sl_1.m4s"/>
          <SegmentURL media="dash_sl_2.m4s"/>
        </SegmentList>
      </Representation>
    </AdaptationSet>
  </Period>
</MPD>
""")
    expected = hashlib.sha256(b"".join(blobs)).hexdigest()
    out = os.path.join(OUT, "dash_sl.mp4")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("dash_sl.mpd"), "-o", out, "-q"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == expected, "DASH SegmentList hash mismatch")


def _make_grab_site():
    files = {}
    for name, size, seed in (("file1.zip", 16 << 10, 450), ("image.png", 4 << 10, 451),
                             ("logo.png", 4 << 10, 452), ("file2.bin", 8 << 10, 453),
                             ("file3.txt", 2 << 10, 454), ("file4.bin", 8 << 10, 455),
                             ("file5.bin", 8 << 10, 456)):
        _, h = make_file(name, size, seed)
        files[name] = h
    _write_text("grab_index.html", """<html><body>
<a href="grab_a.html">A</a> <a href="grab_b.html">B</a>
<a href="file1.zip">zip</a> <a href="image.png">img</a>
<a href="mailto:x@example.com">mail</a>
<img src="logo.png">
</body></html>""")
    _write_text("grab_a.html", '<html><body><a href="grab_deep.html">deep</a> '
                               '<a href="file2.bin">b</a> <a href="file3.txt">t</a>'
                               "</body></html>")
    _write_text("grab_deep.html", '<html><body><a href="file4.bin">b</a></body></html>')
    _write_text("grab_b.html", '<html><body><a href="file5.bin">b</a></body></html>')
    return files


def test_grab_site():
    hashes = _make_grab_site()
    out = os.path.join(OUT, "grab_site")
    shutil.rmtree(out, ignore_errors=True)
    with ServerCtx(SRV) as srv:
        port = srv.httpd.server_address[1]
        r = run(["grab", srv.url("grab_index.html"), "--depth", "2",
                 "--accept", "zip,bin", "--dir", out], timeout=180)
        r2 = run(["grab", srv.url("grab_index.html"), "--depth", "2",
                  "--accept", "zip,bin", "--dir", out], timeout=180)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    hostdir = os.path.join(out, "127.0.0.1_%d" % port)
    for name in ("file1.zip", "file2.bin", "file4.bin", "file5.bin"):
        path = os.path.join(hostdir, name)
        check(os.path.exists(path), "missing grabbed file %s" % name)
        check(sha256_file(path) == hashes[name], "hash mismatch for %s" % name)
    for name in ("file3.txt", "image.png", "logo.png"):
        check(not os.path.exists(os.path.join(hostdir, name)),
              "%s should have been filtered out" % name)
    check("Done: 4 saved" in r.stdout, "unexpected summary: %s" % r.stdout[-400:])
    check(r2.returncode == 0, "second run failed: %s" % r2.stderr)
    check("4 already existed" in r2.stdout, "existing files not skipped: %s" % r2.stdout[-400:])


def test_grab_filters():
    _make_grab_site()
    out = os.path.join(OUT, "grab_filter")
    shutil.rmtree(out, ignore_errors=True)
    with ServerCtx(SRV) as srv:
        port = srv.httpd.server_address[1]
        r = run(["grab", srv.url("grab_index.html"), "--depth", "0", "--accept", "*",
                 "--min-size", "8K", "--dir", out], timeout=180)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    hostdir = os.path.join(out, "127.0.0.1_%d" % port)
    check(os.path.exists(os.path.join(hostdir, "file1.zip")), "min-size kept the wrong files")
    check(not os.path.exists(os.path.join(hostdir, "image.png")),
          "image.png should be below the size threshold")
    check(not os.path.exists(os.path.join(hostdir, "logo.png")),
          "logo.png should be below the size threshold")
    check("Done: 1 saved" in r.stdout and "2 skipped" in r.stdout,
          "unexpected summary: %s" % r.stdout[-400:])


def _ffmpeg_available():
    return bool(shutil.which("ffmpeg")) and bool(shutil.which("ffprobe"))


def _make_av_pair():
    video = os.path.join(SRV, "av_video.m4s")
    audio = os.path.join(SRV, "av_audio.m4s")
    base = ["ffmpeg", "-hide_banner", "-loglevel", "error", "-y"]
    subprocess.run(base + ["-f", "lavfi", "-i", "testsrc=size=320x240:rate=10", "-t", "1.5",
                           "-c:v", "libx264", "-pix_fmt", "yuv420p",
                           "-movflags", "frag_keyframe+empty_moov", "-f", "mp4", video],
                   check=True, capture_output=True)
    subprocess.run(base + ["-f", "lavfi", "-i", "sine=frequency=440:duration=1.5",
                           "-c:a", "aac", "-movflags", "frag_keyframe+empty_moov",
                           "-f", "mp4", audio], check=True, capture_output=True)
    return video, audio


def _start_api(apidir, env=None):
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace", env=env)
    ping = None
    for _ in range(80):
        try:
            with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                ping = json.load(r)
            break
        except Exception:
            if proc.poll() is not None:
                break
            time.sleep(0.1)
    check(ping is not None, "API server did not start")
    return proc, base


def _stop_api(proc):
    proc.terminate()
    try:
        proc.wait(timeout=10)
    except Exception:
        proc.kill()
    proc.stdout.close()
    proc.stderr.close()


def _poll_task(base, tid, timeout=30):
    task = None
    for _ in range(int(timeout * 10)):
        with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
            task = json.load(r)["task"]
        if task["state"] in ("done", "error", "cancelled"):
            break
        time.sleep(0.1)
    return task


def test_api_merge_audio():
    """API audio= pairs video+audio and remuxes them with ffmpeg."""
    if not _ffmpeg_available():
        print("  (skipped: ffmpeg/ffprobe not available)")
        return
    _make_av_pair()
    apidir = os.path.join(WORK, "api_merge")
    os.makedirs(apidir, exist_ok=True)
    proc, base = _start_api(apidir)
    try:
        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({
                "url": srv.url("av_video.m4s"),
                "audio": srv.url("av_audio.m4s"),
                "output": "merge_out.mp4",
                "threads": 2,
                "chunk": 512,
            }, quote_via=quote)
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = _poll_task(base, tid)
        check(task["state"] == "done", task)
        check(os.path.isfile(task["output"]), task)
        probe = subprocess.run(
            ["ffprobe", "-v", "error", "-show_entries", "stream=codec_type",
             "-of", "csv=p=0", task["output"]],
            capture_output=True, text=True)
        check("video" in probe.stdout and "audio" in probe.stdout,
              "merged output lacks a stream: %r" % probe.stdout)
        leftovers = [n for n in os.listdir(apidir) if ".part" in n or n.endswith(".tgstate")]
        check(not leftovers, "temp files left behind: %r" % leftovers)
    finally:
        _stop_api(proc)


def test_api_pair_rejects_tiny_video():
    """A 2-byte "ok" analytics response must fail, not become the video."""
    with open(os.path.join(SRV, "tiny_ok.bin"), "wb") as f:
        f.write(b"ok")
    make_file("tiny_audio.m4s", 16 << 10, 71)
    apidir = os.path.join(WORK, "api_tiny")
    os.makedirs(apidir, exist_ok=True)
    proc, base = _start_api(apidir)
    try:
        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({
                "url": srv.url("tiny_ok.bin"),
                "audio": srv.url("tiny_audio.m4s"),
                "output": "bad_pair.mp4",
                "threads": 2,
                "chunk": 512,
            }, quote_via=quote)
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = _poll_task(base, tid)
        check(task["state"] == "error", task)
        check("异常" in task["message"], "unexpected message: %r" % task["message"])
        check(not os.path.exists(os.path.join(apidir, "bad_pair.mp4")),
              "a junk output file was created")
        leftovers = [n for n in os.listdir(apidir) if ".part" in n or n.endswith(".tgstate")]
        check(not leftovers, "temp files left behind: %r" % leftovers)
    finally:
        _stop_api(proc)


def test_api_merge_without_ffmpeg():
    """Without ffmpeg the video is kept and the audio is saved beside it."""
    if not _ffmpeg_available():
        print("  (skipped: ffmpeg/ffprobe not available)")
        return
    _make_av_pair()
    apidir = os.path.join(WORK, "api_merge_noffmpeg")
    os.makedirs(apidir, exist_ok=True)
    env = os.environ.copy()
    env["LENSING_NO_FFMPEG"] = "1"
    env.pop("LENSING_FFMPEG", None)
    proc, base = _start_api(apidir, env)
    try:
        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({
                "url": srv.url("av_video.m4s"),
                "audio": srv.url("av_audio.m4s"),
                "output": "merge_plain.mp4",
                "threads": 2,
                "chunk": 512,
            }, quote_via=quote)
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = _poll_task(base, tid)
        check(task["state"] == "done", task)
        check("ffmpeg" in task["message"], task)
        out = task["output"]
        check(os.path.isfile(out), task)
        check(os.path.isfile(os.path.join(apidir, "merge_plain.audio.m4s")),
              "audio track was not kept beside the video")
    finally:
        _stop_api(proc)


def test_update_check():
    version = open(os.path.join(BASE, "VERSION"), encoding="utf-8").read().strip()
    fake = [{
        "tag_name": "v99.0.0-demo",
        "html_url": "https://example.com/release",
        "assets": [
            {"name": "Lensing-99.0.0-demo-win64.zip",
             "browser_download_url": "https://example.com/file.zip",
             "url": "https://api.example/assets/1"},
            {"name": "SHA256SUMS.txt",
             "browser_download_url": "https://example.com/sums.txt",
             "url": "https://api.example/assets/2"},
        ],
    }]
    with open(os.path.join(SRV, "releases.json"), "w", encoding="utf-8") as f:
        json.dump(fake, f, separators=(",", ":"))
    with open(os.path.join(SRV, "releases_now.json"), "w", encoding="utf-8") as f:
        now = [dict(fake[0], tag_name="v" + version,
                    assets=[{"name": "Lensing-%s-win64.zip" % version,
                             "browser_download_url": "https://example.com/file.zip",
                             "url": "https://api.example/assets/1"}])]
        json.dump(now, f, separators=(",", ":"))
    with ServerCtx(SRV) as srv:
        env = os.environ.copy()
        env["LENSING_UPDATE_API"] = srv.url("releases.json")
        r = run(["--check-update"], env=env)
        check(r.returncode == 10, "expected update exit 10, got %d: %s" % (r.returncode, r.stdout))
        check("99.0.0-demo" in r.stdout, r.stdout)

        env["LENSING_UPDATE_API"] = srv.url("releases_now.json")
        r = run(["--check-update"], env=env)
        check(r.returncode == 0, "expected up-to-date exit 0, got %d: %s" % (r.returncode, r.stdout))
        check("已是最新版本" in r.stdout, r.stdout)


def test_diag_cli():
    import sqlite3
    work = os.path.join(WORK, "diag")
    shutil.rmtree(work, ignore_errors=True)
    os.makedirs(work)
    exe = os.path.join(work, "lensing.exe")
    shutil.copy2(EXE, exe)
    ini = os.path.join(work, "Lensing.ini")
    with open(ini, "w", encoding="utf-8") as f:
        f.write("threads=5\nport=9222\napiToken=dpapi:not-a-real-token\nlang=en\ncustomKey=keep\n")
    ini_bytes = open(ini, "rb").read()
    env = os.environ.copy()
    env["LENSING_DIAG_DIR"] = work

    r = subprocess.run([exe, "diag"], cwd=work, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", env=env, timeout=120)
    check(r.returncode == 0, "diag exit 0: %s %s" % (r.stdout, r.stderr))
    out = r.stdout.strip()
    check(out.startswith("diagnostics: ") and out.endswith(")"), out)
    zip_path = out[len("diagnostics: "):].rsplit(" (", 1)[0]
    check(os.path.basename(zip_path).startswith("Lensing-diagnostics-" + VERSION + "-"), zip_path)
    check(os.path.isfile(zip_path), "diagnostics zip exists: " + zip_path)

    db = os.path.join(work, "Lensing.db")
    check(os.path.isfile(db), "Lensing.db created next to the exe")
    check(open(ini, "rb").read() == ini_bytes, "legacy ini left untouched as backup")
    con = sqlite3.connect(db)
    try:
        check(con.execute("PRAGMA user_version").fetchone()[0] == 1, "user_version is 1")
        rows = dict(con.execute("SELECT key, value FROM settings").fetchall())
        check(rows.get("threads") == "5" and rows.get("port") == "9222", "ini imported into settings table")
        check(rows.get("customKey") == "keep", "unknown ini key imported")
        check(con.execute("PRAGMA integrity_check").fetchone()[0] == "ok", "integrity_check ok")
        meta = dict(con.execute("SELECT key, value FROM meta").fetchall())
        check(meta.get("migrated.settings") == "ini", "settings migration marker recorded")
    finally:
        con.close()

    with zipfile.ZipFile(zip_path) as z:
        names = set(z.namelist())
        for want in ("README.txt", "info.json", "settings.json", "tasks.json", "db.json", "env.json", "log.jsonl", "app.log"):
            check(want in names, "zip has " + want)
        blob = b"".join(z.read(n) for n in names).decode("utf-8", "replace")
        check("not-a-real-token" not in blob, "token ciphertext excluded from diagnostics")
        check('"threads": 5' in z.read("settings.json").decode("utf-8"), "settings snapshot has threads")
        check(json.loads(z.read("db.json").decode("utf-8")).get("integrity") == "ok", "db.json reports integrity ok")
        log_lines = [ln for ln in z.read("log.jsonl").decode("utf-8").splitlines() if ln.strip()]
        check(all("ts" in json.loads(ln) for ln in log_lines), "structured log lines are valid json")

    out2 = os.path.join(work, "sub", "diag2.zip")
    r2 = subprocess.run([exe, "diag", "-o", out2], cwd=work, capture_output=True, text=True,
                        encoding="utf-8", errors="replace", env=env, timeout=120)
    check(r2.returncode == 0 and os.path.isfile(out2), "diag -o writes to the given path: " + r2.stdout + r2.stderr)
    r3 = subprocess.run([exe, "diag", "--bogus"], cwd=work, capture_output=True, text=True,
                        encoding="utf-8", errors="replace", env=env, timeout=60)
    check(r3.returncode == 1, "diag rejects unknown options")


def test_etag_change_rejected():
    name = "etag.bin"
    make_file(name, 4 << 20, 31)
    out = os.path.join(OUT, "etag_out.bin")
    state_dir = out + ".lensing"
    state = os.path.join(state_dir, "state.json")
    if os.path.isdir(state_dir):
        shutil.rmtree(state_dir)
    if os.path.exists(out):
        os.remove(out)

    srv = ServerCtx(SRV, throttle=256 * 1024)
    srv.sc.etag = '"v1"'
    try:
        proc = subprocess.Popen(
            [EXE, srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
            encoding="utf-8", errors="replace")
        done_chunks = 0
        deadline = time.time() + 8.0
        while time.time() < deadline:
            try:
                done_chunks = len([f for f in os.listdir(state_dir)
                                   if f.startswith("part-") and f.endswith(".bin")
                                   and os.path.getsize(os.path.join(state_dir, f)) >= 512 * 1024])
            except OSError:
                done_chunks = 0
            if done_chunks >= 1:
                break
            time.sleep(0.1)
        proc.kill()
        proc.wait(timeout=10)
        proc.stdout.close()
        proc.stderr.close()
        check(done_chunks >= 1, "no chunk completed before the kill")
        with open(state, encoding="utf-8", errors="replace") as f:
            body = f.read()
            check("v1" in body and "ETag" in body, "state file should record the ETag: %s" % body)

        # Replace the remote file (same size, new content) and change the ETag.
        new_data = random.Random(32).randbytes(4 << 20)
        with open(os.path.join(SRV, name), "wb") as f:
            f.write(new_data)
        srv.sc.etag = '"v2"'

        r = run([srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q"])
        check(r.returncode == 2, "changed resource should exit 2, got %d: %s"
              % (r.returncode, r.stderr))
        blob = (r.stdout + r.stderr).lower()
        check("changed" in blob, "missing change warning: %s" % blob)

        r = run([srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q", "--force"])
        check(r.returncode == 0, "force restart failed: %s" % r.stderr)
        check(sha256_file(out) == hashlib.sha256(new_data).hexdigest(),
              "restart did not produce the new content")
    finally:
        srv.__exit__()


def test_rate_limit():
    name = "limit.bin"
    _, src_hash = make_file(name, 2 << 20, 33)
    out = os.path.join(OUT, "limit_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as srv:
        t0 = time.time()
        r = run([srv.url(name), "-o", out, "-t", "4", "--limit", "512", "-q", "-f"])
        elapsed = time.time() - t0
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch")
    check("Limit:" in r.stdout, "missing limit notice")
    # 2 MiB at 512 KiB/s ≈ 4 s (one-second burst allowance shaves a bit).
    check(elapsed >= 2.2, "speed limit not enforced: finished in %.2fs" % elapsed)
    check(elapsed < 12.0, "speed limit far too slow: %.2fs" % elapsed)


def test_api_token():
    name = "tok.bin"
    _, src_hash = make_file(name, 2 << 20, 34)
    apidir = os.path.join(WORK, "tok_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "--token", "sekrit", "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")
    try:
        ping = None
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping?token=sekrit", timeout=1) as r:
                    ping = json.load(r)
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping is not None, "token API server did not start")
        check(ping["ok"], ping)

        # Without (or with a wrong) token the API must answer 401.
        for bad in ("", "?token=nope"):
            try:
                urllib.request.urlopen(base + "/api/ping" + bad, timeout=3)
                raise AssertionError("missing token should return 401")
            except urllib.error.HTTPError as e:
                check(e.code == 401, "expected 401, got %d" % e.code)

        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({"url": srv.url(name), "threads": 2,
                                         "chunk": 512, "token": "sekrit"})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                j = json.load(r)
            check(j["ok"], j)
            tid = j["id"]
            task = None
            for _ in range(200):
                with urllib.request.urlopen(base + "/api/tasks/%d?token=sekrit" % tid,
                                            timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] in ("done", "error", "cancelled"):
                    break
                time.sleep(0.1)
            check(task["state"] == "done", task)
            check(sha256_file(task["output"]) == src_hash, "token download hash mismatch")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def test_api_security():
    apidir = os.path.join(WORK, "sec_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")

    def raw(target, headers=None, method="GET", extra=None, host=None):
        s = socket.create_connection(("127.0.0.1", port), timeout=5)
        h = {"Host": host if host is not None else "127.0.0.1:%d" % port}
        if headers:
            h.update(headers)
        lines = ["%s %s HTTP/1.1" % (method, target)]
        lines += ["%s: %s" % (k, v) for k, v in h.items()]
        if extra:
            lines += extra
        lines += ["Connection: close", "", ""]
        s.sendall("\r\n".join(lines).encode())
        data = b""
        while True:
            block = s.recv(4096)
            if not block:
                break
            data += block
        s.close()
        head, _, body = data.partition(b"\r\n\r\n")
        status = int(head.split(b" ")[1])
        hs = {}
        for ln in head.split(b"\r\n")[1:]:
            k, _, v = ln.partition(b":")
            hs[k.decode().lower()] = v.strip().decode()
        return status, hs, body.decode(errors="replace")

    try:
        ping = None
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                    ping = json.load(r)
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping is not None, "API server did not start")

        # A plain local client (no Origin/Referer) keeps working.
        check(raw("/api/ping")[0] == 200, "plain ping failed")

        # Web origins must be rejected entirely, for reads and actions alike.
        for hdrs, host, label in [
            ({"Origin": "https://evil.example"}, None, "web origin"),
            ({"Referer": "https://evil.example/page"}, None, "web referer"),
            (None, "evil.example:%d" % port, "rebound host"),
        ]:
            st, _, _ = raw("/api/ping", hdrs, host=host)
            check(st == 403, "%s should be 403, got %d" % (label, st))
        st, _, _ = raw("/api/ping", extra=["Host: 127.0.0.1:%d" % port])
        check(st == 403, "duplicate Host should be 403, got %d" % st)

        with ServerCtx(SRV) as srv:
            name = "sec.bin"
            _, src_hash = make_file(name, 256 << 10, 71)
            qs = urllib.parse.urlencode({"url": srv.url(name), "threads": 2})
            st, _, body = raw("/api/download?" + qs,
                              {"Origin": "https://evil.example"})
            check(st == 403, "page origin download should be 403, got %d" % st)
            with urllib.request.urlopen(base + "/api/tasks", timeout=3) as r:
                check(json.load(r)["tasks"] == [], "blocked request created a task")

            # Extension origins are allowed and receive the CORS grant.
            ext = "chrome-extension://gjkcpjgebdbihimlaegegcbpekcihkic"
            st, hs, _ = raw("/api/ping", {"Origin": ext})
            check(st == 200, "extension ping should be 200, got %d" % st)
            check(hs.get("access-control-allow-origin") == ext, "missing CORS grant")
            check("origin" in hs.get("vary", "").lower(), "missing Vary: Origin")
            st, hs, _ = raw("/api/ping", {"Origin": ext}, method="OPTIONS")
            check(st == 204 and hs.get("access-control-allow-origin") == ext,
                  "extension preflight failed")

            # Method/body/size limits.
            check(raw("/api/ping", method="POST")[0] == 405, "POST should be 405")
            check(raw("/api/ping", extra=["Content-Length: 3"])[0] == 413,
                  "request body should be 413")
            long_url = "http://127.0.0.1:9/" + "a" * 9000
            st, _, _ = raw("/api/download?url=" + urllib.parse.quote(long_url, safe=""))
            check(st == 414, "long URL should be 414, got %d" % st)
            st, _, _ = raw("/api/download?url=http%3A%2F%2F127.0.0.1%3A9%2Fx%00.bin")
            check(st == 400, "NUL in URL should be 400, got %d" % st)

            # output= must stay inside the configured directory; header with
            # CRLF must be dropped without breaking the download.
            qs = urllib.parse.urlencode({
                "url": srv.url(name),
                "output": r"..\..\evil.bin",
                "header": "X-Test: ok\r\nInjected: yes",
                "threads": 2,
            })
            st, _, body = raw("/api/download?" + qs, {"Origin": ext})
            check(st == 200, "extension-origin download rejected: %s" % body)
            tid = json.loads(body)["id"]
            task = None
            for _ in range(200):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=3) as r:
                    task = json.load(r)["task"]
                if task["state"] in ("done", "error", "cancelled"):
                    break
                time.sleep(0.1)
            check(task and task["state"] == "done", task)
            out = task["output"]
            check(os.path.normcase(os.path.dirname(out)) ==
                  os.path.normcase(os.path.abspath(apidir)),
                  "output escaped the download dir: %s" % out)
            check(os.path.basename(out) == "evil.bin", "unexpected output name: %s" % out)
            check(sha256_file(out) == src_hash, "secure download hash mismatch")
            check(not os.path.exists(os.path.join(WORK, "evil.bin")),
                  "traversal wrote outside the download dir")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def test_mirror_sources():
    name = "mirror.bin"
    _, src_hash = make_file(name, 8 << 20, 51)
    out = os.path.join(OUT, "mirror_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as a, ServerCtx(SRV) as b:
        r = run([a.url(name), "--mirror", b.url(name), "-o", out, "-t", "8",
                 "-c", "256", "-q", "-f"], timeout=180)
        served = (a.sc.served.get(name, 0), b.sc.served.get(name, 0))
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "mirror download hash mismatch")
    check(min(served) >= 2, "both sources should serve ranges: %s" % (served,))
    check("Mirror:" in r.stdout, "missing mirror notice: %s" % r.stdout[-300:])
    check("Source stats:" in r.stdout, "missing source stats: %s" % r.stdout[-300:])

    # A mirror with a different size must be skipped, not corrupt the file.
    other = "mirror_other.bin"
    make_file(other, 64 << 10, 52)
    with ServerCtx(SRV) as a, ServerCtx(SRV) as b:
        r = run([a.url(name), "--mirror", b.url(other), "-o", out, "-t", "4",
                 "-c", "256", "-q", "-f"], timeout=180)
    check(r.returncode == 0, "wrong-size mirror failed: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "wrong-size mirror corrupted the output")
    check("size mismatch" in r.stdout, "wrong-size mirror was not reported")


def test_flaky_disconnect_keeps_progress():
    """Server cuts every response after 300 KiB. Retries must keep the partial part file
    (and reset the retry budget when progress is made), not restart the chunk from zero."""
    name = "flaky_progress.bin"
    _, src_hash = make_file(name, 2 << 20, 61)
    out = os.path.join(OUT, "flaky_progress.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as srv:
        srv.sc.cut_bytes = 300 * 1024
        r = run([srv.url(name), "-o", out, "-t", "1", "-c", "1024", "--retries", "2", "-q", "-f"], timeout=120)
        sent = srv.sc.bytes_sent
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch after disconnect-retry download")
    check(sent < 6 * (1 << 20), "too many bytes re-downloaded: %d" % sent)


def test_resume_validator():
    """No ETag: a changed Last-Modified on the same URL must reject resume (exit 2) instead
    of splicing two files; without ETag/Last-Modified at all the stale partial must not be reused."""
    name = "validator.bin"
    size = 2 << 20
    out = os.path.join(OUT, "validator_out.bin")
    state_dir = out + ".lensing"

    def cleanup():
        shutil.rmtree(state_dir, ignore_errors=True)
        if os.path.exists(out):
            os.remove(out)

    def kill_after_partial(srv):
        proc = subprocess.Popen([EXE, srv.url(name), "-o", out, "-t", "1", "-c", "512", "-q"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                encoding="utf-8", errors="replace")
        try:
            deadline = time.time() + 10.0
            while time.time() < deadline:
                try:
                    if any(f.startswith("part-") and os.path.getsize(os.path.join(state_dir, f)) > 0
                           for f in os.listdir(state_dir)):
                        break
                except OSError:
                    pass
                time.sleep(0.05)
        finally:
            proc.kill()
            proc.wait(timeout=10)
            proc.stdout.close()
            proc.stderr.close()

    cleanup()
    make_file(name, size, 62)
    old_mtime = os.path.getmtime(os.path.join(SRV, name))
    srv = ServerCtx(SRV, throttle=256 * 1024)
    try:
        kill_after_partial(srv)
        check(os.path.isfile(os.path.join(state_dir, "state.json")), "state.json missing after kill")
        # same-size replacement with a new mtime -> new Last-Modified, still no ETag
        new_data = random.Random(63).randbytes(size)
        with open(os.path.join(SRV, name), "wb") as f:
            f.write(new_data)
        os.utime(os.path.join(SRV, name), (old_mtime + 30, old_mtime + 30))
        new_hash = hashlib.sha256(new_data).hexdigest()
        r = run([srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q"])
        check(r.returncode == 2, "changed Last-Modified should exit 2, got %d: %s" % (r.returncode, r.stderr))
        blob = (r.stdout + r.stderr).lower()
        check("changed" in blob, "missing change warning: %s" % blob)
        r = run([srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q", "--force"])
        check(r.returncode == 0 and sha256_file(out) == new_hash, "force restart failed: %s" % r.stderr)
    finally:
        srv.__exit__()
    cleanup()

    # No ETag and no Last-Modified: verify partial bytes by sampling and resume when they match.
    def partial_size():
        total = 0
        if os.path.isdir(state_dir):
            for fn in os.listdir(state_dir):
                if fn.startswith("part-") and fn.endswith(".bin"):
                    total += os.path.getsize(os.path.join(state_dir, fn))
        return total

    def kill_with_partial_at_least(min_bytes):
        proc = subprocess.Popen([EXE, srv.url(name), "-o", out, "-t", "1", "-c", "512", "-q"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                encoding="utf-8", errors="replace")
        try:
            deadline = time.time() + 10.0
            while time.time() < deadline:
                if partial_size() >= min_bytes:
                    break
                time.sleep(0.05)
        finally:
            proc.kill()
            proc.wait(timeout=10)
            proc.stdout.close()
            proc.stderr.close()
        check(partial_size() >= min_bytes, "partial data below target before kill: %d" % partial_size())

    # 1) Same content, no ETag and no Last-Modified: sample-check then Resume instead of wiping.
    make_file(name, size, 64)
    srv = ServerCtx(SRV, throttle=512 * 1024)
    srv.sc.send_last_modified = False
    try:
        kill_with_partial_at_least(384 * 1024)
        leftover = partial_size()
        srv.sc.throttle = 0
        # Let killed run's server threads drain socket buffers before zeroing the counter so old bytes
        # are not attributed to the resumed run.
        time.sleep(0.2)
        srv.sc.bytes_sent = 0
        r = run([srv.url(name), "-o", out, "-t", "4", "-c", "512", "-q"])
        check(r.returncode == 0, "no-validator sampling resume failed: %s" % r.stderr)
        check(sha256_file(out) == sha256_file(os.path.join(SRV, name)), "hash mismatch on no-validator resume")
        check("Resume:" in r.stdout, "matching partial data not resumed when server omits validators: %s" % r.stdout[-300:])
        # Full re-download would fetch >= size body bytes (plus sample probes); resumed run fetches remaining (~size-leftover) plus small samples.
        check(srv.sc.bytes_sent < size - 32 * 1024,
              "resumed download re-fetched old bytes from network: leftover=%d bytes_sent=%d" % (leftover, srv.sc.bytes_sent))
    finally:
        srv.__exit__()
    cleanup()

    # 2) Same size but different content (even keeping mtime, no ETag): sampling must reject and start clean.
    _, old_h = make_file(name, size, 65)
    old_mtime = os.path.getmtime(os.path.join(SRV, name))
    srv = ServerCtx(SRV, throttle=512 * 1024)
    srv.sc.send_last_modified = False
    try:
        kill_with_partial_at_least(256 * 1024)
        new_data = random.Random(650).randbytes(size)
        with open(os.path.join(SRV, name), "wb") as f:
            f.write(new_data)
        os.utime(os.path.join(SRV, name), (old_mtime, old_mtime))
        srv.sc.throttle = 0
        r = run([srv.url(name), "-o", out, "-t", "4", "-c", "512", "-q"])
        new_h = hashlib.sha256(new_data).hexdigest()
        check(r.returncode == 0 and sha256_file(out) == new_h and sha256_file(out) != old_h,
              "sampling fallback spliced changed remote bytes into local partial")
        check("Resume:" not in r.stdout, "mismatched partial data must not be resumed: %s" % r.stdout[-200:])
    finally:
        srv.__exit__()
    cleanup()

    # 3) Weak ETag only (W/..., no Last-Modified): byte sampling allows safe resume.
    make_file(name, size, 66)
    srv = ServerCtx(SRV, throttle=512 * 1024)
    srv.sc.send_last_modified = False
    srv.sc.etag = 'W/"weak-1"'
    try:
        kill_with_partial_at_least(256 * 1024)
        srv.sc.throttle = 0
        r = run([srv.url(name), "-o", out, "-t", "4", "-c", "512", "-q"])
        check(r.returncode == 0 and sha256_file(out) == sha256_file(os.path.join(SRV, name)),
              "weak-ETag sampling resume failed: %s" % (r.stdout + r.stderr)[-200:])
        check("Resume:" in r.stdout, "weak-ETag unchanged partial should resume via sampling: %s" % r.stdout[-200:])
    finally:
        srv.__exit__()
    cleanup()


def test_force_true_restart():
    """-f must discard existing partial parts even when ETag/size are unchanged (HTTP and HLS)."""
    name = "force_http.bin"
    _, src_hash = make_file(name, 4 << 20, 201)
    out = os.path.join(OUT, "force_http_out.bin")
    state_dir = out + ".lensing"
    shutil.rmtree(state_dir, ignore_errors=True)
    if os.path.exists(out):
        os.remove(out)

    srv = ServerCtx(SRV, throttle=256 * 1024)
    srv.sc.etag = '"force-http-v1"'
    try:
        proc = subprocess.Popen([EXE, srv.url(name), "-o", out, "-t", "2", "-c", "512"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        deadline = time.time() + 10.0
        leftover = 0
        while time.time() < deadline:
            if os.path.isdir(state_dir):
                leftover = sum(os.path.getsize(os.path.join(state_dir, f))
                               for f in os.listdir(state_dir)
                               if f.startswith("part-") and f.endswith(".bin"))
            if leftover >= 512 * 1024:
                break
            time.sleep(0.05)
        proc.kill()
        proc.wait(timeout=10)
        proc.stdout.close()
        proc.stderr.close()
    finally:
        srv.sc.throttle = 0
    check(leftover > 0, "no partial leftover before -f")
    try:
        r = run([srv.url(name), "-o", out, "-t", "4", "-c", "512", "-f", "--retries", "2"], timeout=60)
    finally:
        srv.__exit__()
    check(r.returncode == 0 and sha256_file(out) == src_hash, "HTTP -f download failed: %s" % (r.stdout + r.stderr)[-300:])
    check("Resume:" not in r.stdout, "-f still resumed old partial data: %s" % r.stdout[-300:])
    shutil.rmtree(state_dir, ignore_errors=True)
    if os.path.exists(out):
        os.remove(out)

    # HLS with -f must re-download cached segments from the server.
    n = 8
    segs = []
    media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n"
    for i in range(n):
        path, _ = make_file("hls_f_%d.ts" % i, 128 << 10, 410 + i)
        with open(path, "rb") as f:
            segs.append(f.read())
        media += "#EXTINF:4.0,\nhls_f_%d.ts\n" % i
    media += "#EXT-X-ENDLIST\n"
    with open(os.path.join(SRV, "hls_f.m3u8"), "w", newline="\n") as f:
        f.write(media)
    expected_h = hashlib.sha256(b"".join(segs)).hexdigest()
    hout = os.path.join(OUT, "hls_force_out.ts")
    hparts = hout + ".lensing-hls"
    for p in (hout, hout + ".tmp"):
        if os.path.exists(p):
            os.remove(p)
    shutil.rmtree(hparts, ignore_errors=True)

    srv = ServerCtx(SRV, throttle=192 * 1024)
    try:
        proc = subprocess.Popen([EXE, srv.url("hls_f.m3u8"), "-o", hout, "-t", "1"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        got = 0
        deadline = time.time() + 15.0
        while time.time() < deadline:
            if os.path.isdir(hparts):
                got = len([x for x in os.listdir(hparts) if x.startswith("seg-") and x.endswith(".bin")])
            if got >= 2:
                break
            time.sleep(0.1)
        proc.kill()
        proc.wait(timeout=10)
        proc.stdout.close()
        proc.stderr.close()
        check(got >= 1, "HLS no cached segment before -f")
        srv.sc.throttle = 0
        srv.sc.bytes_sent = 0
        r = run([srv.url("hls_f.m3u8"), "-o", hout, "-t", "4", "-f", "-q"], timeout=60)
    finally:
        srv.__exit__()
    check(r.returncode == 0 and sha256_file(hout) == expected_h, "HLS -f failed: %s" % (r.stdout + r.stderr)[-300:])
    check(srv.sc.bytes_sent >= n * 128 * 1024,
          "HLS -f reused cached segments instead of refetching: bytes_sent=%d" % srv.sc.bytes_sent)


def test_mid_download_swap_rejected():
    """A 206 response carrying a new ETag mid-download must abort (exit 2) instead of merging old+new bytes."""
    size = 4 << 20
    data_a = random.Random(301).randbytes(size)
    data_b = random.Random(302).randbytes(size)

    class SwapHandler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *a):
            pass

        def do_GET(self):
            rh = self.headers.get("Range") or ""
            if rh.strip() == "bytes=0-0":
                self.send_response(206)
                self.send_header("Content-Range", "bytes 0-0/%d" % size)
                self.send_header("Content-Length", "1")
                self.send_header("Accept-Ranges", "bytes")
                self.send_header("ETag", '"swap-A"')
                self.end_headers()
                self.wfile.write(data_a[:1])
                return
            start, end = 0, size - 1
            if rh.startswith("bytes="):
                a, b = rh[6:].split("-", 1)
                start = int(a) if a else 0
                end = int(b) if b else size - 1
            is_a = end < 512 * 1024
            data = data_a if is_a else data_b
            etag = '"swap-A"' if is_a else '"swap-B"'
            body = data[start:end + 1]
            self.send_response(206)
            self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, size))
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("ETag", etag)
            self.end_headers()
            try:
                self.wfile.write(body)
                self.wfile.flush()
            except OSError:
                pass

    httpd = QuietServer(("127.0.0.1", 0), SwapHandler)
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:%d/swap_cli.bin" % httpd.server_address[1]
    out = os.path.join(OUT, "swap_cli_out.bin")
    if os.path.exists(out):
        os.remove(out)
    shutil.rmtree(out + ".lensing", ignore_errors=True)
    env = dict(os.environ, LENSING_NO_DYNAMIC_SPLIT="1")
    try:
        r = run([url, "-o", out, "-t", "2", "-c", "512", "--retries", "3"], timeout=60, env=env)
    finally:
        httpd.shutdown()
        httpd.server_close()
    check(r.returncode == 2, "expected exit 2 on mid-download ETag change, got %d: %s" % (r.returncode, (r.stdout + r.stderr)[-300:]))
    check(not os.path.exists(out), "mid-download swap produced a merged output file")
    check("changed" in (r.stdout + r.stderr).lower(), "missing remote-changed explanation: %s" % (r.stdout + r.stderr)[-300:])


def test_retry_budget_exact():
    """--retries N means N retries after the initial attempt (N+1 requests total per part)."""
    name = "retry_exact.bin"
    make_file(name, 1 << 20, 401)
    with ServerCtx(SRV) as srv:
        srv.sc.range_faults[0] = {"status": 500, "times": -1}
        r = run([srv.url(name), "-o", os.path.join(OUT, "re_0.bin"), "-t", "1", "-c", "1024",
                 "--retries", "0", "-q", "-f"], timeout=60)
        hits0 = srv.sc.fault_hits.get(0, 0)
        srv.sc.fault_hits.clear()
        r2 = run([srv.url(name), "-o", os.path.join(OUT, "re_2.bin"), "-t", "1", "-c", "1024",
                  "--retries", "2", "-q", "-f"], timeout=60)
        hits2 = srv.sc.fault_hits.get(0, 0)
    check(r.returncode != 0 and hits0 == 1, "--retries 0 should send 1 request, got %d" % hits0)
    check(r2.returncode != 0 and hits2 == 3, "--retries 2 should send 3 requests, got %d" % hits2)


def test_ext_chunk_auto_and_migration():
    """Extension default auto-chunking + legacy storage migration verified by real background.js in Node vm."""
    node = shutil.which("node")
    if not node:
        for cand in (r"D:\Programs\node20\node.exe",
                     os.path.join(os.environ.get("ProgramFiles", r"C:\Program Files"), "nodejs", "node.exe")):
            if os.path.isfile(cand):
                node = cand
                break
    check(node is not None, "node.exe not found to run extension settings test")
    script = os.path.join(BASE, "tests", "ext_chunk_setting_test.cjs")
    r = subprocess.run([node, script], capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=60)
    if r.returncode != 0:
        raise AssertionError("extension chunk test failed:\n" + r.stdout[-2000:] + "\n" + r.stderr[-1000:])
    check("0 failed" in r.stdout, "unexpected node test summary: " + r.stdout[-200:])


def test_redirect_cookie_scope_and_final_url():
    """Cross-host 302 strips manual Cookie/Authorization; same-host keeps Cookie + Set-Cookie; parts use FinalUrl."""
    data_a = random.Random(701).randbytes(3 * 1024 * 1024)
    data_b = random.Random(702).randbytes(3 * 1024 * 1024)
    st = {"cross_hits": 0, "same_hits": 0, "b_hits": 0, "b_cookies": [], "b_auths": [], "same_cookies": []}
    port_b = [0]

    def serve_bytes(h, data, etag):
        size = len(data)
        rh = h.headers.get("Range") or ""
        probe = rh.strip() == "bytes=0-0"
        start, end = 0, size - 1
        is_range = False
        if rh.startswith("bytes=") and not probe:
            a, b = rh[6:].split("-", 1)
            start = int(a) if a else 0
            end = int(b) if b else size - 1
            is_range = True
        elif probe:
            start, end, is_range = 0, 0, True
        end = min(end, size - 1)
        body = data[start:end + 1]
        h.send_response(206 if is_range else 200)
        if is_range:
            h.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, size))
        h.send_header("Content-Length", str(len(body)))
        h.send_header("Accept-Ranges", "bytes")
        h.send_header("ETag", etag)
        h.end_headers()
        try:
            h.wfile.write(body)
            h.wfile.flush()
        except OSError:
            pass

    class HA(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        def log_message(self, *a): pass
        def do_GET(self):
            path = self.path.split("?", 1)[0]
            if path == "/cross":
                st["cross_hits"] += 1
                self.send_response(302)
                self.send_header("Location", "http://localhost:%d/dest.bin" % port_b[0])
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if path == "/same_go":
                st["same_hits"] += 1
                self.send_response(302)
                self.send_header("Location", "http://127.0.0.1:%d/same_final.bin" % self.server.server_address[1])
                self.send_header("Set-Cookie", "hop=abc; Path=/")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if path == "/same_final.bin":
                c = self.headers.get("Cookie")
                if self.headers.get("Range") and (self.headers.get("Range") or "").strip() != "bytes=0-0":
                    st["same_cookies"].append(c or "")
                serve_bytes(self, data_a, '"same-final"')
                return
            self.send_response(404)
            self.send_header("Content-Length", "0")
            self.end_headers()

    class HB(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        def log_message(self, *a): pass
        def do_GET(self):
            if self.path.startswith("/dest.bin"):
                st["b_hits"] += 1
                st["b_cookies"].append(self.headers.get("Cookie") or "")
                st["b_auths"].append(self.headers.get("Authorization") or "")
                serve_bytes(self, data_b, '"dest-b"')
                return
            self.send_response(404)
            self.send_header("Content-Length", "0")
            self.end_headers()

    srv_a = QuietServer(("127.0.0.1", 0), HA)
    srv_b = QuietServer(("127.0.0.1", 0), HB)
    threading.Thread(target=srv_a.serve_forever, daemon=True).start()
    threading.Thread(target=srv_b.serve_forever, daemon=True).start()
    port_a = srv_a.server_address[1]
    port_b[0] = srv_b.server_address[1]
    try:
        out_cross = os.path.join(OUT, "redir_cross_cli.bin")
        r = run(["http://127.0.0.1:%d/cross" % port_a, "-o", out_cross, "-t", "4", "-c", "512", "-f",
                 "--cookie", "session=CROSS_SECRET", "--header", "Authorization: Bearer SECRET_TOKEN_188"], timeout=60)
        leaked_c = any("CROSS_SECRET" in c for c in st["b_cookies"])
        leaked_a = any("SECRET_TOKEN_188" in a for a in st["b_auths"])
        check(r.returncode == 0 and sha256_file(out_cross) == hashlib.sha256(data_b).hexdigest(),
              "cross-host 302 download failed: %s" % (r.stdout + r.stderr)[-300:])
        check(not leaked_c and not leaked_a and st["b_hits"] > 0,
              "cross-host 302 leaked credentials to target: cookie=%s auth=%s" % (st["b_cookies"][:2], st["b_auths"][:2]))
        check(st["cross_hits"] <= 3 and st["b_hits"] > st["cross_hits"],
              "parts re-hit origin redirect instead of using FinalUrl: cross_hits=%d b_hits=%d" % (st["cross_hits"], st["b_hits"]))

        out_same = os.path.join(OUT, "redir_same_cli.bin")
        r2 = run(["http://127.0.0.1:%d/same_go" % port_a, "-o", out_same, "-t", "4", "-c", "512", "-f",
                  "--cookie", "user=KEEP_ME"], timeout=60)
        check(r2.returncode == 0 and sha256_file(out_same) == hashlib.sha256(data_a).hexdigest(),
              "same-host 302 download failed: %s" % (r2.stdout + r2.stderr)[-300:])
        check(any("hop=abc" in c and "user=KEEP_ME" in c for c in st["same_cookies"]),
              "same-host final requests missing Set-Cookie cookie or manual cookie: %s" % st["same_cookies"][:3])
        check(st["same_hits"] <= 3 and len(st["same_cookies"]) >= 3,
              "same-host parts re-hit redirect URL: same_hits=%d final_reqs=%d" % (st["same_hits"], len(st["same_cookies"])))
    finally:
        srv_a.shutdown(); srv_b.shutdown()
        srv_a.server_close(); srv_b.server_close()


def test_no_range_retries_cli():
    """Servers without Range support must honour --retries on single-stream downloads."""
    size = 2 * 1024 * 1024
    src = random.Random(703).randbytes(size)
    src_sha = hashlib.sha256(src).hexdigest()
    st = {"gets": 0, "always_cut": False}

    class H(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        def log_message(self, *a): pass
        def do_GET(self):
            # Ignore Range entirely: always respond 200 full body (non-probe requests have no Range header? ProbeAsync sends Range: bytes=0-0).
            rh = (self.headers.get("Range") or "").strip()
            is_probe = rh == "bytes=0-0"
            if not is_probe:
                st["gets"] += 1
            self.send_response(200)
            self.send_header("Content-Length", str(size))
            self.end_headers()
            cut = (not is_probe) and (st["always_cut"] or st["gets"] == 1 and not is_probe and st.get("cut_once_done") is None)
            try:
                if cut:
                    st["cut_once_done"] = True
                    self.wfile.write(src[:128 * 1024])
                    self.wfile.flush()
                    self.close_connection = True
                    self.connection.shutdown(socket.SHUT_WR)
                else:
                    self.wfile.write(src)
                    self.wfile.flush()
            except OSError:
                pass

    srv = QuietServer(("127.0.0.1", 0), H)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:%d/norange_flaky.bin" % srv.server_address[1]
    try:
        out1 = os.path.join(OUT, "nr_retry_ok.bin")
        r = run([url, "-o", out1, "-t", "1", "--retries", "2", "-f"], timeout=60)
        check(r.returncode == 0 and os.path.isfile(out1) and sha256_file(out1) == src_sha,
              "non-Range download did not recover from cut stream with --retries 2: rc=%d gets=%d %s" % (r.returncode, st["gets"], (r.stdout + r.stderr)[-300:]))
        check(("SHA-256: " + src_sha) in r.stdout and st["gets"] == 2,
              "non-Range retry count or printed SHA-256 wrong: gets=%d stdout_tail=%s" % (st["gets"], r.stdout[-200:]))

        st["always_cut"] = True
        st["gets"] = 0
        r0 = run([url, "-o", os.path.join(OUT, "nr_retry_0.bin"), "-t", "1", "--retries", "0", "-f"], timeout=60)
        hits0 = st["gets"]
        st["gets"] = 0
        r2 = run([url, "-o", os.path.join(OUT, "nr_retry_2.bin"), "-t", "1", "--retries", "2", "-f"], timeout=60)
        hits2 = st["gets"]
        check(r0.returncode != 0 and hits0 == 1 and r2.returncode != 0 and hits2 == 3,
              "non-Range --retries 0/2 attempt counts wrong: hits0=%d (exp 1), hits2=%d (exp 3)" % (hits0, hits2))
    finally:
        srv.shutdown()
        srv.server_close()


class _D189FixtureServer:
    """Self-contained DASH/HLS fixture server with per-path Range 206 and fault rules."""

    def __init__(self, files, rules=None):
        self.files = files
        self.rules = rules or {}
        self.hits = {}
        self.ranges = []
        self.full_gets = []
        self.lock = threading.Lock()
        outer = self

        class H(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"
            def log_message(self, *a): pass
            def do_GET(self):
                path = self.path.split("?", 1)[0]
                rh = self.headers.get("Range")
                with outer.lock:
                    h = outer.hits.get(path, 0) + 1
                    outer.hits[path] = h
                    if rh:
                        outer.ranges.append("%s %s" % (path, rh))
                    else:
                        outer.full_gets.append(path)
                r = outer.rules.get(path)
                if r and h <= r.get("fail_times", 0):
                    self.send_response(r.get("status", 500))
                    if r.get("retry_after"):
                        self.send_header("Retry-After", str(r["retry_after"]))
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                data = outer.files.get(path)
                if data is None:
                    self.send_response(404)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                ignore_range = bool(r and r.get("ignore_range"))
                start, end = 0, len(data) - 1
                is_range = False
                if not ignore_range and rh and rh.startswith("bytes="):
                    a, b = rh[6:].split("-", 1)
                    start = int(a) if a else 0
                    end = min(int(b) if b else end, len(data) - 1)
                    is_range = start <= end
                if not is_range:
                    start, end = 0, len(data) - 1
                code = 206 if is_range else 200
                self.send_response(code)
                if is_range:
                    self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, len(data)))
                self.send_header("Content-Length", str(end - start + 1))
                self.end_headers()
                cs = (r or {}).get("chunk_size", 32768)
                cd = (r or {}).get("chunk_delay", 0)
                try:
                    pos = start
                    while pos <= end:
                        chunk = data[pos:min(end + 1, pos + cs)]
                        self.wfile.write(chunk)
                        self.wfile.flush()
                        pos += len(chunk)
                        if cd:
                            time.sleep(cd)
                except OSError:
                    pass

        self.srv = QuietServer(("127.0.0.1", 0), H)
        self.port = self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def url(self, path):
        return "http://127.0.0.1:%d%s" % (self.port, path)

    def __enter__(self):
        return self

    def __exit__(self, *a):
        self.srv.shutdown()
        self.srv.server_close()


def _d189_mpd(tpl_attrs, inner="", dur="PT4S"):
    return ('<MPD type="static" mediaPresentationDuration="%s"><Period duration="%s">'
            '<AdaptationSet contentType="video" mimeType="video/mp4">'
            '<Representation id="v" bandwidth="1000000">'
            '<SegmentTemplate %s>%s</SegmentTemplate>'
            '</Representation></AdaptationSet></Period></MPD>') % (dur, dur, tpl_attrs, inner)


def test_dash_r_minus_one_cli():
    """SegmentTimeline r=-1 expands to next S@t (first S) and Period duration (last S)."""
    init = random.Random(7201).randbytes(2048)
    t_first = [0, 2000, 4000]       # S1 t=0 d=2000 r=-1 stops at S2 t=6000
    t_second = [6000, 8000]         # S2 t=6000 d=2000 r=-1 stops at PT10S (8000 < 10000, 10000 excluded)
    blobs = {t: random.Random(7210 + t).randbytes(32768) for t in t_first + t_second}
    files = {"/r11/init.mp4": init}
    for t, b in blobs.items():
        files["/r11/seg-%d.m4s" % t] = b
    inner = '<SegmentTimeline><S t="0" d="2000" r="-1"/><S t="6000" d="2000" r="-1"/></SegmentTimeline>'
    files["/r11/test.mpd"] = _d189_mpd('initialization="init.mp4" media="seg-$Time$.m4s" timescale="1000"',
                                       inner, "PT10S").encode("utf-8")
    expected = hashlib.sha256(init + b"".join(blobs[t] for t in t_first + t_second)).hexdigest()
    out = os.path.join(OUT, "d189_r11.mp4")
    with _D189FixtureServer(files) as srv:
        r = run([srv.url("/r11/test.mpd"), "-o", out, "-t", "4", "-q", "-f"], timeout=60)
        hits = dict(srv.hits)
    check(r.returncode == 0 and sha256_file(out) == expected,
          "DASH r=-1 download mismatch: rc=%d %s" % (r.returncode, (r.stdout + r.stderr)[-300:]))
    check(all(hits.get("/r11/seg-%d.m4s" % t) == 1 for t in t_first + t_second)
          and hits.get("/r11/seg-10000.m4s", 0) == 0,
          "DASH r=-1 segment request set wrong: %s" % sorted(k for k in hits if k.endswith(".m4s")))


def test_dash_time_duration_pto_cli():
    """duration-based SegmentTemplate with $Time$ and presentationTimeOffset fills real timestamps."""
    init = random.Random(7301).randbytes(1024)
    t_vals = [2000, 4000, 6000]  # pto=2000 + i*duration(2000)
    blobs = {t: random.Random(7310 + t).randbytes(24576) for t in t_vals}
    files = {"/dto/init.mp4": init}
    for t, b in blobs.items():
        files["/dto/t-%d.m4s" % t] = b
    files["/dto/test.mpd"] = (
        '<MPD type="static" mediaPresentationDuration="PT6S"><Period>'
        '<AdaptationSet contentType="video" mimeType="video/mp4">'
        '<SegmentTemplate initialization="init.mp4" media="t-$Time$.m4s" timescale="1000" '
        'duration="2000" startNumber="5" presentationTimeOffset="2000"/>'
        '<Representation id="v" bandwidth="1000000"/></AdaptationSet></Period></MPD>'
    ).encode("utf-8")
    expected = hashlib.sha256(init + b"".join(blobs[t] for t in t_vals)).hexdigest()
    out = os.path.join(OUT, "d189_dto.mp4")
    with _D189FixtureServer(files) as srv:
        r = run([srv.url("/dto/test.mpd"), "-o", out, "-t", "2", "-q", "-f"], timeout=60)
        hits = dict(srv.hits)
    check(r.returncode == 0 and sha256_file(out) == expected and not any("$" in k for k in hits),
          "DASH duration $Time$ wrong URLs: rc=%d hits=%s" % (r.returncode, sorted(hits)))


def test_dash_segmentlist_ranges_cli():
    """SegmentList Initialization@range and single-byte mediaRange N-N use exact Range requests."""
    pack = random.Random(7401).randbytes(32768)
    files = {"/slr/pack.bin": pack}
    files["/slr/test.mpd"] = (
        '<MPD type="static"><Period><AdaptationSet contentType="video" mimeType="video/mp4">'
        '<Representation id="v" bandwidth="800000"><SegmentList>'
        '<Initialization sourceURL="pack.bin" range="0-1023"/>'
        '<SegmentURL media="pack.bin" mediaRange="4096-4096"/>'
        '<SegmentURL media="pack.bin" mediaRange="1024-4095"/>'
        '</SegmentList></Representation></AdaptationSet></Period></MPD>'
    ).encode("utf-8")
    expected = hashlib.sha256(pack[0:1024] + pack[4096:4097] + pack[1024:4096]).hexdigest()
    out = os.path.join(OUT, "d189_slr.mp4")
    with _D189FixtureServer(files) as srv:
        r = run([srv.url("/slr/test.mpd"), "-o", out, "-t", "2", "-q", "-f"], timeout=60)
        ranges = list(srv.ranges)
        full_gets = list(srv.full_gets)
    check(r.returncode == 0 and sha256_file(out) == expected, "DASH SegmentList ranges hash mismatch: %s" % r.stderr[-200:])
    check("/slr/pack.bin bytes=0-1023" in ranges and "/slr/pack.bin bytes=4096-4096" in ranges
          and "/slr/pack.bin bytes=1024-4095" in ranges and "/slr/pack.bin" not in full_gets,
          "DASH SegmentList wrong Range headers: ranges=%s full=%s" % (ranges, full_gets))


def test_dash_segment_base_cli():
    """SegmentBase on-demand parses sidx from indexRange and uses Initialization range."""
    init = random.Random(7501).randbytes(4096)
    segs = [random.Random(7510 + i).randbytes(n) for i, n in enumerate((50000, 60000, 40000))]
    # sidx version 0: header(8) + version/flags(4) + refID(4) + timescale(4) + ept(4) + first_offset(4) + reserved(2) + count(2)
    box_size = 32 + 12 * len(segs)

    def u16(v): return v.to_bytes(2, "big")
    def u32(v): return v.to_bytes(4, "big")

    sidx = bytearray()
    sidx += u32(box_size) + b"sidx" + b"\x00\x00\x00\x00"
    sidx += u32(1) + u32(1000) + u32(0) + u32(0)
    sidx += u16(0) + u16(len(segs))
    for b in segs:
        sidx += u32(len(b)) + u32(2000) + u32(0x10000000)
    assert len(sidx) == box_size
    sidx_start = len(init)
    sidx_end = sidx_start + len(sidx) - 1
    whole = init + bytes(sidx) + b"".join(segs)
    files = {"/od/od.mp4": whole}
    files["/od/test.mpd"] = (
        '<MPD type="static" mediaPresentationDuration="PT6S"><Period>'
        '<AdaptationSet contentType="video" mimeType="video/mp4">'
        '<Representation id="v" bandwidth="1500000"><BaseURL>od.mp4</BaseURL>'
        '<SegmentBase indexRange="%d-%d"><Initialization range="0-%d"/></SegmentBase>'
        '</Representation></AdaptationSet></Period></MPD>' % (sidx_start, sidx_end, sidx_start - 1)
    ).encode("utf-8")
    expected = hashlib.sha256(init + b"".join(segs)).hexdigest()
    out = os.path.join(OUT, "d189_od.mp4")
    with _D189FixtureServer(files) as srv:
        r = run([srv.url("/od/test.mpd"), "-o", out, "-t", "3", "-q", "-f"], timeout=60)
        ranges = list(srv.ranges)
        full_gets = list(srv.full_gets)
    check(r.returncode == 0 and sha256_file(out) == expected and os.path.getsize(out) == len(init) + sum(len(s) for s in segs),
          "DASH SegmentBase output mismatch: rc=%d size=%s %s" % (r.returncode, os.path.getsize(out) if os.path.exists(out) else -1, r.stderr[-200:]))
    check("/od/od.mp4 bytes=%d-%d" % (sidx_start, sidx_end) in ranges and "/od/od.mp4" not in full_gets,
          "DASH SegmentBase fetched whole file or missed sidx range: ranges=%s full=%s" % (ranges, full_gets))


def test_dash_slow_stream_idle_timeout_cli():
    """A DASH segment streaming steadily (250 ms per chunk) for ~3 s must not be killed by 1.5 s idle timeout."""
    seg = random.Random(7601).randbytes(192 * 1024)
    files = {"/slow/s-1.m4s": seg}
    files["/slow/test.mpd"] = _d189_mpd('media="s-$Number$.m4s" duration="1000" timescale="1000"', "", "PT1S").encode("utf-8")
    expected = hashlib.sha256(seg).hexdigest()
    out = os.path.join(OUT, "d189_slow.mp4")
    env = os.environ.copy()
    env["LENSING_STALL_TIMEOUT"] = "1.5"
    with _D189FixtureServer(files, {"/slow/s-1.m4s": {"chunk_size": 16384, "chunk_delay": 0.25}}) as srv:
        t0 = time.time()
        r = run([srv.url("/slow/test.mpd"), "-o", out, "-t", "1", "--retries", "2", "-q", "-f"], timeout=90, env=env)
        elapsed = time.time() - t0
        seg_hits = srv.hits.get("/slow/s-1.m4s", 0)
    check(r.returncode == 0 and sha256_file(out) == expected and seg_hits == 1 and elapsed >= 2.8,
          "active DASH stream wrongly killed by idle timeout: rc=%d hits=%d elapsed=%.2fs %s"
          % (r.returncode, seg_hits, elapsed, (r.stdout + r.stderr)[-250:]))


def test_dash_hls_status_retries_cli():
    """CLI-level status/retry policy: DASH 404 fast-fail, HLS --retries N+1 exact, HLS 429 Retry-After."""
    s_data = random.Random(7701).randbytes(32768)
    files = {
        "/pol/d404-good.m4s": s_data,
        "/pol/h500-seg.ts": s_data,
        "/pol/h429-seg.ts": s_data,
    }
    files["/pol/d404.mpd"] = _d189_mpd('media="d404-$Number$.m4s" duration="1000" timescale="1000"', "", "PT2S").encode("utf-8")
    # d404-2 is missing from files -> real 404; d404-1 exists -> tests seg 2 failing with 404
    files["/pol/d404-1.m4s"] = s_data
    files["/pol/h500.m3u8"] = b"#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\nh500-seg.ts\n#EXT-X-ENDLIST\n"
    files["/pol/h429.m3u8"] = b"#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\nh429-seg.ts\n#EXT-X-ENDLIST\n"
    rules = {
        "/pol/d404-2.m4s": {"status": 404, "fail_times": 999999},  # explicit 404 rule (not just missing file)
        "/pol/h500-seg.ts": {"status": 500, "fail_times": 999999},
        "/pol/h429-seg.ts": {"status": 429, "fail_times": 1, "retry_after": 1},
    }
    with _D189FixtureServer(files, rules) as srv:
        rd = run([srv.url("/pol/d404.mpd"), "-o", os.path.join(OUT, "pol_d404.mp4"), "-t", "1",
                  "--retries", "3", "-q", "-f"], timeout=60)
        d404_hits = srv.hits.get("/pol/d404-2.m4s", 0)

        r0 = run([srv.url("/pol/h500.m3u8"), "-o", os.path.join(OUT, "pol_h0.ts"), "-t", "1",
                  "--retries", "0", "-q", "-f"], timeout=60)
        h0_hits = srv.hits.get("/pol/h500-seg.ts", 0)

        srv.hits["/pol/h500-seg.ts"] = 0
        r2 = run([srv.url("/pol/h500.m3u8"), "-o", os.path.join(OUT, "pol_h2.ts"), "-t", "1",
                  "--retries", "2", "-q", "-f"], timeout=60)
        h2_hits = srv.hits.get("/pol/h500-seg.ts", 0)

        t0 = time.time()
        r429 = run([srv.url("/pol/h429.m3u8"), "-o", os.path.join(OUT, "pol_h429.ts"), "-t", "1",
                    "--retries", "2", "-q", "-f"], timeout=60)
        el429 = time.time() - t0
        h429_hits = srv.hits.get("/pol/h429-seg.ts", 0)

    check(rd.returncode != 0 and d404_hits == 1,
          "DASH 404 should fail fast on 1 request: rc=%d hits=%d" % (rd.returncode, d404_hits))
    check(r0.returncode != 0 and h0_hits == 1 and r2.returncode != 0 and h2_hits == 3,
          "HLS --retries 0/2 counts wrong: hits0=%d (exp 1), hits2=%d (exp 3)" % (h0_hits, h2_hits))
    check(r429.returncode == 0 and h429_hits == 2 and el429 >= 0.9 and sha256_file(os.path.join(OUT, "pol_h429.ts")) == hashlib.sha256(s_data).hexdigest(),
          "HLS 429 Retry-After not honoured: rc=%d hits=%d elapsed=%.2f" % (r429.returncode, h429_hits, el429))


def test_http2_pool_cli_flags():
    """CLI --http2-pool accepts auto/off/N, rejects bad strings cleanly, and leaves HTTP/1.1 intact."""
    name = "h2flag_http1.bin"
    _, src_hash = make_file(name, 1 << 20, 880)
    with ServerCtx(SRV) as srv:
        for mode in ("4", "off", "auto"):
            out = os.path.join(OUT, "h2flag_%s.bin" % mode)
            r = run([srv.url(name), "-o", out, "--http2-pool", mode, "-t", "4", "-q", "-f"], timeout=60)
            check(r.returncode == 0 and sha256_file(out) == src_hash,
                  "CLI --http2-pool %s failed: rc=%d %s" % (mode, r.returncode, (r.stdout + r.stderr)[-200:]))
        r_bad = run([srv.url(name), "-o", os.path.join(OUT, "h2flag_bad.bin"), "--http2-pool", "bogus", "-q"], timeout=30)
    check(r_bad.returncode != 0 and "http2-pool" in (r_bad.stdout + r_bad.stderr).lower()
          and "unknown option" not in (r_bad.stdout + r_bad.stderr).lower(),
          "invalid --http2-pool value should be rejected as bad value, got rc=%d: %s" % (r_bad.returncode, (r_bad.stdout + r_bad.stderr)[-200:]))


def test_http2_window_cli_flag():
    """CLI --http2-window-kib is parsed and advertised in help."""
    rh = run(["--help"], timeout=30)
    help_txt = rh.stdout + rh.stderr
    check("--http2-pool" in help_txt and "--http2-window-kib" in help_txt,
          "help text missing HTTP/2 pool/window flags")
    name = "h2win_http1.bin"
    _, src_hash = make_file(name, 512 << 10, 881)
    with ServerCtx(SRV) as srv:
        out = os.path.join(OUT, "h2win_out.bin")
        r = run([srv.url(name), "-o", out, "--http2-window-kib", "2048", "--http2-pool", "off", "-t", "2", "-q", "-f"], timeout=60)
    check(r.returncode == 0 and sha256_file(out) == src_hash,
          "CLI --http2-window-kib download failed: rc=%d %s" % (r.returncode, (r.stdout + r.stderr)[-200:]))


def test_expect_sha256_before_post_and_delete():
    """Hash mismatch must exit 3, delete bad file/sidecar, and never run post actions."""
    _, src_hash = make_file("sha_post_guard.bin", 512 << 10, 902)
    out = os.path.join(OUT, "sha_post_guard_out.bin")
    bad_zip = out + ".zip"
    for p in (out, bad_zip):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("sha_post_guard.bin"), "-o", out, "--expect-sha256", "0" * 64,
                 "--post", "archive", "-q"], timeout=60)
    check(r.returncode == 3 and "mismatch" in (r.stdout + r.stderr).lower(),
          "expected hash mismatch rc=3, got rc=%d: %s" % (r.returncode, (r.stdout + r.stderr)[-200:]))
    check(not os.path.exists(out) and not os.path.exists(bad_zip) and not os.path.exists(out + ".lensing"),
          "bad file/zip/sidecar left behind: bin=%s zip=%s dir=%s" % (
              os.path.exists(out), os.path.exists(bad_zip), os.path.exists(out + ".lensing")))

    with ServerCtx(SRV) as srv:
        ok_out = os.path.join(OUT, "sha_post_ok.bin")
        r2 = run([srv.url("sha_post_guard.bin"), "-o", ok_out, "--expect-sha256", src_hash,
                  "--post", "archive", "-q"], timeout=60)
    check(r2.returncode == 0 and os.path.isfile(ok_out) and os.path.isfile(ok_out + ".zip")
          and "SHA-256 verified OK" in r2.stdout,
          "correct hash before post failed: rc=%d %s" % (r2.returncode, (r2.stdout + r2.stderr)[-200:]))


def test_expect_sha256_multi_file_rejected():
    """--resolve with multiple files and --expect-sha256 must fail clearly instead of ignoring hash."""
    make_file("res_a.bin", 64 << 10, 903)
    make_file("private.res.bin", 64 << 10, 904)
    script = os.path.join(BASE, "tests", "fake_resolver.py")
    resolver = '"%s" "%s"' % (sys.executable, script)
    share = "http://share.test/abc"
    with ServerCtx(SRV) as srv:
        env = dict(os.environ, FAKE_RESOLVE_BASE=srv.base)
        work = os.path.join(WORK, "sha_multi")
        os.makedirs(work, exist_ok=True)
        r = run([share, "--resolve", "--resolver", resolver, "--cookie", "sess=ok", "--password", "pw",
                 "--expect-sha256", "0" * 64, "-q"], cwd=work, env=env, timeout=60)
    txt = (r.stdout + r.stderr).lower()
    check(r.returncode != 0 and "expect-sha256" in txt and "Saved:" not in r.stdout,
          "multi-file --resolve + --expect-sha256 should reject before downloading: rc=%d out=%s"
          % (r.returncode, (r.stdout + r.stderr)[-200:]))


def test_resolver_proxy_worker_persist_cli():
    """serve --resolver + --proxy: resolver workers must receive proxy env and be reused across requests."""
    work = os.path.join(WORK, "resolver_proxy_worker")
    shutil.rmtree(work, ignore_errors=True)
    os.makedirs(work, exist_ok=True)
    script = os.path.join(work, "resolve.py")
    script_src = r"""
import json, os, sys

def emit(path):
    req = json.load(open(path, encoding="utf-8"))
    url = req.get("url", "")
    if "share.test" not in url:
        sys.stdout.write("UNHANDLED\n")
        return
    ua = "WPID=%d|PROXY=%s" % (os.getpid(), os.environ.get("LENSING_PROXY", ""))
    sys.stdout.write("OK\n")
    sys.stdout.write("FILE\thttp://127.0.0.1:1/f.bin\tw.bin\t123\t\t\t%s\n" % ua)
    sys.stdout.flush()

if "--worker" in sys.argv:
    while True:
        line = sys.stdin.readline()
        if not line:
            break
        p = line.strip()
        if not p:
            continue
        emit(p)
        sys.stdout.write("@@LENSING-END@@\n")
        sys.stdout.flush()
else:
    emit(sys.argv[1])
"""
    with open(script, "w", newline="\n", encoding="utf-8") as f:
        f.write(script_src)
    port = free_port()
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", work, "--proxy", "http://127.0.0.1:18888",
         "--resolver", '"%s" "%s"' % (sys.executable, script), "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace")
    base = "http://127.0.0.1:%d" % port
    try:
        deadline = time.time() + 15
        up = False
        while time.time() < deadline:
            try:
                urllib.request.urlopen(base + "/api/ping", timeout=1).read()
                up = True
                break
            except Exception:
                time.sleep(0.1)
        check(up, "serve did not start")
        u = base + "/api/resolve?url=" + urllib.parse.quote("http://share.test/x", safe="")
        with urllib.request.urlopen(u, timeout=20) as resp:
            j1 = json.loads(resp.read().decode("utf-8"))
        with urllib.request.urlopen(u, timeout=20) as resp:
            j2 = json.loads(resp.read().decode("utf-8"))
        check(j1.get("ok") and j2.get("ok"), "resolve failed: %s / %s" % (j1, j2))
        ua1 = j1["files"][0]["userAgent"]
        ua2 = j2["files"][0]["userAgent"]
        p1 = ua1.split("|")[0]
        p2 = ua2.split("|")[0]
        px1 = ua1.split("|", 1)[1] if "|" in ua1 else ""
        check(p1 == p2 and p1.startswith("WPID=") and px1 == "PROXY=http://127.0.0.1:18888",
              "proxy worker not reused or proxy env missing: ua1=%r ua2=%r" % (ua1, ua2))
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def test_ftp_special_password_stdin():
    """Password with quotes/backslashes must be transmitted intact and never mangled via argv quoting."""
    from ftp_server import FtpServer

    data = random.Random(990).randbytes(256 * 1024)
    fname = "ftp_pw_special.bin"
    with open(os.path.join(SRV, fname), "wb") as f:
        f.write(data)
    password = 'p@ss"w\\ord'
    srv = FtpServer(SRV)
    try:
        url = "ftp://bob:%s@127.0.0.1:%d/%s" % (urllib.parse.quote(password, safe=""), srv.port, fname)
        dst = os.path.join(OUT, "ftp_special_out.bin")
        if os.path.exists(dst):
            os.remove(dst)
        r = run([url, "-o", dst, "-t", "1"], timeout=60)
        want_pass = "PASS " + password
        check(r.returncode == 0 and sha256_file(dst) == hashlib.sha256(data).hexdigest(),
              "ftp special password download failed: rc=%d %s" % (r.returncode, (r.stdout + r.stderr)[-200:]))
        check(want_pass in srv.requests,
              "server did not receive exact password line; PASS lines=%r" % [x for x in srv.requests if x.startswith("PASS")])
    finally:
        srv.close()


def _find_node_binary():
    node = shutil.which("node")
    if not node:
        for cand in (r"D:\Programs\node20\node.exe",
                     os.path.join(os.environ.get("ProgramFiles", r"C:\Program Files"), "nodejs", "node.exe")):
            if os.path.isfile(cand):
                node = cand
                break
    return node


def test_pdf_sniff_extension_and_crx():
    """PDF sniff helpers + real background.js in Node vm, and signed CRX/packages include pdf_sniff.js."""
    node = _find_node_binary()
    check(node is not None, "node.exe not found to run extension PDF sniff test")
    script = os.path.join(BASE, "tests", "ext_pdf_sniff_test.cjs")
    r = subprocess.run([node, script], capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=60)
    check(r.returncode == 0 and "0 failed" in r.stdout,
          "extension PDF sniff node test failed:\n" + r.stdout[-2500:] + "\n" + r.stderr[-1000:])

    ext_dir = os.path.join(BASE, "browser-extension")
    pdf_js = os.path.join(ext_dir, "pdf_sniff.js")
    check(os.path.isfile(pdf_js), "browser-extension/pdf_sniff.js missing")
    with open(os.path.join(ext_dir, "popup.html"), encoding="utf-8") as f:
        popup_html = f.read()
    check('src="pdf_sniff.js"' in popup_html, "popup.html does not load pdf_sniff.js before popup.js")

    # Signed CRX must carry pdf_sniff.js (explicit FILES lists include it and CRX was rebuilt).
    with open(os.path.join(BASE, "installer", "ext", "Lensing.crx"), "rb") as f:
        crx = f.read()
    header_len = struct.unpack("<I", crx[8:12])[0]
    with zipfile.ZipFile(io.BytesIO(crx[12 + header_len:])) as z:
        check("pdf_sniff.js" in z.namelist(), "Lensing.crx missing pdf_sniff.js: %r" % z.namelist())
        with open(pdf_js, "rb") as f:
            local_pdf_js = f.read()
        crlf = bytes([13, 10])
        lf = bytes([10])
        crx_pdf_js = z.read("pdf_sniff.js").replace(crlf, lf)
        local_norm = local_pdf_js.replace(crlf, lf)
        check(crx_pdf_js == local_norm and len(crx_pdf_js) > 1000,
              "CRX pdf_sniff.js differs from browser-extension/pdf_sniff.js (EOL-normalized)")

    with open(os.path.join(BASE, "scripts", "build_extension_zip.py"), encoding="utf-8") as f:
        zsrc = f.read()
    check('"pdf_sniff.js"' in zsrc, "build_extension_zip.py files list missing pdf_sniff.js")


def test_pdf_download_via_api_like_extension():
    """API /api/download with extension-style params downloads real PDFs (direct, extensionless, non-Range)."""
    pdf_main = b"%PDF-1.6\r\n" + random.Random(1212).randbytes(384 * 1024) + b"\n%%EOF\r\n"
    pdf_alt = b"%PDF-1.7\r\n" + random.Random(1213).randbytes(192 * 1024) + b"\n%%EOF\r\n"
    st = {"part_cookies": [], "part_total_cookies_ok": 0, "part_hits": 0}

    class H(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        def log_message(self, *a): pass
        def do_GET(self):
            path = self.path.split("?", 1)[0]
            if path not in ("/books/072298-01.pdf", "/dl", "/norange"):
                self.send_response(404)
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            data = pdf_main if path == "/books/072298-01.pdf" else pdf_alt
            if path in ("/books/072298-01.pdf", "/dl"):
                cookie = self.headers.get("Cookie") or ""
                if "pdf_sess=ok" not in cookie:
                    self.send_response(403)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
            rh = (self.headers.get("Range") or "").strip()
            is_part_range = rh.startswith("bytes=") and rh != "bytes=0-0"
            if is_part_range:
                st["part_hits"] += 1
                st["part_cookies"].append(self.headers.get("Cookie") or "")
            # /norange ignores Range and always answers 200 full body.
            is_range = (rh.startswith("bytes=") and path != "/norange")
            start, end = 0, len(data) - 1
            if is_range:
                a, b = rh[6:].split("-", 1)
                start = int(a) if a else 0
                end = min(int(b) if b else end, len(data) - 1)
            body = data[start:end + 1]
            self.send_response(206 if is_range else 200)
            if is_range:
                self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, len(data)))
            self.send_header("Content-Type", "application/pdf")
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            try:
                self.wfile.write(body)
                self.wfile.flush()
            except OSError:
                pass

    srv = QuietServer(("127.0.0.1", 0), H)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    base_url = "http://127.0.0.1:%d" % srv.server_address[1]
    apidir = os.path.join(WORK, "pdf_api_dl")
    shutil.rmtree(apidir, ignore_errors=True)
    os.makedirs(apidir, exist_ok=True)
    proc, base = _start_api(apidir)
    try:
        # Case 1: popup addHeaders style (Cookie sent via header=Cookie:...), .pdf direct URL
        qs1 = urllib.parse.urlencode([
            ("url", base_url + "/books/072298-01.pdf"),
            ("threads", "4"), ("chunk", "0"),
            ("output", "072298-01.pdf"),
            ("header", "Referer: " + base_url + "/books/preview.html"),
            ("header", "Cookie: pdf_sess=ok"),
            ("header", "User-Agent: ExtensionTestUA/1.0"),
        ], quote_via=quote)
        with urllib.request.urlopen(base + "/api/download?" + qs1, timeout=5) as r:
            tid1 = json.load(r)["id"]
        t1 = _poll_task(base, tid1, timeout=30)
        check(t1["state"] == "done" and os.path.basename(t1["output"]) == "072298-01.pdf",
              "case1 PDF task failed or wrong filename: %s" % t1)
        out1 = t1["output"]
        check(sha256_file(out1) == hashlib.sha256(pdf_main).hexdigest()
              and open(out1, "rb").read(5) == b"%PDF-",
              "case1 PDF bytes/hash mismatch")
        check(st["part_hits"] >= 1 and all("pdf_sess=ok" in c for c in st["part_cookies"]),
              "case1 cookies did not reach all Range part requests: hits=%d cookies=%r" % (st["part_hits"], st["part_cookies"][:4]))
        check(not os.path.exists(out1 + ".lensing"), "case1 .lensing sidecar not cleaned")

        # Case 2: worker sendDownload style (cookie= param) on extensionless /dl?id=7 with non-ASCII .pdf output
        qs2 = urllib.parse.urlencode([
            ("url", base_url + "/dl?id=7"),
            ("threads", "4"), ("chunk", "0"),
            ("cookie", "pdf_sess=ok"),
            ("output", "第七章-样章.pdf"),
        ], quote_via=quote)
        with urllib.request.urlopen(base + "/api/download?" + qs2, timeout=5) as r:
            tid2 = json.load(r)["id"]
        t2 = _poll_task(base, tid2, timeout=30)
        out2 = t2["output"]
        check(t2["state"] == "done" and os.path.basename(out2) == "第七章-样章.pdf"
              and sha256_file(out2) == hashlib.sha256(pdf_alt).hexdigest(),
              "case2 extensionless PDF failed: %s" % t2)

        # Case 3: non-Range PDF server falls back to single-stream and still saves exact PDF
        qs3 = urllib.parse.urlencode([
            ("url", base_url + "/norange"),
            ("threads", "4"), ("chunk", "0"),
            ("output", "fallback.pdf"),
        ], quote_via=quote)
        with urllib.request.urlopen(base + "/api/download?" + qs3, timeout=5) as r:
            tid3 = json.load(r)["id"]
        t3 = _poll_task(base, tid3, timeout=30)
        check(t3["state"] == "done" and os.path.basename(t3["output"]) == "fallback.pdf"
              and sha256_file(t3["output"]) == hashlib.sha256(pdf_alt).hexdigest(),
              "case3 non-Range PDF fallback failed: %s" % t3)
    finally:
        _stop_api(proc)
        srv.shutdown()
        srv.server_close()


def test_zip_fallback_only_input():
    """When tar is unavailable (LENSING_NO_TAR=1), archive must zip only the input file, not the whole folder."""
    name = "zip_single_in.bin"
    payload, _ = make_file(name, 64 << 10, 501)
    out = os.path.join(OUT, "zip_single_out.bin")
    zip_path = out + ".zip"
    decoy = os.path.join(OUT, "zip_decoy_other.txt")
    with open(decoy, "wb") as f:
        f.write(b"decoy file that must not be archived")
    for p in (out, zip_path):
        if os.path.exists(p):
            os.remove(p)
    env = dict(os.environ, LENSING_NO_TAR="1")
    with ServerCtx(SRV) as srv:
        r = run([srv.url(name), "-o", out, "-q", "--post", "archive", "-f"], env=env, timeout=60)
    check(r.returncode == 0 and os.path.isfile(zip_path), "zip fallback failed: %s" % (r.stdout + r.stderr)[-300:])
    out_name = os.path.basename(out)
    with zipfile.ZipFile(zip_path) as z:
        check(z.namelist() == [out_name], "fallback zip included non-input files: %s" % z.namelist()[:10])
        check(z.read(out_name) == open(payload, "rb").read(), "fallback zip member content mismatch")


def test_mirror_content_mismatch():
    """A mirror with the same size but different bytes must be rejected, not spliced into the output."""
    name = "mirror_same_size.bin"
    _, src_hash = make_file(name, 4 << 20, 71)
    out = os.path.join(OUT, "mirror_content_out.bin")
    if os.path.exists(out):
        os.remove(out)
    bad_root = os.path.join(WORK, "srv_bad")
    os.makedirs(bad_root, exist_ok=True)
    with open(os.path.join(bad_root, name), "wb") as f:
        f.write(random.Random(72).randbytes(4 << 20))
    with ServerCtx(SRV) as a, ServerCtx(bad_root) as b:
        r = run([a.url(name), "--mirror", b.url(name), "-o", out, "-t", "4", "-c", "256", "-q", "-f"], timeout=180)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "a same-size mirror with different content corrupted the output")
    check("content mismatch" in r.stdout, "mirror content mismatch not reported: %s" % r.stdout[-300:])
    check(("Mirror: " + b.url(name)) not in r.stdout, "rejected mirror should not be listed as a valid source: %s" % r.stdout[-300:])


def test_http_status_policy():
    """404 fails fast (no ~8 s of retries); 429 waits for Retry-After before retrying."""
    name = "status.bin"
    _, src_hash = make_file(name, 2 << 20, 81)
    out = os.path.join(OUT, "status_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as srv:
        srv.sc.range_faults[0] = {"status": 404, "times": -1}
        t0 = time.time()
        r = run([srv.url(name), "-o", out, "-t", "1", "-c", "1024", "--retries", "5", "-q", "-f"], timeout=60)
        elapsed = time.time() - t0
    check(r.returncode != 0, "404 should fail: %s" % r.stdout)
    check("404" in (r.stdout + r.stderr), "missing 404 error: %s" % (r.stdout + r.stderr)[-200:])
    check(elapsed < 3.0, "404 was retried for %.1fs instead of failing fast" % elapsed)

    with ServerCtx(SRV) as srv:
        srv.sc.range_faults[0] = {"status": 429, "retry_after": "1", "times": 1}
        t0 = time.time()
        r = run([srv.url(name), "-o", out, "-t", "1", "-c", "1024", "--retries", "3", "-q", "-f"], timeout=60)
        elapsed = time.time() - t0
    check(r.returncode == 0, "429 retry failed: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "hash mismatch after 429 retry")
    check(elapsed >= 0.85, "Retry-After was not honoured (finished in %.2fs)" % elapsed)


def test_read_stall_timeout():
    """A connection that stalls mid-body must be aborted by the idle timeout and retried from the partial file."""
    name = "stall.bin"
    _, src_hash = make_file(name, 1 << 20, 82)
    out = os.path.join(OUT, "stall_out.bin")
    if os.path.exists(out):
        os.remove(out)
    env = os.environ.copy()
    env["LENSING_STALL_TIMEOUT"] = "1.5"
    with ServerCtx(SRV) as srv:
        srv.sc.range_faults[0] = {"status": 206, "stall": 4.0, "times": 1}
        t0 = time.time()
        r = run([srv.url(name), "-o", out, "-t", "1", "-c", "1024", "--retries", "2", "-q", "-f"], timeout=60, env=env)
        elapsed = time.time() - t0
    check(r.returncode == 0, "stalled connection was not recovered: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "hash mismatch after stall recovery")
    check(1.3 <= elapsed < 15.0, "unexpected elapsed time for stall timeout: %.1fs" % elapsed)


def test_serve_concurrent_add():
    """`lensing serve` accepts many concurrent /api/download requests without losing tasks or duplicating IDs."""
    name = "serve_many.bin"
    make_file(name, 64 << 10, 83)
    work = os.path.join(WORK, "serve_concurrent")
    shutil.rmtree(work, ignore_errors=True)
    os.makedirs(work)
    port = free_port()
    with ServerCtx(SRV) as srv:
        proc = subprocess.Popen([EXE, "serve", "--port", str(port), "--dir", work, "-q"],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                encoding="utf-8", errors="replace")
        try:
            base = "http://127.0.0.1:%d" % port
            deadline = time.time() + 15
            while time.time() < deadline:
                try:
                    urllib.request.urlopen(base + "/api/ping", timeout=1).read()
                    break
                except Exception:
                    time.sleep(0.1)
            n = 20
            results = [None] * n
            errors = []

            def submit(i):
                try:
                    q = urllib.parse.urlencode({
                        "url": srv.url(name) + "?n=%d" % i,
                        "output": "f%d_%s" % (i, name),
                        "threads": "1",
                        "chunk": "64",
                    })
                    with urllib.request.urlopen(base + "/api/download?" + q, timeout=20) as r:
                        results[i] = json.loads(r.read().decode("utf-8"))
                except Exception as e:  # noqa: BLE001
                    errors.append("%d:%s" % (i, e))

            threads = [threading.Thread(target=submit, args=(i,)) for i in range(n)]
            for t in threads:
                t.start()
            for t in threads:
                t.join(timeout=30)
            check(not errors, "concurrent requests failed: %s" % errors[:3])
            ids = [res.get("id") for res in results if isinstance(res, dict)]
            check(len(ids) == n and all(isinstance(x, int) for x in ids), "missing ids: %s" % results[:3])
            check(len(set(ids)) == n, "duplicate task ids: %s" % sorted(ids))
            with urllib.request.urlopen(base + "/api/tasks", timeout=10) as r:
                payload = json.loads(r.read().decode("utf-8"))
            task_list = payload.get("tasks", [])
            check(len(task_list) == n, "serve lost tasks: %d of %d" % (len(task_list), n))
            task_ids = sorted(t.get("id") for t in task_list)
            check(task_ids == list(range(1, n + 1)), "task ids are not 1..%d: %s" % (n, task_ids[:30]))
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                proc.kill()
            proc.stdout.close()
            proc.stderr.close()


def test_mirror_anonymous():
    """Cookies and URL user:pass of the primary must never be sent to mirrors."""
    name = "cred.bin"
    _, src_hash = make_file(name, 1 << 20, 84)
    out = os.path.join(OUT, "cred_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV) as a, ServerCtx(SRV) as b:
        a.sc.auth = ("alice", "secret")
        port = a.httpd.server_address[1]
        primary = "http://alice:secret@127.0.0.1:%d/%s" % (port, quote(name))
        r = run([primary, "--mirror", b.url(name), "-o", out, "-t", "4", "-c", "256",
                 "--cookie", "sid=PRIMARYCOOKIE", "-q", "-f"], timeout=120)
        saw_auth, saw_cookie = b.sc.saw_auth, b.sc.saw_cookie
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch with authenticated primary + mirror")
    check("Mirror: " in r.stdout, "mirror was not used: %s" % r.stdout[-300:])
    check(not saw_auth, "mirror received an Authorization header")
    check(not saw_cookie, "mirror received a Cookie header")


def test_i18n_tables():
    """All localized tables follow Loc.cs (same row count, placeholders match)."""
    r = subprocess.run([sys.executable, os.path.join(BASE, "scripts", "gen_loc.py")],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    check(r.returncode == 0, "gen_loc.py failed: %s%s" % (r.stdout[-400:], r.stderr[-400:]))
    check("rows, expected" not in r.stdout, "row count mismatch: %s" % r.stdout[-400:])


def test_adaptive_threads():
    name = "adaptive.bin"
    _, src_hash = make_file(name, 2 << 20, 500)
    out = os.path.join(OUT, "adaptive_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV, throttle=128 * 1024) as srv:
        r = run([srv.url(name), "-o", out, "-q", "--threads-min", "1",
                 "--threads-max", "8"], timeout=180)
        peak = srv.sc.max_inflight
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch with adaptive connections")
    check("Adaptive connections:" in r.stdout, "no adaptive summary: %s" % r.stdout[-300:])
    check("Plan: 8 chunks x 256.0 KB, 1 connections (auto)" in r.stdout,
          "adaptive plan should start at ThreadsMin: %s" % r.stdout[-400:])
    m = re.search(r"Adaptive connections: 1 -> (\d+)", r.stdout)
    check(m is not None and int(m.group(1)) >= 2, "connections did not grow from 1: %s" % r.stdout[-300:])
    check(peak >= 2, "connections never grew (server peak %d)" % peak)

    # min == max: fixed count equal to ThreadsMin (regression: used to fall back to -t default 8)
    name2 = "adaptive_eq.bin"
    _, hash2 = make_file(name2, 1 << 20, 501)
    out2 = os.path.join(OUT, "adaptive_eq_out.bin")
    if os.path.exists(out2):
        os.remove(out2)
    with ServerCtx(SRV, throttle=128 * 1024) as srv:
        r2 = run([srv.url(name2), "-o", out2, "-q", "--threads-min", "4",
                  "--threads-max", "4", "-c", "128"], timeout=180)
    check(r2.returncode == 0, "exit %d: %s" % (r2.returncode, r2.stderr))
    check(sha256_file(out2) == hash2, "hash mismatch for --threads-min == --threads-max")
    check("8 chunks x 128.0 KB, 4 connections" in r2.stdout,
          "min == max should start with 4 connections: %s" % r2.stdout[-300:])


FAKE_YTDLP = r"""
import json, sys
args = sys.argv[1:]
if "--version" in args:
    print("2099.01.02")
    sys.exit(0)
url = args[-1] if args else ""
if "unsupported" in url:
    sys.stderr.write("ERROR: Unsupported URL: %s\n" % url)
    sys.exit(1)
if "bot" in url:
    sys.stderr.write("ERROR: [youtube] Sign in to confirm you're not a bot. Use --cookies\n")
    sys.exit(1)
if "netfail" in url:
    sys.stderr.write("ERROR: Unable to download webpage: <urlopen error [Errno 11001] getaddrinfo failed>\n")
    sys.exit(1)
if "plainfail" in url:
    sys.stderr.write("ERROR: something odd happened\n")
    sys.exit(1)
if "combined" in url:
    data = {"title": "Demo Clip", "id": "x1", "formats": [
        {"format_id": "18", "url": "https://cdn.example.com/combined.mp4", "ext": "mp4",
         "vcodec": "avc1", "acodec": "mp4a", "height": 360, "tbr": 500, "protocol": "https",
         "filesize": 1000, "http_headers": {"User-Agent": "FakeUA/1.0"}},
        {"format_id": "137", "url": "https://cdn.example.com/v720.mp4", "ext": "mp4",
         "vcodec": "avc1", "acodec": "none", "height": 720, "tbr": 2000, "protocol": "https",
         "filesize": 5000}
    ]}
else:
    data = {"title": "Demo/Track: 1", "id": "x2", "formats": [
        {"format_id": "137", "url": "https://cdn.example.com/v720.mp4", "ext": "mp4",
         "vcodec": "avc1", "acodec": "none", "height": 720, "tbr": 2000, "protocol": "https",
         "filesize": 5000, "http_headers": {"Referer": "https://www.youtube.com/", "User-Agent": "FakeUA/2.0"}},
        {"format_id": "hlsv", "url": "https://cdn.example.com/v.m3u8", "ext": "mp4",
         "vcodec": "avc1", "acodec": "none", "height": 1080, "tbr": 5000, "protocol": "m3u8_native"},
        {"format_id": "140", "url": "https://cdn.example.com/a.m4a", "ext": "m4a",
         "vcodec": "none", "acodec": "mp4a", "abr": 128, "protocol": "https", "filesize": 1000},
        {"format_id": "251", "url": "https://cdn.example.com/a.webm", "ext": "webm",
         "vcodec": "none", "acodec": "opus", "abr": 160, "protocol": "https"}
    ]}
print(json.dumps(data, ensure_ascii=False))
"""


def _fake_ytdlp_env():
    os.makedirs(WORK, exist_ok=True)
    script = os.path.join(WORK, "fake_ytdlp.py")
    with open(script, "w", encoding="utf-8", newline="\n") as f:
        f.write(FAKE_YTDLP)
    env = os.environ.copy()
    env["LENSING_YTDLP"] = '%s "%s"' % (sys.executable, script)
    env.pop("LENSING_YTDLP_URL", None)
    env.pop("LENSING_PROXY", None)
    return env


def _get_json(url):
    with urllib.request.urlopen(url, timeout=30) as r:
        return json.load(r)


def test_extractor_ytdlp_native():
    """Built-in yt-dlp runner (no Python wrapper needed): format pick, audio pair, friendly errors."""
    apidir = os.path.join(WORK, "api_extract")
    os.makedirs(apidir, exist_ok=True)
    proc, base = _start_api(apidir, _fake_ytdlp_env())
    try:
        def extract(url, cookie=""):
            qs = urllib.parse.urlencode({"url": url, "cookie": cookie})
            return _get_json(base + "/api/extract?" + qs)

        j = extract("https://www.youtube.com/watch?v=separate", "SID=1")
        check(j.get("ok") is True and len(j.get("files", [])) == 1, j)
        f = j["files"][0]
        check(f["url"] == "https://cdn.example.com/v720.mp4", f)
        check(f["name"] == "Demo_Track: 1.mp4", f)
        check(f["size"] == 6000, f)
        check(f["audio"] == "https://cdn.example.com/a.m4a", f)
        check(f["cookie"] == "SID=1" and f["userAgent"] == "FakeUA/2.0", f)
        check("yt-dlp" in j.get("note", "") and "137" in j["note"] and "140" in j["note"], j)

        j = extract("https://www.youtube.com/watch?v=combined")
        check(j.get("ok") is True and j["files"][0]["url"] == "https://cdn.example.com/combined.mp4", j)
        check(j["files"][0]["audio"] == "" and j["files"][0]["name"] == "Demo Clip.mp4", j)
        check(j["files"][0]["size"] == 1000 and j["files"][0]["userAgent"] == "FakeUA/1.0", j)

        j = extract("https://www.youtube.com/watch?v=unsupported")
        check(j.get("ok") is False and "不支持" in j.get("error", ""), j)
        j = extract("https://www.youtube.com/watch?v=bot")
        check(j.get("ok") is False and "登录" in j.get("error", ""), j)
        j = extract("https://www.youtube.com/watch?v=netfail")
        check(j.get("ok") is False and "代理" in j.get("error", ""), j)
        j = extract("https://www.youtube.com/watch?v=plainfail")
        check(j.get("ok") is False and "something odd happened" in j.get("error", ""), j)
    finally:
        _stop_api(proc)


def _version_exe():
    """A small real Windows exe that prints a version and exits 0 for --version (for install test)."""
    cand = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "curl.exe")
    if not os.path.isfile(cand):
        return None
    try:
        r = subprocess.run([cand, "--version"], capture_output=True, text=True, timeout=15)
    except Exception:
        return None
    return cand if r.returncode == 0 and r.stdout.strip() else None


def test_extractor_install_and_status():
    """`lensing extractor status/install` in an isolated app folder: one-click download, verify, update, failure."""
    apidir = os.path.join(WORK, "extractor_app")
    shutil.rmtree(apidir, ignore_errors=True)
    os.makedirs(apidir)
    app_exe = os.path.join(apidir, "lensing.exe")
    shutil.copy2(EXE, app_exe)
    managed = os.path.join(apidir, "extractors", "yt-dlp.exe")

    clean = os.environ.copy()
    clean.pop("LENSING_YTDLP", None)
    clean.pop("LENSING_YTDLP_URL", None)
    clean["PATH"] = r"C:\Windows\System32;C:\Windows"

    r = subprocess.run([app_exe, "extractor", "status"], capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=60, env=clean)
    check(r.returncode == 1 and "not found" in r.stdout, "missing status: rc=%d %r %r" % (r.returncode, r.stdout, r.stderr))

    tool = _version_exe()
    if tool is None:
        print("  (skipped install part: no version-reporting system exe)")
        return
    shutil.copy2(tool, os.path.join(SRV, "yt-dlp-dl.exe"))
    with open(os.path.join(SRV, "bad-ytdlp.bin"), "wb") as f:
        f.write(b"<html>this is not an executable</html>")
    with ServerCtx(SRV) as srv:
        env = os.environ.copy()
        env.pop("LENSING_YTDLP", None)
        env.pop("LENSING_PROXY", None)
        env["LENSING_YTDLP_URL"] = srv.url("yt-dlp-dl.exe")
        r = subprocess.run([app_exe, "extractor", "install"], capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=120, env=env)
        check(r.returncode == 0 and "yt-dlp installed:" in r.stdout, "install: rc=%d %r %r" % (r.returncode, r.stdout, r.stderr))
        check(os.path.isfile(managed) and os.path.getsize(managed) == os.path.getsize(tool), "managed yt-dlp.exe missing/wrong size")
        check(not os.path.exists(managed + ".download"), "temp download left behind")

        r = subprocess.run([app_exe, "extractor", "status"], capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=60, env=clean)
        check(r.returncode == 0 and "yt-dlp:" in r.stdout and "(app)" in r.stdout,
              "managed status: rc=%d %r %r" % (r.returncode, r.stdout, r.stderr))

        r = subprocess.run([app_exe, "extractor", "install"], capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=120, env=env)
        check(r.returncode == 0 and os.path.isfile(managed), "update failed: %r %r" % (r.stdout, r.stderr))

        env_bad = dict(env)
        env_bad["LENSING_YTDLP_URL"] = srv.url("bad-ytdlp.bin")
        r = subprocess.run([app_exe, "extractor", "install"], capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=120, env=env_bad)
        check(r.returncode == 1 and "install failed" in r.stderr, "bad payload accepted: rc=%d %r %r" % (r.returncode, r.stdout, r.stderr))
        check(os.path.isfile(managed) and os.path.getsize(managed) == os.path.getsize(tool),
              "a failed update must keep the previous yt-dlp.exe")
        check(not os.path.exists(managed + ".download"), "temp download left after failure")


def test_auto_finalize_mp4():
    """--finalize-mp4 remuxes HLS .ts output to .mp4 with ffmpeg; bad input keeps the .ts with a note."""
    if not _ffmpeg_available():
        print("  (skipped: ffmpeg/ffprobe not available)")
        return
    ts = os.path.join(SRV, "real_av.ts")
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10",
                    "-f", "lavfi", "-i", "sine=frequency=440:duration=1.2",
                    "-t", "1.2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-f", "mpegts", ts], check=True, capture_output=True)
    with open(ts, "rb") as f:
        raw = f.read()
    packets = len(raw) // 188
    check(packets >= 2, "generated TS too small")
    cut = (packets // 2) * 188
    with open(os.path.join(SRV, "real_0.ts"), "wb") as f:
        f.write(raw[:cut])
    with open(os.path.join(SRV, "real_1.ts"), "wb") as f:
        f.write(raw[cut:])
    with open(os.path.join(SRV, "real_hls.m3u8"), "w", newline="\n") as f:
        f.write("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:2\n"
                "#EXTINF:1.0,\nreal_0.ts\n#EXTINF:1.0,\nreal_1.ts\n#EXT-X-ENDLIST\n")
    out = os.path.join(OUT, "auto_finalize_out.ts")
    mp4 = os.path.join(OUT, "auto_finalize_out.mp4")
    for p in (out, mp4):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("real_hls.m3u8"), "-o", out, "--finalize-mp4", "-q"], timeout=120)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(mp4), "MP4 output missing: %s" % r.stdout[-300:])
    check(not os.path.exists(out), "original .ts should be removed after remux")
    check("Remuxed to MP4" in r.stdout, "missing remux note: %s" % r.stdout[-300:])
    with open(mp4, "rb") as f:
        head = f.read(64)
    check(b"ftyp" in head, "output is not an MP4 container")
    probe = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "stream=codec_type",
                            "-of", "csv=p=0", mp4], capture_output=True, text=True)
    kinds = [x.strip() for x in probe.stdout.splitlines() if x.strip()]
    check("video" in kinds and "audio" in kinds, "MP4 streams wrong: %s" % kinds)
    check("SHA-256: " + sha256_file(mp4) in r.stdout, "printed SHA-256 does not match the MP4")

    # explicit -o *.mp4 must also produce a real MP4 (TS written to a .source.ts intermediate, then remuxed)
    named_mp4 = os.path.join(OUT, "auto_named.mp4")
    for p in (named_mp4, named_mp4 + ".source.ts"):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        rn = run([srv.url("real_hls.m3u8"), "-o", named_mp4, "--finalize-mp4", "-q"], timeout=120)
    check(rn.returncode == 0, "named mp4 exit %d: %s" % (rn.returncode, rn.stderr))
    with open(named_mp4, "rb") as f:
        head_named = f.read(64)
    check(b"ftyp" in head_named and not os.path.exists(named_mp4 + ".source.ts"),
          "explicit -o .mp4 should be a real MP4 and clean up the intermediate TS: %s" % rn.stdout[-300:])
    check(not os.path.exists(named_mp4 + ".source.ts.lensing-hls"), "HLS cache left behind for -o .mp4")

    # synthetic bytes are not a valid stream: ffmpeg fails, keep the .ts and note the failure
    segs = []
    media = "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n"
    for i in range(2):
        p, _ = make_file("bad_ts_%d.ts" % i, 64 << 10, 300 + i)
        with open(p, "rb") as f:
            segs.append(f.read())
        media += "#EXTINF:4.0,\nbad_ts_%d.ts\n" % i
    media += "#EXT-X-ENDLIST\n"
    with open(os.path.join(SRV, "bad_ts.m3u8"), "w", newline="\n") as f:
        f.write(media)
    out2 = os.path.join(OUT, "auto_finalize_bad.ts")
    bad_mp4 = os.path.join(OUT, "auto_finalize_bad.mp4")
    for p in (out2, bad_mp4):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r2 = run([srv.url("bad_ts.m3u8"), "-o", out2, "--finalize-mp4", "-q"], timeout=120)
    check(r2.returncode == 0, "fallback run failed: %d %s" % (r2.returncode, r2.stderr))
    check(os.path.exists(out2) and sha256_file(out2) == hashlib.sha256(b"".join(segs)).hexdigest(),
          "original .ts must be kept intact when remux fails")
    check(not os.path.exists(bad_mp4), "no .mp4 should be left after a failed remux")
    check("MP4 remux failed" in r2.stdout, "missing failure note: %s" % r2.stdout[-300:])


def test_repo_hub_downloads():
    """Model hubs: HuggingFace (with hf-mirror fallback) + ModelScope: list, batch download, SHA-256 verify, mirrors."""
    _, a_hash = make_file("hub_a.bin", 1 << 20, 601)
    _, b_hash = make_file("hub_b.bin", 300 << 10, 602)
    _, ms_a_hash = make_file("ms_a.bin", 512 << 10, 603)
    _, ms_b_hash = make_file("ms_b.bin", 2 << 10, 604)
    hf_tree = json.dumps([
        {"type": "directory", "path": "sub"},
        {"type": "file", "oid": "a" * 40, "size": 1 << 20, "path": "hub_a.bin",
         "lfs": {"oid": a_hash, "size": 1 << 20, "pointerSize": 130}},
        {"type": "file", "oid": "b" * 40, "size": 300 << 10, "path": "hub_b.bin"},
    ]).encode()
    hf_bad = json.dumps([
        {"type": "file", "oid": "c" * 40, "size": 300 << 10, "path": "hub_b.bin",
         "lfs": {"oid": "0" * 64, "size": 300 << 10, "pointerSize": 130}},
    ]).encode()
    ms_files = json.dumps({"Code": 200, "Success": True, "Data": {"Files": [
        {"Path": "sub/ms_a.bin", "Name": "ms_a.bin", "Size": 512 << 10, "Sha256": ms_a_hash, "Type": "blob"},
        {"Path": "ms_b.bin", "Name": "ms_b.bin", "Size": 2 << 10, "Sha256": ms_b_hash, "Type": "blob"},
    ]}}).encode()
    dl = os.path.join(WORK, "repo_dl")
    shutil.rmtree(dl, ignore_errors=True)
    os.makedirs(dl)
    with ServerCtx(SRV) as hf, ServerCtx(SRV) as mir, ServerCtx(SRV) as ms:
        hf.sc.routes = {"/api/models/o/r/tree/main": (hf_tree, "application/json"),
                        "/api/models/o/bad/tree/main": (hf_bad, "application/json")}
        ms.sc.routes = {"/api/v1/models/o/r/repo/files": (ms_files, "application/json")}
        ms.sc.range_status_200 = True
        env = os.environ.copy()
        env.pop("LENSING_YTDLP", None)
        env["LENSING_HF_ENDPOINT"] = hf.base.rstrip("/")
        env["LENSING_HF_MIRROR"] = mir.base.rstrip("/")
        env["LENSING_MS_ENDPOINT"] = ms.base.rstrip("/")

        r = run(["repo", "https://huggingface.co/o/r"], env=env, timeout=60)
        check(r.returncode == 0, "hf list exit %d: %s" % (r.returncode, r.stderr))
        check("hub_a.bin" in r.stdout and a_hash in r.stdout and "hub_b.bin" in r.stdout, r.stdout[-400:])
        check("sub" not in r.stdout.replace("sub/", "") and "2 files" in r.stdout,
              "directory entries must be skipped: %s" % r.stdout[-300:])

        r = run(["repo", "https://huggingface.co/o/r", "--download", "--dir", dl, "--only", "hub_b"], env=env, timeout=120)
        check(r.returncode == 0, "hf single download exit %d: %s %s" % (r.returncode, r.stdout[-300:], r.stderr))
        check(sha256_file(os.path.join(dl, "hub_b.bin")) == b_hash and not os.path.exists(os.path.join(dl, "hub_a.bin")),
              "only the filtered file should be downloaded")

        r = run(["repo", "https://huggingface.co/o/r", "--download", "--dir", dl, "-f"], env=env, timeout=180)
        check(r.returncode == 0, "hf full download exit %d: %s %s" % (r.returncode, r.stdout[-400:], r.stderr))
        check(sha256_file(os.path.join(dl, "hub_a.bin")) == a_hash and sha256_file(os.path.join(dl, "hub_b.bin")) == b_hash,
              "hf files hash mismatch")
        m = re.search(r"primary: (\d+) chunks", r.stdout)
        m2 = re.search(r"mirror: (\d+) chunks", r.stdout)
        check(m is not None and m2 is not None and int(m.group(1)) > 0 and int(m2.group(1)) > 0,
              "hf mirror should participate: %s" % r.stdout[-400:])

        bad_dir = os.path.join(dl, "bad")
        r = run(["repo", "https://huggingface.co/o/bad", "--download", "--dir", bad_dir], env=env, timeout=120)
        check(r.returncode == 3, "sha mismatch must exit 3, got %d: %s %s" % (r.returncode, r.stdout[-300:], r.stderr))
        check("SHA-256" in (r.stdout + r.stderr), "missing sha mismatch message")
        check(not os.path.exists(os.path.join(bad_dir, "hub_b.bin")), "corrupted file should be removed after sha mismatch")

        ms_dir = os.path.join(dl, "ms")
        r = run(["repo", "https://modelscope.cn/models/o/r", "--download", "--dir", ms_dir, "--threads", "4"],
                env=env, timeout=180)
        check(r.returncode == 0, "modelscope download exit %d: %s %s" % (r.returncode, r.stdout[-400:], r.stderr))
        check(sha256_file(os.path.join(ms_dir, "sub", "ms_a.bin")) == ms_a_hash and
              sha256_file(os.path.join(ms_dir, "ms_b.bin")) == ms_b_hash, "modelscope files/hash mismatch")
        check("Fallback: using one connection" not in r.stdout and "chunks x" in r.stdout,
              "modelscope 200+Content-Range should support multi-connection: %s" % r.stdout[-400:])

        r = run(["repo", "https://modelscope.cn/models/o/r"], env=env, timeout=60)
        check(r.returncode == 0 and "sub/ms_a.bin" in r.stdout and ms_a_hash in r.stdout, r.stdout[-300:])


def test_schedule_start_and_repeat():
    """Scheduled tasks (start_at) wait in the queue; repeat (fractional minutes) re-runs after completion."""
    name = "sched.bin"
    _, src_hash = make_file(name, 256 << 10, 611)
    apidir = os.path.join(WORK, "api_sched")
    shutil.rmtree(apidir, ignore_errors=True)
    os.makedirs(apidir)
    proc, base = _start_api(apidir)
    try:
        with ServerCtx(SRV) as srv:
            start_at = int(time.time()) + 3
            qs = urllib.parse.urlencode({
                "url": srv.url(name), "output": "sched.bin", "threads": "1", "chunk": "64",
                "start_at": str(start_at), "repeat": "0.05",
            })
            t_submit = time.time()
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            time.sleep(0.8)
            with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                early = json.load(r)["task"]
            check(early["state"] == "paused" and early["done"] == 0,
                  "scheduled task must wait instead of starting now: %s" % early)

            first = None
            deadline = time.time() + 20
            while time.time() < deadline:
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    t = json.load(r)["task"]
                if t["state"] == "done":
                    first = (time.time(), t)
                    break
                time.sleep(0.2)
            check(first is not None, "scheduled task never ran")
            t_first, task1 = first
            check(t_first - t_submit >= 2.0, "task started too early (%.1fs)" % (t_first - t_submit))
            check(task1["sha256"] == src_hash and os.path.isfile(task1["output"]),
                  "first scheduled run hash mismatch: %s" % task1)
            check("下次计划" in task1.get("message", ""), "repeat should schedule the next run: %s" % task1.get("message"))

            # The re-run can finish between polls; the next-plan timestamp in the message changes,
            # so a done state with a different message proves the second run happened.
            second = None
            deadline = time.time() + 15
            while time.time() < deadline:
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    t = json.load(r)["task"]
                if t["state"] == "done" and t.get("message") != task1.get("message"):
                    second = t
                    break
                time.sleep(0.2)
            check(second is not None, "repeating task did not run a second time")
            check(second["sha256"] == src_hash, "second scheduled run hash mismatch")
            check("下次计划" in second.get("message", ""), "second run should schedule the next one: %s" % second.get("message"))

            # cancelling a scheduled (still paused) task must clear its schedule: it must not start later
            qs2 = urllib.parse.urlencode({
                "url": srv.url(name), "output": "sched_cancel.bin", "threads": "1", "chunk": "64",
                "start_at": str(int(time.time()) + 2),
            })
            with urllib.request.urlopen(base + "/api/download?" + qs2, timeout=5) as r:
                tid2 = json.load(r)["id"]
            urllib.request.urlopen(base + "/api/tasks/%d/cancel" % tid2, timeout=5).read()
            time.sleep(3.0)
            with urllib.request.urlopen(base + "/api/tasks/%d" % tid2, timeout=5) as r:
                cancelled = json.load(r)["task"]
            check(cancelled["state"] == "cancelled", "cancelled scheduled task was revived: %s" % cancelled)
    finally:
        _stop_api(proc)


def test_concurrency_fallback():
    """Servers rejecting parallel connections (503 / abrupt reset) make Lensing halve connections down to 1 and resume."""
    name = "busy.bin"
    _, src_hash = make_file(name, 512 << 10, 621)
    for label, close in (("503", False), ("reset", True)):
        out = os.path.join(OUT, "busy_%s.bin" % label)
        for p in (out,):
            if os.path.exists(p):
                os.remove(p)
        shutil.rmtree(out + ".lensing", ignore_errors=True)
        with ServerCtx(SRV) as srv:
            srv.sc.max_inflight_reject = 2
            srv.sc.reject_close = close
            srv.sc.throttle = 32 * 1024
            srv.sc.exact_inflight = True
            r = run([srv.url(name), "-o", out, "-t", "4", "-c", "64", "--retries", "1", "-q"], timeout=120)
        msg = "exit %d: %s %s" % (r.returncode, r.stdout[-500:], r.stderr[-200:])
        check(r.returncode == 0, "%s fallback %s" % (label, msg))
        check(sha256_file(out) == src_hash, "%s fallback hash mismatch" % label)
        check("retrying with 2 connections" in r.stdout and "concurrent connections" in r.stdout,
              "%s fallback note missing: %s" % (label, r.stdout[-500:]))

    # persistent 503 with a single connection must fail with a useful message (no fallback left)
    out = os.path.join(OUT, "busy_always.bin")
    if os.path.exists(out):
        os.remove(out)
    shutil.rmtree(out + ".lensing", ignore_errors=True)
    with ServerCtx(SRV) as srv:
        srv.sc.always_503 = True
        r = run([srv.url(name), "-o", out, "-t", "1", "-c", "128", "--retries", "1", "-q"], timeout=60)
    check(r.returncode == 5, "persistent 503 should exit 5, got %d: %s" % (r.returncode, (r.stdout + r.stderr)[-300:]))
    combined = r.stdout + r.stderr
    check("HTTP 503" in combined and "并发" in combined, "503 message should explain the cause: %s" % combined[-400:])


def test_threads_up_to_64():
    """-t accepts up to 64 connections (server sees >32 in flight); values above 64 clamp to 64."""
    help_r = run(["--help"])
    check(help_r.returncode == 0, "--help exit %d" % help_r.returncode)
    pos = help_r.stdout.find("--threads")
    check("1-64" in help_r.stdout[pos:pos + 160],
          "help does not advertise 1-64: %r" % help_r.stdout[pos:pos + 160])

    name = "t64.bin"
    _, src_hash = make_file(name, 8 << 20, 91)
    out = os.path.join(OUT, "t64_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV, throttle=48 * 1024) as srv:
        srv.sc.exact_inflight = True
        r = run([srv.url(name), "-o", out, "-t", "64", "-c", "128", "-q"], timeout=180)
        peak64 = srv.sc.max_inflight
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch with 64 connections")
    check(peak64 >= 40, "64 connections requested but server peak was only %d" % peak64)

    name = "t128.bin"
    _, src_hash = make_file(name, 12 << 20, 92)
    out = os.path.join(OUT, "t128_out.bin")
    if os.path.exists(out):
        os.remove(out)
    with ServerCtx(SRV, throttle=48 * 1024) as srv:
        srv.sc.exact_inflight = True
        r = run([srv.url(name), "-o", out, "-t", "128", "-c", "128", "-q"], timeout=180)
        peak = srv.sc.max_inflight
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "hash mismatch with clamped connections")
    check(40 <= peak <= 68, "threads=128 should clamp to 64 (server peak %d)" % peak)


def test_dynamic_split():
    name = "split.bin"
    _, src_hash = make_file(name, 12 << 20, 35)
    out = os.path.join(OUT, "split_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url(name), "-o", out, "-t", "8", "-c", "4096", "-q", "-f"])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch")
    check("Dynamic split" in r.stdout, "no range was split dynamically: %s" % r.stdout[-300:])


def test_wildcard_batch():
    hashes = {}
    for i in (1, 2, 3):
        fname = "wd_%03d.bin" % i
        _, h = make_file(fname, 1 << 20, 40 + i)
        hashes[fname] = h
    outdir = os.path.join(OUT, "wild")
    os.makedirs(outdir, exist_ok=True)
    for entry in os.listdir(outdir):
        os.remove(os.path.join(outdir, entry))
    with ServerCtx(SRV) as srv:
        url = srv.base + "wd_[001-003].bin"
        r = run([url, "-t", "2", "-q"], cwd=outdir)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check("Batch done: 3/3 ok" in r.stdout, r.stdout[-400:])
    for fname, h in hashes.items():
        path = os.path.join(outdir, fname)
        check(os.path.exists(path), "missing %s" % fname)
        check(sha256_file(path) == h, "hash mismatch %s" % fname)


def test_basic_auth():
    name = "auth.bin"
    _, src_hash = make_file(name, 2 << 20, 44)
    out = os.path.join(OUT, "auth_out.bin")
    with ServerCtx(SRV) as srv:
        srv.sc.auth = ("alice", "secret")
        r = run([srv.url(name), "-o", out, "-q", "-f"])
        check(r.returncode == 5, "401 without credentials should fail, got %d" % r.returncode)
        check("401" in (r.stdout + r.stderr), "missing 401 notice: %s" % r.stderr)

        r = run([srv.url(name), "-o", out, "-q", "-f", "--user", "alice:wrong"])
        check(r.returncode == 5, "wrong password should fail, got %d" % r.returncode)

        r = run([srv.url(name), "-o", out, "-q", "-f", "--user", "alice:secret"])
    check(r.returncode == 0, "auth download failed: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "file hash mismatch")


def test_cookie_private():
    name = "private.bin"
    _, src_hash = make_file(name, 1 << 20, 47)
    out = os.path.join(OUT, "private_out.bin")
    with ServerCtx(SRV) as srv:
        r = run([srv.url(name), "-o", out, "-q", "-f"])
        check(r.returncode != 0, "private file must fail without a cookie")
        check("404" in (r.stdout + r.stderr), "missing 404 notice: %s" % r.stderr)
        r = run([srv.url(name), "-o", out, "-q", "-f", "--cookie", "tg_session=ok"])
    check(r.returncode == 0, "cookie download failed: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "file hash mismatch")


def test_api_probe_cookie():
    name = "private.bin"
    _, src_hash = make_file(name, 1 << 20, 48)
    apidir = os.path.join(WORK, "api_cookie_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")
    try:
        ping = None
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                    ping = json.load(r)
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping is not None, "API server did not start")

        with ServerCtx(SRV) as srv:
            url = srv.url(name)
            qs = urllib.parse.urlencode({"url": url})
            with urllib.request.urlopen(base + "/api/probe?" + qs, timeout=10) as r:
                j = json.load(r)
            check(not j["ok"] and j["status"] == 404,
                  "anonymous probe should see 404: %s" % j)

            qs = urllib.parse.urlencode({"url": url, "cookie": "tg_session=ok"})
            with urllib.request.urlopen(base + "/api/probe?" + qs, timeout=10) as r:
                j = json.load(r)
            check(j["ok"] and j["size"] == (1 << 20), "cookie probe failed: %s" % j)
            check(j.get("range") is True, "probe should report range support: %s" % j)

            # The probe is read-only and must not queue a task.
            with urllib.request.urlopen(base + "/api/tasks", timeout=5) as r:
                check(json.load(r)["tasks"] == [], "probe must not create tasks")

            qs = urllib.parse.urlencode({"url": url, "cookie": "tg_session=ok",
                                         "threads": 2, "chunk": 512})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = None
            for _ in range(150):
                with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                    task = json.load(r)["task"]
                if task["state"] in ("done", "error", "cancelled"):
                    break
                time.sleep(0.1)
            check(task["state"] == "done", task)
            check(sha256_file(task["output"]) == src_hash, "cookie download hash mismatch")
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def _make_av_mp4(name="post_src.mp4", seconds=2):
    path = os.path.join(SRV, name)
    subprocess.run(
        ["ffmpeg", "-hide_banner", "-loglevel", "error", "-y",
         "-f", "lavfi", "-i", "testsrc=size=320x240:rate=15",
         "-f", "lavfi", "-i", "sine=frequency=440", "-t", str(seconds),
         "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path],
        check=True, capture_output=True)
    return path


def _ffprobe_types(path):
    r = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "stream=codec_type",
                        "-of", "json", path], capture_output=True, text=True)
    check(r.returncode == 0, "ffprobe failed: %s" % r.stderr)
    return [s.get("codec_type") for s in json.loads(r.stdout).get("streams", [])]


def test_post_extract_archive():
    if not _ffmpeg_available():
        print("    (ffmpeg unavailable, skipped)")
        return
    _make_av_mp4()
    out = os.path.join(OUT, "post_av.mp4")
    m4a = os.path.join(OUT, "post_av.m4a")
    zip_path = out + ".zip"
    for p in (out, m4a, zip_path):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("post_src.mp4"), "-o", out, "-q",
                 "--post", "extract-audio", "--post", "archive"], timeout=180)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(m4a), "extracted audio missing")
    check(_ffprobe_types(m4a) == ["audio"], "m4a should be audio-only")
    check(os.path.exists(zip_path), "zip archive missing")
    with zipfile.ZipFile(zip_path) as z:
        check(z.namelist() == ["post_av.mp4"], "unexpected zip content: %s" % z.namelist())
    check("post: audio" in r.stdout and "archived" in r.stdout,
          "missing post notes: %s" % r.stdout[-400:])


def test_post_remux():
    if not _ffmpeg_available():
        print("    (ffmpeg unavailable, skipped)")
        return
    _make_av_mp4()
    out = os.path.join(OUT, "post_rm.mp4")
    mkv = os.path.join(OUT, "post_rm.mkv")
    for p in (out, mkv):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("post_src.mp4"), "-o", out, "-q", "--post", "remux:mkv"],
                timeout=180)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(mkv), "remuxed mkv missing")
    types = _ffprobe_types(mkv)
    check("video" in types and "audio" in types, "mkv streams: %s" % types)
    check("remuxed" in r.stdout, "missing remux note")


def test_post_transcode():
    if not _ffmpeg_available():
        print("    (ffmpeg unavailable, skipped)")
        return
    _make_av_mp4()
    out = os.path.join(OUT, "post_tc.mp4")
    tc = os.path.join(OUT, "post_tc.transcoded.mp4")
    for p in (out, tc):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV) as srv:
        r = run([srv.url("post_src.mp4"), "-o", out, "-q", "--post", "transcode:mp4"],
                timeout=300)
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(os.path.exists(tc), "transcoded output missing")
    types = _ffprobe_types(tc)
    check("video" in types and "audio" in types, "transcoded streams: %s" % types)
    check("transcoded" in r.stdout, "missing transcode note")


def test_api_post_archive():
    name = "post_api.bin"
    _, src_hash = make_file(name, 256 << 10, 600)
    apidir = os.path.join(WORK, "api_post_out")
    os.makedirs(apidir, exist_ok=True)
    proc, base = _start_api(apidir)
    try:
        with ServerCtx(SRV) as srv:
            qs = urllib.parse.urlencode({"url": srv.url(name), "post": "archive",
                                         "threads": 2, "chunk": 512})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = _poll_task(base, tid)
        check(task["state"] == "done", task)
        check("archived" in task["message"], "missing archive note: %s" % task["message"])
        out = task["output"]
        check(sha256_file(out) == src_hash, "downloaded file hash mismatch")
        zip_path = out + ".zip"
        check(os.path.exists(zip_path), "API zip missing")
        with zipfile.ZipFile(zip_path) as z:
            check(z.namelist() == [name], "unexpected API zip content: %s" % z.namelist())
    finally:
        _stop_api(proc)


def test_ipv6_loopback():
    try:
        probe = socket.socket(socket.AF_INET6, socket.SOCK_STREAM)
        probe.close()
    except OSError:
        print("    (IPv6 unavailable, skipped)")
        return

    class QuietServer6(QuietServer):
        address_family = socket.AF_INET6

    name = "v6.bin"
    _, src_hash = make_file(name, 2 << 20, 45)
    out = os.path.join(OUT, "v6_out.bin")
    try:
        srv = ServerCtx(SRV, host="::1", server_cls=QuietServer6)
    except OSError:
        print("    (cannot bind ::1, skipped)")
        return
    with srv:
        r = run([srv.url(name), "-o", out, "-t", "2", "-c", "512", "-q", "-f"])
    check(r.returncode == 0, "IPv6 download failed: %s" % r.stderr)
    check(sha256_file(out) == src_hash, "file hash mismatch over IPv6")


def test_on_complete_run():
    name = "oc.bin"
    _, src_hash = make_file(name, 1 << 20, 46)
    out = os.path.join(OUT, "oc_out.bin")
    marker = os.path.join(OUT, "oc_marker.txt")
    if os.path.exists(marker):
        os.remove(marker)
    with ServerCtx(SRV) as srv:
        r = run([srv.url(name), "-o", out, "-q", "-f",
                 "--on-complete", "run:echo ok>" + marker])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch")
    check(os.path.exists(marker), "on-complete command did not run")
    with open(marker, encoding="utf-8", errors="replace") as f:
        check(f.read().strip() == "ok", "unexpected marker content")


def test_http_proxy():
    name = "proxy.bin"
    _, src_hash = make_file(name, 2 << 20, 36)
    out = os.path.join(OUT, "proxy_out.bin")
    with ServerCtx(SRV) as srv:
        upstream = ("127.0.0.1", srv.httpd.server_address[1])
        with ProxyServer(upstream=upstream) as proxy:
            # Fake host: without the proxy this name cannot even resolve, and
            # WinHTTP silently bypasses proxies for loopback addresses.
            url = "http://tg-proxy.invalid/" + quote(name)
            r = run([url, "-o", out, "-t", "2", "-c", "512", "-q", "-f",
                     "--proxy", "127.0.0.1:%d" % proxy.port])
    check(r.returncode == 0, "exit %d: %s" % (r.returncode, r.stderr))
    check(sha256_file(out) == src_hash, "file hash mismatch via proxy")
    check(proxy.hits > 0 and proxy.rejected == 0,
          "proxy not used (%d hits, %d rejected)" % (proxy.hits, proxy.rejected))


def test_ftp_download():
    """FTP via system curl: fresh download, REST resume, missing file."""
    from ftp_server import FtpServer

    size = 2 << 20
    data = random.Random(7).randbytes(size)
    src = os.path.join(SRV, "ftp_sample.bin")
    with open(src, "wb") as f:
        f.write(data)
    srv = FtpServer(SRV)
    try:
        url = "ftp://bob:secret@127.0.0.1:%d/ftp_sample.bin" % srv.port
        dst = os.path.join(OUT, "ftp_out.bin")
        for p in (dst, dst + ".tgstate"):
            if os.path.exists(p):
                os.remove(p)
        r = run([url, "-o", dst, "-t", "1"])
        check(r.returncode == 0, "ftp rc %d: %s%s" % (r.returncode, r.stdout, r.stderr))
        check("FTP:" in r.stdout, "no FTP banner: " + r.stdout)
        check(sha256_file(dst) == hashlib.sha256(data).hexdigest(), "ftp content mismatch")
        check(any(x.startswith("USER bob") for x in srv.requests), "no USER sent")
        check(any(x.startswith("RETR") for x in srv.requests), "no RETR sent")

        # Resume: keep the first half, expect REST at that offset.
        half = size // 2
        with open(dst, "wb") as f:
            f.write(data[:half])
        srv.requests.clear()
        r = run([url, "-o", dst, "-t", "1"])
        check(r.returncode == 0, "ftp resume rc %d: %s%s" % (r.returncode, r.stdout, r.stderr))
        check("Resume: from" in r.stdout, "no resume line: " + r.stdout)
        check(("REST %d" % half) in srv.requests, "no REST %d: %s" % (half, srv.requests))
        check(sha256_file(dst) == hashlib.sha256(data).hexdigest(), "resume content mismatch")

        # Complete file without --force is an error, like HTTP.
        r = run([url, "-o", dst, "-t", "1"])
        check(r.returncode == 2, "complete rc %d: %s%s" % (r.returncode, r.stdout, r.stderr))

        # Missing file surfaces the curl/FTP error.
        r = run(["ftp://127.0.0.1:%d/nope.bin" % srv.port, "-o",
                 os.path.join(OUT, "ftp_nope.bin"), "-t", "1"])
        check(r.returncode == 5, "missing rc %d" % r.returncode)
        check("ftp failed" in (r.stdout + r.stderr), "no ftp error text")

        # FTP through the SOCKS5 bridge (curl gets --proxy socks5://...).
        from socks_server import SocksServer
        socks = SocksServer()
        try:
            dst2 = os.path.join(OUT, "ftp_socks.bin")
            r = run([url, "-o", dst2, "-t", "1", "--proxy",
                     "socks5://127.0.0.1:%d" % socks.port])
            check(r.returncode == 0, "ftp socks rc %d: %s%s" %
                  (r.returncode, r.stdout, r.stderr))
            check(sha256_file(dst2) == hashlib.sha256(data).hexdigest(),
                  "ftp via socks content mismatch")
            check(any(p == srv.port for _, p, _ in socks.sessions),
                  "FTP control connection did not use SOCKS: %s" % socks.sessions)
        finally:
            socks.close()
    finally:
        srv.close()


def test_api_ftp_resume():
    """API cancel keeps the FTP partial; resume continues with REST."""
    from ftp_server import FtpServer

    size = 6 << 20
    data = random.Random(17).randbytes(size)
    src = os.path.join(SRV, "api_ftp.bin")
    with open(src, "wb") as f:
        f.write(data)
    apidir = os.path.join(WORK, "api_ftp_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q"],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")
    srv = FtpServer(SRV, throttle=512 * 1024)
    try:
        ping = False
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                    ping = json.load(r)["ok"]
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping, "API server did not start")

        qs = urllib.parse.urlencode(
            {"url": "ftp://u:p@127.0.0.1:%d/api_ftp.bin" % srv.port, "threads": 1})
        with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
            tid = json.load(r)["id"]

        task = None
        for _ in range(200):
            with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                task = json.load(r)["task"]
            if task["state"] == "running" and task["done"] >= 256 * 1024:
                break
            time.sleep(0.1)
        check(task["state"] == "running" and task["done"] >= 256 * 1024, task)

        urllib.request.urlopen(base + "/api/tasks/%d/cancel" % tid, timeout=5).read()
        for _ in range(100):
            with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                task = json.load(r)["task"]
            if task["state"] == "cancelled":
                break
            time.sleep(0.1)
        check(task["state"] == "cancelled", task)
        partial = task["output"]
        check(os.path.exists(partial) and os.path.getsize(partial) < size,
              "partial file missing after FTP cancel")

        srv.requests.clear()
        urllib.request.urlopen(base + "/api/tasks/%d/resume" % tid, timeout=5).read()
        for _ in range(300):
            with urllib.request.urlopen(base + "/api/tasks/%d" % tid, timeout=5) as r:
                task = json.load(r)["task"]
            if task["state"] in ("done", "error"):
                break
            time.sleep(0.1)
        check(task["state"] == "done", task)
        check(sha256_file(partial) == hashlib.sha256(data).hexdigest(),
              "FTP resume hash mismatch")
        rests = [int(x.split()[1]) for x in srv.requests
                 if x.startswith("REST ") and x.split()[1] != "0"]
        check(rests and rests[-1] > 0, "resume did not use REST: %s" % srv.requests)
    finally:
        srv.close()
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        proc.stdout.close()
        proc.stderr.close()


def lan_reachable_ip(port):
    """First non-loopback local address that accepts connections on port.

    WinHTTP bypasses the proxy for loopback targets, so SOCKS tests need a
    real interface address to exercise the proxy path.
    """
    cands = []
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("8.8.8.8", 80))
        cands.append(s.getsockname()[0])
        s.close()
    except OSError:
        pass
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            cands.append(info[4][0])
    except OSError:
        pass
    seen = set()
    for ip in cands:
        if not ip or ip.startswith("127.") or ip == "0.0.0.0" or ip in seen:
            continue
        seen.add(ip)
        try:
            c = socket.create_connection((ip, port), timeout=1)
            c.close()
            return ip
        except OSError:
            pass
    return "127.0.0.1"


def test_socks5_download():
    """SOCKS5 bridge: authenticated, anonymous and wrong-password paths."""
    from socks_server import SocksServer

    name = "socks.bin"
    _, src_hash = make_file(name, 4 << 20, 31)
    out1 = os.path.join(OUT, "socks1.bin")
    out2 = os.path.join(OUT, "socks2.bin")
    out3 = os.path.join(OUT, "socks3.bin")
    for p in (out1, out2, out3):
        if os.path.exists(p):
            os.remove(p)
    with ServerCtx(SRV, host="0.0.0.0") as srv:
        web_port = srv.httpd.server_address[1]
        web_ip = lan_reachable_ip(web_port)
        url = "http://%s:%d/%s" % (web_ip, web_port, quote(name))
        check(web_ip != "127.0.0.1", "no non-loopback interface for the SOCKS test")
        auth = SocksServer(require_auth=True, user="alice", password="s3cret")
        anon = SocksServer()
        try:
            r = run([url, "-o", out1, "-t", "4", "--proxy",
                     "socks5://alice:s3cret@127.0.0.1:%d" % auth.port])
            check(r.returncode == 0, "auth socks rc %d: %s%s" %
                  (r.returncode, r.stdout, r.stderr))
            check(sha256_file(out1) == src_hash, "auth socks hash mismatch")
            check(any(p == web_port for _, p, _ in auth.sessions),
                  "no SOCKS session to the test server: %s" % auth.sessions)
            check(any(u == "alice" for _, _, u in auth.sessions),
                  "proxy did not receive the username: %s" % auth.sessions)

            r = run([url, "-o", out2, "-t", "2", "--proxy",
                     "socks5h://127.0.0.1:%d" % anon.port])
            check(r.returncode == 0, "anon socks rc %d: %s%s" %
                  (r.returncode, r.stdout, r.stderr))
            check(sha256_file(out2) == src_hash, "anon socks hash mismatch")
            check(len(anon.sessions) > 0, "anonymous SOCKS server saw no sessions")

            r = run([url, "-o", out3, "-t", "1", "--proxy",
                     "socks5://alice:wrong@127.0.0.1:%d" % auth.port])
            check(r.returncode != 0, "wrong password should fail")
            check("ERROR" in (r.stdout + r.stderr), "no error reported for bad auth")
        finally:
            auth.close()
            anon.close()


def test_socks5_connect_tunnel():
    """serve --proxy socks5://... downloads a LAN-IP URL through the SOCKS5 proxy."""
    from socks_server import SocksServer

    name = "socks_connect.bin"
    size = 256 * 1024
    _, src_hash = make_file(name, size, 32)
    socks = SocksServer()
    apidir = os.path.join(WORK, "socks_api_out")
    os.makedirs(apidir, exist_ok=True)
    port = free_port()
    base = "http://127.0.0.1:%d" % port
    proc = subprocess.Popen(
        [EXE, "serve", "--port", str(port), "--dir", apidir, "-q", "--proxy",
         "socks5://127.0.0.1:%d" % socks.port],
        stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True,
        encoding="utf-8", errors="replace")
    try:
        ping = None
        for _ in range(80):
            try:
                with urllib.request.urlopen(base + "/api/ping", timeout=1) as r:
                    ping = json.load(r)
                break
            except Exception:
                if proc.poll() is not None:
                    break
                time.sleep(0.1)
        check(ping is not None, "API server did not start")
        with ServerCtx(SRV, host="0.0.0.0") as web:
            web_port = web.httpd.server_address[1]
            web_ip = lan_reachable_ip(web_port)
            check(web_ip != "127.0.0.1", "no non-loopback interface for the socks test")
            url = "http://%s:%d/%s" % (web_ip, web_port, name)
            qs = urllib.parse.urlencode({"url": url, "threads": 2, "chunk": 128})
            with urllib.request.urlopen(base + "/api/download?" + qs, timeout=5) as r:
                tid = json.load(r)["id"]
            task = _poll_task(base, tid, timeout=30)
            check(task["state"] == "done", task)
            check(sha256_file(task["output"]) == src_hash, "hash mismatch over socks5")
        check(any(p == web_port for _, p, _ in socks.sessions),
              "download did not go through the SOCKS5 server: %s" % socks.sessions)
    finally:
        socks.close()
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except Exception:
            proc.kill()
        if proc.stderr:
            proc.stderr.close()


def test_cross_process_names():
    """Four processes resolving the same output name must not clobber."""
    name = "race.bin"
    size = 4 << 20
    _, src_hash = make_file(name, size, 61)
    outdir = os.path.join(OUT, "race_names")
    shutil.rmtree(outdir, ignore_errors=True)
    os.makedirs(outdir)
    with ServerCtx(SRV, throttle=512 * 1024) as srv:
        url = srv.url(name)
        procs = [
            subprocess.Popen([EXE, url, "-t", "2", "-q", "--auto-rename"], cwd=outdir,
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                             text=True, encoding="utf-8", errors="replace")
            for _ in range(4)
        ]
        for p in procs:
            out, err = p.communicate(timeout=60)
            check(p.returncode == 0, "parallel download failed: %s%s" % (out, err))
    files = sorted(f for f in os.listdir(outdir) if f.lower().endswith(".bin"))
    check(len(files) == 4, "expected 4 distinct outputs, got %s" % files)
    for f in files:
        check(sha256_file(os.path.join(outdir, f)) == src_hash, "hash mismatch: " + f)



def test_resolver_share():
    name_a, hash_a = make_file("res_a.bin", 1 << 20, 61)
    name_b, hash_b = make_file("private.res.bin", 1 << 20, 62)
    script = os.path.join(BASE, "tests", "fake_resolver.py")
    resolver = '"%s" "%s"' % (sys.executable, script)
    share = "http://share.test/abc"
    sizes = {
        "FAKE_RESOLVE_SIZE_A": str(os.path.getsize(name_a)),
        "FAKE_RESOLVE_SIZE_B": str(os.path.getsize(name_b)),
    }
    with ServerCtx(SRV) as srv:
        env = dict(os.environ)
        env["FAKE_RESOLVE_BASE"] = srv.base
        env.update(sizes)
        r = run([share, "--resolve", "--resolver", resolver, "-q"], cwd=OUT, env=env)
        check(r.returncode != 0, "resolver must fail without a session cookie")
        check("cookie required" in (r.stdout + r.stderr).lower(),
              "missing resolver error: %s" % r.stderr)

        r = run(["resolve", share, "--resolver", resolver, "--cookie", "sess=ok",
                 "--password", "pw"], cwd=OUT, env=env)
        check(r.returncode == 0, "resolve-only failed: %s" % r.stderr)
        check("2 file(s)" in r.stdout, "resolved file count missing: %s" % r.stdout)
        check(not os.path.exists(os.path.join(OUT, "a.bin")), "resolve-only wrote files")

        for f in ("a.bin", "b.bin"):
            try:
                os.remove(os.path.join(OUT, f))
            except FileNotFoundError:
                pass
        r = run([share, "--resolve", "--resolver", resolver, "--cookie", "sess=ok",
                 "--password", "pw", "-q"], cwd=OUT, env=env)
        check(r.returncode == 0, "resolved download failed: %s" % (r.stderr + r.stdout))
        check(sha256_file(os.path.join(OUT, "a.bin")) == hash_a, "first file hash mismatch")
        check(sha256_file(os.path.join(OUT, "b.bin")) == hash_b, "second file hash mismatch")

        r = run([share, "--resolve", "--resolver", resolver, "--cookie", "sess=ok",
                 "--password", "pw", "-o", "one.bin"], cwd=OUT, env=env)
        check(r.returncode != 0, "-o must be rejected for multi-file results")

        r = run(["http://share.test/unhandled", "--resolve", "--resolver", resolver,
                 "--cookie", "sess=ok", "--password", "pw"], cwd=OUT, env=env)
        check(r.returncode == 2, "UNHANDLED must exit 2, got %d" % r.returncode)


TESTS = [
    ("basic segmented (8 MiB, 4 conns)", test_basic_segmented),
    ("single connection (4 MiB)", test_single_connection),
    ("interrupt + resume + torn state line", test_resume_after_kill),
    ("no Range support -> fallback", test_no_range_fallback),
    ("chunked / unknown size -> fallback", test_chunked_unknown_size),
    ("zero-byte file", test_zero_byte),
    ("404 handling", test_404),
    ("existing output / --force", test_existing_output),
    ("--expect-sha256 guard", test_sha_guard),
    ("flaky server -> per-chunk retries", test_flaky_retry),
    ("filename from URL (unicode)", test_url_filename),
    ("Content-Disposition UTF-8 name", test_content_disposition_utf8),
    ("Content-Disposition RFC 5987", test_content_disposition_rfc5987),
    ("adaptive chunk (auto probe)", test_adaptive_chunk),
    ("HLS master playlist", test_hls_master_plain),
    ("HLS AES-128 playlist", test_hls_aes128),
    ("HLS concurrent segments (4 conns)", test_hls_concurrent),
    ("HLS interrupt + resume", test_hls_resume),
    ("DASH SegmentTemplate duration", test_dash_duration),
    ("DASH SegmentTimeline", test_dash_timeline),
    ("DASH SegmentList + BaseURL", test_dash_segmentlist),
    ("Site grab: depth/rules/mirror", test_grab_site),
    ("Site grab: depth 0 + size filter", test_grab_filters),
    ("API: merge video+audio (ffmpeg)", test_api_merge_audio),
    ("API: reject 2-byte fake video", test_api_pair_rejects_tiny_video),
    ("API: pair fallback without ffmpeg", test_api_merge_without_ffmpeg),
    ("CLI update check (fake release)", test_update_check),
    ("diag: SQLite migration + bundle", test_diag_cli),
    ("flaky disconnect keeps chunk progress", test_flaky_disconnect_keeps_progress),
    ("resume validator + no-validator sampling", test_resume_validator),
    ("--force truly discards partial (HTTP+HLS)", test_force_true_restart),
    ("mid-download same-size file swap rejected", test_mid_download_swap_rejected),
    ("retry budget exact (--retries 0/2)", test_retry_budget_exact),
    ("zip archive fallback packs only input", test_zip_fallback_only_input),
    ("extension chunk auto default + migration", test_ext_chunk_auto_and_migration),
    ("302 cookie scope + FinalUrl direct parts", test_redirect_cookie_scope_and_final_url),
    ("no-Range single-stream retries (--retries)", test_no_range_retries_cli),
    ("DASH SegmentTimeline r=-1 expansion", test_dash_r_minus_one_cli),
    ("DASH duration $Time$ + presentationTimeOffset", test_dash_time_duration_pto_cli),
    ("DASH SegmentList init/single-byte ranges", test_dash_segmentlist_ranges_cli),
    ("DASH SegmentBase sidx on-demand", test_dash_segment_base_cli),
    ("DASH active slow stream vs idle timeout", test_dash_slow_stream_idle_timeout_cli),
    ("DASH/HLS status & --retries policy CLI", test_dash_hls_status_retries_cli),
    ("HTTP/2 pool CLI flags + HTTP/1.1 fallback", test_http2_pool_cli_flags),
    ("HTTP/2 window CLI flag + help", test_http2_window_cli_flag),
    ("--expect-sha256 before post + delete bad", test_expect_sha256_before_post_and_delete),
    ("--expect-sha256 multi-file rejected", test_expect_sha256_multi_file_rejected),
    ("Resolver proxy worker persist + proxy env", test_resolver_proxy_worker_persist_cli),
    ("FTP special password via stdin config", test_ftp_special_password_stdin),
    ("PDF sniff extension + CRX packaging (Node vm)", test_pdf_sniff_extension_and_crx),
    ("PDF API download (direct/extensionless/non-Range)", test_pdf_download_via_api_like_extension),
    ("mirror same-size content mismatch rejected", test_mirror_content_mismatch),
    ("HTTP 404 fails fast + 429 honours Retry-After", test_http_status_policy),
    ("stalled connection hits idle read timeout", test_read_stall_timeout),
    ("serve: 20 concurrent API adds keep all tasks/IDs", test_serve_concurrent_add),
    ("mirror never receives cookies or URL credentials", test_mirror_anonymous),
    ("ETag change rejects resume", test_etag_change_rejected),
    ("speed limit (512 KiB/s)", test_rate_limit),
    ("API token required", test_api_token),
    ("API: host/origin/path hardening", test_api_security),
    ("multi-source mirror download", test_mirror_sources),
    ("cross-process output names", test_cross_process_names),
    ("FTP download + resume + errors", test_ftp_download),
    ("API: FTP cancel keeps partial + resume", test_api_ftp_resume),
    ("SOCKS5 download (auth/anon/bad pass)", test_socks5_download),
    ("API download over SOCKS5 proxy (LAN IP)", test_socks5_connect_tunnel),
    ("post: extract-audio + archive", test_post_extract_archive),
    ("post: remux mkv", test_post_remux),
    ("post: transcode mp4", test_post_transcode),
    ("API: post=archive", test_api_post_archive),
    ("i18n tables complete", test_i18n_tables),
    ("adaptive connection count", test_adaptive_threads),
    ("HLS auto-finalize to MP4 (--finalize-mp4)", test_auto_finalize_mp4),
    ("repo: HF/hf-mirror + ModelScope list/download/sha", test_repo_hub_downloads),
    ("schedule: start_at + repeat via serve API", test_schedule_start_and_repeat),
    ("connection fallback on 503 / reset", test_concurrency_fallback),
    ("extractor: native yt-dlp run + failure hints", test_extractor_ytdlp_native),
    ("extractor: status/install/update (one-click)", test_extractor_install_and_status),
    ("threads up to 64 (clamp above 64)", test_threads_up_to_64),
    ("dynamic split (12 MiB, 4 MiB chunks, 8 conns)", test_dynamic_split),
    ("HTTP proxy forwarding", test_http_proxy),
    ("wildcard batch [001-003]", test_wildcard_batch),
    ("Basic auth (401 -> --user)", test_basic_auth),
    ("private file needs --cookie (404 otherwise)", test_cookie_private),
    ("resolver: share link -> multi-file", test_resolver_share),
    ("API: probe + cookie download", test_api_probe_cookie),
    ("IPv6 loopback download", test_ipv6_loopback),
    ("on-complete run:<cmd>", test_on_complete_run),
    ("benchmark 1 vs 8 connections", test_benchmark),
    ("browser API: download + cancel", test_api_server),
]


def main():
    if not os.path.isfile(EXE):
        print("lensing.exe not found: build the C# CLI first (dotnet publish app/Lensing.Cli ...)")
        return 2
    shutil.rmtree(WORK, ignore_errors=True)
    for d in (SRV, OUT):
        os.makedirs(d, exist_ok=True)

    failures = 0
    t_all = time.time()
    for name, fn in TESTS:
        t0 = time.time()
        try:
            fn()
            print("[PASS] %-42s %6.2fs" % (name, time.time() - t0))
        except Exception:
            failures += 1
            print("[FAIL] %-42s %6.2fs" % (name, time.time() - t0))
            traceback.print_exc()

    total = time.time() - t_all
    print("-" * 60)
    if BENCH:
        print("Benchmark: %d MiB, %.1f MiB/s per connection, 1 vs 8 conns"
              % (BENCH["size_mb"], BENCH["per_conn_mbps"]))
        print("  1 conn : %6.2f s  (%.2f MiB/s)"
              % (BENCH["t1"], BENCH["size_mb"] / BENCH["t1"]))
        print("  8 conns: %6.2f s  (%.2f MiB/s)"
              % (BENCH["t8"], BENCH["size_mb"] / BENCH["t8"]))
        print("  speedup: %.1fx" % BENCH["speedup"])
    print("%d/%d passed in %.1fs" % (len(TESTS) - failures, len(TESTS), total))
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

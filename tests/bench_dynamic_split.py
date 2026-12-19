"""Dynamic split on/off comparison for Lensing.

Scenario: 9 MiB file, 8 connections, 1 MiB chunks, 256 KiB/s per connection
(9 chunks for 8 workers). Without dynamic split the 9th chunk is a full extra
round; with dynamic split the last chunk is halved and picked up by a free
worker, so the tail shrinks from one chunk time to half a chunk time.

Usage:
  py tests/bench_dynamic_split.py            # 3 runs each way
  py tests/bench_dynamic_split.py --runs 5
"""
import argparse
import hashlib
import os
import random
import shutil
import subprocess
import sys
import threading
import time
from http.server import ThreadingHTTPServer

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from range_server import Handler, Scenario  # noqa: E402

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(BASE, "lensing.exe")
WORK = os.path.join(BASE, "tests", "_work_split")
SIZE = 9 << 20
CHUNK_KIB = 1024
THREADS = 8
THROTTLE = 256 * 1024


class QuietServer(ThreadingHTTPServer):
    daemon_threads = True

    def handle_error(self, request, client_address):
        exc = sys.exc_info()[1]
        if isinstance(exc, (ConnectionError, OSError)):
            return
        super().handle_error(request, client_address)


def measure(name, src_hash, out, no_split):
    sc = Scenario()
    sc.root = WORK
    sc.throttle = THROTTLE
    srv = QuietServer(("127.0.0.1", 0), Handler)
    srv.scenario = sc
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:%d/%s" % (srv.server_address[1], name)
    env = os.environ.copy()
    if no_split:
        env["LENSING_NO_DYNAMIC_SPLIT"] = "1"
    try:
        t0 = time.time()
        r = subprocess.run([EXE, url, "-o", out, "-t", str(THREADS), "-c", str(CHUNK_KIB), "-q", "-f"],
                           capture_output=True, text=True, encoding="utf-8", errors="replace",
                           timeout=180, env=env)
        elapsed = time.time() - t0
    finally:
        srv.shutdown()
        srv.server_close()
    ok = r.returncode == 0 and os.path.isfile(out)
    if ok:
        h = hashlib.sha256()
        with open(out, "rb") as f:
            for block in iter(lambda: f.read(1 << 20), b""):
                h.update(block)
        ok = h.hexdigest() == src_hash
    if not ok:
        raise SystemExit("download failed (no_split=%s): %s%s" % (no_split, r.stdout[-300:], r.stderr[-300:]))
    return elapsed, ("Dynamic split" in r.stdout)


def bar(seconds, scale):
    return "#" * max(1, int(round(seconds / scale * 30)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--runs", type=int, default=3)
    args = ap.parse_args()
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(WORK, exist_ok=True)
    name = "split_bench.bin"
    data = random.Random(90).randbytes(SIZE)
    with open(os.path.join(WORK, name), "wb") as f:
        f.write(data)
    src_hash = hashlib.sha256(data).hexdigest()
    out = os.path.join(WORK, "out.bin")
    print("Lensing dynamic split benchmark: %d MiB, %d conns, %d KiB chunks, %d KiB/s per connection"
          % (SIZE >> 20, THREADS, CHUNK_KIB, THROTTLE >> 10))
    print("runs=%d\n" % args.runs)
    with_split, without_split = [], []
    for i in range(args.runs):
        el, sp = measure(name, src_hash, out, False)
        with_split.append(el)
        print("with split    #%d  %6.2fs  (Dynamic split notice: %s)" % (i + 1, el, sp))
    for i in range(args.runs):
        el, sp = measure(name, src_hash, out, True)
        without_split.append(el)
        print("without split #%d  %6.2fs  (Dynamic split notice: %s)" % (i + 1, el, sp))
    a = sum(with_split) / len(with_split)
    b = sum(without_split) / len(without_split)
    scale = max(a, b)
    print("\n| mode | mean time | bar |")
    print("| :--- | ---: | :--- |")
    print("| without dynamic split | %.2f s | `%s` |" % (b, bar(b, scale)))
    print("| with dynamic split | %.2f s | `%s` |" % (a, bar(a, scale)))
    print("\nspeedup: %.2fx (%.1f%% faster)" % (b / a if a > 0 else 0, (b - a) / b * 100 if b > 0 else 0))
    shutil.rmtree(WORK, ignore_errors=True)


if __name__ == "__main__":
    main()

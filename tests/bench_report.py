"""Benchmark matrix for Lensing -> Markdown report.

Runs a local range server with a 2 MiB/s per-connection cap and measures the
end-to-end download time for several scheduling configurations:

  * connections  1 / 2 / 4 / 8 / 16   (chunk 1 MiB, no limit)
  * chunk size   256 / 1024 / 4096 KiB (8 connections, no limit)
  * speed limit  2048 / 8192 KiB/s     (8 connections, chunk 1 MiB)

Usage:
  py tests/bench_report.py                 # print the table
  py tests/bench_report.py --out docs/bench-report.md

Only used by developers; not part of the test suite (run_tests.py keeps the
single 1-vs-8 regression check).
"""
import hashlib
import os
import random
import subprocess
import sys
import threading
import time
from http.server import ThreadingHTTPServer

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from range_server import Handler, Scenario  # noqa: E402

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(BASE, "lensing.exe")
WORK = os.path.join(BASE, "tests", "_work_bench")
SIZE = 16 << 20  # 16 MiB
PER_CONN = 2 * 1024 * 1024  # bytes/sec, enforced by the test server
MIB = 1024.0 * 1024.0


class QuietServer(ThreadingHTTPServer):
    daemon_threads = True

    def handle_error(self, request, client_address):
        exc = sys.exc_info()[1]
        if isinstance(exc, (ConnectionError, OSError)):
            return
        super().handle_error(request, client_address)


def main():
    out_path = None
    if "--out" in sys.argv:
        out_path = sys.argv[sys.argv.index("--out") + 1]

    if not os.path.isfile(EXE):
        print("lensing.exe not found: build app/Lensing.Cli first")
        return 2

    os.makedirs(WORK, exist_ok=True)
    src = os.path.join(WORK, "bench.bin")
    data = random.Random(7).randbytes(SIZE)
    with open(src, "wb") as f:
        f.write(data)
    src_hash = hashlib.sha256(data).hexdigest()

    sc = Scenario()
    sc.root = WORK
    sc.throttle = PER_CONN
    httpd = QuietServer(("127.0.0.1", 0), Handler)
    httpd.scenario = sc
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    url = "http://127.0.0.1:%d/bench.bin" % httpd.server_address[1]

    rows = []

    def run_case(threads, chunk_kib, limit_kib):
        out = os.path.join(WORK, "out.bin")
        cmd = [EXE, url, "-o", out, "-q", "-f",
               "-t", str(threads), "-c", str(chunk_kib)]
        if limit_kib:
            cmd += ["--limit", str(limit_kib)]
        t0 = time.perf_counter()
        r = subprocess.run(cmd, capture_output=True, text=True,
                           encoding="utf-8", errors="replace", timeout=300)
        dt = time.perf_counter() - t0
        if r.returncode != 0:
            raise SystemExit("case failed (%d): %s" % (r.returncode, r.stderr))
        with open(out, "rb") as f:
            got = hashlib.sha256(f.read()).hexdigest()
        if got != src_hash:
            raise SystemExit("hash mismatch for %s" % cmd)
        speed = SIZE / dt / MIB
        rows.append((threads, chunk_kib, limit_kib, dt, speed))
        print("  %2d conns  chunk %4d KiB  limit %5s  %6.2f s  %5.2f MiB/s"
              % (threads, chunk_kib, limit_kib or "off", dt, speed), flush=True)

    print("Lensing benchmark: %d MiB file, %.0f MiB/s per connection"
          % (SIZE >> 20, PER_CONN / MIB), flush=True)

    baseline = None
    for t in (1, 2, 4, 8, 16):
        run_case(t, 1024, 0)
        if t == 1:
            baseline = rows[-1][3]
    for chunk in (256, 4096):  # 1024 already covered by the connection sweep
        run_case(8, chunk, 0)
    for limit in (2048, 8192):
        run_case(8, 1024, limit)

    httpd.shutdown()
    httpd.server_close()

    lines = []
    lines.append("# Lensing 基准报告")
    lines.append("")
    lines.append("- 文件：16 MiB 随机数据；测试服务器单连接限速 2 MiB/s")
    lines.append("- 环境：%s" % sys.platform)
    lines.append("- 加速比 = 单连接耗时 / 本行耗时")
    lines.append("")
    lines.append("| 连接数 | 分片 KiB | 限速 KiB/s | 耗时 s | 速度 MiB/s | 加速比 |")
    lines.append("| ---: | ---: | ---: | ---: | ---: | ---: |")
    for threads, chunk, limit, dt, speed in rows:
        lines.append("| %d | %d | %s | %.2f | %.2f | %.2fx |"
                     % (threads, chunk, limit or "不限", dt, speed, baseline / dt))
    lines.append("")
    table = "\n".join(lines)
    print("")
    print(table)
    if out_path:
        with open(out_path, "w", encoding="utf-8") as f:
            f.write(table + "\n")
        print("\nwritten:", out_path)
    return 0


if __name__ == "__main__":
    sys.exit(main())

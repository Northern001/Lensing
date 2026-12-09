# 典型运行输出

## 1. 分段下载（支持 Range）

```text
D:\...\TurboGet> turboget.exe http://127.0.0.1:18080/demo.bin -o demo.bin -t 8 -c 512
[TurboGet] 0.3-demo - segmented downloader
[TurboGet] URL: http://127.0.0.1:18080/demo.bin
[TurboGet] Server: HTTP 206, ranges supported, size 64.00 MB
[TurboGet] Plan: 128 chunks x 512.00 KB, 8 connections
[########>---------------]  39.8%  25.50 MB/64.00 MB  5.94 MB/s  ETA 00:06
...
[########################] 100.0%  64.00 MB/64.00 MB  2.33 MB/s  ETA 00:00
[TurboGet] Saved: tests\_real\demo_out.bin
[TurboGet] Size: 67108864 bytes (64.00 MB)
[TurboGet] Time: 15.84 s, average 4.04 MB/s
SHA-256: 8cd76ae82d3b08de5725fa16e69db374fbf985bfacf7b3dfa25e1f5735e200ca
```

## 2. 中断后续传

```text
# 第一次运行中按 Ctrl+C
[TurboGet] ERROR: interrupted; re-run the same command to resume

# 重新执行完全相同的命令
[TurboGet] Server: HTTP 206, ranges supported, size 64.00 MB
[TurboGet] Plan: 128 chunks x 512.00 KB, 8 connections
[TurboGet] Resume: 41/128 chunks already complete (20.50 MB)
...
SHA-256: ...
```

## 3. 文件名解析（0.3）

```text
# 服务器返回 Content-Disposition: attachment; filename="报告 2026.bin"
[TurboGet] Server: HTTP 206, ranges supported, size 2.00 MB
[TurboGet] File: D:\Downloads\报告 2026.bin
...
[TurboGet] Saved: D:\Downloads\报告 2026.bin
```

## 4. 服务器不支持 Range（回退）

```text
[TurboGet] Server: HTTP 200, ranges not supported, size 8.00 MB
[TurboGet] Fallback: byte ranges unavailable; using one connection (no resume).
...
[TurboGet] Time: 3.21 s, average 2.49 MB/s
```

## 5. 浏览器接管：serve + 扩展

```text
D:\...\TurboGet> turboget.exe serve --port 8765 --dir tests\_real\api_out
[TurboGet] 0.3-demo - local API server (browser integration)
[TurboGet] Listening on http://127.0.0.1:8765 (loopback only)
[TurboGet] Download dir: tests\_real\api_out
[TurboGet] Ctrl+C to stop.
[TurboGet] Server: HTTP 206, ranges supported, size 2.00 MB
[TurboGet] File: tests\_real\api_out\small.bin
[TurboGet] Plan: 4 chunks x 512.00 KB, 4 connections
[api] task 1 done: http://127.0.0.1:18080/small.bin
```

扩展或脚本通过 HTTP 触发：

```text
GET /api/download?url=http%3A%2F%2F127.0.0.1%3A18080%2Fsmall.bin&threads=4&chunk=512
{"ok":true,"id":1}

GET /api/tasks/1
{"ok":true,"task":{"id":1,"state":"done","done":2097152,"total":2097152,
 "sha256":"…","output":"tests\\_real\\api_out\\small.bin"}}
```

## 6. 自动化测试

```text
D:\...\TurboGet> py tests/run_tests.py
[PASS] basic segmented (8 MiB, 4 conns)             0.58s
[PASS] single connection (4 MiB)                    0.56s
[PASS] interrupt + resume + torn state line         2.28s
[PASS] no Range support -> fallback                 0.54s
[PASS] chunked / unknown size -> fallback           0.53s
[PASS] zero-byte file                               0.53s
[PASS] 404 handling                                 0.53s
[PASS] existing output / --force                    0.70s
[PASS] --expect-sha256 guard                        0.55s
[PASS] flaky server -> per-chunk retries            0.94s
[PASS] filename from URL (unicode)                  0.55s
[PASS] Content-Disposition UTF-8 name               0.69s
[PASS] Content-Disposition RFC 5987                 0.56s
    bench: 1 conn 7.95s, 8 conns 1.07s, speedup 7.4x
[PASS] benchmark 1 vs 8 connections                 9.96s
[PASS] browser API: download + cancel               3.23s
------------------------------------------------------------
Benchmark: 16 MiB, 2.0 MiB/s per connection, 1 vs 8 conns
  1 conn :   7.95 s  (2.01 MiB/s)
  8 conns:   1.07 s  (14.98 MiB/s)
  speedup: 7.4x
15/15 passed in 22.7s
```

# 典型运行输出

## 1. 分段下载（支持 Range）

```text
D:\...\TurboGet> turboget.exe http://127.0.0.1:18080/demo.bin -o demo.bin -t 8 -c 512
[TurboGet] 0.2-demo - segmented downloader
[TurboGet] URL: http://127.0.0.1:18080/demo.bin
[TurboGet] Server: HTTP 206, ranges supported, size 64.00 MB
[TurboGet] Plan: 128 chunks x 512.00 KB, 8 connections
[########>---------------]  40.6%  26.00 MB/64.00 MB  8.88 MB/s  ETA 00:04
...
[########################] 100.0%  64.00 MB/64.00 MB  8.22 MB/s  ETA 00:00
[TurboGet] Saved: tests\_real\demo_out.bin
[TurboGet] Size: 67108864 bytes (64.00 MB)
[TurboGet] Time: 15.34 s, average 4.17 MB/s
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

## 3. 服务器不支持 Range（回退）

```text
[TurboGet] Server: HTTP 200, ranges not supported, size 8.00 MB
[TurboGet] Fallback: byte ranges unavailable; using one connection (no resume).
...
[TurboGet] Time: 3.21 s, average 2.49 MB/s
```

## 4. 浏览器接管：serve + 扩展

```text
D:\...\TurboGet> turboget.exe serve --port 8765 --dir tests\_real\api_out
[TurboGet] 0.2-demo - local API server (browser integration)
[TurboGet] Listening on http://127.0.0.1:8765 (loopback only)
[TurboGet] Download dir: tests\_real\api_out
[TurboGet] Ctrl+C to stop.
[TurboGet] Server: HTTP 206, ranges supported, size 2.00 MB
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

## 5. 自动化测试

```text
D:\...\TurboGet> py tests/run_tests.py
[PASS] basic segmented (8 MiB, 4 conns)             0.58s
[PASS] single connection (4 MiB)                    0.56s
[PASS] interrupt + resume + torn state line         2.28s
[PASS] no Range support -> fallback                 0.54s
[PASS] chunked / unknown size -> fallback           0.55s
[PASS] zero-byte file                               0.53s
[PASS] 404 handling                                 0.53s
[PASS] existing output / --force                    0.70s
[PASS] --expect-sha256 guard                        0.54s
[PASS] flaky server -> per-chunk retries            0.96s
[PASS] filename from URL (unicode)                  0.54s
    bench: 1 conn 7.96s, 8 conns 1.17s, speedup 6.8x
[PASS] benchmark 1 vs 8 connections                10.00s
[PASS] browser API: download + cancel               2.69s
------------------------------------------------------------
Benchmark: 16 MiB, 2.0 MiB/s per connection, 1 vs 8 conns
  1 conn :   7.96 s  (2.01 MiB/s)
  8 conns:   1.17 s  (13.69 MiB/s)
  speedup: 6.8x
13/13 passed in 21.0s
```

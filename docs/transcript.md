# 典型运行输出

## 1. 分段下载（支持 Range）

```text
D:\...\TurboGet> turboget.exe http://127.0.0.1:18080/demo.bin -o demo.bin -t 8 -c 512
[TurboGet] 0.1-demo - segmented downloader
[TurboGet] URL: http://127.0.0.1:18080/demo.bin
[TurboGet] Server: HTTP 206, ranges supported, size 64.00 MB
[TurboGet] Plan: 128 chunks x 512.00 KB, 8 connections
[########>---------------]  40.6%  26.00 MB/64.00 MB  5.00 MB/s  ETA 00:07
...
[########################] 100.0%  64.00 MB/64.00 MB  7.87 MB/s  ETA 00:00
[TurboGet] Saved: tests\_real\demo_out.bin
[TurboGet] Size: 67108864 bytes (64.00 MB)
[TurboGet] Time: 15.41 s, average 4.15 MB/s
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

## 4. 自动化测试

```text
D:\...\TurboGet> py tests/run_tests.py
[PASS] basic segmented (8 MiB, 4 conns)             0.59s
[PASS] single connection (4 MiB)                    0.56s
[PASS] interrupt + resume + torn state line         2.29s
[PASS] no Range support -> fallback                 0.54s
[PASS] chunked / unknown size -> fallback           0.54s
[PASS] zero-byte file                               0.53s
[PASS] 404 handling                                 0.53s
[PASS] existing output / --force                    0.70s
[PASS] --expect-sha256 guard                        0.54s
[PASS] flaky server -> per-chunk retries            0.96s
[PASS] filename from URL (unicode)                  0.56s
    bench: 1 conn 7.94s, 8 conns 1.07s, speedup 7.4x
[PASS] benchmark 1 vs 8 connections                 9.99s
------------------------------------------------------------
Benchmark: 16 MiB, 2.0 MiB/s per connection, 1 vs 8 conns
  1 conn :   7.94 s  (2.02 MiB/s)
  8 conns:   1.07 s  (14.96 MiB/s)
  speedup: 7.4x
12/12 passed in 18.3s
```

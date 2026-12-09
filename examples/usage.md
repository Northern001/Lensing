# 用法示例

## 1. 最简：URL 即用

```bash
turboget.exe https://example.com/files/report.pdf
# 输出文件名自动取 URL 最后一段（百分号编码会解码，中文/空格可用）
```

## 2. 指定输出、连接数与分片

```bash
turboget.exe https://example.com/big.iso -o D:\Downloads\big.iso -t 16 -c 2048
# 16 个连接，每片 2 MiB
```

## 3. 下载后强制校验哈希

```bash
turboget.exe https://example.com/big.iso -o big.iso --expect-sha256 3a7bd3e2360a3d29eea436fcfb7e44c735d117c42d1c1835420b6b9942dd4f1b
# 不符时退出码 3
```

## 4. 中断后续传

```bash
# Ctrl+C 或直接关窗口后，重新执行同一条命令
turboget.exe https://example.com/big.iso -o big.iso -t 8
# 输出会显示 Resume: 已完成片数/总片数
```

## 5. 与本地测试服务器配合（无需外网）

```bash
# 终端 A：起一个带 Range 的本地服务器（Python 3.11+ 的 http.server 不支持 Range，
# 所以用项目自带的测试服务器）
py -c "import sys; sys.path.insert(0,'tests'); from range_server import *; from http.server import ThreadingHTTPServer; import functools
sc=Scenario(); sc.root='.'; httpd=ThreadingHTTPServer(('127.0.0.1',8000),Handler); httpd.scenario=sc; httpd.serve_forever()"

# 终端 B：
turboget.exe http://127.0.0.1:8000/README.md -o readme.md -t 4
```

## 6. 强制覆盖已有文件

```bash
turboget.exe https://example.com/big.iso -o big.iso -f
```

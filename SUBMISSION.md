# TurboGet 多连接分段下载器

CS101 课程大作业 · 2026 年秋季学期

| 项目 | 内容 |
| :--- | :--- |
| 姓名 | Northern001 |
| 院系 | （已移除） |
| 学号 | REDACTED |
| 项目名称 | TurboGet — 多连接分段下载器（IDM 式切片加速） |
| GitHub 仓库 | https://github.com/Northern001/TurboGet |
| 提交版本 | v0.3-demo（演示版，main 分支，commit 见仓库 tag） |
| 日期 | 2026-12-09 |

## 一、项目背景与目标

浏览器和普通下载工具通常只用 1 个连接下载。很多站点会按连接限速（例如每连接 2 MiB/s），大文件单连接下载很慢；一旦中断还需要从头再来。IDM 等下载器的核心思路是把文件按字节区间切片，用多个连接并行下载，并把已完成的分片记录下来以便续传。

本项目面向「经常下载大文件、但受服务器单连接限速困扰」的用户，用 C++17 实现了一个命令行下载器 TurboGet：给出 URL 即可自动探测服务器能力，切分文件、多连接并行下载、合并写入、校验完整性；中断后重跑同一条命令即可从断点继续。项目不依赖第三方库，网络层使用 Windows 自带的 WinHTTP（支持 HTTPS 与重定向）。0.2 版本新增浏览器接管：本地控制 API + Edge/Chrome 扩展，可右键发送链接或自动接管浏览器下载。

## 二、功能一览

| 功能 | 说明 |
| :--- | :--- |
| 多连接分段下载 | 默认 8 连接（1–32 可调），共享任务队列动态领片 |
| 可配置分片 | 默认 1 MiB（16 KiB–64 MiB 可调） |
| 断点续传 | append-only 状态日志；强杀后重跑同命令继续 |
| 失败重试 | 分片级重试 + 指数退避（0.3 s 起，上限 4.8 s） |
| SHA-256 校验 | 自实现哈希；可用 --expect-sha256 强制比对 |
| 自动回退 | 服务器不支持 Range 或长度未知（chunked）时改单连接 |
| HTTPS / 重定向 | WinHTTP + SChannel，跟随 301/302 |
| 中文文件名 | URL 百分号解码 + Windows 非法字符清洗 |
| 文件名解析（0.3） | Content-Disposition（RFC 5987/UTF-8 乱码回转）> 最终 URL > Content-Type |
| 实时进度 | 进度条、瞬时/平滑速率、ETA；重定向输出时改为周期行 |
| 浏览器接管（0.2） | 本地 serve API + Edge/Chrome 扩展：右键/弹窗提交、下载接管 |
| 自定义请求头（0.2） | --header / API header=，可带 Referer、User-Agent 等 |
| 任务管理 API（0.2） | /api/tasks 查询进度、取消任务、返回 SHA-256 与输出路径 |

## 三、核心设计与课程知识

### 3.1 总体结构

```text
URL --> HttpClient（WinHTTP）
        探针: Range bytes=0-0 -> 206 + Content-Range 总长
        分段 GET / 流式 GET
              |
        Downloader（与网络层解耦）
        分片表 + 共享任务队列 + N 个工作线程
        每片完成后追加到状态文件
              |
        预分配输出文件（每线程独立文件流按偏移写）
              |
        SHA-256 校验、删除状态文件
```

### 3.2 数据结构与算法

- **分片表：** `std::vector<Chunk>`，第 i 段为 [i*c, min((i+1)*c, n)-1]（闭区间），随机访问 O(1)。
- **共享任务队列（动态负载均衡）：** `std::deque<uint64_t>` 存未完成分片下标，互斥锁保护的 pop_front 由 N 个线程抢任务。与 IDM 的动态分段等价：先完成的线程继续领新片，避免静态均分时「慢连接拖尾」。若静态均分且某线程慢 2 倍，总时间会多出约 1/(2N)；共享队列可摊平这种不均衡。
- **完成位图：** `vector<char>` + 计数，判重 O(1)，恢复时建表 O(片数)。
- **进度统计：** `std::atomic<uint64_t>` 无锁累加；重试前回滚本次已计入字节，避免进度虚高。
- **断点续传：** 状态文件先写头（URL、总长、片大小、片数），每完成一片追加一行 `c<下标>;`。分号是行终结符，进程被强杀留下的半行会被忽略，不会把未完成分片误判为完成；头信息校验可防止「换了 URL 却续传旧文件」。
- **重试：** 每片最多重试 5 次（可调），第 k 次等待 300 ms × 2^k（封顶 4.8 s）；整片重下保证区间内容完整，不依赖失败位置。
- **SHA-256：** 按 FIPS 180-4 自实现（消息填充、64 轮压缩、位运算），下载完成后对成品计算哈希并与 --expect-sha256 比对。
- **降级：** 探针返回 200（忽略 Range）或长度未知（chunked）时改单连接顺序下载；0 字节文件直接创建空文件。

### 3.3 复杂度与取舍

- 下载耗时约 T ≈ B / min(链路带宽, 服务端允许总带宽)；请求数约 ceil(B/c)；状态文件空间 O(B/c)；每线程内存为一块 256 KiB 读缓冲。
- 分片大小权衡：c 越小，请求/握手开销越大、状态越碎；c 越大，负载越不均、崩溃后最多重传 c 字节。默认 1 MiB。
- 连接数权衡：线程越多越能压满带宽，但受服务端按 IP 限流与握手成本限制，默认 8。
- 写文件不共享锁：预分配文件后，每个线程持有独立文件流，seekp 到自己的区间写，避免全局写锁竞争。

## 四、安装与运行

环境：Windows 10/11，MinGW-w64 g++（C++17）；无第三方依赖（WinHTTP 为系统组件）。

```bash
make                          # 生成 turboget.exe（静态链接）
turboget.exe <url> [-o 输出] [-t 连接数] [-c 分片KiB] [--retries n]
                    [--expect-sha256 hex] [-f] [-q]

# 示例
turboget.exe https://example.com/big.iso -o big.iso -t 8 -c 512
# 中断后重新执行同一条命令即可续传
```

退出码：0 成功；1 本地错误；2 输出/状态冲突（--force 覆盖）；3 哈希不匹配；5 网络/服务器错误；130 被中断（重跑可续传）。

## 五、功能展示

实时进度（64 MiB 演示文件，8 连接、每片 512 KiB，服务器每连接限速 512 KiB/s）：

![progress](docs/screenshots/progress.png)

下载完成（尺寸、耗时、平均速率与 SHA-256）：

![done](docs/screenshots/done.png)

## 六、浏览器接管（0.2 新增）

```text
Edge/Chrome 扩展  --HTTP GET-->  turboget serve (127.0.0.1:8765)
  右键 / 弹窗 / 下载接管             任务表 + 每任务一个 Downloader 线程
                                     进度 / 取消 / SHA-256 / 输出目录
```

`turboget serve --port 8765 --dir D:\Downloads\TurboGet` 启动本地控制 API（只绑定回环地址，不对外网开放）；扩展在开发者模式下加载 `browser-extension/`，支持右键链接/媒体/当前页、弹窗提交，以及「接管浏览器下载」开关（浏览器新建的 http(s) 下载自动取消并转给 TurboGet）。

控制 API：`/api/ping`、`/api/download`（threads/chunk/header 等参数）、`/api/tasks`、`/api/tasks/<id>`、`/api/tasks/<id>/cancel`。任务在后台线程运行，进度通过回调汇总，取消与 Ctrl+C 共用同一套原子标志。

扩展面板（连接本地 serve 的真实任务）：

![extension](docs/screenshots/extension.png)

serve 控制台（API 触发下载并完成）：

![serve](docs/screenshots/serve.png)

## 七、测试与结果

测试服务器 `tests/range_server.py` 支持 Range、按连接限速、故障注入（某分片首次只发一半就断开）、无 Range、chunked 五种模式；`tests/run_tests.py` 含 15 个端到端用例，一条命令运行。

```bash
py tests/run_tests.py
```

![tests](docs/screenshots/tests.png)

| 用例 | 验证点 |
| :--- | :--- |
| basic segmented (8 MiB, 4 conns) | 成品 SHA-256 == 源文件；状态文件清理 |
| single connection (4 MiB) | 单连接同样字节一致 |
| interrupt + resume + torn state line | 强杀后续传；半行状态被忽略；哈希一致 |
| no Range support -> fallback | 忽略 Range 时自动单连接，哈希一致 |
| chunked / unknown size -> fallback | 长度未知时回退，哈希一致 |
| zero-byte file | 0 字节文件正确创建 |
| 404 handling | 非 0 退出码并报告 404 |
| existing output / --force | 默认拒绝覆盖；--force 后哈希一致 |
| --expect-sha256 guard | 哈希不符时退出码 3 |
| flaky server -> per-chunk retries | 注入半段断连，重试后哈希一致 |
| filename from URL (unicode) | 中文+空格文件名正确解码 |
| Content-Disposition UTF-8 name | 原始 UTF-8 文件名（GBK/Latin-1 乱码回转）正确还原 |
| Content-Disposition RFC 5987 | filename* 百分号编码正确解码；-o 优先 |
| benchmark 1 vs 8 connections | 限速服务器上多连接真实提速 |
| browser API: download + cancel | serve 模式经 HTTP 下载哈希一致；运行中任务可取消 |

16 MiB 文件、服务器每连接限速 2 MiB/s 的基准（多次运行）：

| 连接数 | 耗时 | 平均速率 | 加速比 |
| :---: | :---: | :---: | :---: |
| 1 | 7.91–7.97 s | 2.01–2.02 MiB/s | 1.0x |
| 8 | 1.07–1.60 s | 10.0–14.96 MiB/s | 5.0–7.4x |

单连接稳定贴着限速线，说明客户端无额外瓶颈；多连接在 5–7.4 倍之间波动。测试服务器每次响应后关闭连接（最坏情况），keep-alive 场景实测更快；外网 HTTPS 也做了实测（OVH 10 MB 文件 8 连接 5.82 s，瓶颈在出口带宽）。

## 八、已知局限与改进方向

- 仅 Windows：网络后端绑定 WinHTTP；调度核心与网络层已分离，补 POSIX/OpenSSL 后端即可跨平台。
- 扩展未上架商店：需要开发者模式加载；只接管 http(s)，blob:/data: 不处理；暂不转发 Cookie，需要登录的站点可用 --header 手动带。
- 无桌面 GUI：浏览器扩展提供了轻量操作面板，桌面 GUI/托盘在路线图中。
- 代理：使用 WinHTTP 系统代理设置（netsh winhttp），不读取第三方代理软件规则。
- 分片大小固定：可做自适应（先小片探测，再放大）。
- 超大文件全量 SHA-256 耗时明显：可改为可选或分块校验。
- 少数站点兼容性：个别服务器对 Range/HTTP2 处理异常（实测 Hetzner 测速站返回 WinHTTP 12152），会给出明确错误，可重试或换镜像。

## 九、来源与 AI 使用声明

```text
使用工具：Qoder（AI 编程智能体）
参与环节：需求梳理、架构设计讨论、核心 C++ 代码与测试服务器/测试脚本编写、
          编译调试（定位并修复测试服务器与 WinHTTP 的 keep-alive 交互问题）、
          文档初稿。
本人完成的设计、修改与判断：
          〔提交前按实际填写：选题与功能范围、验收标准、代码审查与修改、
            亲自运行的测试与基准、对分片调度/续传状态/哈希的解释〕
验证方法及结果：
          py tests/run_tests.py 全量 15 用例通过；16 MiB 限速基准 1 vs 8 连接
          加速约 5.0–7.4x；外网 HTTPS 实测（OVH 10 MB）成功。
代表性协作案例或记录位置（如有）：
          docs/benchmark.md 记录了基准数据与「单连接掉速」问题的定位过程。
引用与复用的外部资源：
          WinHTTP API（Microsoft Learn）；SHA-256 按 FIPS 180-4 自实现；
          测试使用 Python 标准库 http.server；未复用现成下载器源码。
```

项目源代码、测试与完整说明见 GitHub 仓库 README.md；本文档与 README 内容一致，略去目录结构与许可证细节。

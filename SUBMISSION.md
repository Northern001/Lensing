# Lensing — Windows 桌面下载管理器

CS101 课程大作业 · 2026 年秋季学期

| 项目 | 内容 |
| :--- | :--- |
| 姓名 | Northern001 |
| 院系 | （课程提交时填写） |
| 学号 | （课程提交时填写） |
| 项目名称 | Lensing — 多连接分段下载器与桌面下载管理器 |
| GitHub 仓库 | https://github.com/Northern001/Lensing |
| 提交版本 | v1.3.0（main 分支，tag `v1.3.0`，release commit `607cf7c5`；1.1 起桌面端为 C# / .NET 8 + WPF，CLI 保持 C++17） |
| 发布日期 | 2026-12-16 |
| 运行平台 | Windows 10/11 x64（win64） |

## 摘要

浏览器和普通下载工具通常只用一条连接下载文件。很多站点会按连接限速，单连接下载大文件时无法用满带宽；一旦中断，还要从头再来。Lensing 是一个 Windows 桌面下载管理器：先探测服务器能力，再把文件切成字节区间，由多个连接并行下载，完成后合并并校验；已完成的分片写入状态日志，中断后从断点继续，不重复下载。

项目最初用 C++17 实现了分段引擎、命令行与 Win32 界面，之后持续扩展出 HLS/DASH 分片下载、FTP/FTPS、SOCKS5、多源镜像调度、整站抓取、下载后处理、浏览器接管、本地控制 API 与网盘解析器插件。1.1 起桌面端用 **C# / .NET 8 + WPF（WPF-UI Fluent）** 重写为自包含单文件 `lensing-gui.exe`（下载内核也是托管实现），并加入了任务队列、托盘、剪贴板、网盘文件管理与回收站、19 种界面语言（含「文言」「猫语」两种趣味语言）与 Inno Setup 每用户安装包；`lensing.exe` 命令行保留给脚本与高级用法。

当前版本 **v1.3.0**（2026-12-16）是交作业前的稳定性版本：对引擎、本地 API、界面、浏览器扩展（1.3.0）和安装器做了一轮独立审计与修复。项目共有约 1.7 万行 C++（CLI 与旧版 GUI）、约 1.1 万行 C# / XAML（桌面端，另有约 4.7 千行自动生成的 19 语言翻译表）、约 2.3 千行扩展 JS 与约 3.5 千行测试代码；**54 个 CLI 端到端用例、22 项桌面引擎 / API 测试**全部通过；在服务器每连接限速 2 MiB/s 的 16 MiB 基准中，8 连接相对单连接加速约 **5–7 倍**。

**关键词：** 多连接下载；分段调度；断点续传；本地 API 安全；WinHTTP；WPF；HLS/DASH

## 一、选题背景与目标

### 1.1 问题

下载大文件时，常见的瓶颈不是本地磁盘，而是服务器对单条连接的限速，以及长距离链路的丢包与拥塞。浏览器通常只开一条连接，遇到每连接 1–2 MiB/s 的站点时，即使本地带宽充足也跑不快；下载中断后，浏览器往往只能从头开始。把文件按字节区间切开、用多条连接分别下载，再把区间拼回完整文件，是绕开单连接限速的直接办法；难点在于调度、续传、校验和异常处理，而不是「开几个线程」。

除此之外，日常使用中还有几类真实需求：视频网站的 m3u8 / mp4 媒体需要嗅探与合并，网盘分享链接需要先换成直链，很多站点需要 Cookie / Referer 才能下载，希望浏览器里点一下就能交给桌面下载器，还希望下载器「看起来像个现代 Windows 应用」。Lensing 把这些需求做成了同一个产品。

### 1.2 目标

- **正确性优先：** 任何情况下都不能把错误字节拼进成品；续传必须能发现资源变化；完成后给出可复核的 SHA-256。
- **速度来自调度：** 不是简单固定切 N 份，而是共享队列动态领片、按实测速度选择分片大小与连接数、多源镜像按在途请求数分摊。
- **可日常使用：** 原生 Fluent 桌面应用、浏览器接管、任务持久化、暂停继续、托盘、网盘文件管理、19 种界面语言；命令行只用于脚本与无桌面环境。
- **可验证、可交付：** 每个功能有自动化测试或可复现的实测记录；CI 构建、测试并产出安装包、便携包、扩展包与 SHA-256 校验和；README 能让第一次接触项目的人安装、运行并理解关键设计。
- **可长期演进：** 协议、调度、界面分层；核心逻辑与界面分离，解析器 / 提取器做成外部插件，为后续演进留出边界。

### 1.3 范围与非目标

项目只做「通用文件与开放媒体」的下载：不支持 DRM、不破解付费内容、不做直播流录制，也不实现 BitTorrent。Windows 是唯一目标平台（WinHTTP、WPF、DPAPI、Inno Setup）；跨平台留在长期路线中。网盘解析器是**外部插件**：仓库公开协议与示例模板（`docs/netdisk.md`、`resolvers/example.py`），不含任何第三方网盘的私有解析脚本；用户可自备解析器并放在程序目录的 `resolvers` 文件夹，或通过解析器命令接入。

## 二、功能总览

| 类别 | 能力 |
| :--- | :--- |
| 传输核心 | 多连接分段（1–32）、可配置分片（16 KiB–64 MiB）、动态区间折半、失败重试与指数退避、全局限速（令牌桶）、SHA-256 校验、无 Range / 未知长度自动回退单流 |
| 可靠性 | 追加式续传状态（`.tgstate` / 分段 `.parts`）、强杀后续传、ETag / Last-Modified 与 `If-Range` 校验、资源变化拒绝续传、弱 ETag 不参与 `If-Range`、暂停 / 取消保留半截、任务持久化与损坏备份 |
| 协议与网络 | HTTP/1.1 与 HTTP/2、IPv6、重定向、系统代理动态读取与显式代理、Basic/Digest/NTLM、Cookie / Referer 等自定义头、FTP/FTPS、SOCKS5（回环 CONNECT 桥）、HLS（AES-128、fMP4、byte-range）、DASH（SegmentTemplate/Timeline/List、多级 BaseURL） |
| 调度策略 | 探针测速后自适应分片、连接数探测式增减、多源镜像按在途最少选源与失败冷却、共享令牌桶限速、并发任务队列与补位（1–8，桌面端） |
| 媒体 | 浏览器扩展网页媒体嗅探（m3u8/mpd/mp4/m4s/webm/flv，保留 Referer/UA/Cookie）、视频轨 + 音频轨配对下载（C# `Pair.cs` / C++ `mux.cpp`）、ffmpeg 合并 / 转码 / 提取音频 / 归档 / Defender 扫描 |
| 桌面应用（C# / WPF） | Fluent 单窗口：任务列表（虚拟化 + 像素级平滑滚动）、新建下载（高级选项弹性展开）、网盘文件与回收站窗口、应用内 Fluent 确认框 / 提示框、系统托盘 Fluent 菜单、剪贴板监听、全局搜索与筛选、运行状态 API 指示、19 种界面语言、自定义细滚动条 |
| 网盘与提取器 | 十家网盘分享链接识别（夸克/UC/百度/阿里/115/123/迅雷/移动/天翼/蓝奏）；应用内 WebView2 登录窗口（百度校验 BDUSS、迅雷 OAuth、阿里云盘 `localStorage.token`）、登录库 DPAPI 加密；外部提取器（yt-dlp 包装器）用于 YouTube / X 等签名站点；网盘文件管理支持六家网盘的目录浏览、下载、删除与回收站 |
| 浏览器扩展（MV3，1.3.0） | 右键下载、弹窗任务列表、网页媒体嗅探与画质选择、视音频配对、页面悬浮「Lensing」按钮、网盘登录态自动同步到本机、安装包默认登记到 Edge/Chrome（外部扩展，用户启用一次） |
| 本地 API | 仅监听 `127.0.0.1`：下载 / 探测 / 解析 / 提取 / 任务查询与控制 / 网盘登录同步；Host、Origin 与 Sec-Fetch 来源校验（按解析后的主机名），恒定时间令牌比较，头注入 / 路径穿越防护，请求大小与超时限制 |
| 安全与数据 | 任务、设置、`.tgstate` 原子写；令牌 / 代理 / 网盘 Cookie DPAPI 加密；跨进程输出名预留；安装器升级保留数据；错误信息与日志不泄露凭据 |
| 交付 | Inno Setup 7 每用户安装包、便携 zip、CRX3 签名扩展、SHA256SUMS；GitHub Actions 构建 + 测试 + 打包；GitHub Release |

### 2.1 版本演进（节选）

| 阶段 | 重点 | 可验证结果 |
| :--- | :--- | :--- |
| 0.3–0.9 | 文件名解析、ETag/If-Range、限速、代理、API 令牌、GUI | 中文文件名；断点校验；测试 27 例 |
| 0.10–0.15 | HTTP/2、IPv6、HLS/DASH、站点抓取、自适应连接、多语言 | 真实 HTTP/2 与 IPv6 回环；媒体合并；54 例体系成形 |
| 0.16–0.21 | 后处理、抓取向导、全盘审计、API 安全、多源镜像、FTP/SOCKS5 | Host/Origin/头注入安全回归；FTP REST；SOCKS5 CONNECT |
| 1.0.0–1.0.1 | 安装包、DPAPI、原子写、跨进程预留；由 TurboGet 更名 Lensing | setup 安装/升级/卸载；密文 ini/tasks；4 进程同名下载 |
| 1.1.0–1.1.38 | 桌面端 C# / .NET 8 + WPF 重写：托管分段引擎、HLS/AES-128、配对合并、内置 API、托盘、队列、网盘登录 WebView2、12 语言 | 24 MiB 分段哈希、暂停/续传、HLS 串接、ffmpeg 合并、API 安全、`tests/engine` |
| 1.2.0–1.2.24 | 十家网盘解析全部接入、系统代理动态读取；网盘文件管理与回收站；安装包登记 Edge/Chrome 扩展；API 来源校验加固、同名任务隔离、HLS 续传；`smoke_gui` | 十家网盘实测；回收站恢复/彻底删除；覆盖升级保留扩展注册；54 CLI + 21 engine 用例 |
| 1.2.25–1.3.0 | 界面与稳定性：语言选择独立弹层、Windows 11 设置同款滚动条与平滑滚动、Fluent 重启提示框、文言 / 猫语 19 语言；1.3.0 全面审计修复引擎 / API / 界面 / 安装器 / 扩展 1.3.0 | 1.3.0：54 CLI + 22 engine 全过；CI 绿；安装版实测 `/api/ping` 1.3.0 |

## 三、系统架构

```text
+-----------------------------------------------------------------------+
| 客户端层                                                               |
|   lensing-gui.exe (C# / .NET 8 + WPF)   lensing.exe (C++17 CLI)        |
|   LensExtension (MV3 浏览器扩展)         本地 API (127.0.0.1:8765)       |
+----------------------------+------------------------------------------+
                             |  任务请求（URL / 头 / 镜像 / 配对音频）
+----------------------------v------------------------------------------+
| 核心引擎层                                                             |
|   C#: DownloadEngine (分段 / 配对 / HLS) + DownloadManager (队列/持久化) |
|   C++: downloader / segdl / hls / dash / grab / postprocess / mux      |
+----------------------------+------------------------------------------+
                             |  外部命令（stdin/stdout JSON-line 协议）
+----------------------------v------------------------------------------+
| 插件层                                                                 |
|   Resolver（网盘解析器：resolve.py 等，网盘目录 / 直链 / 回收站）          |
|   Extractor（yt-dlp 包装器：YouTube / X 等）                             |
+----------------------------+------------------------------------------+
+----------------------------v------------------------------------------+
| 系统与数据层                                                           |
|   WinHTTP / .NET HttpClient · DPAPI · 原子文件 · 任务/设置持久化          |
|   Inno Setup 7 安装器 · 便携 zip · CRX3 签名 · GitHub Actions 发布       |
+-----------------------------------------------------------------------+
```

架构分为四层。客户端层只描述「要下载什么」，不实现下载逻辑；引擎层决定「怎么切、谁来下、失败怎么办」；插件层负责把网盘分享链接 / 签名站点媒体解析成直链，是独立进程、独立协议；系统与数据层负责续传、持久化、加密与交付。这样同一个下载逻辑可以同时服务桌面界面、命令行、浏览器扩展与本地 API。

### 3.1 模块划分

| 模块 | 规模（约） | 职责与关键设计 |
| :--- | ---: | :--- |
| `app/Lensing.App/Engine.cs` | 1050 行 | 托管分段引擎：探针、分片表、共享队列、区间折半、重试、续传、限速、SHA-256、输出预留；`CleanFileName` 文件名清洗 |
| `app/.../Pair.cs` + `Hls.cs` | 245 + 540 行 | 音视频配对（两路子下载 + ffmpeg `-c copy` 合并 + 无 ffmpeg 回退旁路保存）；HLS 播放列表解析（master 选最高 BANDWIDTH、AES-128、fMP4、byte-range、媒体序号） |
| `app/.../DownloadManager.cs` | 650 行 | 任务队列（并发上限、FIFO 补位）、取消/暂停、403 自动重解析（带取消令牌）、任务持久化与秒数统计、Dispatcher 合并刷新 |
| `app/.../ApiServer.cs` + `Resolver.cs` | 680 + 700 行 | 本地 HTTP API（来源校验、令牌、字节级头解析、错误透传）；外部解析器运行器（JSON-line 协议、超时、进程树结束、输出上限） |
| `app/.../MainWindow.xaml(.cs)` + 其他窗口 | ~4200 行 | WPF Fluent 界面：主窗口、新建下载、设置（独立语言弹层）、网盘文件与回收站、网盘账号与登录、解析结果、确认框、提示框 |
| `app/.../ScrollSmoother.cs` + `ScrollBarFeel.cs` | 170 + 110 行 | 逐帧时间基准缓动（`CompositionTarget.Rendering`，指数衰减时间常数 75 ms）；细滚动条淡入淡出与悬停加粗 |
| `app/.../Loc.cs` + `Localization/*.cs` | 427 + 4700 行（生成） | 19 种界面语言的 265 条翻译表（英文在 `Loc.cs`，其余由 `scripts/loc_src/*.txt` 生成） |
| `app/.../Infrastructure.cs` | 950 行 | 设置（`Lensing.ini` + DPAPI 加密）、任务持久化（`Lensing.tasks.json`，坏文件备份）、原子写、输出名预留、原生宿主与 Win32 互操作 |
| `src/*.cpp/h`（C++17） | 17300 行 | CLI 与旧版 Win32 GUI：分段 / 续传 / HLS / DASH / FTP / SOCKS5 / 抓取 / 后处理 / 本地 API / 中文及其它语言表 |
| `browser-extension/` | 2260 行 | Manifest V3 扩展：background 嗅探与接管、弹窗、页面浮条、native messaging、登录态同步 |
| `tests/` + `scripts/` | 3500 行 | CLI 54 例、桌面引擎/API 22 项、发布版/安装器冒烟；打包、CRX3 签名、翻译表生成、校验和脚本 |

### 3.2 一次下载的数据流（桌面端）

```text
URL ──► Probe：Range: bytes=0-0 → 206 / Content-Range / ETag / Last-Modified
     ├─► HLS (.m3u8)：master 选最高带宽 → 解析分片（#EXT-X-MEDIA-SEQUENCE / KEY / MAP）
     ├─► 配对（AudioUrl）：视频轨 + 音频轨分别下载 → ffmpeg -c copy 合并 → 失败时保留旁路音频
     └─► 普通文件：按实测速度/分片配置建分片表 → 共享队列领区间 → 每连接独立 Range GET
          → 完成一片写一片（状态文件 / .parts）→ 全部完成后 SHA-256 → 清理状态
     ──► 403 且来自网盘/提取器：调用解析器重新换取直链后按原进度续传（可随时暂停/取消）
```

### 3.3 并发模型与取舍

**C# 桌面端：** 每个运行中的任务有独立的 `CancellationTokenSource`；分片 worker 用 `Task.WhenAll` 并发，每连接一个 `HttpClient` 请求（`SocketsHttpHandler` 连接池）；进度通过 `IProgress<DownloadProgress>` 回到 UI 线程，`DownloadManager` 用 `DispatcherTimer` 把 1 秒内的多次保存合并为一次。队列在同一时刻最多跑「同时下载任务数」个任务，其余排队，结束后自动补位。303/403 重解析与解析器子进程也接受同一个取消令牌，用户在解析等待期间点暂停/取消可立即停止。

**C++ CLI：** `std::deque<uint64_t>` 共享任务队列 + `mutex` 保护的 `pop_front`；原子变量累计进度；每个 worker 用独立文件流按偏移写预分配的输出文件（不共享写锁）；限速用共享令牌桶。取舍：阻塞读 + 线程模型实现简单、取消需等当前读返回；后续可收敛到固定线程池 / 异步 IO。

## 四、核心算法与数据结构

### 4.1 分片与动态负载均衡

设文件长度为 B、分片大小为 c，则分片数 n = ceil(B / c)，第 i 片为闭区间 `[i·c, min((i+1)·c, B)−1]`。分片表用 `vector<Chunk>`（C++）/ `Part` 列表（C#）保存，随机访问 O(1)；完成状态用位图 + 计数（C++）或每片独立文件（C# `.parts`），判重 O(1)，恢复时建表 O(n)。

未完成分片下标放在共享队列中，N 个 worker 在互斥锁（C++）或 `SemaphoreSlim` / 任务队列（C#）保护下领取。相比「静态均分给每个线程」，共享队列让先完成的连接继续领片，避免慢连接拖尾：若静态均分且某个线程慢 2 倍，总时间约多出 `1/(2N)`；共享队列把不均衡摊平。

**动态区间折半（C++ CLI）：** 当队列见底且剩余区间长度不小于 1 MiB 时，把区间折半放回队列，让空闲连接接手后半段；完成计数按整片累计，只有拼满原始分片才追加状态行，折半出的子区间共享同一原始分片编号。

### 4.2 分片大小、连接数与限速

C++ CLI 先用 256 KiB 采样测速（含握手耗时），再从 256 KiB–4 MiB 中选分片，并按线程数保证至少约 `2×线程数` 片；`--threads-min/max` 按吞吐探测增开连接、错误 / 骤降回退（1–32）。C# 桌面端使用用户设置的连接数（1–32）与默认分片。限速为共享令牌桶（按字节配额、周期补充），C++ 侧 HLS 切片同样受限；实测 512 KiB/s 限速下 2 MiB 文件耗时约 4 秒。

### 4.3 断点续传与正确性

- **C++ CLI：** 追加式状态文件 `<输出>.tgstate`：先写头（URL、总长、片大小、片数、ETag / Last-Modified），每完成一片追加一行 `c<下标>;`；`;` 作为行终结符，强杀留下的半行会被解析器忽略。续传时发送 `If-Range`（**仅强 ETag**，`W/…` 弱 ETag 不参与，避免服务器返回 200 被判「忽略了 Range」）；ETag 变化则拒绝续传并提示 `--force`。
- **C# 桌面端：** 每个分片写入独立文件，完成后记录到 JSON 状态（长度 + ETag）；最终合并为输出并计算 SHA-256。强 ETag 且大小一致时允许在直链刷新后续传；不完整分片在下一次运行时按长度校验后重下。
- **输出名预留：** 进程内 `ActiveOutputs` 集合 + 跨进程锁文件（C++），同名文件并发下载自动改名为 `name (1).ext`，避免共用分段目录互相破坏。
- **文件名清洗：** 去除控制字符与非法字符，处理 Windows 保留设备名（`CON`/`NUL`/`COM1`…；按第一个点之前的主名判断，`NUL.tar.gz` → `_NUL.tar.gz`）、长度上限 180、扩展名按 Content-Type 补齐。
- **原子写：** 配置、任务列表、状态文件都是「写临时文件 → `Flush(true)` → `File.Move(…, overwrite: true)`」；任务文件损坏时备份为 `.bad` 不丢旧数据。

### 4.4 多源镜像调度

`--mirror` / API `mirror=` / 桌面输入框可提供多个镜像 URL。计划阶段逐个探测镜像，要求文件大小一致且支持 Range；运行中按「最少在途请求」选源，失败则冷却该源并换源；**音频轨不使用视频镜像**（镜像仅属于视频源）。双源测试中源文件与镜像哈希一致。

### 4.5 HLS 与 DASH

- **HLS：** master 播放列表按 `BANDWIDTH`（而非误读的 `AVERAGE-BANDWIDTH`）选最高码率变体，相对地址解析；`#EXT-X-MEDIA-SEQUENCE` 决定默认 AES-128 的 IV 序号（1.3.0 修复了取冒号位置偏一位的问题）；支持 `METHOD=AES-128`（密钥 16 字节校验）、`EXT-X-MAP`（fMP4）、`EXT-X-BYTERANGE`；不支持的加密方式明确报错；暂停后已完成切片保留，重跑跳过。
- **DASH（C++ CLI）：** 解析静态 MPD，支持 `SegmentTemplate`（`$Number%05d$`、`$Time$`、`S@t/@d/@r`）、`SegmentList`、多级 `BaseURL`；选最高带宽视频轨与音频轨并发下载，交给 ffmpeg 合并。
- **音视频配对（C#）：** `Pair.cs` 把视频与音频分别作为两路普通下载（各自支持 HLS），完成后 `ffmpeg -c copy -movflags +faststart` 无损合并为 MP4；缺少 ffmpeg 时保留视频并另存 `<名称>.audio.m4s` 与备注。1.3.0 修复了 `.m3u8` 视频 + 独立音频轨时先被判成普通 HLS 只下视频的问题。

### 4.6 本地 API 与安全边界

本地 API 只绑定 `127.0.0.1`。请求校验：① `Host` 必须是 `127.0.0.1` / `localhost` / `[::1]`（带端口）；② 来源校验按解析后的**主机名**判断（修复了 `localhost.evil.com` 这类前缀绕过），只允许白名单扩展 `chrome-extension://` 来源、本机页面（`http://localhost` / `127.0.0.1`）以及无来源的本机工具；③ 浏览器跨站请求（`Origin` 不在白名单，或 `Sec-Fetch-Site: cross-site` 且 `Sec-Fetch-Mode: no-cors` 的 `<img>` 类请求）一律 403；④ 可选访问令牌用 `CryptographicOperations.FixedTimeEquals` 恒定时间比较；⑤ HTTP 头按**字节**查找 `CRLFCRLF` 解析（非 ASCII 头不截断），请求体 / 头长度、参数数量、头名字符集严格限制并清理 CR/LF 注入；⑥ `/api/resolve`、`/api/extract` 在解析器输出出错（文件过多、缺 URL、无文件）时返回 `ok:false` 与 `error`，不再吞错返回空列表。`/api/download` 的 `output` / `name` 现在真正作为显式文件名（此前被忽略，按服务器命名）；`/api/tasks` 返回 `seconds` 等统计字段。

### 4.7 桌面界面与国际化

- **布局：** `FluentWindow`（WPF-UI 4.3.0）+ 自绘标题栏；任务列表开启虚拟化（`VirtualizationMode=Recycling`、`ScrollUnit=Pixel`），`ListBox` 的容器复用避免大列表卡顿；窗口位置、大小、设置、任务全部持久化。
- **滚动体验：** 滚轮 / 点轨道翻页由 `ScrollSmoother` 驱动：监听 `CompositionTarget.Rendering`（与显示刷新对齐、同一帧去重），按真实 `dt` 做指数衰减（`next = current + diff·(1−e^(−dt/τ))`，τ = 75 ms），与帧率无关；`ScrollBarFeel` 只做透明度淡入淡出与悬停加粗，不做位移/压缩，避免弹性动画干扰阅读。
- **语言选择弹层：** 设置里的语言选择不用 ComboBox（其鼠标捕获语义在自定义模板下导致「鼠标一移开就关闭」），改为 `ToggleButton` + `StaysOpen=False` 的独立 `Popup` + `ItemsControl` 按钮行：宽度跟随开关、向下展开、下方空间不足时限制列表高度在内部滚动；仅选中、Esc、点击外部或再次点开关才收起；`ScrollViewer` 行为与普通下拉一致。
- **国际化：** `Loc` 以中文源串为键查表，英文表在 `Loc.cs`，其余 18 种语言由 `scripts/loc_src/<code>.txt`（每语言 265 行、UTF-8 CRLF）经 `scripts/gen_loc.py` 校验占位符 / 换行 / 反斜杠后生成 `Localization/LocTables.*.cs`；`UiLocalizer` 在窗口加载时翻译静态文本，跳过所有绑定（含 `{TemplateBinding}`）并处理虚拟化后新生成的任务行；切换语言在下次启动生效；`MessageDialog` / `ConfirmDialog` 均为应用内 Fluent 对话框，不用系统 MessageBox。19 种语言包含「文言」（`lzh`）与「猫语」（`lol`）两种娱乐语言，各 265 条手写翻译。
- **复杂度：** 任务列表虚拟化使内存与可见行数 O(visible) 而非 O(n)；翻译查表 O(1)；滚动缓动 O(1)/帧。

## 五、工程实现与产品化

### 5.1 桌面应用（C# / .NET 8 + WPF）

![GUI 主界面](docs/screenshots/gui-main.png)

图 1 桌面端主界面（v1.3.0）

- **新建下载**：一行一个链接（可批量）、保存目录、文件名（显式指定时优先）、连接数（1–32）、Referer / Cookie / 镜像；输入网盘分享链接或 YouTube/X 链接时自动勾选「网盘分享链接」或「外部提取器」；「高级选项」弹性展开。
- **任务列表**：状态图标、文件名、进度条、大小 / 速度 / ETA、来源（扩展 / 本机）；搜索（含筛选）与「全部 / 进行中 / 已完成」；右键 / 中键操作：继续、暂停、取消、重试、打开文件 / 目录、复制链接 / SHA-256、移除或移除并删除文件。
- **设置**：保存目录、连接数、并发任务数、限速、代理、解析器 / 提取器命令、本地 API 开关 / 端口 / 令牌、开机自启、19 种界面语言、剪贴板 / 托盘 / 通知行为；所有输入都有校验与本地化错误提示。

![新建下载](docs/screenshots/gui-add.png)

图 2 新建下载（v1.3.0）

![设置界面](docs/screenshots/gui-settings.png)

图 3 设置界面（v1.3.0）

![猫语界面](docs/screenshots/gui-lol.png)

图 4 「猫语」界面（19 种语言中的趣味语言之一）

![文言界面](docs/screenshots/gui-lzh.png)

图 5 「文言」界面

- **网盘文件与回收站**：主界面工具栏「网盘文件」打开统一窗口，一个下拉框切换已登录的网盘，浏览目录、勾选下载（保留原名）、移入回收站、恢复、彻底删除、清空回收站；删除前用应用内 Fluent 确认框；百度网盘不支持彻底删除时给出说明并可一键打开网页版。
- **托盘与单实例**：关闭默认进托盘；托盘图标右键是 WPF-UI Fluent 菜单（与任务右键同一套）；重复启动只激活已运行窗口（按进程名发窗口消息，界面语言变化后依然有效）。
- **数据**：设置保存 exe 同目录 `Lensing.ini`，任务在 `Lensing.tasks.json`；令牌、带账号代理、网盘登录 Cookie 均用 Windows DPAPI 加密；首次启动导入旧版任务文件。

### 5.2 浏览器扩展与本地 API

- **扩展（MV3，1.3.0）**：右键「交给 Lensing 下载」、弹窗任务列表（进度、取消、完成用时）、`webRequest` 网页媒体嗅探（m3u8/mpd/mp4/m4s/webm/flv 及 Referer/UA/Cookie）、视音频配对、页面悬浮「Lensing」按钮（YouTube/X 等优先调 yt-dlp 外部提取器），自动把用户自己的网盘登录态同步到本机（阿里云盘发送整段 `localStorage.token` JSON；迅雷合并 Cookie + OAuth）——只发往 `127.0.0.1`，保存在本机 DPAPI 加密的登录库中。
- **本地 API**：同时支持 CLI `serve` 模式与桌面端内置 API；Native Messaging 宿主可自动拉起或激活 Lensing；扩展的端口 / 令牌在设置里配置。
- **安装器登记扩展**：安装包默认把随包的 CRX3 签名扩展（`installer/ext/Lensing.crx`，ID `nccabneokjklhpbchcnmfofhhngipjhp`）与解包版复制到安装目录，并写入 HKCU 的 Edge / Chrome 外部扩展注册（`path` / `version`）；卸载或取消勾选时只移除指向本安装目录的注册，不误删其它副本。

### 5.3 安装包、凭据与原子写

- **Inno Setup 7 每用户安装**：无需管理员权限；支持自定义目录、桌面 / 开始菜单快捷方式、运行程序、打开浏览器扩展页；升级保留 `Lensing.ini`、任务与登录库；安装器检测运行中的 Lensing 用单实例互斥体（非中文界面也有效）；静默安装 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=…`（可选 `/TASKS=startmenuicon,browserext`）。
- **凭据保护**：API 令牌、带账号代理、网盘 Cookie、FTP 密码用 DPAPI（CurrentUser 作用域，`.NET ProtectedData` / C++ `CryptProtectData`）加密；日志不写令牌；仓库不含真实凭据（`examples/` 只有占位符）。
- **构建与发布：** `make` 构建 C++ CLI；`dotnet publish app/Lensing.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` 发布桌面端；`scripts/build_portable.py`、`build_installer.py`、`build_extension_crx.py`、`build_extension_zip.py`、`build_release_sums.py` 生成发布资产；GitHub Actions 每次 push 在全新 Windows 环境上跑 CLI 54 例、`tests/engine` 22 项、`tests/smoke_gui.py`（发布版 + 安装器冒烟）并上传构建产物。

## 六、关键难点与解决

- **限速与多连接调度的真实性：** 服务器按连接限速时，多连接才有意义。用本地限速测试服务器（每连接 2 MiB/s）验证：16 MiB 文件 1 连接约 8 秒，8 连接约 1.1–1.6 秒（5–7 倍）；测试用「按进度触发取消」而不是按时间，机器快慢都稳定。
- **同名任务互相破坏：** 并发下载同名文件会共用分段目录；引入输出名预留（进程内集合 + 跨进程锁文件）与自动改名 `name (1).ext`，4 进程同名测试都得到正确哈希。
- **续传一致性：** 状态日志半行撕裂、ETag 变化、直链刷新、弱 ETag 分别处理；直链刷新后对比强 ETag 与大小保留已下载分片。
- **本地 API 被网页滥用：** 任意网页可向 `127.0.0.1` 发请求；改为按解析后的主机名校验来源并拒绝无 `Origin` 的跨站 GET，且对扩展来源、地址栏访问、本机工具分别放行，测试覆盖 `localhost.evil.com`、`127.0.0.1.evil.com`、`<img>` 等绕过方式。
- **WPF 细节：** 语言选择改用独立弹层解决「一移开就消失」；细滚动条按 Windows 11 设置重做并从用户反馈中反复调整（可见性、无弹性）；`UiLocalizer` 修复了把 `{TemplateBinding Content}` 当静态文本覆写导致语言开关不刷新、以及带绑定的 ToolTip 被冻结的问题；虚拟化任务行在容器生成时翻译；新建下载的高级选项用 `RectAnimation` + `BitmapCache` 做弹性展开且收起时把滚动位置同步回收。
- **翻译表工程化：** 每语言 265 行手写文本，生成脚本校验行数、`{0}` 占位符、换行与反斜杠，避免漏译或格式串崩溃；文言/猫语在保留技术词的前提下整体改写。
- **发布与安装器：** 安装器在已有旧版时默认沿用上次任务选择（修复升级丢扩展）；运行中检测用互斥体，不再依赖中文窗口标题；便携包不再夹带 `__pycache__`；扩展 manifest 版本独立于主程序（本次 1.3.0 同步升级并重签 CRX）。

## 七、测试与验证

### 7.1 CLI 端到端（`py tests/run_tests.py`，54 项）

`tests/range_server.py` 提供 Range、限速、故障注入、无 Range、chunked、ETag、Basic 认证、媒体播放列表等场景；用 Python 标准库 `http.server` 起本地服务器与多种代理 / FTP / SOCKS5 测试服务器。**54/54 通过**（缺 ffmpeg 时合并 / 转码相关用例跳过），覆盖：

| 组 | 代表性用例 |
| :--- | :--- |
| 分段与降级 | 8 连接分段哈希一致；单连接；无 Range 回退单连接；chunked 未知长度回退；0 字节文件；404 / --force |
| 续传与一致性 | 强杀后已完成分片不重下、半行状态被忽略；ETag 变化拒绝续传；`--expect-sha256` 校验；直链刷新保留进度；动态折半 |
| 调度与限速 | 自适应分片；`--limit 512` 限速；自适应连接数；多源镜像；HTTP 代理转发；SOCKS5 认证/匿名/错密码与 CONNECT 隧道 |
| 协议 | HTTPS、HTTP/2、IPv6 回环、Basic 认证、Cookie 私有资源、HLS master / AES-128 / byte-range / fMP4 / 并发 / 续传、DASH 三种模板、FTP 下载/续传/错误、通配符批量、整站抓取（深度/规则/大小过滤/镜像） |
| 后处理 | 提取音频 + zip 归档；remux mkv；转码 mp4；无 ffmpeg 时保留旁路音频 |
| API 与安全 | 令牌 401/200；API 来源校验（Origin / Host / Sec-Fetch）；FTP 取消保留半截并 resume；`/api/probe` + Cookie；音视频合并；拒绝 2 字节假视频 |
| 其它 | 跨进程同名输出名；resolver 协议多文件 / UNHANDLED / ERROR；更新检查 |

### 7.2 桌面引擎与本地 API（`dotnet run --project tests/engine -c Release`，22 项）

直接编译桌面端引擎与 API 源码（WPF 类型用 `Stubs.cs` 替代），Windows 与 Linux 均可运行。**22/22 通过**：Range 下载哈希、空响应有限重试、同名文件并发、直链刷新按强 ETag 续传、音频轨不用视频镜像、限速、HLS 限速 / 不支持加密报错 / 按 BANDWIDTH 选变体 / 缺分片报错 / 暂停续传、保留设备名多点（`NUL.tar.gz` 等）、API 允许本机工具 / 扩展 / localhost 页面 / 地址栏并拒绝网页、`localhost.evil.com`、`127.0.0.1.evil.com`、带/不带 Referer 的 `<img>` 等来源。测试中的取消按进度触发，稳定可复现。

### 7.3 发布版与安装器冒烟（`tests/smoke_gui.py`，CI）

在干净的 Windows runner 上启动私有副本的发布版 `lensing-gui.exe`，通过本地 API 新建下载、暂停、继续、取消并像用户一样关窗；安装器部分验证每用户静默安装、升级保留数据与扩展注册、卸载清理。冒烟测试会先检查本机没有正在运行 / 已安装的 Lensing，避免改动真实环境。

### 7.4 v1.3.0 实测记录

- CLI `py tests/run_tests.py`：**54/54**；`tests/engine`：**22/22**；`node --check` 三份扩展脚本通过；安装器脚本 ISCC 编译通过。
- 开发构建 `lang=en` 截图与实测：主窗口 / 设置页完整英文、语言开关保持本名；搜索框按 Delete 只删字不删任务（任务数保持 9）；本地 API `output=my-name.bin` 按显式文件名落盘、`/api/tasks` 返回 `seconds`。
- 静默安装 1.3.0：exit=0，`lensing-gui.exe` 文件版本 1.3.0.0，CRX / 解包 / Edge 与 Chrome 扩展注册版本 1.3.0，`/api/ping` 返回 1.3.0；发布包 SHA-256 与 Release 的 `SHA256SUMS.txt` 一致。
- 界面截图（`docs/screenshots/gui-main.png`、`gui-add.png`、`gui-settings.png`、`gui-lol.png`、`gui-lzh.png`）均由 v1.3.0 构建生成，与提交版本一致。

### 7.5 基准

16 MiB 文件、服务器每连接限速 2 MiB/s（`tests/bench_report.py` 可复跑矩阵）：

| 连接数 | 耗时 | 平均速率 | 加速比 |
| :---: | :---: | :---: | :---: |
| 1 | 约 7.9–8.0 s | 约 2.0 MiB/s | 1.0x |
| 8 | 约 1.1–1.6 s | 约 11–15 MiB/s | 5.0–7.4x |

## 八、成果与使用方式

- **仓库：** https://github.com/Northern001/Lensing （MIT；`app/Lensing.App` 桌面端、`src/` CLI、`browser-extension/` 扩展、`tests/`、`docs/`、安装器脚本与 CI）
- **提交版本：** tag `v1.3.0`（release commit `607cf7c5`）；Release 资产：`Lensing-1.3.0-setup.exe`（51,403,915 B）、`Lensing-1.3.0-win64.zip`（72,264,124 B）、`Lensing-extension-1.3.0.zip`（44,669 B）与 `SHA256SUMS.txt`。
- **安装：** 运行 `Lensing-1.3.0-setup.exe`（每个 Windows 用户安装，无需管理员）；或解压便携 zip 双击 `lensing-gui.exe`。首次启动即可用；扩展安装任务默认勾选，重启浏览器后在扩展页把「Lensing 下载接管」开关打开一次即可（非商店扩展的浏览器安全限制）。
- **最小使用示例：** 打开 Lensing → 点「新建下载」粘贴链接 → 选择保存目录与连接数 → 开始下载；在任务列表查看进度 / 速度 / ETA，行尾「…」可打开文件、复制 SHA-256 等。命令行：`lensing.exe https://example.com/big.iso -t 8 -c 512 -q`。
- **验证入口：** `py tests/run_tests.py`（CLI）；`dotnet run --project tests/engine -c Release`（桌面引擎/API）；`py tests/smoke_gui.py <exe> [setup.exe]`（发布版/安装器冒烟）；`bash` 下 `make` 构建 CLI。

## 九、局限与下一步

- **仅 Windows x64：** 桌面端依赖 WPF / WebView2 / DPAPI，CLI 依赖 WinHTTP；跨平台需要替换网络层与 UI，列为 1.x 长期方向。
- **未代码签名：** 安装包未签名，SmartScreen 会提示「未知发布者」，README 给出了校验方法；已准备 SignPath / 文档，仍在积累外部使用。
- **扩展安装限制：** 非商店扩展被 Edge / Chrome 标为「来自其他源」，需要用户手动打开一次开关；商店审核仍在进行，上架后可用商店 `update_url` 静默安装。
- **网盘解析器不随仓库分发：** 解析器是外部插件；蓝奏云公开分享免登录，其它网盘需要用户自己的登录态，且受官方安全验证限制（如百度彻底删除需网页版完成验证）。
- **CLI 与桌面功能边界：** DASH、FTP/FTPS、站点抓取、完成后动作仍只在 `lensing.exe` CLI / `serve` API 中；桌面端仅支持 HTTP(S)、HLS、配对合并与解析器直链。
- **直播 / DRM：** 不录制直播 HLS（仅保存可见切片）、不支持 DRM 与动态 MPD。
- **尚未完成：** CLI 统一到托管内核、代码签名与 winget 分发、更多自动化 UI 测试。
- **已知问题：** 个别服务器对 Range/HTTP2 兼容异常（给出明确错误并可重试/换镜像）；探针采样有误差，可用固定分片/连接数规避。

## 十、AI 使用声明

```text
使用工具：Qoder（Qoder 桌面 AI 编程智能体，由大模型参与编码、调试与文档编写；本机另提供
          只读审计的并行子代理辅助排查）。

参与环节：需求梳理与方案比较、C++17 CLI（调度/网络/续传/HLS/DASH/FTP/SOCKS5/抓取/后处理）、
          C# / .NET 8 + WPF 桌面端（托管下载引擎、本地 API、界面与对话框、19 种语言表）、
          网盘解析器与外部提取器插件接入、浏览器扩展（MV3）、测试服务器与自动化测试、
          构建/打包/发布脚本、README/CHANGELOG/STATUS 等文档初稿。

本人完成的设计、修改与判断（Northern001）：
          - 选题与范围：面向「服务器按连接限速」的真实下载痛点，确定多连接分段 + 续传 + 校验
            的核心目标，并逐步扩展到浏览器接管、网盘解析与桌面应用；
          - 关键取舍与验收：0.x 小步发布与测试门槛 → 1.0 的每用户安装包 / DPAPI / 原子写 /
            跨进程文件名预留优先级；1.1 决定用 C# / .NET 8 + WPF 重写桌面端而保留 C++ CLI；
            1.2 网盘文件管理、回收站与趣味语言（文言 / 猫语）；1.3 交作业前全盘排查与修复；
          - 亲自使用每一版并给出验收结论与问题反馈：例如语言选择框「稍微一移开就消失」、
            滚动条「一动滚轮就消失 / 弹性不自然」、切换语言后开关仍显示旧值、旧式系统
            MessageBox 太丑等，都是本人在实际使用中截图反馈，由 AI 定位修复后本人复测确认；
          - 对 AI 的输出做审查：不直接接受未经验证的结论，要求每个修复都有可复现的测试或截图
            （如 1.3.0 的独立只读审计结果逐条复核后才修复）。
          日常答疑、验收反馈与最终提交决策由本人负责。

验证方法及结果（v1.3.0）：
          - CLI `py tests/run_tests.py` 54/54 通过；16 MiB、每连接限速 2 MiB/s 基准 8 连接
            约为单连接的 5–7 倍；
          - 桌面端 `dotnet run --project tests/engine -c Release` 22 项全部通过；
            `tests/smoke_gui.py` 在 CI 的新 Windows 环境验证发布版与安装器；
          - 静默安装 1.3.0 exit=0，`/api/ping` 返回 1.3.0，CRX/解包/注册表版本一致；
            覆盖升级保留设置与任务；CI 每次提交自动跑全部测试并产出发布包；
          - 关键界面截图与最终版本一致（docs/screenshots/gui-main.png 等）；
            en / 猫语 / 文言 切换实测，搜索框 Delete、语言开关刷新、API output= 文件名等
            均有实测记录；发布包 SHA-256 与 Release 的 SHA256SUMS.txt 一致。

代表性协作案例（1–3，体现判断与改进过程）：
          1) 语言选择框（1.2.25）：用户截图反馈「稍微一移开就消失」→ 复核 WPF ComboBox 在
             自定义模板下丢失鼠标捕获即关闭；AI 改为 ToggleButton + 独立 Popup 弹层，并按
             屏幕下方空间限制列表高度。复测后用户又反馈滚动条滚完像消失 → 定位到空闲不透明度
             0.3 使 #9A9A9A 变 #E1E1E1 与白底同色，调为 0.62、全亮保持 1.4 s；用户再反馈
             「弹性不自然」→ 去掉撞边压缩弹簧，仅保留淡入淡出。三轮均由用户体验驱动。
          2) 语言开关文字不刷新（1.2.30）：用户猫语界面截图「已经选中简体中文，上面还显示
             跟随系统」→ 定位为 UiLocalizer 把 {TemplateBinding Content} 误当静态文本覆写，
             改为普通绑定并加固绑定检测；随后在 1.3.0 排查中用独立只读审计复核了翻译扫描的
             其它风险（ToolTip 绑定、虚拟化新行翻译）。
          3) 交作业前全盘审计（1.3.0）：三个只读子代理分别审计 UI / 引擎与 API / 窗口装机，
             人工逐条复核后修复 HLS 媒体序号、`.m3u8`+音频配对、显式文件名未生效、API 头
             字节解析与错误透传、搜索框 Delete 误删任务、安装器非中文界面检测等，并补上
             保留设备名回归用例与实测（API output=my-name.bin、搜索框删字不删任务）。
          记录位置：CHANGELOG.md（1.2.25–1.3.0 条目）、STATUS.md（排查过程与验证数据）、
          docs/benchmark.md（基准方法）、docs/SUITE.md（长期架构判断）。

引用与复用的外部资源：WinHTTP / Win32 / Direct2D（C++ CLI 与旧版 GUI）；.NET 8、WPF、WPF-UI
          4.3.0（Fluent 控件与 FluentWindow）、Microsoft.Web.WebView2、System.Security.
          Cryptography.ProtectedData（DPAPI，NuGet）；Python 标准库与 python-docx（仅用于
          本地生成交作业文档，不随程序分发）；ffmpeg 为可选外部工具（不随项目分发）；
          docs/store 中商店文案与隐私政策为自写。未复用其它下载器的源代码。
```

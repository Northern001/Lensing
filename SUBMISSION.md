# Lensing — Windows 桌面下载管理器

CS101 课程大作业 · 2026 年秋季学期

| 项目 | 内容 |
| :--- | :--- |
| 姓名 | Northern001 |
| 院系 | （课程提交时填写） |
| 学号 | （课程提交时填写） |
| 项目名称 | Lensing — 多连接分段下载器与桌面下载管理器 |
| GitHub 仓库 | https://github.com/Northern001/Lensing |
| 提交版本 | v1.3.0（main 分支，tag `v1.3.0`；1.1 起桌面端由 C# / .NET 8 + WPF 重写，CLI 保持 C++17） |
| 发布日期 | 2026-12-16 |
| 运行平台 | Windows 10/11 x64（win64） |

## 摘要

浏览器和普通下载工具通常只用一条连接下载文件。很多站点会按连接限速，单连接下载大文件时无法用满带宽；一旦中断，还要从头再来。Lensing 用 C++17 实现了一个 Windows 桌面下载管理器：先探测服务器能力，再把文件切成字节区间，由多个连接并行下载，完成后合并并校验；已完成的分片写入状态日志，中断后继续，不重复下载。

在分段引擎之上，项目逐步扩展出 HLS/DASH 分片下载、FTP/FTPS、SOCKS5、多源镜像调度、整站抓取、下载后处理、浏览器接管、本地控制 API、12 种界面语言和原生 Win32 图形界面。1.0 收口了四个硬门槛：每用户安装包、DPAPI 凭据保护、任务/配置原子写、跨进程文件名预留。当前版本 v1.0.1（由 TurboGet 更名 Lensing，功能与 1.0.0 相同）包含约 1.65 万行 C++ 代码；53 个端到端用例全部通过；在服务器每连接限速 2 MiB/s 的 16 MiB 基准中，8 连接相对单连接加速约 7.4 倍。

1.1 起桌面端以 C# / .NET 8 + WPF 重写为自包含单文件 `lensing-gui.exe`（内置本地控制 API、托盘、网盘文件管理与回收站、19 种界面语言与 Inno Setup 每用户安装包），CLI 仍为 C++17；截至 v1.3.0 共 54 个 CLI 端到端用例、21 个桌面引擎 / API 用例与安装器冒烟测试全部通过。

本文不只描述“做了什么”，也讨论“为什么这样做”：分段与调度的数据结构、续传正确性、镜像与自适应策略、API 安全边界，以及从单机 GUI 演进为“一个 Core + 多个独立单体”的长期架构判断。

**关键词：** 多连接下载；分段调度；断点续传；WinHTTP；HLS/DASH；SOCKS5；Win32

## 一、选题背景与目标

### 1.1 问题

下载大文件时，常见的瓶颈不是本地磁盘，而是服务器对单条连接的限速，以及长距离链路的丢包与拥塞。浏览器通常只开一条连接，遇到每连接 1–2 MiB/s 的站点时，即使本地带宽充足也跑不快；下载中断后，浏览器往往只能从头开始。把文件按字节区间切开、用多条连接分别下载，再把区间拼回完整文件，是绕开单连接限速的直接办法；难点在于调度、续传、校验和异常处理，而不是“开几个线程”。

### 1.2 目标

项目设定四个目标：

- **正确性优先：** 任何情况下都不能把错误字节拼进成品；续传必须能发现资源变化；完成后给出可复核的 SHA-256。
- **速度来自调度：** 不是简单固定切 N 份，而是共享队列动态领片、按实测速度选择分片大小与连接数、多源镜像按在途请求数分摊。
- **可日常使用：** 原生桌面 GUI、浏览器接管、任务持久化、暂停继续、托盘、12 种语言；命令行只用于脚本与无桌面环境。
- **可长期演进：** 协议、调度、UI 分层；为后续 Core/多客户端架构预留边界，而不是把功能继续堆进一个窗口。

### 1.3 范围与非目标

项目只做“通用文件与开放媒体”的下载：不支持 DRM、不破解付费内容、不做直播流录制，也不在当前阶段实现 BitTorrent。Windows 是唯一目标平台，原因是网络层使用系统 WinHTTP、GUI 使用 Win32；跨平台需要重写网络后端，放在长期路线中评估。0.x 历史版本带 `-demo` 后缀；1.0.0 起为 Windows 单机稳定版（1.0.1 更名 Lensing），签名、Core 服务化与跨平台留给 1.x。

## 二、功能总览

| 类别 | 能力 |
| :--- | :--- |
| 传输核心 | 多连接分段（1–32）、可配置分片（16 KiB–64 MiB）、共享队列动态领片、动态区间折半、失败分片重试与指数退避、全局限速、SHA-256 校验、无 Range/未知长度自动回退单流 |
| 可靠性 | `.tgstate` 追加式续传、强杀后继续、ETag/Last-Modified 与 `If-Range` 校验、资源变化拒绝续传、暂停/取消保留半截、GUI 任务持久化 |
| 协议与网络 | HTTP/1.1 与 HTTP/2、IPv6、重定向、系统代理与显式代理、Basic/Digest/NTLM 认证、Cookie/Referer 等自定义头、FTP/FTPS、SOCKS5、HLS、DASH |
| 调度策略 | 探针测速后自适应分片、连接数探测式增减、多源镜像按在途最少选源与失败冷却、共享令牌桶限速、并发任务队列与补位 |
| 媒体 | HLS master/media、AES-128、fMP4、byte-range；DASH SegmentTemplate/Timeline/SegmentList、多级 BaseURL、音视频轨配对；ffmpeg 合并/转码/提取音频 |
| 采集与自动化 | 浏览器扩展（右键、弹窗、接管、媒体嗅探、页面链接批量）、整站抓取、通配符批量、完成后关机/睡眠/运行命令、版本检查与一键更新 |
| 产品化 | 原生 Win32 GUI、Direct2D 自绘、PerMonitorV2 DPI、任务详情与多选、托盘、剪贴板监视、12 种界面语言、界面缩放、逐任务后处理 |
| 本地集成 | 仅回环的 HTTP API、任务查询/取消/继续、扩展令牌、Host/Origin/Referer 校验、请求限额与头注入防护 |
| 1.0 收口 | NSIS 每用户安装包/卸载项；任务、配置、`.tgstate` 头原子写；DPAPI 加密令牌/代理与 FTP 密码；跨进程文件名预留；`--auto-rename` |

### 2.1 版本演进（节选）

| 阶段 | 重点 | 可验证结果 |
| :--- | :--- | :--- |
| 0.3 | 文件名解析、Content-Disposition、测试服务器 | 中文/空格/乱码文件名；15 个端到端用例 |
| 0.5–0.9 | GUI 任务持久化、详情与多选；ETag/If-Range、限速、代理、API 令牌 | 重启恢复、断点校验、令牌 401；测试 27 例 |
| 0.10–0.12 | HTTP/2、IPv6、站点认证；HLS 并发/续传；DASH 三种模板 | 真实 HTTP/2 与 IPv6 回环；媒体合并 |
| 0.13–0.15 | 站点抓取、自适应连接、12 语言界面、紧凑工具栏 | 抓取镜像、连接数探测、多语言目检 |
| 0.16–0.19 | 下载后处理、逐任务勾选、抓取向导、全盘审计、API 安全 | 4 个后处理用例；Host/Origin/头注入安全回归 |
| 0.20–0.21 | 多源镜像、FTP/FTPS、SOCKS5、API resume | 双源哈希一致；FTP REST；SOCKS5 CONNECT |
| 1.0.0 | 安装包、DPAPI、原子写、跨进程预留；53 例测试 | setup.exe 安装/升级/卸载；密文 ini/tasks；4 进程同名下载 |

## 三、系统架构

![architecture](docs/screenshots/architecture.png)

图 1 Lensing 总体架构（v1.0.1）

架构分为四层。客户端层只描述“要下载什么”，不实现下载逻辑；任务与调度层决定“怎么切、谁来下、失败怎么办”；协议适配层只负责“把字节取回来”；状态与系统层负责续传、持久化、后处理与发布。这样的分层不是形式上的，它让同一个引擎可以同时服务桌面 GUI、命令行、浏览器扩展和本地 API。

### 3.1 模块划分

| 模块 | 规模（约） | 职责与关键设计 |
| :--- | ---: | :--- |
| `http_client` | 520 行 | WinHTTP 封装：探针、Range GET、流式 GET、HTTP/2、认证、代理；每个请求独立句柄，可多线程并发 |
| `downloader` | 1450 行 | 调度核心：分片表、共享队列、续传状态、重试、动态细分、镜像源池、FTP 分派 |
| `segdl` | 410 行 | HLS/DASH 共享分段引擎：并发、逐段重试、`.parts` 缓存、清单指纹、按序拼接 |
| `hls` / `dash` | 500 / 760 行 | 播放列表与 MPD 解析、AES-128、SegmentTemplate/Timeline/List、选轨与 BaseURL |
| `api_server` | 1270 行 | 本地控制 API、任务表、并发队列、音视频配对任务、安全校验 |
| `gui` | 4530 行 | 原生 Win32 窗口、Direct2D 绘制、对话框、任务模型、托盘、持久化、i18n |
| `grab` | 740 行 | 静态站点广度优先抓取、规则/大小过滤、路径镜像、取消 |
| `socks_bridge` | 550 行 | 回环 HTTP→SOCKS5 桥：CONNECT 隧道、absolute-URI 改写、RFC1929 |
| `postprocess` | 370 行 | ffmpeg 提取/封装/转码、zip 归档、Defender 扫描 |
| `i18n` | 2170 行（生成） | 中文源串为键的 12 语言查表，英文回退 |

### 3.2 一次下载的数据流

```text
URL
  -> Probe：Range: bytes=0-0，读 206/Content-Range/ETag/Last-Modified/HTTP 版本
  -> Plan：根据实测速度选分片大小；若多源，逐个探测镜像并要求同大小且支持 Range
  -> Workers：共享队列领区间，每个区间独立 GET；完成后原子累加进度并追加状态行
  -> Verify：全部区间完成，计算 SHA-256；可选用 --expect-sha256 强制比对
  -> Post：按任务或全局设置执行提取音频/封装/转码/归档/扫描
  -> Done：删除 .tgstate，打印大小、耗时、平均速率与哈希
```

### 3.3 并发模型与取舍

GUI 与 API 共用同一个 HTTP 客户端和任务队列；每个任务内部再由 N 个 worker 领分片。进度用原子变量累加，状态行由互斥锁保护，文件写入不共享锁：输出文件预分配后，每个 worker 用独立文件流按偏移写自己的区间。代价是任务线程数随“任务数 × 连接数”增长，当前实现用阻塞读 + 线程，取消需要等待当前读返回；长期会把调度收敛到 Core 的固定线程池/异步 IO。

## 四、核心算法与数据结构

### 4.1 分片与动态负载均衡

设文件长度为 B，分片大小为 c，则分片数 n = ceil(B/c)，第 i 片为闭区间 [i·c, min((i+1)·c, B)−1]。分片表用 `std::vector<Chunk>` 存储，随机访问 O(1)；完成状态用 `vector<char>` 位图加计数，判重 O(1)，恢复时建表 O(n)。

未完成分片下标放在 `std::deque<uint64_t>` 中，N 个 worker 在互斥锁保护下 `pop_front` 抢任务。与“静态均分给每个线程”相比，共享队列让先完成的连接继续领片，避免慢连接拖尾：若静态均分且某线程慢 2 倍，总时间约多出 1/(2N)；共享队列把不均衡摊平。

动态细分进一步缩短长尾：当队列见底、且剩余区间长度不小于 1 MiB 时，把一个区间折半后放回队列，让空闲连接接手后半段。为避免重复写，完成计数按“整片”累计，只有拼满一个原始分片才追加状态行；折半产生的子区间共享同一个原始分片编号。

### 4.2 分片大小与连接数自适应

启动时先下载 256 KiB 探针样本，按实测速率从 256 KiB、512 KiB、1 MiB、2 MiB、4 MiB 中选择分片：太小时握手与状态开销大，太大时负载不均、崩溃后最多重传一整片。连接数默认 8；自适应模式下从 `--threads-min` 起步，supervisor 每 1.5 s 测一次吞吐，大约每 3 s 尝试增加一条连接，3 s 后若吞吐增益不低于 12% 就保留，否则回退并冻结增长；出现错误或吞吐骤降时减一条。验收标准不是“连接数一定增加”，而是“有增益才增加，没增益不折腾”。

### 4.3 断点续传与正确性

状态文件先写头：URL、总长、片大小、片数、ETag、Last-Modified；每完成一片追加一行 `c<下标>;`。分号是行终结符，进程被强杀留下的半行会被忽略，不会把未完成分片误判为完成；头信息校验防止“换了 URL 却续传旧文件”。续传前再次探测：若 ETag/Last-Modified 变化，拒绝续传并提示 `--force`，避免把两个版本的字节拼在一起；分片请求带 `If-Range`，服务器返回 200 表示资源已变，调用方必须重启而不是静默接受。

单流回退（服务器不支持 Range）不写 `.tgstate`。暂停或取消后会留下半截文件；继续时如果发现输出存在但没有状态文件，就按“从头重下”处理，避免“文件已存在”错误。FTP 是例外：它用本地文件长度和 `REST` 续传，继续时必须保留半截，不能套用 HTTP 的强制重下规则。

### 4.4 多源镜像调度

同一文件配置多个镜像时，主地址先探测；每个镜像都要通过“大小一致 + 支持 Range”校验，否则跳过并打印原因。调度器维护每个源的在途请求数、被选次数、失败次数与冷却截止时间；每次领片选择“非冷却、在途最少”的源，数量相同则轮转。某个源失败后冷却 3 秒，重试会换到其它源；`If-Range` 只发给主地址，因为不同镜像的 ETag 往往不同，发给镜像会被误判为资源已变。结束后打印 `Source stats`，便于比较各源贡献。

### 4.5 HLS 与 DASH

HLS 支持 master 选最高码率、相对地址、AES-128-CBC（按媒体序号派生 IV）、fMP4 的 `EXT-X-MAP`、`EXT-X-BYTERANGE`；DASH 支持静态 MPD、SegmentTemplate（duration 与 SegmentTimeline）、SegmentList、多级 BaseURL，选最高带宽视频与音频轨。两者共用 `segdl`：分片按连接数并发，完成段落在 `<输出>.parts/seg_NNNNN.bin`，`state.txt` 记录清单指纹；指纹变化清缓存，成功后按序拼接并删除缓存。有 ffmpeg 时把视频与音频 `-c copy` 封装为 MP4，没有 ffmpeg 时保留视频并另存音频旁路文件。

### 4.6 FTP/FTPS 与 SOCKS5

WinHTTP 不支持 FTP，也不支持 SOCKS。FTP/FTPS 分派给系统自带的 `curl.exe`（Schannel）：`SIZE` 探长、PASV/EPSV、`REST` 续传、`--limit-rate` 限速，轮询文件大小上报进度，取消时终止子进程；服务器不支持 REST 时删掉半截重下一次。SOCKS5 则在 127.0.0.1 起一个随机端口的 HTTP 代理桥：普通 HTTP 把 absolute-URI 改写为 origin-form 并强制 `Connection: close`；HTTPS 用 CONNECT 建立纯字节隧道，TLS 仍由 WinHTTP 与源站端到端协商。桥只监听回环、随进程退出；主机名交给代理解析。

### 4.7 复杂度与空间

下载耗时约 T ≈ B / min(本地出口带宽, 服务端允许总带宽)，请求数约 ceil(B/c)；状态文件空间 O(B/c)，每个 worker 的内存约为一块读缓冲。分片越小，请求与状态越碎；越大，长尾与崩溃重传成本越高。当前默认 1 MiB，是在本地千兆网络与常见限速站点之间的折中。

## 五、工程实现与产品化

### 5.1 桌面 GUI

GUI 使用原生 Win32，自绘任务行、按钮、状态栏和完成提示；Direct2D/DirectWrite 负责抗锯齿文本与圆角，失败时回退 GDI。窗口按 PerMonitorV2 处理 DPI，支持跟随系统/100%/125%/150% 的界面缩放。任务列表复用同一个模型展示 GUI 任务、扩展/API 任务与站点抓取任务；双击查看详情，可暂停、继续、重下、删除（含文件）、复制地址、打开文件/目录。托盘、单实例、剪贴板监视、完成通知、退出确认和窗口位置记忆都已实现。

![gui-main](docs/screenshots/gui-main.png)

图 2 桌面 GUI：任务列表、进度、速度、剩余时间与状态

![gui-dialogs](docs/screenshots/gui-dialogs.png)

图 3 新建下载（镜像与逐任务后处理）与站点抓取向导

### 5.2 浏览器扩展与本地 API

扩展是 MV3：`webRequest` 按标签页记录 m3u8/mpd/mp4/m4s/webm/flv 及 Referer/UA/Cookie；弹窗提供下载、页面媒体、页面链接批量、接管开关与令牌；浮条跟随页面最大视频，一键投递。扩展把请求发到 `127.0.0.1` 的本地 API：`/api/ping`、`/api/probe`、`/api/download`、`/api/tasks`、`/api/tasks/<id>`、`/api/tasks/<id>/cancel`、`/api/tasks/<id>/resume`。API 只绑定回环地址，并校验 Host 必须是回环名、浏览器来源只允许扩展、请求行/头/参数有上限；`/api/probe` 让“接管浏览器下载”先探测再取消，失败时保留浏览器原下载。

### 5.3 1.0 收口：安装包、凭据与原子写

1.0.0 不再增加协议，而是补齐“敢交给别人用”的四件事。**安装包**用 NSIS 做成每用户安装：默认装到 `%LOCALAPPDATA%\Programs\Lensing`，不需要管理员；开始菜单快捷方式、可选桌面图标、标准卸载项；静默安装 `/S`，升级覆盖程序但保留 `Lensing.ini` / `Lensing.tasks`，卸载默认保留数据、只有交互确认才删除。**凭据**方面，`Lensing.ini` 的 API 令牌与含账号的代理地址、`Lensing.tasks` 里的 FTP 密码改用 Windows DPAPI（当前用户）加密；任务文件只写 `ftp://user@host/...`，完整 URL 放进 `urlsecret=dpapi:…`，重启时解密恢复。它绑定当前 Windows 用户，换用户/换机器必须重填，这是有意的取舍。

**原子写**覆盖任务列表、配置与 `.tgstate` 头：先写同目录临时文件，`FlushFileBuffers` 落盘，再用 `MoveFileEx(REPLACE_EXISTING | WRITE_THROUGH)` 替换；写到一半崩溃/断电只会留下旧文件，不会留下半个任务表或半个状态头。**跨进程文件名**用 `%TEMP%\Lensing-locks` 的锁文件（`FILE_FLAG_DELETE_ON_CLOSE`，进程退出自动释放，孤儿锁 1 小时后清理）；GUI 与独立 `serve` 同时下载同名文件会自动编号，CLI 新增 `--auto-rename`。最后，安装包**尚未代码签名**，SmartScreen 仍可能提示“未知发布者”；1.0.0 是“未签名稳定版”，签名与 Store 留给 1.x。

### 5.4 国际化与持续交付

界面字符串以中文源串为键，`src/lang/zh-CN.txt` 与 11 份 TSV 由脚本生成 `i18n.cpp`；缺项回退英文再回退中文。12 种语言覆盖简繁中文、英日韩、德法西葡俄意波；按钮和列宽按 DirectWrite 实测文字宽度自适应，长语言不会截断。构建使用 MinGW-w64 与 Makefile，静态链接 CLI 与 GUI；GitHub Actions 在 Windows 上构建、跑 53 个用例、生成便携包与 NSIS 安装包；Release 附带 setup.exe、win64 zip、扩展 zip 与 SHA256SUMS。

## 六、关键难点与解决

**（1）续传状态被强杀截断。** 现象是续传时偶发“已完成分片被重下”或“半行状态导致解析失败”。根因是状态写入不是原子的。解决：每行以分号结尾，读取时只接受完整行；头信息校验 URL/总长/分片参数；续传前比对 ETag/Last-Modified，并用 `If-Range` 让服务器参与判断。验证：测试强制杀进程后重跑，半行被忽略，哈希一致；资源被替换时拒绝续传。

**（2）单流任务暂停后无法继续。** 现象是服务器不支持 Range 时，暂停再继续报“输出文件已存在”。根因是单流模式不写 `.tgstate`，而续传逻辑把“有文件”当成“已完成”。解决：启动时若输出存在且没有状态文件，就置 `force` 从头重下；FTP 例外，保留半截并用 REST。验证：无 Range 服务器暂停/继续成功；FTP 取消后恢复发送非零 `REST`。

**（3）排队任务取消不生效。** 现象是取消一个还在排队的 API 任务，它仍占着队列槽位，轮到时还会先启动再取消。根因是只有运行中的任务有 worker 消费取消标志。解决：`CancelTask` 对 queued 任务立即置为 cancelled；GUI 在所有模态弹窗期间忽略排队命令，避免快速双击叠出第二个对话框。验证：并发上限 1 时提交 3 个慢任务，取消排队任务立即让出槽位，下一个任务补位。

**（4）旧 worker 覆盖新状态。** 现象是运行中“重新下载”，旧任务结束后把新任务的界面状态与下载器指针覆盖。解决：每个任务维护递增的 `runGen`，启动时捕获代号；worker 结束时若代号已过期就直接退出，不再回写状态。验证：运行中重下，最终文件与状态都来自新任务。

**（5）镜像 ETag 不一致导致误判。** 现象是加入镜像后，某些分片带 `If-Range` 请求镜像，镜像 ETag 与主地址不同，返回 200 被当成“资源已变”。解决：`If-Range` 只发给主地址；镜像只做普通 Range 请求；镜像必须与主地址同大小且支持 Range。验证：双源分片下载哈希一致；尺寸不符的镜像被跳过。

**（6）本地 API 被网页或 DNS rebinding 利用。** 现象是任意网页都可能向 `127.0.0.1` 发请求，伪造 Host 还可能绕过同源限制。解决：Host 必须是 `127.0.0.1`/`localhost`/`[::1]` 且不得重复；带 Origin 的请求只接受 `chrome-extension://`/`moz-extension://`；CORS 只回显允许的扩展来源；请求行 ≤16 KiB、头 ≤64 KiB、拒绝请求体、只允许 GET/OPTIONS；URL 拒绝 NUL，输出只取文件名并固定在下载目录。验证：原始 socket 构造 Host/Origin/Referer/头注入/路径穿越，全部按预期拒绝。

**（7）回环代理测试的假象。** 现象是 SOCKS5 配好后，下载仍然成功，但代理服务器一个会话都没收到。根因是 WinHTTP 对回环目标会自动绕过代理。解决：SOCKS 测试改用本机非回环网卡地址，并单独用原始 socket 验证 CONNECT 隧道的字节转发；FTP 的 curl 不绕过回环，单独测通。这个坑也写进了 README，避免用户误判。

## 七、测试与验证

测试不依赖外网：`range_server.py` 提供 Range、按连接限速、故障注入（某分片首次只发一半就断开）、无 Range、chunked、ETag 变化、Basic 认证、私有 Cookie 资源；`proxy_server.py` 是 HTTP 转发代理；`ftp_server.py` 是最小 PASV FTP（SIZE/REST/RETR，可限速）；`socks_server.py` 是最小 SOCKS5（CONNECT，可选用户名密码）。API 安全用例直接用原始 socket 构造畸形请求。

**当前结果：53/53 通过（2026-12-11，Windows 11，g++ 16.2.0；缺少 ffmpeg 时合并/转码相关用例自动跳过）。**

| 类别 | 覆盖内容 | 代表用例 |
| :--- | :--- | :--- |
| 传输基础 | 分段、单连接、强杀续传、半行状态、无 Range/chunked 回退、零字节、404、覆盖保护、哈希守卫、故障重试、文件名、Content-Disposition | basic segmented；interrupt + resume；flaky server |
| 媒体 | HLS master/AES/并发/续传；DASH 三种模板；音视频合并与无 ffmpeg 回退 | HLS concurrent；DASH SegmentTimeline |
| 调度与性能 | 自适应分片、自适应连接、动态细分、限速、ETag 变化、多源镜像 | adaptive threads；mirror sources |
| 协议 | HTTP 代理、Basic 认证、私有 Cookie、IPv6、通配符批量、FTP 下载/续传/错误、FTP 经 SOCKS5、SOCKS5 认证/匿名/错密码、CONNECT 隧道；4 进程同名下载 | FTP download + resume；SOCKS5 CONNECT；cross-process names |
| API 与安全 | 令牌、Host/Origin/Referer、重复 Host、预检、方法/请求体/超长 URL/路径穿越/头注入、任务取消/继续、probe+cookie | API security；API FTP resume |
| 后处理与自动化 | 提取音频、remux、转码、归档、Defender 扫描、完成动作 | post: remux；API post=archive |
| 其他 | i18n 表对齐、更新检查、基准 | i18n tables；benchmark |

16 MiB 文件、服务器每连接限速 2 MiB/s 的基准（多次运行，取最近一次）：

| 连接数 | 耗时 | 平均速率 | 加速比 |
| :---: | :---: | :---: | :---: |
| 1 | 7.96 s | 2.01 MiB/s | 1.0x |
| 8 | 1.07 s | 14.94 MiB/s | 7.4x |

```text
[PASS] FTP download + resume + errors             0.43s
[PASS] API: FTP cancel keeps partial + resume    12.91s
[PASS] SOCKS5 download (auth/anon/bad pass)       0.74s
[PASS] SOCKS5 CONNECT tunnel (HTTPS path)         0.52s
...
Benchmark: 16 MiB, 2.0 MiB/s per connection, 1 vs 8 conns
  1 conn : 7.96 s (2.01 MiB/s)
  8 conns: 1.07 s (14.94 MiB/s)
  speedup: 7.4x
53/53 passed in 100.6s
```

GUI 侧另做了人工与脚本化的端到端验证：新建/暂停/继续/重下/详情/删除、托盘、单实例、退出确认、语言切换、重启持久化、站点抓取、FTP 任务完成并写入 `state=done`、GUI 代理设置传入 curl（SOCKS 会话数 3）、多源双服务器分片（32/35 请求，哈希一致）、并发队列取消补位。CI 使用 GitHub Actions 在 Windows 上构建、跑测试并打包，v1.0.0 的测试与打包在 CI 通过（工作流修正提交 `6749915`）。

需要诚实说明的测试缺口：当前以端到端为主，没有单元测试与覆盖率门槛；没有 ASan/UBSan、fuzz 与 ARM64 构建；FTPS 没有接真实 TLS 服务器，HTTPS 经 SOCKS5 只用原始 CONNECT 隧道验证过字节转发，没有用真实证书跑完整 TLS。这些是下一阶段要补的，而不是“已经没问题”。

## 八、成果与使用方式

日常使用直接双击 `lensing-gui.exe`：新建下载、拖拽链接、剪贴板监视或浏览器扩展提交；任务在列表中显示进度、速度、剩余时间与状态，可暂停继续、重下、打开文件/目录。命令行用于脚本：

```text
lensing <url> [-o 输出] [-t 连接数] [-c 分片KiB] [--mirror 镜像]
              [--limit KiB/s] [--proxy host:port|socks5://host:port]
              [--post extract-audio|remux:mkv|archive|scan]
lensing grab <url> [--depth n] [--accept pdf,zip] [--dir 目录]
lensing serve [--port 8765] [--token 令牌]
```

退出码：0 成功；1 本地错误；2 输出/状态冲突（`--force` 覆盖）；3 哈希不匹配；5 网络/服务器错误；6 媒体错误；130 被中断（重跑可续传）。FTP/FTPS 使用 `ftp://`、`ftps://`，凭据可写在 URL 或 `--user`；SOCKS5 使用 `--proxy socks5://[user:pass@]host:port`。

## 九、局限与下一步：从单机 GUI 到“一个 Core，多种单体”

这一版功能广度已经够用，但工程上仍有明显短板，必须直说：

- **GUI 是单体。** `gui.cpp` 约 4500 行，窗口、任务模型、调度触发、持久化、i18n、API 轮询都在一起；GUI、CLI、`serve` 各有一套任务表，靠轮询拼接，不是共享事实源。
- **状态仍是文本不是数据库。** 1.0.0 已把任务/配置/状态头改成原子写，但仍是行文本，没有事务与 schema 迁移；输出仍直接写最终文件名，没有 `.part` + 原子落地；跨进程文件名已解决，但 GUI/CLI/`serve` 仍有三套任务表。
- **调度深度不够。** 没有每任务限速/优先级/分类队列/定时计划；线程数随任务数增长；FTP 是单流且依赖系统 curl；没有 WebDAV/SFTP/S3/torrent。
- **分发与安全仍有欠账。** 安装包与 DPAPI 已在 1.0.0 落地，但安装包未签名，SmartScreen 仍会提示；扩展权限偏宽；更新包只校验同源 SHA256，没有发布包签名。
- **质量体系偏薄。** 53 个端到端用例是优点，但缺单元测试、fuzz、sanitizer、GUI CI 和崩溃转储。

1.0.0 已完成四项硬门槛（安装包、DPAPI、原子写、跨进程预留）；下一步不是继续往 GUI 里加协议，而是把能力收敛成 Core：

| 单体 | 独立价值 | 共享契约 |
| :--- | :--- | :--- |
| Core（daemon + CLI） | 无头调度/协议/RPC，服务器可用 | JSON-RPC v1 / SQLite / DPAPI |
| Desktop | 原生 GUI，可内嵌或连远程 Core | 同一 RPC |
| Agent | 托盘、浏览器与协议捕获 | 只投递，不下载 |
| Grab | 整站镜像，独立 CLI/GUI | 文件走 Core |
| Media | HLS/DASH、封装/转码队列 | 媒体插件 |
| Sync | 目录同步（WebDAV/SFTP） | 复用协议/调度 |
| Server | 远程多用户 Web 面板 | HTTPS 网关 |

迁移分三步：先抽 `TransferService` 与 RPC、把任务状态迁到 SQLite（带旧格式导入）、下载输出改为 `.part` + 原子改名；再把 GUI/CLI 改成 Core 客户端；最后拆出 Grab/Media/Sync/Server。现有 53 个端到端用例作为行为金标准，不做大爆炸重写。完整判断与接口草案见仓库 `docs/SUITE.md`。

## 十、AI 使用声明

```text
使用工具：Qoder（AI 编程智能体）。

参与环节：需求梳理与方案讨论；C++ 核心、测试服务器与测试脚本、构建与发布脚本、
          GUI/扩展/文档的实现与调试；问题定位（续传、取消、镜像、API 安全、
          SOCKS5 回环绕过等）；本文初稿与排版。

本人完成的设计、修改与判断：选题与功能范围；各版本的取舍与验收标准
          （例如坚持 -demo 版本策略、删除多余快捷输入条、逐任务后处理、
          多源镜像与 FTP/SOCKS5 的优先级）；对每次迭代的界面与运行结果
          进行验收，确认产品行为；对关键实现与测试结果做复核。

验证方法及结果：py tests/run_tests.py 全量 53 用例通过；16 MiB 限速基准
          1 连接约 7.9 s、8 连接 1.1 s（约 7 倍）；GUI 与 API 的 FTP、
          多源镜像、队列取消/继续、DPAPI 重启鉴权做了实际运行验证；
          安装/升级/卸载与 CI（Windows 构建、测试、打包）通过。

引用与复用的外部资源：Microsoft WinHTTP/Win32/Direct2D 文档；SHA-256 按
          FIPS 180-4 自实现；测试使用 Python 标准库；ffmpeg 为可选外部
          工具，未复用现成下载器源码。
```

完整源代码、测试与说明见 https://github.com/Northern001/Lensing ；版本记录见 `CHANGELOG.md`，当前状态与路线见 `STATUS.md`、`ROADMAP.md`、`docs/SUITE.md`。

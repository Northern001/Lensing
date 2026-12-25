# Lensing — Windows 桌面下载管理器

[![Release](https://img.shields.io/github/v/release/Northern001/Lensing)](https://github.com/Northern001/Lensing/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-blue)](#)
[![CLI tests](https://img.shields.io/badge/CLI%20tests-69%2F69-brightgreen)](#)

**多连接分段加速 · 断点续传 · 浏览器扩展接管 · 网页媒体嗅探与音视频合并 · yt-dlp 外部提取 · 十家网盘分享解析 · HLS/DASH · FTP/FTPS · SOCKS5 · 站点抓取 · 19 语言界面（含文言、猫语）**

Lensing 是 Windows 上的桌面下载管理器：把文件切成若干字节区间，多个连接同时下载不同区间，最后合并成完整文件；已完成的区间会记录，中断后继续，不会因为单连接被限速而拖慢整体速度。桌面端用 C# / .NET 10 + WPF 写成自包含单文件 `lensing-gui.exe`（双击即用，不需要另装 .NET），配 Edge / Chrome 扩展与内置本地 API；还能解析十家网盘分享链接、把 YouTube 等站点交给 yt-dlp 提取，并支持 HLS/DASH、FTP/FTPS、SOCKS5 与 19 种界面语言。命令行 `lensing.exe` 保留给脚本、DASH、站点抓取等高级用法。

<img src="docs/screenshots/hero.png" alt="Lensing 桌面界面">

> 当前版本 **1.8.12**（[最新 Release](https://github.com/Northern001/Lensing/releases/latest)） · Windows 10/11 x64 · 桌面 C# / .NET 10 + WPF + 扩展 · CLI C# 共用内核（`Lensing.Cli`）· MIT · CLI 90/90 测试通过 · [CHANGELOG](CHANGELOG.md) · [网盘解析说明](docs/netdisk.md)
>
> **1.5.0 更新**：桌面端、内核与命令行全部升级到 **.NET 10 LTS**（SDK 10.0.405 / 运行时 10.0.16，单文件自包含发布，不需要另装 .NET）；新增 `global.json` 固定 SDK 特性带、CI 切到 10.0.x，移除不再需要的显式 `Microsoft.Win32.Registry` 包引用，`ProtectedData` 跟随 10.0.16。
>
> **1.2.0 更新**：十家网盘（夸克 / UC / 123 / 阿里 / 115 / 百度 / 迅雷 / 移动 / 天翼 / 蓝奏）分享解析全部接入并实测；蓝奏公开分享免登录；系统代理在每次连接重建时动态读取；YouTube/X 等提取站点的悬浮「Lensing」按钮优先走 yt-dlp 音视频合并。1.1 起桌面端为 **C# / .NET 8 + WPF（Fluent UI）** 重写，`lensing-gui.exe` 为自包含单文件，不需要另装 .NET；旧 C++ 命令行保留（FTP/DASH/站点抓取）。安装包尚未代码签名（正在申请 SignPath Foundation 免费 OSS 签名），SmartScreen 说明见下文。

## 项目背景与目标

**面向谁：** 经常需要下载大文件、又受限于服务器「单连接限速」的同学和开发者。

**问题：** 浏览器或普通下载工具通常只开 1 个连接。很多站点会对每个连接限速（例如 2 MiB/s），单连接下载大文件很慢；一旦中断还要从头再来。核心思路是：把一个文件按字节区间切片，多个连接各下一段，最后拼成一个文件，并把已完成的分片记下来以便续传。本项目用课程学到的数据结构与算法实现了这套机制。

**已完成功能：**

| 功能 | 状态 |
| :--- | :--- |
| 多连接分段下载（默认 8 连接，可 1–64；1.8.0 起上限由 32 提到 64） | ✅ |
| 可配置分片大小（1.8.7 起默认自动，可选手动固定分片） | ✅ |
| 断点续传（kill 后重跑同一命令继续） | ✅ |
| 分片级失败重试（指数退避） | ✅ |
| SHA-256 结果校验（可 `--expect-sha256` 强制比对；1.8.11 起在跑后处理前先验哈希，不符删坏文件并退出码 3，多文件解析/批量明确拒绝） | ✅ |
| 无 Range 服务器自动回退单连接（1.8.8 起支持 `--retries` 有界自动重试，不支持字节级断点续传） | ✅ |
| 未知长度（chunked）响应回退 | ✅ |
| HTTPS（.NET SocketsHttpHandler；Windows 上走系统 TLS/Schannel）与重定向 | ✅ |
| 中文/空格文件名（URL 百分号解码） | ✅ |
| 文件名解析（0.3）：Content-Disposition / RFC 5987 / 最终 URL / Content-Type | ✅ |
| 自动分片（0.4；1.4 C# 内核简化）：未指定 `-c` 时按 `max(256 KiB, 总大小/(连接数×4))` 自动分片（1.8.7 起浏览器扩展默认也走自动分片）；连接自适应见 `--threads-min/--threads-max` | ✅ |
| 实时进度、速度、ETA | ✅ |
| 自定义请求头（`--header` / API `header=`，可带 Referer） | ✅ 0.2 |
| 本地控制 API（`serve` 模式，任务进度/取消/哈希） | ✅ 0.2 |
| 浏览器扩展（Edge/Chrome：右键、弹窗、下载接管；0.4.3 Win11 弹窗，0.4.4 任务角标/同链接去重，0.6.0 页面媒体检测，0.7.0 网页媒体嗅探；1.2.22 安装包默认把扩展装进 Edge/Chrome） | ✅ 0.2 |
| HLS/m3u8 视频下载（0.6.0；0.12.0 起分片并发 + 断点续传）：master/media 播放列表、AES-128、fMP4、byte-range；已完成分片保留在 `<输出>.lensing-hls`（`seg-*.bin`），中断后重跑跳过（输出含 `resumed`）；1.8.0 起 `--finalize-mp4` / 设置开关可在完成后自动转 MP4；1.8.9 起分片流式落盘、Range 校验 206、遵守 `--retries` 预算与 `Retry-After`、实时 `Speed` | ✅ |
| DASH/mpd 下载（0.12.0）：静态 MPD，SegmentTemplate（duration/SegmentTimeline、`r="-1"`、`$Time$`+`presentationTimeOffset`、`$Number$`）、SegmentList（含 `Initialization@range` 与 `mediaRange`）、SegmentBase on-demand（`sidx` 区间，1.8.9 起）、多级 BaseURL；选最高带宽视频+音频轨并发下载，有 ffmpeg 时合并 MP4，无 ffmpeg/合并失败保留视频与 `<stem>.audio.m4a` | ✅ |
| 网页媒体嗅探（0.7.0–0.12.0）：webRequest 实时记录每标签页的 m3u8/mpd/mp4/m4s/webm/flv 及 Referer/UA/Cookie；分离音视频轨道（DASH/m4s）自动配对、显示画质（4K/1080P/480P）并优先高分辨率，ffmpeg 合并为 MP4；扫描在主世界运行，兼容画质解锁类油猴脚本；对提供 playurl 的站点可主动探测 qn=120 的高画质（账号有权限时）；异常视频响应直接报错 | ✅ |
| 站点抓取（CLI `grab`，0.13.0）：`lensing grab` 从起始页广度优先镜像静态站点，支持 `--depth/--accept/--reject/--min-size/--max-size/--any-host/--max-pages/--max-files` 等完整参数；0.18.0 的 Win32 GUI 抓取向导在 1.1 C#/WPF 桌面端未保留（桌面端暂无抓取界面） | ✅ |
| 自适应连接数（0.13.0；1.8.0 起上限 64）：`--threads-min/--threads-max`，从 `--threads-min` 个连接起步，每秒看一次吞吐：上一次加路后窗口吞吐提升 ≥12% 才继续加（1.8.11 起，队空即停），最多到 `--threads-max`（1–64）；固定 `-t` 行为不变 | ✅ |
| 多语言界面（0.14.0；1.2.21 起 17 种，1.2.28 起 19 种含趣味语言）：简体中文 / 繁體中文 / English / 한국어 / Tiếng Việt / ไทย / Bahasa Indonesia / हिन्दी / Türkçe / Nederlands / Français / Deutsch / Español / Italiano / Polski / Português / Русский / 文言 / 猫语，可跟随系统；设置里切换、重启生效；按钮/列宽按文字自适应 | ✅ |
| 紧凑工具栏 + 界面缩放（0.15.0）：横向图标+文字小按钮；设置可选跟随系统 / 100% / 125% / 150% | ✅ |
| 界面细节（1.2.25）：设置里的语言选择为独立弹层（鼠标移开不消失，选中 / 点开关 / Esc / 点外部才收起）；滚动条统一为 Windows 11「设置」同款细滚动条（3 px 圆条静止清晰可见，悬停/拖动加粗到 6 px，平滑滚动，无弹性回弹，无箭头） | ✅ |
| 多源镜像下载（0.20.0）：同一文件从多个镜像并发分段，分段按源轮转、失败重试换源；预检要求大小一致且内容一致（强 ETag 或头/中/尾抽样哈希，1.6.1）；CLI `--mirror`、API `mirror=`、GUI 镜像输入框，源统计可输出；镜像请求不带主链接凭据（1.7.0） | ✅ |
| FTP/FTPS（0.21.0）：`ftp://` 与隐式 TLS 的 `ftps://`，PASV、REST 断点续传、`--user` 或 URL 内嵌凭据、限速/进度/哈希；走系统 `curl.exe`（Schannel），单流下载 | ✅ |
| SOCKS5（0.21.0；1.4 起原生）：`--proxy socks5://[user:pass@]host:port`；HTTP(S) 由 .NET `SocketsHttpHandler` 原生支持（`socks5h://` 按 `socks5://`，域名由代理解析）；FTP 由系统 curl 走 SOCKS5 | ✅ |
| 外部提取器（1.1.17→1.2.0）：YouTube / X / Instagram / TikTok 等签名站点交给 yt-dlp（内置 `extractors\ytdlp.py` 包装器），视频+音频自动合并；API `/api/extract`；扩展悬浮按钮优先走外部提取，失败才回退页面嗅探；命令只来自设置/自动发现 | ✅ |
| 网盘分享解析（1.2.0 十家全实测）：粘贴夸克/UC/百度/阿里/115/123/迅雷/移动/天翼/蓝奏分享链接自动识别、提取码（`?pwd=` 或输入框）、文件勾选批量建任务、403 自动重解析；除蓝奏云公开分享免登录外，缺登录态时先弹内嵌 WebView2 登录窗口，登录一次 DPAPI 记住（设置里也能管理），扩展自动同步登录态；解析器是独立插件（协议见 [docs/netdisk.md](docs/netdisk.md)，模板 `resolvers/example.py`，仓库不包含各网盘私有解析器） | ✅ 十家 |
| 系统代理动态读取（1.2.0；1.8.11 绕过列表）：每次创建下载/探测连接重新读取 Windows 系统代理（`ProxyEnable`/`ProxyServer`）与 `HTTPS_PROXY` 等环境变量，Clash 等代理开关/切换/关闭不需要重启 Lensing；1.8.11 起尊重 `NO_PROXY`/`no_proxy` 与 Windows `ProxyOverride` 例外列表（域/子域/端口/`*`），网盘解析与换直链同样走配置的代理并复用带对应代理环境的常驻解析 worker | ✅ |
| 网盘文件管理（1.2.20）：主界面工具栏「网盘文件」按钮打开与主界面同风格（Fluent 标题栏 / 圆角卡片 / 自绘列表与下拉框）的统一窗口，一个下拉框切换 阿里云盘 / 115 网盘 / 百度网盘 / 迅雷云盘 / 移动云盘 / 天翼云盘，查看目录、进入文件夹、勾选下载（保留原名）或删除（应用内 Fluent 二次确认框、移入网盘回收站）；工具栏「回收站」切换查看回收站里的文件（灰显 + 删除时间），可恢复所选、彻底删除、清空回收站（应用内红色危险确认框；百度网盘彻底删除由百度安全验证拦截时会弹窗说明并可一键打开百度网盘网页版）；1.2.12 起常驻解析器进程 + 目录短时缓存 + 本地即时更新 + 加载可打断，切换目录/服务明显更快；1.2.13 修复进入子目录后「上一级」仍置灰；1.2.14 支持鼠标中键删除行（文件视图移入回收站、回收站视图确认后彻底删除）；1.2.15 修复部分文件夹双击打不开（按双击所在行直接打开）+ 右键菜单（打开/下载所选/删除所选/恢复所选/彻底删除/清空回收站/刷新）+ Enter 打开、Backspace 上一级；1.2.16 右键菜单改用与主界面相同的 WPF-UI Fluent 菜单样式；1.2.17 网盘窗口改为非模态单实例（主界面开着时仍可点）并禁止最小化（不会缩没）；1.2.18 百度回收站也显示彻底删除/清空回收站并调用百度接口，被百度安全验证拦截时弹窗引导打开网页版；1.2.19 服务下拉只显示已登录的网盘（登录一个显示一个，未登录不占位，一个都没有时提示去登录）；1.2.20 托盘图标右键菜单改用与主界面相同的 WPF-UI Fluent 菜单（关窗口到托盘时也不再弹会压住菜单的系统气泡）；标题栏右侧带边框的「管理网盘登录」按钮；迅雷 OAuth 过期自动用 refresh_token 续期并 DPAPI 缓存 | ✅ 六家网盘 |
| 应用内网盘登录（1.1.31→1.2.0）：WebView2 登录窗口；百度校验 `BDUSS`、迅雷同时保存 Cookie 与 OAuth `Authorization`、移动云盘改用移动版登录页、天翼直达登录页；登录态只在 Windows DPAPI 本机保存 | ✅ |
| 扩展悬浮「Lensing」按钮（0.10→1.2.0）：在视频角上一键把当前页最佳媒体交给 Lensing；YouTube / X / Instagram / TikTok 等提取站点优先调用 yt-dlp（视频+音频合并，避免无声音的单轨直链/过期链接），失败才回退页面嗅探 | ✅ |
| 1.0 稳定性：每用户安装包/卸载项（1.1.36 起为 Inno Setup 7 向导）；任务、配置、状态文件（`.lensing/`）原子写；DPAPI 加密令牌/代理与 FTP 密码；跨进程文件名预留；`--auto-rename` | ✅ |
| 下载后处理（0.16.0；CLI `--post` / API `post=`）：`extract-audio / remux:mp4|mkv / transcode:mp4|mkv / archive / scan`；任务的后处理列表随状态库持久化（当前 WPF 界面未保留旧 Win32 GUI 的勾选界面） | ✅ |
| 版本检测与一键更新（0.8.0）：GitHub Release 检查、SHA256 校验、PowerShell 原位替换、重启；扩展版本不一致提示 | ✅ |
| 安全续传（0.9.0）：ETag/Last-Modified 记录与 `If-Range` 校验；1.6.1 起同地址续传要求强 ETag 或 Last-Modified 一致（变了退出码 2），1.8.6 起无匹配校验值时改为抽样比对已下字节、一致才续用（不一致再重下），所有主源分片带 `If-Range` 并校验 `206` ETag、中途换文件不合并，`--force` 始终从零重下 | ✅ |
| 限速、代理、Cookie（0.9.0）：`--limit` / `--proxy` / `--cookie`，GUI 与 API 同步支持；多连接合计严格不超限 | ✅ |
| 登录态下载（0.11.2）：扩展自动读取目标站点 Cookie（含 HttpOnly）交给本机；接管前 `/api/probe` 预检，失败保留浏览器下载 | ✅ |
| API 令牌（0.9.0）：`serve --token` / GUI 设置；扩展弹窗填同值令牌即可继续工作 | ✅ |
| 动态细分（0.9.0；1.7.0 在 C# 内核恢复）：队列见底且当前区间剩余 ≥1 MiB 时对半拆出后半段放回队列给空闲连接，缩短短板尾延迟（1.8.7 起仅多连接场景自拆，`-t 1` 不自拆，并新增空闲工作窃取）；`tests/bench_dynamic_split.py` 输出有/无对比（9 MiB、8 连接、1 MiB 分片、256 KiB/s/连接：约 8.0 s → 6.0 s）；`tests/bench_report.py` 输出基准矩阵 | ✅ |
| 网页悬浮浮条（0.10.0；0.10.1 起桌面程序未运行时会自动拉起）：视频角上悬浮「Lensing」按钮，一键把该标签页最佳嗅探流（含音视频配对）交给本机下载 | ✅ |
| 页面链接批量（0.10.0）：弹窗「列出链接」扫描当前页全部 http(s) 链接，文件类默认勾选，批量提交 | ✅ |
| 媒体批量勾选（1.8.0）：弹窗「页面媒体」每条与「视频 + 音频合并下载」配对项前都有复选框（默认全选，1.5 秒自动刷新后保留），「下载勾选 (n)」一次批量提交（单次最多 50 项，配对项已勾选时跳过其视频/音频单轨避免重复；每项仍带 Referer/UA/Cookie） | ✅ |
| 通配符批量（0.10.0）：`img_[001-200].png` 展开成 200 个任务（CLI：`lensing.exe "https://x/img_[001-200].png"`）；GUI 批量粘贴为一行一个直链，暂不支持通配符 | ✅ |
| 完成动作（0.10.0）：全部任务完成后关机/睡眠/运行命令（CLI `--on-complete shutdown|sleep|run:<命令>`；桌面端设置里仅保存该字段，暂无界面开关） | ✅ |
| HTTP/2 + IPv6（0.10.0）：HTTPS 上经 ALPN 协商 HTTP/2（服务器不支持时回退 HTTP/1.1），IPv6 回环实测；`--user user:pass` 支持 Basic/Digest/NTLM 登录 | ✅ |
| 桌面 GUI（0.4；0.4.2 起 Win11 风格重做；0.4.5 起显示扩展任务；0.5.0 持久化/详情/多选/批量/剩余时间）：工具条 + 任务列表 + 状态栏、圆角卡片/进度、托盘、内置 API | ✅ |
| Direct2D 渲染（0.11.0 实验，旧 Win32 GUI）：D2D/DWrite 自绘任务行/按钮/状态栏/提示卡（ClearType、抗锯齿圆角），D2D 不可用自动回退 GDI；PerMonitorV2 DPI | 已被 1.1 的 C# / WPF 界面取代（不再使用） |
| 状态库与诊断（1.6.0）：SQLite（WAL）状态库 `Lensing.db` 存放设置与任务（旧 `Lensing.ini` / `Lensing.tasks.json` 首次启动自动导入并保留为备份，schema 版本化迁移）；结构化日志 `app.log` + `Lensing.log.jsonl`（1 MB 轮转）；设置窗口「导出诊断包」/ `lensing diag` 一键导出脱敏诊断包 | ✅ |
| 可靠性加固（1.7.0）：空闲超时 30 s（等响应头 / 读数据都算，`LENSING_STALL_TIMEOUT` 可调）；404 等 4xx（408/429 除外）立即失败，429/503 按 `Retry-After` 等待；`lensing serve` 并发添加任务串行化（不丢任务不撞 ID）；镜像请求不带 Cookie / Authorization / URL 账号密码；扩展 / API 任务同样持久化；旧任务文件或 `Lensing.db` 损坏自愈；诊断包二次脱敏（1.6.1 起） | ✅ |
| 自动分类归档（1.8.0）：下载完成后按文件扩展名或来源站点域名自动移入下载目录下的分类子文件夹（默认关闭；设置 →「自动分类」，默认规则 Video / Audio / Programs / Archives / Documents / Images，可自定义「文件夹: 规则1, 规则2…」，支持 example.com / *.example.com 与首匹配优先；重名自动加 (n) 不覆盖；任务路径与状态库同步，下载后处理产物落在同一分类目录；CLI 独立下载不参与） | ✅ |
| 媒体自动转 MP4（1.8.0）：非 MP4 媒体（HLS 的 `.ts`、`.mkv`/`.flv`/`.mov`/`.webm` 等常见视频容器）下载完成后用 ffmpeg 无损换封装为同名 MP4（`-map 0 -c copy -movflags +faststart`）：设置 →「行为」全局开关 `AutoFinalizeMedia`（默认关闭），新建下载对话框逐任务勾选（`TaskItem.FinalizeMedia`：null 跟随全局），CLI `--finalize-mp4`；成功后任务输出路径/大小/SHA-256 改为 MP4 并删除原文件，重名自动加 (n)（`--force` 覆盖）；缺少 ffmpeg 或换封装失败时保留原文件并在备注提示，不影响任务成功；DASH 与配对合并本身已用 ffmpeg 输出 MP4 | ✅ |
| 外部提取器体验（1.8.0）：设置 →「连接」自动检测 yt-dlp（`LENSING_YTDLP` / 程序目录 `extractors\yt-dlp.exe` / PATH / `py -3 -m yt_dlp` / `python -m yt_dlp`），点「安装 / 更新 yt-dlp」一键下载官方 `yt-dlp.exe` 到程序目录（先校验能输出版本再替换，失败保留旧版）；新增不依赖 Python 的原生 yt-dlp 运行器（`YtDlp.cs`：`-J` 解析、优先直链 MP4、分离音视频配对、`--proxy` 透传）；常见失败给出中文提示（不支持链接 / 需要登录或人机验证 / 视频不可用 / 区域限制 / 403 / 网络代理）；CLI `lensing extractor [status|install]`；扩展悬浮按钮仍优先外部提取 | ✅ |
| 模型仓库下载（1.8.0）：HuggingFace（`huggingface.co` / `hf-mirror.com`，可带 `/tree/<rev>`）与 ModelScope（`modelscope.cn/models/...`）仓库链接 → 列出文件（大小 / SHA-256）→ 解析结果窗口多选入队（保留子目录）→ 每文件期望 SHA-256 校验（失败删除坏文件并报错；HF LFS 与 ModelScope 哈希，非 LFS 小文件无哈希）→ 镜像互备（HF 官方与 hf-mirror 主备切换；引擎兼容 ModelScope 的 `200 + Content-Range` 分段响应，可多连接/续传）；CLI `lensing repo <url> [--download] [--only <substr>] [--dir <path>] [--threads <n>]` | ✅ |
| 计划任务（1.8.0）：新建下载 → 高级选项可填「计划开始」（如 2026-12-20 09:00，留空立即）与「重复间隔（分钟，0=不重复）」；到点自动开始（应用没开时下次启动补跑），完成后按间隔自动再次排队并覆盖旧文件（周期重同步）；计划与间隔随任务存入 SQLite，重启保留；API `/api/download` 支持 `start_at`（Unix 秒或时间字符串）与 `repeat`（分钟，可为小数）；`lensing serve` 同样生效 | ✅ |
| 精简安装包（1.8.0）：可选 `Lensing-<版本>-setup-lite.exe`（本地构建约 5.3 MB；完整自包含版约 83 MB）；内含框架依赖版 `lensing-gui.exe` 与 `lensing.exe`（需 .NET 10 Desktop Runtime，约 55 MB）；安装时检测运行时（注册表 / `C:\Program Files\dotnet` / `DOTNET_ROOT`），缺失则提示并打开微软官方下载页；与完整版共用同一 AppId / 安装目录 / 数据，可随时用完整版覆盖升级；CI 同时构建并对两套安装包各跑一次冒烟 | ✅ |
| 并发受限自动降级（1.8.1）：服务器因限制并发返回 503/429 或主动断开（`An error occurred while sending the request.` / `The response ended prematurely.` 等）导致分片重试耗尽时，自动把连接数减半（8→4→2→1）并从已下载分片续传重试，备注 `Server refused concurrent connections (...); retrying with N connections`；Range 探测遇短暂 5xx/连接错误自动退避重试；错误保留完整异常链并在 503/429 时提示可能限流/限制并发；1.8.6 起只对 429/503 与连接重置/提前结束判为并发被拒（DNS 失败、端口拒连不误降），降级重试恢复调用方参数且累计统计全部轮次耗时 | ✅ |
| 下载凭据隔离（1.8.2）：网盘解析器的登录态若为 JSON（如迅雷 `{"cookie","authorization","refresh_token"}`），任务创建/读取/保存与发包前只提取内层 `cookie` 作为 Cookie 头，不再把整段 JSON（含 access/refresh token）当 Cookie 发给下载服务器或存库；重新解析仍用 DPAPI 保护的 `ResolveCookie` | ✅ |
| 直链过期刷新与空间回收（1.8.3）：403 自动重新解析失败时保留原错误并附上解析器原因（如迅雷云盘空间不足、登录过期）；重新解析拿到新转存副本时自动清理旧副本；移除任务时异步清理其临时转存副本，避免孤儿副本占满网盘空间；配套本地解析器优先复用已转存副本换新直链（不重复转存） | ✅ |
| 百分比实时刷新（1.8.4）：任务列表右侧百分比文字随已下载大小/总大小变化实时更新（此前只在状态切换时刷新，续传后会停在旧的 2%/3%） | ✅ |
| 百分比不提前到 100%（1.8.5）：下载中百分比向下取整且最多显示 99%，只有任务真正完成（State=Done）才显示 100%——修复 99.5% 以上被四舍五入成 100% 但仍在下载/收尾 | ✅ |
| 分片一致性与续传底线（1.8.6）：主源所有分片带 `If-Range`（强 ETag 或 Last-Modified）且 `206` 校验响应强 ETag，下载中途换同尺寸文件立即以退出码 2 中止、绝不合并新旧字节；`--force` 真正丢弃 HTTP/HLS/DASH 旧分片重下；无匹配强校验器时改为抽样比对已下字节、一致才续传；`--retries N` 严格 N+1 次请求且滴流字节不能无限重置重试，磁盘写入失败/416 快速失败；内置「网盘文件」窗口任务支持 403 自动重取直链，「清除已完成」清理已取消任务的网盘临时副本；压缩兜底只打包输入单文件 | ✅ |
| 分片与尾巴提速（1.8.7）：浏览器扩展默认分片从固定 1 MiB 改为「自动」（含老用户默认 1024 KiB 设置一次性幂等迁移、迁移后手动改选 1 MiB 仍保留；弹窗补「自动」选项）；空闲 worker 真·工作窃取（队列空时从在途慢片的未下剩余区间后半段切出新分片文件给空闲连接下载，原分片边界与已预留游标在同锁内收缩、写盘前预留字节、合并按声明长度限长读取；新分片随机后缀文件名、先落盘 state.json WAL 快照再建文件、续传启动清理孤儿分片文件）；自研慢连接看门狗（滑窗速度对照 + 绝对下限，只取消慢连接自身令牌并从已落盘偏移断点重连，带整体限速保护、每片次数/冷却/单轮上限；用户主动 `--limit` 限速时关闭）；`-t 1` 不再自拆；拆分状态快照移出工作锁写盘（布局变更先落盘） | ✅ |
| 跳转安全与非 Range 重试（1.8.8）：手动跟随 301/302/303/307/308（≤10 跳、仅 http/https），手动 Cookie/Authorization/URL userinfo 仅发往与原始 URL 同主机地址，跨域自动剥离，各跳 `Set-Cookie` 由共享 `CookieContainer` 按域规则携带，`--user` 凭据绑定原始源站 URI；分片默认直连最终 URL `probe.FinalUrl`（失败重试可回退 `o.Url`），不再每个分片重走源站 302；不支持 Range/chunked 的单流下载按 `--retries` 做任务内有界重试（断流/超时/5xx/408/429/503 与 `Retry-After` 生效，4xx 与磁盘错误快失败），写盘同时流内算 SHA-256 免二次读盘 | ✅ |
| DASH/HLS 分片可靠性（1.8.9）：DASH 支持 `SegmentTimeline` `r="-1"`（到下一个 `S@t` 或 Period 结束精确展开）、duration 模式 `$Time$` 与 `presentationTimeOffset`、`SegmentList` 的 `Initialization@range` 与单字节 `mediaRange`、`SegmentBase` on-demand（只拉 `indexRange` 解析 `sidx` 区间与 init 区间，不整文件下载）；分片每次 `ReadAsync` 独立过空闲看门狗流式写 `.tmp`（不再把整片缓冲进内存，活跃慢流不被误当整片超时掐断），`init` 先拉先校验；实时上报 `Fraction`/估算 `Total`/`Speed`/`Eta`/`OutputPath`；DASH/HLS 分片统一 4xx（除 408）快失败、429/503 与 `Retry-After`、严格 `o.Retries` 预算内失败排回队尾重试（健康分片优先且不超 N+1 次请求预算）；HLS 分片尊重 `--retries`、Range 校验 `206`/`Content-Range`（忽略 Range 回 200 读头即拒）、未加密直落盘与 AES 本地流式解密、`Speed` 实时刷新；DASH sidecar 指纹忽略签名 query 含路径/Range、按预期长度与 `sizes.txt` 校验缓存、输出名走 `ReserveOutput` 防同名互毁，取消/移除清理 DASH 临时目录，拼接内联哈希免二次整读 | ✅ |
| HTTP/2 流窗口与多 TCP 池（1.8.10）：`InitialHttp2StreamWindowSize` 默认从 64 KiB 提到 **1 MiB**（高 RTT 下不加 TCP 连接数也提速，实测 WAN RTT 40ms 下 1 条 h2 TCP 提速 1.82×；HTTP/1.1 不受影响）；新增可控 HTTP/2 多 TCP 池（K 个独立 `HttpClient` 各自精确池化 1 条 h2 TCP，避开单开 `EnableMultipleHttp2Connections` 不可控的问题）：`--http2-pool auto|off|N` 与 `--http2-window-kib`；`auto` 默认在 HTTP/2 + 线程 ≥4 + 文件 ≥16 MiB + 剩余分片 ≥4 + 无整体限速时开启 K=`clamp(threads/2,2,4)`（最多 4 条 TCP），单 TCP 限速场景实测比单路多路复用快约 **3.9 倍**（16 MiB 4 MiB/s 每 TCP 限速下 1.03s vs 4.02s），显式 `N`（2–16）绕过文件大小/限速软限制并按线程与分片数封顶；所有池客户端共享 Cookie 容器/请求头、`If-Range` 与安全 302，取消无残留连接；非 HTTP/2 或 `off` 完全保持原逻辑 | ✅ |
| 边界正确性与收尾加固（1.8.11）：Pair 暂停/音轨失败保留已下完视频轨与半截分片（固定 `.lensing-pair` 指纹缓存、完成轨道 `.done` 校验复用 0 重下）、`Clone` 补齐鉴权与线程/HTTP2 参数、无 ffmpeg 回退按视频真实容器后缀保存（WebM 不伪装 `.mp4`）并复用哈希；代理尊重 `NO_PROXY`/`ProxyOverride`；401 也自动重取直链且最多 2 次有界刷新防刷接口（路径含裸 `403` 不误触）；解析器统一走配置代理且带代理时也复用常驻 `--worker`；`--expect-sha256` 先验再后处理、不符删坏文件与缓存、多文件明确拒绝；运行中 `Remove` 在 worker 退出后兜底清缓存无孤儿目录；合并前查目标盘剩余空间（不足保留分片提示腾出空间续传）、免强制物理写穿刷盘、实时显示 `正在合并 x%`；自适应仅在边际吞吐提升 ≥12% 时继续加路；FTP 密码改 `curl -K -` 走 stdin（不暴露命令行、引号反斜杠正确转义）且实时上报速度/ETA | ✅ |
| PDF 嗅探与下载（1.8.12）：`webRequest` 覆盖 `main_frame`（直接标签页/内置 PDF 阅读器）、`sub_frame`（iframe）、`object`、`xmlhttprequest`；`application/pdf`（含无后缀下载端点）与 `.pdf`+octet-stream 识别，排除 HTML 登录页/404/query 诱饵/微型埋点响应；`#page=N` 翻页不清列表；自动扫描页内 `.pdf`/`type`/`download` 链接与 `<embed>/<iframe>/<object>`，内置阅读器禁注入时以当前标签 URL 兜底；弹窗显示 PDF 徽标与真实 `.pdf` 文件名（保留 Cookie/Referer），批量勾选、页面链接、右键与纯 PDF 页悬浮按钮均可一键交 Lensing 下载 | ✅ |

## 安装与运行

**桌面应用（1.8.12）：** Windows 10/11 x64。发布包里的 `lensing-gui.exe` 是 .NET 10 自包含单文件，**不需要安装 .NET**。源码构建需要 .NET 10 SDK：

```powershell
dotnet publish app/Lensing.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -o dist/app-1.8.12
# 日常使用：直接双击 dist\app-1.8.12\lensing-gui.exe
# 或运行 Releases 里的 Lensing-1.8.12-setup.exe（Inno Setup 每用户安装，无需管理员权限）
```

**命令行（CLI，C# / .NET 10）：** 与桌面端共用 `Lensing.Core` 内核，由 `app/Lensing.Cli` 构建成自包含单文件 `lensing.exe`（不需要另装 .NET）；HTTP(S) 走 .NET `SocketsHttpHandler`（SOCKS5 由它原生支持），FTP/FTPS 交给 Windows 自带的 `curl.exe`。分离音视频合并需要可选的 [ffmpeg](https://ffmpeg.org/)（`ffmpeg.exe` 在 PATH 或设置 `LENSING_FFMPEG`）；没有 ffmpeg 也能下载，只是视频与音频分开保存。

```powershell
# 构建 CLI（在项目根目录，产物 dist\cli-1.4.0\lensing.exe）
dotnet publish app/Lensing.Cli -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -o dist/cli-1.4.0
```

```bash
# 基本用法
./lensing.exe <url> [-o 输出文件] [-t 连接数] [-c 分片KiB] [--retries n]
                    [--limit KiB/s] [--proxy host:port] [--cookie "a=b"]
                    [--expect-sha256 hex] [-f] [-q]

# 基本用法
./lensing.exe <url> [-o 输出文件] [-t 连接数] [-c 分片KiB] [--retries n]
                    [--limit KiB/s] [--proxy host:port] [--cookie "a=b"]

# 示例：8 连接、每片 512 KiB 下载
./lensing.exe https://example.com/big.iso -o big.iso -t 8 -c 512 -q

# 限速 2 MiB/s，走本地代理，并带上站点 Cookie
./lensing.exe https://example.com/big.iso --limit 2048 --proxy 127.0.0.1:7890 \
               --cookie "SESSID=abc; theme=dark"

# 自适应连接数：从 1 个连接起步，按吞吐最多加到 8 个
./lensing.exe https://example.com/big.iso -o big.iso --threads-min 1 --threads-max 8

# HLS 下载完成后自动无损转成 MP4（失败时保留原 .ts 并提示）
./lensing.exe https://example.com/video/index.m3u8 -o video.ts --finalize-mp4

# 整站抓取：同站 2 层，只抓 zip/bin，8 KiB 以下的跳过，镜像到 dl/
./lensing.exe grab https://example.com/downloads/ --depth 2 --accept zip,bin \
               --min-size 8K --dir dl

# 中断后继续：重新执行完全相同的命令即可
./lensing.exe https://example.com/big.iso -o big.iso -t 8 -c 512

# 需要登录/防盗链的站点：附加请求头（可重复）
./lensing.exe https://example.com/big.iso --header "Referer: https://example.com/" --header "User-Agent: Mozilla/5.0"

# 检查更新 / 一键更新（Windows）
./lensing.exe --check-update
./lensing.exe --update

# 外部提取器（yt-dlp）：查看状态 / 一键安装或更新官方 yt-dlp.exe
./lensing.exe extractor status
./lensing.exe extractor install

# 模型仓库（HuggingFace / ModelScope）：列出文件 / 批量下载并校验 SHA-256
./lensing.exe repo https://huggingface.co/sshleifer/tiny-gpt2
./lensing.exe repo https://huggingface.co/sshleifer/tiny-gpt2 --download --dir models

# 浏览器接管（0.2）：先启动本地 API，再在 Edge/Chrome 加载 browser-extension/
./lensing.exe serve --port 8765 --dir D:\Downloads\Lensing

# 可选的 serve 级默认值：所有 API 任务限速 / 走代理 / 要求访问令牌
./lensing.exe serve --limit 4096 --proxy 127.0.0.1:7890 --token mySecret
```

分片默认自动（CLI、GUI、浏览器扩展自 1.8.7 起默认一致）：按文件大小与连接数取整（至少 256 KiB，约 `4×连接数` 片，最多 4096 片）；`-c <KiB>` 可固定分片
（如 `-c 512`）。自动分片续传时会沿用 `<输出>.lensing/` 里的旧分片布局，不会改变；`--threads-min/--threads-max`
从 `--threads-min` 个连接起步，每秒看一次总速度，有进展就再加一路（最多到 `--threads-max`）。

退出码：`0` 成功，`1` 本地错误，`2` 输出/状态冲突（加 `--force`），`3` 哈希不匹配，`5` 网络/服务器错误，`6` 媒体协议/分片错误（HLS/DASH 解析或分片失败），`130` 被中断（重跑可续传）。

## 桌面应用（C# / .NET 10 + WPF）

1.1 起桌面端用 **C# / WPF（WPF-UI Fluent）** 重写，1.5.0 起基于 **.NET 10 LTS**，下载内核也是托管实现；`lensing-gui.exe` 是自包含单文件，双击即可，不需要安装 .NET。1.2.0 在此基础上补齐十家网盘解析、系统代理动态读取与扩展外部提取，旧版 C++ GUI 已由它取代。

![GUI 主界面](docs/screenshots/gui-main.png)

![新建下载](docs/screenshots/gui-add.png)

![设置界面](docs/screenshots/gui-settings.png)

内置 19 种界面语言，除常见语言外还有「文言」「猫语」两种趣味语言（1.2.28 起），切换并重启后整个界面随之变化：

![猫语界面](docs/screenshots/gui-lol.png)

![文言界面](docs/screenshots/gui-lzh.png)

- **新建下载**：一行一个链接（可批量）、保存目录、文件名、连接数（1–64）、Referer / Cookie / 镜像；勾选「覆盖同名文件」可关闭自动改名。
- **任务列表**：状态图标、文件名、进度条、大小/速度/ETA、来源（扩展/本机）；搜索与「全部 / 进行中 / 已完成」筛选。
- **任务操作**：暂停/继续/取消/重试、打开文件/文件夹、复制链接/SHA-256、移除或移除并删除文件；更多操作在行尾「…」菜单。
- **统一队列**：设置里的「同时下载任务数」同时约束桌面与扩展任务，多出的任务排队，结束自动补位。
- **计划任务**：新建下载 → 高级选项填「计划开始」与「重复间隔（分钟）」（0 = 不重复），到点自动开始、完成后按间隔重跑并覆盖旧文件（周期性同步）；计划时间与间隔随任务持久化，重启不丢；API 可用 `start_at` / `repeat` 参数。
- **自动分类**：设置 →「自动分类」开启后，已完成的任务按扩展名或来源站点域名归入下载目录下的子文件夹（默认 Video / Audio / Programs / Archives / Documents / Images，可自定义规则）；同名文件自动改为「名称 (1)」不覆盖，任务列表与状态库里的路径随文件移动同步更新，后处理产物（转码/归档/提取音轨）也落在同一分类目录。默认关闭；CLI 独立下载不参与。
- **媒体自动转 MP4**：设置 →「行为」勾选（或新建下载对话框里按任务勾选，初始值来自全局设置、只作用于当前任务）后，下载完成的 `.ts`/`.mkv`/`.flv`/`.mov`/`.webm` 等非 MP4 媒体用 ffmpeg 无损换封装为同名 MP4，任务输出路径、大小与 SHA-256 改为 MP4，原文件成功后删除；发 `--finalize-mp4`（CLI）同理。DASH 与配对合并本来就由 ffmpeg 直接输出 MP4；缺少 ffmpeg 或失败时保留原文件并在任务备注提示。
- **托盘与单实例**：关闭默认进托盘；托盘菜单可新建、全部暂停/开始与退出；重复启动只激活已运行窗口，不会覆盖配置。
- **剪贴板监听**：开启后复制 http(s) 链接会自动建任务并在托盘提示（默认关闭）。
- **本地 API**：新应用内直接监听 `127.0.0.1:8765`（端口/令牌可改），扩展无需再启动 `serve`；native host 会自动拉起或激活窗口。
- **配对下载**：扩展传来的视频/音频分离流会同时下载；检测到 ffmpeg 时合并为 MP4，否则保留视频并把音频另存。
- **数据**：设置、任务与网盘登录态保存在 exe 同目录的 SQLite 状态库 `Lensing.db`（WAL 模式，schema 版本化迁移）；令牌、带账号代理、Cookie 与任务密码仍用 Windows DPAPI 加密（库里只有密文）。首次启动会把旧 `Lensing.ini` / `Lensing.tasks.json`（以及更早的 `Lensing.tasks` / `TurboGet.tasks`）一次性自动导入，原文件保留为备份。1.7.0 起浏览器扩展 / API 发来的任务与桌面任务一样持久化（重启后以暂停状态保留，来源标记仍为「扩展」）；无界面的 `lensing.exe serve` 不读写桌面任务库。
- **日志与诊断**：运行日志同时写可读的 `app.log` 与结构化的 `Lensing.log.jsonl`（每条带时间/级别/类别/消息/异常堆栈，1 MB 轮转保留 `.1`）。设置窗口「数据与诊断」→「导出诊断包」生成 `Lensing-diagnostics-<版本>-<时间>.zip`（版本、运行环境、脱敏设置、脱敏任务列表、数据库自检 `PRAGMA integrity_check`、最近日志）；会自动隐藏令牌、Cookie、密码、代理账号与 URL 查询参数，并把用户目录缩写成 `%USERPROFILE%`。命令行等价：`lensing.exe diag [-o <zip>]`。
- **能力边界**：HTTP(S) 分段、HLS（含 AES-128）、配对合并与网盘分享链接解析在 GUI 内完成；FTP/FTPS、DASH 与站点抓取仍用 `lensing.exe` CLI。

> 说明：下文 0.x–1.0 章节保留了历史功能与 CLI 用法；1.1+ 桌面端已内置网盘解析、外部提取器、多语言界面等现代功能，个别旧版 GUI 专属功能（如完成后动作、逐任务后处理勾选）仍以 `lensing.exe` CLI / 本地 API 为准。

## 网盘分享解析（1.2.0）

桌面端粘贴分享链接即可识别网盘并解析，解析结果里勾选文件后批量下载；下载直链过期/403 会自动重新解析。各网盘接口、登录要求与限制详见 [docs/netdisk.md](docs/netdisk.md)。

| 网盘 | 分享列表 | 下载直链 | 备注 |
| :--- | :--- | :--- | :--- |
| 夸克 / UC | 匿名可读 | 需登录 Cookie | 提取码、文件夹递归、分页 |
| 123 云盘 | 匿名可读 | 小文件匿名；大文件/风控分享需登录 | 提取码、文件夹递归 |
| 阿里云盘 | 匿名可读 | 登录后转存到本人云盘再换直链，下载完成自动清理副本 | `refresh_token` 自动续期，失效需重登 |
| 115 网盘 | 匿名可读 | 需登录 Cookie | 大文件可能要求云盘有足够空间 |
| 百度网盘 | 匿名可读 | 需登录（`BDUSS` 等） | `share/tplconfig` 取签名；大文件/额度受网页端限制会明确提示 |
| 迅雷云盘 | 匿名可读 | 普通文件匿名直链；压缩包等登录后自动转存、按需改名、下载后清理 | 应用内登录同时保存 Cookie 与 `Authorization` |
| 移动云盘（139） | 匿名可读 | 需登录 Cookie（`authorization` + `mcloud-sign`） | 应用内登录用移动版登录页 |
| 天翼云盘 | 匿名可读 | 需登录 Cookie（`getFileDownloadUrl.action`） | 登录态绑定出口 IP，解析器优先直连 |
| 蓝奏云 | 匿名可读 | **免登录** | 单文件 / 提取码 / 文件夹分页；本地解 `acw_sc__v2` 挑战 |

> 仓库不包含各网盘的私有解析器脚本：Lensing 只负责识别链接、应用内登录/登录库与调用外部解析器（协议 v1，见 [docs/netdisk.md](docs/netdisk.md) 与模板 `resolvers/example.py`）。已发布的安装包/便携包里不含 `resolvers
esolve.py`；需要自备可信的本地解析器并放到程序目录的 `resolvers\` 下（或在设置 → 连接 → 网盘解析器命令里配置）。

## 下载与 SmartScreen

**安装版（推荐）**：运行 `Lensing-1.8.12-setup.exe`，Inno Setup 现代向导，左侧为 Lensing 品牌插画；安装路径可修改，默认 `%LOCALAPPDATA%\Programs\Lensing`，无需管理员权限。「创建快捷方式」页可勾选桌面快捷方式（默认不勾）和开始菜单快捷方式（默认勾选）。「浏览器集成」默认勾选：把随包的 Lensing 下载接管扩展装进 Microsoft Edge 与 Google Chrome（每用户外部扩展注册，不用开开发者模式；重启浏览器后在扩展页把开关打开一次即可）。完成页可直接运行 Lensing。设置/任务保存在安装目录，升级覆盖程序但保留数据。静默安装：`Lensing-1.8.12-setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=D:\Tools\Lensing /TASKS=startmenuicon,browserext`（`/TASKS=` 列出要勾选的项，没列出的不勾选；桌面快捷方式是 `desktopicon`）。升级时沿用上次的勾选。**1.2.23 的安装包**在升级时会自动取消「浏览器集成」并移除扩展注册；扩展因此丢失的，装 1.3.1 时请在向导里重新勾选一次，静默安装请带上面的 `/TASKS=`。

**便携版**：`Lensing-1.8.12-win64.zip` 解压即用。

**精简版（可选）**：如果不想下载约 83 MB 的完整安装包，可以用 `Lensing-1.8.12-setup-lite.exe`（约 5–6 MB）。它包含框架依赖版的桌面程序与命令行（功能相同），但需要本机装有 **.NET 10 Desktop Runtime**（约 55 MB，微软官方免费）；安装器检测不到运行时会提示并打开官方下载页，装好运行时后重新运行安装包即可。精简版与完整版共用同一安装目录与数据，之后随时可以用完整安装包覆盖升级，不需要先卸载。

发布包目前未使用商业代码签名证书；Lensing 正在申请 SignPath Foundation 的免费开源代码签名（Free code signing provided by SignPath.io, certificate by SignPath Foundation）。审核与 CI 接入完成前，从浏览器下载后 Windows 仍可能提示“已保护你的电脑”。先解除锁定，再运行/解压：

```powershell
Unblock-File .\Lensing-1.8.12-setup.exe
# 或右键文件 → 属性 → 勾选“解除锁定” → 确定
Get-FileHash .\Lensing-1.8.12-setup.exe -Algorithm SHA256   # 与 Release 的 SHA256SUMS.txt 对照
Get-FileHash .\Lensing-1.8.12-win64.zip -Algorithm SHA256
```

为什么没签名、自签名为什么没用、拿到证书后如何签：见 [docs/signing.md](docs/signing.md)、[docs/signpath.md](docs/signpath.md) 与根目录 `sign.ps1`。结论：SmartScreen 只认受信任 CA 的证书且需要声誉；EV 可即时建立信誉，OV 需要下载量积累，自签名无效。隐私说明见 [docs/privacy.md](docs/privacy.md)，签名政策见 [docs/code-signing-policy.md](docs/code-signing-policy.md)。

## 浏览器接管（0.2 新增）

```text
 Edge / Chrome 扩展 browser-extension/
   右键菜单 / 弹窗 / 下载接管(chrome.downloads)
        |  GET http://127.0.0.1:8765/api/download?url=...
        v
 lensing-gui.exe 内置 API（1.1，默认开启；纯 CLI 时用 lensing.exe serve）
   任务队列 + 托管分段引擎（--dir 对应保存目录）
   进度回调 / 暂停 / 取消 / SHA-256
        v
   HTTP(S) 分段 / HLS / 配对合并
```

**用法：**

1. 直接运行 `lensing-gui.exe`，默认监听 `127.0.0.1:8765`（设置里可关/改端口与令牌）；无桌面环境时用 `lensing.exe serve --port 8765 --dir D:\Downloads\Lensing`
2. 安装扩展：
   - **安装版会顺带装好**：安装向导「浏览器集成」默认勾选，会把随包的扩展解出到安装目录的 `extension\`（签名的 `Lensing.crx` + 解包版 `unpacked\`），并写入 Edge / Chrome 的每用户外部扩展注册（`HKCU\Software\Microsoft\Edge\Extensions\<id>`、`HKCU\Software\Google\Chrome\Extensions\<id>`，无需管理员权限）；卸载时自动清理。完成页还可直接勾选「重启后打开 Edge / Chrome 扩展页」。重启浏览器后在扩展页「来自其他源」里把「Lensing 下载接管」的开关打开一次即可（Chrome / Edge 要求用户亲自确认非商店扩展，安装包不能代为静默启用）。**注意**：2026-12 的 Edge 159 起，外部注册的非商店扩展会显示「此扩展不是来自任何已知来源」且开关变灰、无法在扩展页启用——此时请改用下一项的开发者模式方式，加载安装目录里的 `extension\unpacked\`（或仓库的 `browser-extension/`）；
   - 商店上架材料已准备（[docs/store](docs/store/README.md)），审核通过后可从 Edge Add-ons / Chrome Web Store 安装（上架后外部注册可改用商店 `update_url`，连那一次开关都不需要）；
   - 免安装包或想自己加载：Edge 打开 `edge://extensions` → 开发人员模式 → 加载解压缩的扩展 → 选 `browser-extension/`（Chrome 用 `chrome://extensions`，步骤相同）；或把 `Lensing-extension.crx`（便携包附带）拖进扩展页；
   - 商店上传包：`dist/Lensing-extension-<version>.zip`（`py scripts/build_extension_zip.py` 生成）；自托管安装用 CRX 由 `py -3 scripts/build_extension_crx.py` 生成到 `installer/ext/Lensing.crx`（需要仓库外的私钥）
3. 面板里粘贴 URL 或直接右键链接/媒体；打开「接管浏览器下载」后，浏览器新建的 http(s) 下载会自动转给 Lensing（浏览器下载条目会消失，进度看工具栏图标的任务角标或弹窗；同一链接重复点击不会重复建任务）。0.11.2 起扩展提交时会自动带上目标站点在本机的 Cookie（含页面脚本看不到的 HttpOnly 登录态），GitHub `settings/...` 这类私有链接无需手工复制 Cookie；接管前会先用同样的 Cookie 调 `/api/probe` 预检，探测失败就保留浏览器原下载并提示原因，不再出现「取消后才发现下载不了」

4. 网页视频角上的悬浮「Lensing」按钮：YouTube / X / Instagram / TikTok 等提取站点会调用 yt-dlp 外部提取（视频+音频合并成完整 MP4，避免抓到无声音的单轨直链）；其他站点提交当前标签页嗅探到的最佳媒体（混合页优先视频、纯 PDF 页可选 PDF）。
5. **下载 PDF（1.8.12）**：无论是直接把 PDF 拖进/链接到浏览器标签页打开（含内置 PDF 阅读器，翻页 `#page=N` 不会丢列表）、网页里嵌的 iframe/embed PDF，还是页面上还没点的「样章下载」PDF 链接，打开扩展弹窗在「页面媒体与 PDF」里勾选后点「下载勾选」（或单条「交给 Lensing」）即可多连接下载并保留原站 Cookie/Referer 与 `.pdf` 文件名；也可右键 PDF 链接选「用 Lensing 下载此链接」，或在「页面链接」里批量勾选下载。

**控制 API（GET，参数 URL 编码）：**

| 端点 | 作用 |
| :--- | :--- |
| `/api/ping` | 服务状态与版本 |
| `/api/probe?url=...&header=K:V&cookie=...` | 只探测目标（状态/大小/Range 支持），不建任务；接管前预检用 |
| `/api/download?url=...&threads=&chunk=&force=&output=&header=K:V&cookie=...&mirror=...&audio=...` | 新建任务（`header`/`mirror` 可重复；`cookie` 为 Cookie 头的便捷写法；`audio` 为配对音频轨） |
| `/api/tasks` | 任务列表（状态、进度、哈希、输出路径） |
| `/api/tasks/<id>` | 单个任务详情 |
| `/api/tasks/<id>/pause` | 暂停并保留断点 |
| `/api/tasks/<id>/cancel` | 取消并清理该任务的未完成临时分片 |
| `/api/tasks/<id>/resume` | 暂停/失败的任务重新排队，按分片续传 |

**API 安全（1.1）：**

- 只监听 `127.0.0.1`，并校验 `Host` 必须是 `127.0.0.1` / `localhost` / `[::1]`；伪造域名（DNS rebinding）一律 403
- 带 `Origin` 的浏览器请求只接受本扩展的固定 ID 与 `localhost`；普通网页的 `Origin` 一律 403，网页脚本无法借浏览器向本机 API 下单
- 允许的请求返回 `Access-Control-Allow-Origin: *` 并支持私网预检；因为 Origin 白名单在服务端强制执行，且 API 不依赖 Cookie 鉴权，`*` 不会扩大实际访问面
- 请求行与 URL 有长度上限，拒绝请求体；`header`/`cookie` 过滤控制字符与 CRLF，`output` 只取文件名并固定在下载目录内，避免头注入与路径穿越
- 设置里的 API 令牌仍是最强保护（扩展与桌面填同一个令牌）；公共或共享电脑上建议设置。无 Origin 的本地工具（curl、脚本）可直接调用

扩展的安装与限制见 [browser-extension/README.md](browser-extension/README.md)。

## 界面语言（0.14.0 新增）

设置 →「界面语言」可选 **跟随系统 / 简体中文 / 繁體中文 / English / 한국어 / Tiếng Việt / ไทย / Bahasa Indonesia / हिन्दी / Türkçe / Nederlands / Français / Deutsch / Español / Italiano / Polski / Português / Русский / 文言 / 猫语**（19 种，最后两种是趣味语言）。选择立即作用于主窗口、菜单、列表头、托盘与提示，已打开的对话框在下次打开时更新；选择写入 `Lensing.ini` 的 `lang=`（`auto` 跟随 Windows 显示语言）。

- 字符串以中文源串为键：英文表在 `app/Lensing.App/Loc.cs`，其余语言的翻译在 `scripts/loc_src/<code>.txt`（每行一条，顺序与英文表一致），`py -3 scripts/gen_loc.py` 生成 `Localization/LocTables.*.cs` 并校验行数与 `{0}` 占位符；新增语言补一份 260 行的文本并在 `Loc.Choices` 与 `gen_loc.py` 注册即可
- 缺项自动回退英文，再回退中文；工具条按钮与列表列宽按实际文字测量，长语言不会被省略号截断
- 暂不含阿拉伯语/希伯来语等 RTL 语言（需要镜像布局）；CLI 输出不随此设置变化

## 下载后处理（0.16.0 新增；CLI `--post` / API `post=`）

下载成功后可以链式执行后处理动作（CLI `--post` 可重复；API 用 `post=` 参数；任务的后处理列表随 SQLite 状态库持久化）。当前 WPF 桌面端界面没有后处理勾选或全局默认（旧 Win32 GUI 的逐任务勾选未在新界面保留），桌面端任务需经本地 API 的 `post=` 指定。

| 动作 | 作用 |
| :--- | :--- |
| `extract-audio` | 提取音轨为 `<名称>.m4a`；复制失败时自动回落 AAC 192k |
| `remux:mp4` / `remux:mkv` | 无损换封装为 mp4/mkv |
| `transcode:mp4` / `transcode:mkv` | 转码为 H.264 CRF23 + AAC 192k，输出 `<名称>.transcoded.<ext>` |
| `archive` | 生成 `<文件>.zip`（优先 Windows `tar.exe`，失败/超时或 `LENSING_NO_TAR=1` 时用内置 .NET 压缩兜底且只打包输入单文件，1.8.6 起） |
| `scan` | Windows Defender 扫描该文件（MpCmdRun；找不到时跳过并提示） |

例子：`lensing.exe <url> --post extract-audio --post archive`。后处理失败不会把下载标成失败，只在任务备注/CLI 中给出警告；已有产物默认跳过，`--force` 可覆盖。API 见 `post=` 参数；桌面端任务列表/详情会显示后处理备注。

## 整站抓取（CLI `grab`，0.13.0）

> 0.18.0 的 Win32 GUI「站点抓取」向导（深度/类型/大小上限、扫描进度、暂停继续、任务持久化）随 1.1 的 C# / WPF 桌面端重写没有保留，当前桌面端不提供抓取界面；请使用下面的 CLI `lensing grab`（规则与目录镜像一致）。

命令行 `lensing grab <url>` 从起始页开始广度优先爬取静态 HTML（只解析 `href/src`，不执行 JavaScript），把匹配规则的文件镜像到 `<dir>/<主机>/<URL 路径>`：

| 参数 | 作用 |
| :--- | :--- |
| `--depth <n>` | HTML 页面跟进层数（默认 1；0 = 只抓起始页里的文件） |
| `--accept <ext,..\|*>` | 允许的扩展名；默认归档/音视频/文档；`*` = 除 HTML 外全部 |
| `--reject <ext,..>` | 排除的扩展名（优先于 accept） |
| `--min-size` / `--max-size` | 先探测大小再过滤（支持 `K`/`M`/`G` 后缀） |
| `--max-pages` / `--max-files` | 页面与文件数量上限（默认 100 / 200） |
| `--any-host` | 允许跟到其它主机（默认只抓同站） |
| `--dir <path>` | 输出根目录（默认当前目录） |

下载选项（`-t`、`--retries`、`--limit`、`--proxy`、`--cookie`、`--header`、`--user`、`-f`）同样适用于抓取：页面和文件请求都带 Cookie/UA，文件默认带来源页 Referer；每个文件仍用多连接引擎（HLS/DASH 链接也会被自动识别）。已有文件默认跳过，存在 `.tgstate` 时继续断点续传。

例子：`lensing grab https://example.com/docs/ --depth 2 --accept pdf,zip --max-files 50 --dir D:\Downloads\site`

限制：只适合服务端渲染的静态站点；单页应用/登录后由 JS 生成的链接抓不到；一次下载一个文件（`-t` 给每个文件多连接），大规模镜像会比较慢。

## 多源镜像下载（0.20.0 新增）

同一个文件有多个下载地址（镜像/CDN）时，可以用 `--mirror` 把它们一起用上，分段会分散到各个源：

```powershell
lensing.exe https://a.example.com/big.iso `
  --mirror https://b.example.com/big.iso `
  --mirror https://c.example.com/big.iso `
  -t 16 -c 512 -o big.iso
```

规则与实现：

- 主地址先探测；镜像必须**大小一致、支持 Range 且内容一致**（强 ETag 相同，或头/中/尾各 64 KiB 的分段 SHA-256 抽样一致），否则跳过并打印原因（unknown size / no range support / size mismatch / content mismatch）
- 分段按源轮转：第 n 个分片的初始源为 `n % 源数`（主链接排第一），重试一次换下一个源；单个源失败不会卡住其它分片
- 镜像请求匿名：不带主链接的 Cookie、`Authorization`、URL 里的 `user:pass`，也不带 `--user` 凭据；`If-Range` 只发给主地址（镜像 ETag 通常不同）
- 续传状态与分片文件保存在 `<输出>.lensing/`（`state.json` + `part-NNN.bin`）；1.6.1 起复用旧分段优先看强 ETag 或 Last-Modified 一致；1.8.6 起无匹配校验值时抽样比对一致后复用，`--force` 始终清空重下
- 结束时会打印 `Source stats: primary: N chunks / M reqs; mirror: ...;`，方便比较各源贡献

API 用可重复的 `mirror=` 参数；GUI 新建下载里的「镜像（可选，逗号分隔）」输入框同样生效，并随任务写入 `Lensing.db`。镜像只收到匿名请求（不带任务的 Cookie / Authorization / URL 账号密码）；仍只添加你信任的镜像。

## FTP/FTPS 与 SOCKS5（0.21.0 新增）

**FTP/FTPS** 直接用 URL 或 `--user`：

```powershell
lensing.exe ftp://user:pass@ftp.example.com/pub/big.iso -o big.iso
lensing.exe ftps://user:pass@ftp.example.com/pub/big.iso      # 隐式 TLS（通常 990）
lensing.exe ftp://ftp.example.com/pub/big.iso --user user:pass
```

- 被动模式（PASV/EPSV）、`SIZE` 探测总长、`REST` 断点续传、`--limit` 限速、完成后的 SHA-256 与普通任务一致；暂停/取消后继续会接着下，不会从头重来
- FTP 是单流协议，`-t/--threads` 对它无效（仍是一个连接）；GUI 任务列表、API、拖拽/粘贴都接受 `ftp(s)://`
- 复用 Windows 自带的 `curl.exe`（Schannel，Win10/11 系统目录内），不额外捆绑 TLS 库；系统找不到 curl 时任务会报 `curl.exe not found`
- `--proxy` 对 FTP 同样生效（HTTP 代理或 `socks5://` 均可，交给 curl）

**SOCKS5** 不改变下载引擎：

```powershell
lensing.exe https://example.com/big.iso --proxy socks5://127.0.0.1:1080
lensing.exe https://example.com/big.iso --proxy socks5h://user:pass@127.0.0.1:1080
```

- 1.4 起 HTTP(S) 由 .NET `SocketsHttpHandler` 原生支持 SOCKS5（旧版的本地 CONNECT 桥已随 C++ 实现退役）；`socks5h://` 按 `socks5://` 处理
- 域名交给代理解析，本机不做 DNS；只有代理服务器地址本身需要本机解析
- GUI 设置里的代理填 `socks5://[user:pass@]主机:端口`（改动需重启/重开任务），CLI `--proxy` 与 API `serve --proxy` 同样接受
- 测试注意：测试服务器在 127.0.0.1 上，走代理解析域名时用局域网 IP 拨测（见 `API download over SOCKS5 proxy (LAN IP)` 用例）
- 旧的 `host:port` / `http://host:port` 写法继续有效；HTTP/2（HTTPS ALPN，1.8.10 起默认 1 MiB 流窗口并支持 `--http2-pool` 多 TCP 池）、HLS/DASH、整站抓取、镜像下载都走同一套 HTTP 客户端

## 网盘分享链接（resolver 插件，2026-12 新增）

核心只下载直链；网盘分享链接由外部解析器换成直链，再交给现成的多连接切片引擎。1.1.15 起桌面 GUI 直接可用，1.1.31 起登录也在应用内完成：

0. 任意识别到的网盘（夸克/UC/百度/阿里/115/123/迅雷/移动/蓝奏/天翼）：粘贴链接点「开始下载」，没有登录态时会就地弹出对应登录页；登录一次就记住（DPAPI，加密存本机），以后直接解析。也可以在 主界面「网盘文件」窗口右上角「管理网盘登录…」里点每家的「网页登录」直接登录（登录后自动记录并保存），或粘贴 Cookie。
1. 把解析器放到程序目录 `resolvers\resolve.py`（或 `resolve.exe`），或在 设置 → 连接 → 网盘解析器命令 里指定。
2. 新建下载里粘贴分享链接——常见网盘域名会自动勾选「网盘分享链接」，`?pwd=` 自动填提取码；其他需要登录态的在高级选项填 Cookie。
3. 点「开始下载」→ 勾选文件列表 → 批量加入队列；直链 403 过期时自动重解析一次。

CLI 同样支持：

```bat
lensing resolve "https://pan.quark.cn/s/xxxx" --cookie "SESS=..." --password abcd ^
  --resolver "py D:/Downloads/Qoderfile/Lensing/resolvers/resolve.py"
lensing "https://pan.quark.cn/s/xxxx" --resolve --cookie "SESS=..." ^
  --resolver "py D:/Downloads/Qoderfile/Lensing/resolvers/resolve.py" -t 16
```

解析器协议（JSON 输入、`OK`/`UNHANDLED`/`ERROR` + `FILE` 行）、GUI/API 用法、云析（YunX）方法的五步抽象、风控/法律边界和模板在 [docs/netdisk.md](docs/netdisk.md)。核心保持 MIT；YunX 是 AGPL-3.0，请独立实现其公开行为，不要抄源码。

注意：分享文件列表通常可以匿名读取，但直链是否允许匿名下载由网盘决定；夸克/UC 实测需要把你自己浏览器里的登录 Cookie 填到 新建下载 → 高级选项 → Cookie。Lensing 不内置账号，也不做绕过登录、提取码爆破或付费内容绕过。

## 外部提取器（YouTube / X 等，1.1.17 新增；1.8.0 一键安装 yt-dlp）

普通嗅探只能拿到直链/HLS/DASH；YouTube、X 这类站点给的是签名、短时有效、音视频分离的流，需要专用提取器。Lensing 内置不依赖 Python 的 `YtDlp.cs` 原生运行器，并保留 `extractors\ytdlp.py` 包装器作为回退：

1. 设置 → 连接 → 点「安装 yt-dlp」（一键下载官方 `yt-dlp.exe` 到程序目录 `extractors\`，先校验能输出版本再替换；已安装后按钮变为「更新 yt-dlp」）——或自行 `py -m pip install -U yt-dlp` / 把 `yt-dlp.exe` 放进 PATH；
2. 需要代理的话在 设置 → 连接 填好代理（会传给 yt-dlp）；
3. 新建下载粘贴 YouTube/X 链接——会自动勾选「外部提取器」；开始下载后选文件，Lensing 下载视频+音频并用 ffmpeg 合并；
4. 命令行等价：`lensing extractor status`（显示版本与来源）/ `lensing extractor install`（安装或更新）。

查找顺序：`LENSING_YTDLP` 环境变量 → 程序目录 `extractors\yt-dlp.exe` → PATH 的 `yt-dlp.exe` → `py -3 -m yt_dlp` → `python -m yt_dlp`。失败时给出可读提示（不支持链接、需要登录/人机验证、视频不可用、区域限制、HTTP 403、网络/代理问题），而不是只甩一行 yt-dlp 原始日志。

协议（JSON 输入、FILE 行第 8 字段为音频直链）、`/api/extract`、命令替换与边界见 [docs/extractor.md](docs/extractor.md)。

## 模型仓库下载（HuggingFace / ModelScope，1.8.0）

在「新建下载」粘贴 `https://huggingface.co/<owner>/<repo>`（或 `https://hf-mirror.com/...`、`https://modelscope.cn/models/<owner>/<repo>`；HF 可带 `/tree/<rev>`），Lensing 调仓库 API 列出文件（大小、SHA-256），在解析结果窗口勾选后批量入队：

- **目录结构保留**：`onnx/model.onnx` 这类子目录会下载到 `<保存目录>/onnx/model.onnx`；
- **SHA-256 校验**：HuggingFace 的 LFS 文件（`lfs.oid`）与 ModelScope 的 `Sha256` 都会作为期望哈希写入任务；完成后校验不符就删除损坏文件并报错（CLI 退出码 3 / 任务失败）；HF 非 LFS 小文件没有 SHA-256 可校验；
- **镜像互备**：HuggingFace 优先官方 API，连不上自动改用 `hf-mirror.com` 列出；下载时两个基址互为主备（引擎镜像预检 + 分片轮转）。测试或自建镜像可用 `LENSING_HF_ENDPOINT` / `LENSING_HF_MIRROR` / `LENSING_MS_ENDPOINT` 覆盖；
- **ModelScope**：官方 API 列出文件（全部带 `Sha256`）；其下载地址对 Range 返回 `200 + Content-Range`，引擎已兼容（按分段请求处理，可多连接与续传）；
- **CLI**：`lensing repo <仓库链接>` 列出文件；加 `--download` 批量下载（`--only <子串>` 过滤、`--dir`、`--threads`、`-f`）。

## 文件名解析（0.3 新增）

下载器按以下优先级确定本地文件名，显式 `-o` 永远最高：

1. `Content-Disposition` 的 `filename*`（RFC 5987，如 `UTF-8''%E4%B8%AD...`）
2. `Content-Disposition` 的 `filename`
3. 重定向后的**最终 URL** 最后一段
4. 原始 URL 最后一段
5. `download` + 由 `Content-Type` 推测的扩展名

`filename` 还处理了真实世界常见的坑：部分服务器直接发送 UTF-8 字节，WinHTTP 会按系统 ANSI（中文 Windows 上是 GBK）或 Latin-1 解码成乱码；解析器会尝试 ANSI/Latin-1 → UTF-8 回转，能无损还原就采用。serve 模式下同名文件自动追加 ` (1)`、` (2)`。

## 核心设计

> 1.4.0 起内核是 C#（`app/Lensing.Core/Engine.cs`：SocketsHttpHandler、`<输出>.lensing/` 的 `state.json` + `part-NNN.bin`、共享工作队列 + 动态细分）；下面「总体结构 / 数据结构与算法 / 与商业下载器的对照」是 0.x–1.0 WinHTTP + C++ 实现的历史说明，仅作算法讲解参考。

### 总体结构

```text
              +-----------------------------+
   URL ---->  |  HttpClient (WinHTTP)       |   Probe: Range bytes=0-0
              |  探针 / 分段 GET / 流式 GET   |   -> 206 + Content-Range 总长
              +--------------+--------------+
                             |
              +--------------v--------------+
              |  Downloader（与网络层解耦）    |
              |  分片表 + 共享任务队列 + N 线程  |
              |  状态文件（append-only 日志）   |
              +--------------+--------------+
                             |
              +--------------v--------------+
              |  预分配输出文件（每个线程独立   |
              |  文件流，seekp 到自己的区间写） |
              +--------------+--------------+
                             |
                    SHA-256 校验 / 清理状态
```

### 数据结构与算法

- **分片表：** `std::vector<Chunk>` 保存每段的 `[start, end]`（闭区间）。总长 `n`、分片大小 `c` 时共有 `ceil(n/c)` 段，第 `i` 段为 `[i*c, min((i+1)*c, n) - 1]`。
- **任务队列（动态负载均衡）：** `std::deque<uint64_t>` 存放未完成分片的下标，N 个工作线程用 `mutex` 保护的 `pop_front` 抢任务。也就是「动态分段」：先完成的线程继续领新片，不会被慢连接拖住尾部。
  - 对照：若静态均分，把 16 片平均分给 8 个线程，某个线程的网络路径慢 2 倍，总时间就会多出约 1/8；共享队列把这种不均衡摊平。
- **完成标记：** `vector<char>` 位图 + 计数，判断「是否已完成」O(1)；读状态文件建位图 O(片数)。
- **进度统计：** `std::atomic<uint64_t>` 记录已写字节数，`atomic` 累加无锁；失败重试时回滚本次已计入的字节，避免进度虚高。
- **断点续传（append-only 日志）：** 状态文件 `<输出>.tgstate` 先写头（URL、总长、片大小、片数），每完成一片追加一行 `c<下标>;`。`;` 是行终结符，进程被强杀留下的半行会被解析器忽略，不会把未完成的分片误判为已完成。校验头信息可防止「换了 URL/分片大小却续传旧文件」。
- **重试：** 每片最多重试 `--retries` 次（默认 5），指数退避 `300ms × 2^k`（上限 4.8 s）。整片重下保证该区间内容完整，不依赖失败位置。
- **SHA-256：** 自实现（FIPS 180-4），下载完成后对成品计算哈希，可与 `--expect-sha256` 比对；测试用它对照源文件字节级一致性。
- **降级策略：** 探针发现服务器不支持 Range（返回 200）或长度未知（chunked）时，自动改为单连接顺序下载；0 字节文件直接创建空文件。
- **复杂度：** 下载耗时约 `T ≈ B / min(链路带宽, 服务端允许的总带宽)`；HTTP 请求数为 `ceil(B/c)`；状态文件空间 `O(B/c)`；每线程内存为一块 256 KiB 读缓冲。分片越小请求/握手开销越大、续传粒度越细；分片越大负载越不均、崩溃后最多浪费一片。1 MiB 是折中值，可用 `-c` 调整。

### 与商业下载器的对照

| 商业下载器的做法 | 本项目的对应实现 |
| :--- | :--- |
| 动态分段、连接复用 | 共享分片队列 + WinHTTP 会话级连接池 |
| 断点续传 | append-only 状态日志，行带终结符防撕裂 |
| 浏览器接管下载 | Edge/Chrome 扩展 + 本地 API（0.2）；与其它接管类扩展二选一 |
| 桌面下载列表与进度条 | 1.1：C# / WPF Fluent 单窗口；暂停/续传、队列、托盘、剪贴板、搜索筛选（1.0 及以前为原生 Win32 GUI） |
| 多线程写同一文件 | 预分配文件，每个线程独立文件流按偏移写 |

## 功能展示

实时进度（CLI，8 连接、每片 512 KiB，服务器单连接限速场景）：

![progress](docs/screenshots/progress.png)

完成后的统计（尺寸、耗时、平均速率、SHA-256）：

![done](docs/screenshots/done.png)

自动化测试与 1 vs 8 连接基准（截图为 0.6.0 时的 18 用例；当前 CLI 90 用例、桌面引擎与本地 API 104 项测试、状态库/日志/诊断 141 项检查，另有发布版/安装器冒烟测试）：

![tests](docs/screenshots/tests.png)

浏览器接管（0.2；1.1 起由桌面应用内置 API 承接）：扩展弹窗（Win11 风格；自动嗅探页面媒体、显示画质，分离音视频可配对合并下载；下方 `serve` 截图为纯 CLI 模式）：

![extension](docs/screenshots/extension.png)

![serve](docs/screenshots/serve.png)

## 测试与结果

测试由 `tests/range_server.py`（支持 Range、限速、故障注入、无 Range、chunked 的本地服务器）与 `tests/run_tests.py` 组成，一条命令跑完：

```bash
py tests/run_tests.py
```

桌面端与状态层：`dotnet run --project tests/engine -c Release`（104 项：1.8.11 代理 `NO_PROXY`/`ProxyOverride` 绕过/401 与有界 403 重解析/Pair 暂停保视频缓存与真实后缀回退/运行中 Remove 清理/合并空间预检与合并进度/自适应边际增益/FTP stdin 凭据转义，HTTP/2 1 MiB 流窗口与多 TCP 池策略/本地 Kestrel TLS h2 池 TCP 数与限速提速实测/Cookie 与 If-Range 跨池一致/取消无残留，分段/续传/HLS/AES-128/配对合并/限速、DASH `r=-1`/`$Time$` PTO/`SegmentBase` sidx/init 与单字节 range/实时进度与 sidecar 指纹长度校验/并发同名隔离/队尾重排预算、HLS `o.Retries`/Range 206/实时 `Speed`/队尾重试、302 跨域凭据剥离与 FinalUrl 直连、非 Range 断流重试次数与 Retry-After、中途换文件拒绝合并、重试预算与滴流上限、限并发降级参数与累计耗时、压缩单文件、空闲工作窃取提速与合并精确性、-t 1 不自拆、慢连接看门狗断点重连提速与字节精确、用户限速不干扰、续传不采用孤儿分片字节、看门狗纯判定边界规则、真实 DownloadManager 的网盘直链 403 重取与云盘清理、API 来源校验）；`dotnet run --project tests/state -c Release`（141 项检查：SQLite schema 与迁移、网盘刷新标记持久化、DPAPI 密文、解析器 JSON 凭据只取内层 cookie、进度/总大小更新刷新 PercentText、下载中百分比不到 100%、连接上限 64、自动分类规则/移动/ini 转义、媒体自动转 MP4 开关/任务字段/期望 SHA-256/计划任务字段与旧 ini/tasks 导入且不重复导入、损坏旧任务文件仍能读库、损坏数据库备份重建、API 任务持久化、日志轮转与 JSON 行、诊断包对日志/命令二次脱敏、并发写）。动态细分有/无对比：`py tests/bench_dynamic_split.py`。

**90/90 通过（2026-12-25，Windows 11，C# CLI `lensing.exe`；缺少 ffmpeg 时合并用例自动跳过）：**

| 用例 | 验证点 |
| :--- | :--- |
| basic segmented (8 MiB, 4 conns) | 成品 SHA-256 == 源文件；状态文件清理 |
| single connection (4 MiB) | 单连接同样字节一致 |
| interrupt + resume + torn state line | 强杀后已完成分片不重下；半行状态被忽略；续传后哈希一致 |
| no Range support -> fallback | 服务器忽略 Range 时自动单连接，哈希一致 |
| chunked / unknown size -> fallback | 长度未知时回退，哈希一致 |
| zero-byte file | 0 字节文件正确创建 |
| 404 handling | 非 0 退出码并报告 404 |
| existing output / --force | 默认拒绝覆盖；`--force` 后哈希一致 |
| --expect-sha256 guard | 哈希不符时退出码 3 且删除坏文件与分片缓存（1.8.11 起先验再后处理） |
| PDF sniff extension + CRX packaging (Node vm) | pdf_sniff 判定/命名/链接候选；真实 background.js 与 popup.js 沙箱（main_frame/sub_frame 嗅探、翻页保留、阅读器兜底、PDF output/Cookie 提交）35 项检查；签名 CRX 与 zip 清单含 pdf_sniff.js |
| PDF API download (direct/extensionless/non-Range) | 本地服务器模拟扩展 `header=Cookie:` 与 `cookie=` 两条链路下载直链/无后缀中文名 PDF 哈希一致且分片全带 Cookie，非 Range 200 回退精确 |
| flaky server -> per-chunk retries | 注入「每段首次只发一半就断开」，重试后哈希一致 |
| filename from URL (unicode) | 中文+空格文件名百分号解码正确 |
| Content-Disposition UTF-8 name | 服务器发送原始 UTF-8 文件名（GBK/Latin-1 乱码回转）正确还原 |
| Content-Disposition RFC 5987 | `filename*=UTF-8''...` 百分号编码正确解码；`-o` 优先 |
| adaptive chunk (auto probe) | 512 KB/s 限速下自动选片、计划合理、哈希一致 |
| HLS master playlist | master 选最高码率、相对地址解析、分段拼接后哈希一致 |
| HLS AES-128 playlist | AES-128-CBC 解密（按媒体序号派生 IV），哈希一致 |
| HLS concurrent segments (4 conns) | 限速服务器上 8 个分片 4 连接并发（服务端峰值并发 ≥2），拼接后哈希一致，缓存目录清理 |
| HLS interrupt + resume | 强杀后已完成分片留在 `<输出>.parts`；重跑跳过已完成分片（输出含 `resumed`），哈希一致 |
| DASH SegmentTemplate duration | 选最高带宽表示、`$Number%05d$` 补零、音轨并存；无 ffmpeg/无法合并时视频落地并保留音频旁路文件 |
| DASH SegmentTimeline | `$Time$` 与 `S@t/@d/@r` 展开正确，拼接后哈希一致 |
| DASH SegmentList + BaseURL | `Initialization sourceURL` + `SegmentURL media`，BaseURL 继承（含末尾斜杠）解析正确 |
| post: extract-audio + archive | 视频下载后提取纯音轨 m4a（ffprobe 只有 audio），并生成包含原文件的 zip |
| post: remux mkv | 无损转封装为 mkv，视频+音频流仍在 |
| post: transcode mp4 | 转码输出播放器可读的 H.264/AAC mp4 |
| API: post=archive | API 任务带 `post=archive`，任务完成后 message 含 archived，zip 内容正确 |
| Site grab: depth/rules/mirror | 两层测试站点：`--depth 2 --accept zip,bin` 抓 4 个文件、镜像路径正确、哈希一致；第二次运行全部「already existed」；图片/txt 不下载 |
| Site grab: depth 0 + size filter | `--depth 0` 只抓起始页文件；`--accept *` + `--min-size 8K` 跳过小图，汇总 1 saved / 2 skipped |
| adaptive connection count | 限速服务器上从 1 个连接起步自动增开（服务端峰值并发 ≥2），文件哈希一致 |
| threads up to 64 (clamp above 64) | `-t 64`：服务端峰值并发 > 32 且哈希一致；`-t 128`：收敛到 64（峰值 33–64）；`--help` 标 1-64 |
| HLS auto-finalize to MP4 (--finalize-mp4) | 真实 H.264/AAC TS 分片 → `--finalize-mp4` 输出 `.mp4`（`ftyp` + ffprobe 有 video/audio）、删除 `.ts`、打印的 SHA-256 为 MP4 的；合成坏数据时 ffmpeg 失败保留原 `.ts` 完整并在输出提示 `MP4 remux failed` |
| extractor: native yt-dlp run + failure hints | 伪 yt-dlp（`LENSING_YTDLP`）走内置原生运行器：分离轨道选出直链 MP4 视频(720p)+M4A 音频，Cookie/UA/大小/备注正确；组合格式优先于分离轨道；不支持链接 / 需登录 / 网络失败 / 普通错误给出对应中文提示 |
| extractor: status/install/update (one-click) | 隔离程序目录：无 yt-dlp 时 `extractor status` 退出 1 并提示 not found；`extractor install`（`LENSING_YTDLP_URL` 指向本地服务器）下载→校验→落到 `extractors\yt-dlp.exe`；status 显示 `(app)`；再次 install 即更新；坏载荷被拒绝、保留旧文件、无临时残留 |
| repo: HF/hf-mirror + ModelScope list/download/sha | 本地伪仓库端点：HF 列表跳过目录项、显示大小/哈希；`--only` 只下匹配文件；全量下载主源与镜像各分担分片、哈希一致；伪造哈希 → 退出码 3 且删除坏文件；ModelScope `200 + Content-Range` 分段响应对 512 KiB 文件仍多连接下载并保留子目录，所有文件 SHA-256 一致 |
| schedule: start_at + repeat via serve API | `start_at=now+3s`、`repeat=0.05` 分钟：提交 0.8 s 后仍为 paused/done=0 未提前开跑；到点完成且 SHA 一致、备注含「下次计划」；随后自动再次排队并完成第二次（哈希一致） |
| connection fallback on 503 / reset | 限 2 并发服务器上 4 连接下载 512 KiB：被 503 或直接断连拒绝后自动 `retrying with 2 connections` 并从分片续传，哈希一致；持久 503 单连接退出码 5，错误含 `HTTP 503` 与“并发”提示 |
| i18n tables complete | 11 份翻译表与中文源串逐行对齐（148 行），`%d/%ls/%s` 占位符一致 |
| API: merge video+audio (ffmpeg) | `audio=` 成对下载视频/音频，ffmpeg `-c copy` 合并后 ffprobe 能同时看到 video/audio 流，临时文件清理 |
| API: reject 2-byte fake video | 视频地址返回 2 字节 `ok`（统计接口）时任务失败并说明原因，不生成垃圾输出 |
| CLI update check (fake release) | 解析 GitHub Release 风格 JSON，发现新版本退出码 10，当前最新退出码 0 |
| diag: SQLite migration + bundle | 独立目录首次 `diag`：`Lensing.ini` 导入 `Lensing.db`（`user_version=1`、settings 表、未知键保留、原 ini 不动）；zip 8 个文件、令牌密文不入包、结构化日志为合法 JSON；`-o` 与未知参数 |
| ETag change rejects resume | 中断后服务器文件被替换（ETag 变化）：续传被拒绝（退出码 2）并提示 `--force`；强制重下得到新内容 |
| flaky disconnect keeps chunk progress | 服务器每段传 300 KiB 就断开：分片重试从断点继续、有进展重置重试计数，2 MiB 文件 `-t 1 -c 1024 --retries 2` 仍成功且总流量 < 6 MiB |
| resume validator + no-validator sampling | 无 ETag 时 Last-Modified 变 → 退出码 2 提示 changed，`--force` 重下得到新内容；无 ETag/Last-Modified 或只有弱 ETag 时：内容一致则抽样比对后 `Resume:` 且不重拉已下字节，同尺寸换成不同内容则抽样不符、清空重下得到纯新文件 |
| --force truly discards partial (HTTP+HLS) | 同 ETag 下有残留分片时加 `-f`：HTTP 不出现 `Resume:` 而是重下得到原内容哈希；HLS 重新从服务器拉全部切片而不是复用 `.lensing-hls` 缓存 |
| mid-download same-size file swap rejected | 下载中途服务器把后续 `206` 换成同尺寸新内容并返回新 ETag：立即退出码 2、提示 `changed`，不产出合并坏文件 |
| retry budget exact (--retries 0/2) | 分片持续返回 500：`--retries 0` 恰好发 1 次非探测请求，`--retries 2` 恰好发 3 次（1 首发 + 2 重试）后失败 |
| zip archive fallback packs only input | `LENSING_NO_TAR=1` 强制走 .NET 压缩兜底且输出目录有其它干扰文件：生成的 zip 仅含下载产物这一个条目且内容一致 |
| extension chunk auto default + migration | 在 Node `vm` 沙箱中运行真实 `background.js`：旧 `chunkKiB=1024` 一次性迁移为 `0` 并持久化版本标记、幂等、非默认 512 保留、迁移后手动选 1024 不被改回；`sendDownload` 默认发 `chunk=0`；弹窗含 `value="0"` 且无 `|| undefined` |
| 302 cookie scope + FinalUrl direct parts | 双服务器不同 Host：跨主机 302 目标零手动 Cookie 与自定义 `Authorization` 泄露、分片直连 FinalUrl 源站 302 命中 ≤3；同主机保留手动 Cookie 且合并 `Set-Cookie`（`hop=abc` + `user=KEEP_ME`）且不重复走跳转 |
| no-Range single-stream retries (--retries) | 恒回 200 忽略 Range 的服务器首请求断流：`--retries 2` 重试恢复成功、打印内联 SHA-256 与源一致且恰好 2 次 GET；持续断流 `--retries 0`/`2` 分别恰好 1/3 次请求后失败 |
| DASH SegmentTimeline r=-1 expansion | 双 `<S r="-1">` 分别到下一个显式 `S@t` 与 Period 末尾精确展开：5 段各恰好 1 次请求、`t=10000` 不请求、拼接哈希一致（旧代码只下 2 段报成功） |
| DASH duration $Time$ + presentationTimeOffset | `duration` 模式 `$Time$` 按 `pto + i*duration` 生成 `t-2000/4000/6000.m4s`，不出现字面 `$` 请求，哈希一致 |
| DASH SegmentList init/single-byte ranges | `Initialization@range` + 单字节 `mediaRange=4096-4096` 与乱序媒体区间全部发精确 `Range` 头（无整文件裸 GET），拼接顺序与哈希精确 |
| DASH SegmentBase sidx on-demand | 按 `indexRange` 单独拉取 `sidx` 并解析 `first_offset`/`referenced_size` 逐段发 Range，不整文件下载 `od.mp4`，输出长度与哈希精确 |
| DASH active slow stream vs idle timeout | 1.5s 空闲超时下分片每 0.25s 稳定发送 16 KiB 共约 3s：一次请求下完（`hits=1`）、不被误杀重拉，SHA-256 一致 |
| DASH/HLS status & --retries policy CLI | DASH 404 在 `--retries 3` 下精确 1 次请求快失败；HLS 持续 500 在 `--retries 0`/`2` 下精确 1/3 次请求；HLS 429 `Retry-After: 1` 等待 ≥0.9s 后第 2 次成功且哈希一致 |
| HTTP/2 pool CLI flags + HTTP/1.1 fallback | `--http2-pool 4`/`off`/`auto` 均正常下载且哈希一致；非法 `--http2-pool bogus` 以参数值错误拒绝（非 unknown option） |
| HTTP/2 window CLI flag + help | `--help` 包含 `--http2-pool` 与 `--http2-window-kib`；`--http2-window-kib 2048 --http2-pool off` 正常下载且哈希一致 |
| --expect-sha256 before post + delete bad | 哈希不符退出码 3、坏文件与缓存删除且坏 `.zip` 不生成；正确哈希配合 `--post archive` 正常打包并提示验证通过 |
| --expect-sha256 multi-file rejected | 多文件 `--resolve` 携带 `--expect-sha256` 在下载前明确报错退出，不静默忽略也不落盘文件 |
| Resolver proxy worker persist + proxy env | `serve --proxy ... --resolver ...` 下连续两次 `/api/resolve` 由同一常驻解析 worker（PID 相同）处理，且 worker 环境 `LENSING_PROXY` 与配置代理一致 |
| FTP special password via stdin config | 含双引号/反斜杠的特殊密码经 `-K -` stdin 发送，本地 FTP 服务器收到精确一致的 `PASS` 行且文件哈希一致 |
| mirror same-size content mismatch rejected | 同大小但内容不同的镜像：抽样哈希不符 → `Mirror skipped (content mismatch)`，不被列为可用源，成品哈希等于主链接内容 |
| HTTP 404 fails fast + 429 honours Retry-After | 分片请求返回 404：3 s 内失败并报 404（不再退避重试约 8 s）；429 带 `Retry-After: 1`：等待 ≥0.85 s 后重试成功、哈希一致 |
| stalled connection hits idle read timeout | 服务器发完 206 头与 4 KiB 后卡住：`LENSING_STALL_TIMEOUT=1.5` 下按空闲超时断开、从半截续传，约 1.5–2 s 完成且哈希一致 |
| serve: 20 concurrent API adds keep all tasks/IDs | `lensing serve` 并发 20 个 `/api/download`：全部返回 ID 且互不重复，`/api/tasks` 恰为 20 个且 ID 为 1..20 |
| mirror never receives cookies or URL credentials | 主链接 `user:pass@` + `--cookie`：镜像仍被用作下载源，但收到的请求既无 Authorization 也无 Cookie |
| dynamic split (12 MiB, 4 MiB chunks, 8 conns) | 12 MiB `-t 8 -c 4096`：输出含 `Dynamic split:`，哈希一致；`tests/bench_dynamic_split.py` 有/无对比（9 MiB、8 连接、1 MiB 分片、256 KiB/s/连接）约 8.0 s → 6.0 s |
| speed limit (512 KiB/s) | `--limit 512` 时 2 MiB 文件耗时符合限速（约 4 s），哈希一致 |
| API token required | `serve --token`：无令牌/错令牌 401，带令牌可下载且哈希一致 |
| dynamic range splitting | 大分片小队列时触发区间折半（输出含 `Dynamic split`），哈希一致 |
| HTTP proxy forwarding | `--proxy` 经本地转发代理完成下载（假域名只能由代理转发），哈希一致 |
| FTP download + resume + errors | 本地 PASV FTP：URL 凭据下载哈希一致；保留半截后重跑发送 `REST` 续传；无 `--force` 拒绝覆盖；缺失文件报 curl 错误；经 SOCKS5 下载同样一致 |
| cross-process output names | 4 个进程同时下载同名文件：得到 `race.bin` / `race (1..3).bin`，四份哈希一致；锁文件随进程退出释放 |
| API: FTP cancel keeps partial + resume | 限速 FTP 任务取消后保留半截文件；`/api/tasks/<id>/resume` 重新排队并发送非零 `REST`，最终哈希一致 |
| SOCKS5 download (auth/anon/bad pass) | SOCKS5 桥 + 用户名密码/匿名两种握手；错密码任务失败；服务端记录到目标端口与用户名 |
| SOCKS5 CONNECT tunnel (HTTPS path) | 直连桥发 `CONNECT`，隧道内取回完整文件；验证 HTTPS 所用的 CONNECT 路径与字节转发 |
| wildcard batch [001-003] | `wd_[001-003].bin` 展开 3 个任务，全部哈希一致，输出 `Batch done: 3/3 ok` |
| Basic auth (401 -> --user) | 无凭据/错密码退出码 5；`--user alice:secret` 经 401 挑战重放后成功 |
| private file needs --cookie (404 otherwise) | 私有资源匿名 404；`--cookie "tg_session=ok"` 后下载哈希一致（GitHub 设置页式路由） |
| API: probe + cookie download | `/api/probe` 无 Cookie 报 404、带 Cookie 返回大小与 Range 支持且不建任务；`/api/download?cookie=` 下载哈希一致 |
| IPv6 loopback download | `::1` 上的测试服务器，多连接下载哈希一致 |
| on-complete run:<cmd> | `--on-complete run:echo ok>file` 在下载成功后执行并等待完成 |
| API: pair fallback without ffmpeg | 找不到/禁用 ffmpeg 时任务完成，视频按真实容器后缀保存（`.webm` 不伪装 `.mp4`），音频另存 `<名称>.audio.m4s`，备注说明原因；音轨中断续传可复用已下完视频轨 |
| benchmark 1 vs 8 connections | 限速服务器上多连接带来真实加速 |
| browser API: download + cancel | `serve` 模式经 HTTP 触发下载、哈希一致；运行中任务可取消 |

**基准（16 MiB，服务器每连接限速 2 MiB/s，多次重复）：**

| 连接数 | 耗时 | 平均速率 | 加速比 |
| :---: | :---: | :---: | :---: |
| 1 | 7.92–7.96 s | 2.01–2.02 MiB/s | 1.0x |
| 8 | 1.07–1.60 s | 13.99–14.97 MiB/s | 5.0–7.4x |

局限说明：测试服务器每次响应后关闭连接（最坏情况），若服务器保持 keep-alive，连接池复用会更快；真实互联网的速度还受出口带宽与服务端策略限制（例：OVH 10 MB 文件 8 连接 5.82 s，约 1.72 MB/s，是因为出口链路本身是瓶颈）。

## 版本与路线图

版本号在仓库根目录的 [`VERSION`](VERSION) 文件里单点维护（`Lensing.App` / `Lensing.Core` / `Lensing.Cli` 三个 csproj 由 `scripts/bump_version.py` 一条命令同步；页面/API 版本号从程序集版本读取）。完整发布流程（bump → CI → tag 自动发 Release）见 [docs/releasing.md](docs/releasing.md)。版本策略：`0.x-demo` 是历史预览版；`1.0.0` 起为 Windows 单机稳定版（`1.0.1` 更名 Lensing）；`1.1.0` 桌面端重写为 C#/WPF，`1.1.1` 是安装与 HLS 补丁，`1.1.2` 收敛标题栏 API 状态，`1.1.3` 修复压缩单文件白屏并移除置顶闪烁，`1.1.4` 修复托盘恢复白屏，`1.1.5` 把 API 状态做成悬停弹性展开，`1.1.6` 修正空闲圆点被裁成半圆，`1.1.7` 重做新建下载的高级选项并消除卡顿，`1.1.8` 给高级选项加弹性展开并重做滚动条，`1.1.9` 把对话框滚动改成平滑滚动，`1.1.10` 修复滚到底后收起高级选项的跳动，`1.1.11` 用缓存和更短的收起动画让折叠更跟手，`1.1.12` 统一设置与新建下载的滚动条并让两者都平滑滚动，`1.1.13` 修复搜索框光标与占位文字重叠，`1.1.14` 把网盘分享链接解析接入 GUI（自动识别/提取码/文件勾选/403 重解析）并新增 `/api/resolve`；`1.1.15` 新增网盘登录库（每家 Cookie 存一次、按域名自动取用）与十家网盘识别；`1.1.16` 修复任务「更多」菜单中文显示成方块；`1.1.17` 新增通用外部提取器（yt-dlp 包装器）与 `/api/extract`，YouTube/X 等签名站点交给 yt-dlp，音视频自动合并；`1.1.18` 让扩展浮动条直接调用外部提取器（`add=1`），点一下即可建任务；`1.1.19` 扩展自动同步网盘登录态，阿里云盘分享改为勾选后自动转存、换直链、下完清理；`1.1.20` 修复图标按钮提示文字变方框，搜索框去掉聚焦粗蓝线；`1.1.21` 任务列表改像素级平滑滚动；`1.1.22` 设置与新建下载同样平滑；`1.1.23` 滑块改为滚到顶/底才压缩回弹（正常滚动保持原长）；`1.1.24` 修复滚轮边界处理顺序；`1.1.25` 滚轮目标越过边界就压缩（不必停稳/点滚动条），压缩 10% 更柔；`1.1.26` 点击别处自动收起搜索框聚焦边框；`1.1.27` 点上边框/标题栏也清除搜索焦点；`1.1.28` 任务行中键移除、右键菜单；`1.1.29` 边界压缩 16%；`1.1.30` 改成 iOS 式软弹簧（约 10% 压缩、180ms 保持、自然回弹）；`1.1.31` 网盘登录内嵌化（WebView2 登录窗口，登录一次记住）并接入 115 网盘解析；`1.1.32` 内嵌登录扩展到全部十家已识别网盘（百度校验 BDUSS）；`1.1.33` 恢复硬件渲染并把滚动改成逐帧缓动，滚动条缩到 4 px；`1.1.34` 滚动条空闲自动淡出、悬停整条热区展开到 6 px，缓动再放慢到约 260 ms；`1.1.35` 目录选择改成文件夹图标并去掉 ScrollViewer/ListBox 的焦点黑框；`1.1.36` 安装程序换成 Inno Setup 7 现代向导（可选路径/快捷方式/运行）；`1.1.37` 设置里新增开机自启与界面语言；`1.1.38` 语言扩展到 12 种（跟随系统 + 简体中文/繁體中文/English/日本語/한국어/Français/Deutsch/Español/Italiano/Polski/Português/Русский），语言改为下拉框；`1.2.0` 十家网盘分享解析全部接入并实测（夸克/UC/123/阿里/115/百度/迅雷/移动/天翼/蓝奏，蓝奏公开分享免登录），系统代理在每次连接重建时动态读取，扩展悬浮按钮在 YouTube 等提取站点优先走 yt-dlp，并修复大文件/代理出口 IP 相关提示；`1.2.20` 托盘右键菜单改为与主界面一致的 WPF-UI Fluent 菜单并去掉会压住菜单的系统气泡；`1.2.21` 界面语言去掉日语，新增越南语、泰语、印尼语、印地语、土耳其语、荷兰语（17 种）；`1.2.22` 安装包默认把随包扩展注册进 Edge/Chrome（每用户外部扩展，用户在扩展页把开关打开一次）；`1.2.23` 本地 API 改为按解析后的主机名校验来源并拒绝无 Origin 的跨站 GET，修复同名任务互相破坏与空响应无限重试，HLS 支持暂停续传与限速；`1.2.24` 安装器覆盖升级时保留扩展注册；`1.2.25` 设置语言选择改为独立弹层（不再一移开就消失），滚动条统一为 Windows 11 设置同款细滚动条并补齐网盘窗口/对话框的平滑滚动。`1.2.26` 修复细滚动条静止时几乎看不见（空闲不透明度 0.3→0.62，滚动后保持全亮 1.1→1.4 s）。`1.2.27` 去掉滚动条撞边压缩回弹的弹性动画（滑到顶/底直接停住，滑块不变形，和 Windows 11 设置一致）。`1.2.28` 新增两种趣味语言：文言、猫语（各 260 条手写翻译，界面语言共 19 种）。`1.2.29` 语言切换后的重启提示改为应用内 Fluent 对话框（替代旧式系统 MessageBox）。`1.2.30` 修复非中文界面下语言选择开关文字不随选择更新（TemplateBinding 被翻译扫描覆盖）。`1.3.0` 全面排查并修复引擎/API/界面/安装器问题（HLS 媒体序号、HLS 音视频配对、显式文件名、API 头解析与错误返回、搜索框 Delete 误删任务、非中文启动唤出窗口、安装器运行检测、阿里云盘登录同步等），扩展升到 1.3.0。`1.3.1` 修复网盘文件窗口底部状态栏截断长错误提示（改为自动换行、完整显示），并把解析器里仍指向旧界面的网盘登录指引改到当前入口「网盘文件」窗口右上角「管理网盘登录」→ 对应网盘 → 网页登录。CLI 行为以现有 54 个 E2E 为回归门槛；Core 服务化、SQLite/RPC、代码签名、CLI 统一与跨平台仍为后续计划（见 [ROADMAP.md](ROADMAP.md)）。

完整路线与验收标准见 [ROADMAP.md](ROADMAP.md)，当前状态、环境坑与待办见 [STATUS.md](STATUS.md)。长期产品线与「一个 Core + 多种单体」的架构方向见 [docs/SUITE.md](docs/SUITE.md)。

近期规划（可能调整）：

| 版本 | 方向 |
| :--- | :--- |
| 0.2（已完成） | 浏览器接管：本地 API + Edge/Chrome 扩展、下载接管、自定义请求头、任务取消 |
| 0.3（已完成） | 文件名解析：Content-Disposition / RFC 5987 / 最终 URL / Content-Type，乱码回转 |
| 0.4（已完成） | 探针测速、分片自适应；原生 Win32 桌面 GUI（提前自 0.6）：列表/暂停续传/托盘/剪贴板/内置 API |
| 0.4.2（已完成） | Windows 11 风格 GUI 重做：圆角卡片/工具条/Fluent 图标/快速地址栏；闪烁与空闲重绘优化 |
| 0.4.3（已完成） | 浏览器扩展同步外观：Win11 浅色弹窗、Fluent 开关、同款淡金图标（功能不变） |
| 0.4.4（已完成） | 接管可见性：工具栏角标显示活动任务数；同一链接重复点击不重复建任务 |
| 0.4.5（已完成） | GUI 列表合并扩展/API 任务：进度/状态实时显示，可删除、打开、复制地址 |
| 0.4.6（已完成） | 同时任务数可设为「不限制」；并发输出文件名预留，避免多个任务抢同一文件 |
| 0.4.7（已完成） | 去掉下载完成的托盘弹窗（避免连续打扰与旧通知图标缓存） |
| 0.4.8（已完成） | 完成提示改为应用内轻提示（新图标，默认开，设置可关） |
| 0.5.0（已完成） | 任务持久化、详情对话框、多选/队列操作、剩余时间列、批量链接、扩展任务暂停/继续 |
| 0.5.1（已完成） | GUI/API 统一并发队列、窗口位置大小记忆、详情实时刷新 |
| 0.5.2（已完成） | 重试分类（4xx 不重试、429 尊重 Retry-After）、失败建议与失败轻提示 |
| 0.5.3（已完成） | 进度条丝滑化：下载中约 30 fps、缓动插值与亚像素宽度 |
| 0.5.4（已完成） | 单实例：重复启动只激活已有窗口，完成提示不再叠加 |
| 0.6.0（已完成） | HLS/m3u8 视频下载（AES-128/fMP4/byte-range）＋扩展页面媒体检测 |
| 0.7.0（已完成） | 扩展 webRequest 网页媒体嗅探（Referer/UA/Cookie）；分离音视频 `.m4s` 配对，ffmpeg 合并 MP4 |
| 0.7.1（已完成） | 修复统计 URL 被当视频（2 字节 `ok`）；按 URL 路径判定媒体；显示 1080P/480P 并优先高分辨率；异常响应直接报错 |
| 0.7.2（已完成） | 扫描改到页面主世界（MAIN world），读取油猴脚本改写后的 `__playinfo__`；不支持时回退 |
| 0.7.3（已完成） | 高画质/4K 探测：playurl `qn=120`，页面只播 1080P 也能列出账号可用的最高画质 |
| 0.7.4（已完成） | 文档与介绍措辞通用化：突出「网页媒体嗅探 / HLS/DASH / 音视频合并」定位 |
| 0.8.0（已完成） | 版本检测与一键更新：GitHub Release 检查、SHA256 校验、原位替换、重启；扩展版本提示/商店自动更新说明 |
| 0.9.0（已完成） | 可靠性：ETag/If-Range 安全续传、代理/Cookie、API 令牌；调度：限速、动态细分、bench_report |
| 0.10.0（已完成） | 体验：网页悬浮浮条、页面链接批量、通配符批量、完成动作；协议：HTTP/2+IPv6、站点登录认证 |
| 0.10.1（已完成） | 修复浮条在桌面程序未运行时只报 Failed to fetch：扩展经 native messaging 自动拉起 GUI 并重试 |
| 0.10.2（已完成） | 平台表述全面统一为 Windows x64（win64）：README/About/CLI help/关于对话框；Makefile 增加 64 位构建守卫 |
| 0.11.0（已完成） | 渲染升级实验：Direct2D/DirectWrite 自绘（AA 文本/圆角/胶囊）+ PerMonitorV2 DPI；GDI 逐处回退 |
| 0.11.1（已完成） | 暂停色换暖橙；修复已取消任务恢复成暂停；D2D 设备丢失恢复/字体退役/最大化 DPI 保护 |
| 0.11.2（已完成） | 登录态下载：扩展自动带浏览器 Cookie（含 HttpOnly）；新增 `/api/probe`，接管前先探测，失败保留浏览器下载 |
| 0.12.0（已完成） | HLS 分片并发 + 断点续传；DASH/mpd 下载（SegmentTemplate/Timeline/SegmentList、多级 BaseURL、音视频合并）；扩展嗅探 `.mpd` |
| 0.13.0（已完成） | 整站抓取 `grab`（深度/规则/大小过滤/路径镜像）；自适应连接数（`--threads-min/max`，探测增益，无增益回退） |
| 0.14.0（已完成） | 多语言界面：12 种语言即时切换、跟随系统；TSV 翻译表 + 生成脚本；按钮/列宽按文字自适应 |
| 0.14.1（已完成） | 去掉主窗口快捷输入条（新建下载/拖放/剪贴板/扩展不受影响）；新建下载对话框右侧留白修正 |
| 0.14.2（已完成） | 对话框字体统一 17px；确定/取消/粘贴/浏览/关闭等按钮改为扁平圆角自绘（悬停/按下/焦点），标签底色修正 |
| 0.15.0（已完成） | 工具栏改横向紧凑按钮；设置新增界面缩放（跟随系统/100/125/150%，重启生效） |
| 0.16.0（已完成） | 下载后处理：ffmpeg 提取音频/remux/转码、zip 归档、Defender 扫描；CLI/API/GUI 接入 |
| 0.16.1（已完成） | 修复关闭「新建下载/设置/任务详情」时主窗口菜单栏、标题栏的瞬态闪烁 |
| 0.17.0（已完成） | 新建下载逐任务选择后处理（5 个勾选项，预填全局默认；选择随任务持久化，重启续传仍生效） |
| 0.18.0（已完成） | 站点抓取图形向导：深度/类型/大小上限/仅同站，任务带扫描与文件进度，可暂停继续并持久化 |
| 0.18.1（已完成） | 全盘审计修复：单流/测速阶段暂停后继续、重新下载菜单与运行竞态、窄窗口长语言工具栏重叠 |
| 0.18.2（已完成） | 第二轮审计修复：并发调整立即生效、API 任务暂停/继续、Esc 取消弹窗、非链接不预填、退出取消 API 任务、手动检查更新 |
| 0.19.0（已完成） | 本地 API 安全加固：Host/Origin/Referer 校验、CORS 仅扩展、请求与参数限额、头注入/路径穿越防护、安全回归 |
| 0.19.1（已完成） | 排队任务取消立即生效（不再占队列槽位）；拒绝 URL 中的 NUL；并发/畸形请求压测收尾 |
| 0.20.0（已完成） | 多源镜像分段下载：最少在途选源、失败冷却换源、镜像校验与源统计；CLI/API/GUI 接入并持久化 |
| 0.21.0（已完成） | FTP/FTPS（系统 curl、PASV/REST/限速）与 SOCKS5 回环 CONNECT 桥；FTP 半截续传；API resume；12 语言代理提示 |
| 0.22（已完成） | 大作业报告/演示重做到 0.21：架构/算法/基准/截图/AI 声明；docx+PDF 与 12 页 PPT |
| 1.1.18（已完成） | 扩展浮动条在 YouTube/X 等页面直接调用 `/api/extract?add=1` 建任务；新增 `tg-extract` 消息与自动拉起 |
| 1.1.19（已完成） | 扩展自动同步网盘登录态（`/api/netdisk-login`）；阿里云盘分享自动转存/换直链/清理；解析器不再继承全局代理 |
| 1.1.20（已完成） | 修复图标按钮 ToolTip 中文变方框；搜索框改为圆角卡片 + 浅色聚焦边框，去掉主题粗蓝下划线 |
| 1.1.21（已完成） | 任务列表像素级虚拟化滚动 + 缓出滚轮 |
| 1.1.22（已完成） | 设置/新建下载滚动条接入 ScrollBarFeel；对话框滚轮 56px 缓出 |
| 1.1.23（已完成） | 取消滚动时拉长；改为撞到顶/底才压缩回弹，正常滚动滑块原长 |
| 1.1.24（已完成） | 滚轮处理顺序修复；时间基准缓出、步长 56/48 |
| 1.1.25（已完成） | ScrollSmoother 越界即 EdgeHit + 2px 容差；压缩 10%、近临界阻尼 |
| 1.1.26（已完成） | 点击搜索框外区域清除键盘焦点，聚焦边框不再常亮 |
| 1.1.27（已完成） | 非客户区（上边框/标题栏）点击也清除搜索焦点 |
| 1.1.28（已完成） | 任务行中键移除（保留文件）、右键就地打开任务菜单 |
| 1.1.29（已完成） | 边界压缩 16%，低阻尼弹簧回弹过冲 3–4% |
| 1.1.30（已完成） | 去掉瞬间硬压；轻柔压缩约 10% + iOS 式软弹簧回弹 |
| 1.1.31（已完成） | 网盘登录内嵌化：夸克/UC/阿里云盘/115 缺登录态时就地弹出 WebView2 登录窗口，登录一次加密记住；解析器接入 115 网盘（网页版 snap/downurl）并 GUI 实测下载 |
| 1.1.32（已完成） | 内嵌登录扩展到全部十家已识别网盘（百度/123/迅雷/139/蓝奏/天翼 也弹对应登录页）；百度完成登录时校验 BDUSS，游客 Cookie 不会被保存 |
| 1.1.33（已完成） | 恢复 WPF 硬件渲染（白屏时可用 `LENSING_SOFTWARE_RENDER=1` 强制软件渲染）；滚轮/翻页缓动改逐帧（`CompositionTarget.Rendering`，同一帧去重、1 px 收敛、1.2 s 强制落位），边界弹簧用真实 dt；滚动条视觉 8→4 px（悬停 6 px）、命中 12→10 px、默认更浅 |
| 1.1.34（已完成） | 滚动条空闲 1.1 s 自动淡到 30%，悬停/滚动恢复全亮；鼠标进入整条 10 px 热区即展开 4→6 px；缓动时间常数 60→75 ms（一格约 260 ms） |
| 1.1.35（已完成） | 设置/新建下载的「浏览…」改为文件夹图标按钮（E838，34×34，提示「浏览文件夹…」）；ScrollViewer/ListBox 设 `FocusVisualStyle=Null`，点击空白或切换焦点不再突然出现黑色焦点框 |
| 1.1.36（已完成） | 安装程序由 NSIS 换成 Inno Setup 7：品牌插画欢迎/完成页、可改路径、桌面/开始菜单快捷方式勾选、完成页运行；覆盖升级清理旧 NSIS 卸载项并保留数据；静默参数改 `/VERYSILENT /DIR=` |
| 1.1.37（已完成） | 设置新增「启动与语言」：开机自启（HKCU Run，`--tray` 托盘启动）与界面语言（跟随系统/简体中文/English，切换提示并自动重启）；英文界面覆盖主窗口/新建下载/设置/解析结果/网盘登录/托盘/任务状态与常见错误 |
| 1.1.38（已完成） | 界面语言扩展到 12 种（跟随系统 + 简体中文/繁體中文/English/日本語/한국어/Français/Deutsch/Español/Italiano/Polski/Português/Русский）；语言胶囊改为下拉框，展开一屏列出本名，11 套手写翻译覆盖全部窗口/提示/任务状态/引擎错误，占位文字同步翻译 |
| 1.2.0（已完成） | 十家网盘（夸克/UC/123/阿里/115/百度/迅雷/移动/天翼/蓝奏）分享解析与直链全部实测（蓝奏公开分享免登录）；下载/探测每次重建连接时动态读取 Windows 系统代理；YouTube/X 等提取站点的悬浮「Lensing」按钮优先走 yt-dlp 音视频合并；扩展 1.2.0 |
| 1.2.22（已完成） | 安装包默认安装浏览器扩展：CRX3 签名（`scripts/build_extension_crx.py`），写 HKCU Edge/Chrome 外部扩展注册，卸载/取消勾选清理；便携包附 CRX |
| 1.2.23（已完成） | 本地 API 按解析后的主机名校验来源并拒绝无 `Origin` 跨站 GET；`ReserveOutput` 防同名任务互毁；空响应退避重试；HLS 续传/限速；新增 `tests/engine` 与 `tests/smoke_gui.py` |
| 1.2.24（已完成） | 安装器覆盖升级沿用上次任务勾选，不再丢扩展注册；`RemoveExtKeys` 只删指向本安装目录或失效的注册；冒烟测试防误动本机 |
| 1.2.25（已完成） | 设置语言选择改 `ToggleButton` + 独立 `Popup` 弹层（不随鼠标移开消失、下方空间不足时内部滚动）；`SlimScrollBarStyle` 重做为 Windows 11 设置同款（3 px 细条、悬停/拖动 6 px、轨道悬停、无箭头）；网盘文件/服务下拉、账号窗口、确认框接入 `ScrollSmoother` + `ScrollBarFeel`；`ScrollSmoother.Wheel(int)` |
| 1.2.26（已完成） | 修复语言选择弹层滚动条滚完几乎看不见：`ScrollBarFeel` 空闲不透明度 0.3→0.62（静止细条 #C0C0C0 清晰可见），滚动后保持全亮 1.1→1.4 s；全局滚动条同步 |
| 1.2.27（已完成） | 去掉滚动条撞边压缩回弹：`ScrollBarFeel` 移除滑块 `ScaleTransform` 弹簧动画（0.88 压缩 + 过冲回弹），改为纯淡入淡出；`ScrollSmoother` 移除 `EdgeHit`；滑到顶/底直接停住 |
| 1.2.28（已完成） | 新增趣味界面语言「文言」（`lzh`）与「猫语」（`lol`）：手写 260 条翻译表 `scripts/loc_src/lzh.txt`、`lol.txt`，生成 `LocTables.Lzh.cs`/`LocTables.Lol.cs`，`Loc.Choices` 共 19 种 |
| 1.2.29（已完成） | 新增 `MessageDialog`（FluentWindow）：刷新图标徽标 + 提示文字 + 「稍后 / 立即重启」按钮，替换语言变更后的系统 MessageBox；新增文案「立即重启」「稍后」（262 条，全语言翻译） |
| 1.2.30（已完成） | 修复非中文界面设置里选语言后开关仍显示旧值：模板文字改 `{Binding Content, RelativeSource=TemplatedParent}`，`UiLocalizer.HasBinding` 同时检查 `GetBindingExpressionBase`（不再覆写模板绑定） |
| 1.3.0（已完成） | 稳定性版本（全面 bug 排查）：HLS `#EXT-X-MEDIA-SEQUENCE` 解析、HLS+音频配对、保留设备名多点、弱 ETag If-Range、403 重解析取消令牌；`/api/download` 显式文件名、字节级头解析、恒定时间令牌比较、resolve/extract 错误透传、`/api/tasks` 增加 `seconds`、配置保存加锁；搜索框 Delete 不删任务、非中文二次启动唤出主窗口、UiLocalizer 跳过绑定并翻译新生成任务行、语言切换/端口校验/窗口标题等界面修复；扩展 1.3.0 修复阿里云盘登录 JSON 同步与空引用；安装器用互斥体检测运行中、便携包去 `__pycache__` |
| 1.3.1（已完成） | 网盘文件窗口底部状态栏由单行省略改为自动换行，解析器返回的长错误（如百度网盘需要登录的完整指引）不再被截断；登录窗口状态文字同步换行；解析器里过时的网盘登录指引（「设置 → 网盘登录」「回到新建下载会弹出登录窗口」）改到当前入口「网盘文件」窗口右上角「管理网盘登录」→ 网页登录；扩展 1.3.1 仅版本对齐 |
| 1.1.17（已完成） | 通用外部提取器：yt-dlp 包装器、YouTube/X 自动识别、视频+音频合并、`/api/extract`；提取器任务按解析文件名落盘 |
| 1.1.16（已完成） | 修复任务「更多」菜单继承 Segoe Fluent Icons 导致中文菜单项变成方块；菜单显式使用界面字体 |
| 1.1.15（已完成） | 网盘登录一次：设置 → 管理网盘登录，十家网盘各存一份 Cookie（DPAPI），按分享链接域名自动取用；服务识别注册表覆盖 quark/uc/baidu/aliyun/115/123/xunlei/139/lanzou/tianyi；未接入的解析器给出明确提示 |
| 1.1.14（已完成） | 网盘分享链接接入 GUI：粘贴常见网盘链接自动勾选、`?pwd=` 自动填提取码、解析后文件勾选批量建任务；解析来源/Cookie/提取码 DPAPI 持久化；403 自动重解析一次；新增 `/api/resolve` 与设置里的解析器命令 |
| 1.1.13（已完成） | 搜索框聚焦时隐藏占位提示，光标不再与“搜索任务”文字重叠；失焦且为空时恢复提示 |
| 1.1.12（已完成） | 设置与新建下载共用 App 级细滚动条（12 px 热区、8 px 圆角滑块、悬停轨道）；两个对话框接入同一个平滑滚动器，滚轮约 200 ms 缓出、点轨道平滑翻屏 |
| 1.1.11（已完成） | 收起更跟手：收起时长 240→160 ms；动画期间对高级选项内容用 BitmapCache（按缓存位图裁切），减少软件渲染的逐帧重绘，结束即清除 |
| 1.1.10（已完成） | 修复「高级选项」在滚动状态下收起时的跳动：收起动画同步把滚动位置滑回新的最大值，不再瞬间夹到顶部 |
| 1.1.9（已完成） | 新建下载滚动改为约 200 ms 缓出平滑滚动（滚轮/触控板）；点击滚动条空白轨道平滑翻一屏；拖动滑块不变 |
| 1.1.8（已完成） | 「高级选项」弹性展开：520 ms 关键帧内容弹入（+9 px 过冲、−3 px 回弹）＋380 ms 裁切展开；滚动条重做：8 px 圆角滑块、悬停显示轨道、12 px 热区 |
| 1.1.7（已完成） | 新建下载「高级选项」改为轻量自绘展开（后台预热 + 细滚动条槽位），连续展开/收起 15–47 ms（首次约 0.2 s），不再卡顿或横向跳动 |
| 1.1.6（已完成） | 修正空闲 API 绿点被裁成半圆（空闲宽度留足 8px 圆点） |
| 1.1.5（已完成） | API 状态真正缩成小绿点，悬停立即弹性展开显示端口；关闭 API 隐藏，失败红字 |
| 1.1.4（已完成） | 关闭到托盘后从开始菜单/再次双击恢复时纯白：改为窗口消息让运行中的实例自己 Show/Activate；隐藏→第二实例→恢复正常 |
| 1.1.3（已完成） | 修复压缩单文件首次启动/遮挡时的整窗白屏（改为未压缩自包含单文件 ＋ 软件渲染）；托盘恢复不再短暂置顶 |
| 1.1.2（已完成） | 标题栏 API 状态改为小绿点：悬停显示端口与本机用途；API 关闭时隐藏；仅启动失败显示红字 |
| 1.1.1（已完成） | 安装/卸载时清理 native host 注册；便携/开发副本不再抢占已安装程序的浏览器启动器；HLS 支持 EXT-X-BYTERANGE 与 MAP BYTERANGE；静默安装/卸载遇到运行中的程序不再弹窗卡住 |
| 1.1.0（已完成） | 桌面端 C# / .NET 8 + WPF Fluent 重写：托管分段引擎、HLS/AES-128、音视频配对、内置 API、队列/托盘/剪贴板、自包含单文件；旧任务自动导入；CLI 保留 |
| 1.0.1（已完成） | 更名 Lensing：可执行文件/命令/安装目录/扩展 host 改名，旧 `TurboGet.ini`/`TurboGet.tasks` 自动迁移；功能与 1.0.0 相同 |
| 1.0.0（已完成） | Windows 单机稳定版：NSIS 每用户安装包、DPAPI 凭据、任务/配置原子写、跨进程文件名预留；安装包未签名 |
| 1.x | Core 服务化 + SQLite/JSON-RPC；代码签名与 winget/Store；WebDAV/SFTP、原生分段 FTP；跨平台 |

## 已知局限与改进方向

- **仅 Windows x64（win64）：** 发布包只有 64 位构建，32 位 Windows 无法运行。桌面端（.NET 10 + WPF）与 CLI（`Lensing.Cli`）都基于同一套 `Lensing.Core`（.NET 10，自包含发布）；跨平台需要补 .NET 的 Linux/macOS 打包与 DPAPI/注册表等平台层适配（1.x 计划）。
- **HLS/DASH 续传边界：** HLS 分片与 DASH 分片都并发下载并支持续传（已完成分片分别在 `<输出>.lensing-hls`、`<输出>.lensing-dash` 及音轨旁路 sidecar，重跑跳过）；但直播 HLS、动态 MPD（`type=dynamic`）、DRM/ContentProtection、多 Period 与嵌套子 `sidx` 的 DASH 暂不支持（单层 `SegmentBase` on-demand 自 1.8.9 起支持）；播放列表/清单变化（分段 URL 路径或 Range 列表不同）会自动重建缓存，仅链接签名 query 参数刷新可复用已完成分片。普通文件任务用 `<输出>.lensing/`（`state.json` + `part-NNN.bin`）续传，带强 ETag/If-Range 校验（资源变化会拒绝续传，加 `--force` 重下）。
- **SOCKS5：** 可用 `--proxy socks5://[user:pass@]host:port`（`socks5h://` 按 `socks5://` 处理），由 .NET `SocketsHttpHandler` 原生支持，支持匿名与用户名/密码两种握手；FTP/FTPS 由 curl 直接走 SOCKS5。
- **FTP/FTPS：** 复用系统 `curl.exe`，只支持被动模式；FTP 本身是单流，`-t` 无效；隐式 FTPS（`ftps://`）可用，显式 `AUTH TLS` 升级暂未暴露；FTP 续传依赖服务器的 `REST`/`SIZE` 支持（不支持时重建失败会从头重下一次）。
- **扩展安装与权限：** 商店上架材料已准备（[docs/store](docs/store/README.md)），审核通过前可用开发者模式加载；只接管 http(s)，blob:/data: 不处理；接管后浏览器下载条目会被取消，进度看工具栏角标、弹窗或 GUI 列表（0.4.5 起扩展任务会出现在 GUI）。0.7.0 起嗅探到的媒体会把 Referer/User-Agent/Cookie 一并交给本机 Lensing（仅保存在扩展内存、只发往 127.0.0.1），因此需要 Referer/Cookie 的防盗链站点也可直接下载；0.11.2 起全部提交路径都会按目标 URL 读取浏览器 Cookie（`cookies` 权限，含 HttpOnly），同样只发往本机；命令行仍可用 `--cookie` / `--header` 手动指定。
- **界面语言：** GUI 提供 19 种语言（含文言、猫语两种趣味语言）并可跟随系统；阿拉伯语/希伯来语等 RTL 语言与 CLI 本地化未做；翻译源在 `scripts/loc_src/*.txt` 与 `Loc.cs`，修正后运行 `py -3 scripts/gen_loc.py`。
- **代理：** 未显式指定时每次新建连接都会重新读取环境变量（`HTTPS_PROXY` 等）与 Windows 系统代理（注册表 `ProxyEnable/ProxyServer`），不读取第三方代理软件的分流规则；也可用 `--proxy host:port` / `http://host:port` / `socks5://[user:pass@]host:port` 显式指定。
- **自动分片是静态估算：** 默认分片只按文件大小与连接数取整，不含链路速度探测；对限速/不均衡链路可用 `-c` 固定或 `--threads-min/--threads-max` 自适应连接数。
- **超大文件每次全量算 SHA-256：** 数百 GB 时会增加可观时间，可改为可选/分块校验。
- **少数站点兼容性：** 个别服务器对 Range/HTTP2 处理异常（实测 Hetzner 测速站返回 WinHTTP 12152），会给出明确错误；可重试或换镜像。

## 目录结构

```text
Lensing/
├── app/
│   ├── Lensing.Core/     # 内核类库（.NET 10，无 WPF）：下载引擎、HLS、DASH、音视频配对、后处理、整站抓取、
│   │                     #   本地 API、解析器/提取器运行器、任务队列、设置与任务存储、19 种界面语言 Loc 表
│   ├── Lensing.Cli/      # 命令行前端（输出 lensing.exe，自包含单文件；下载/grab/serve/resolve/更新检查）
│   └── Lensing.App/      # 桌面端（C# / .NET 10 + WPF-UI Fluent 界面、对话框、托盘、本地 API 宿主）
├── browser-extension/    # Edge/Chrome MV3 扩展（弹窗、右键、下载接管）
├── installer/            # Inno Setup 7 脚本 + 向导插画（开始菜单/卸载/升级）
├── tests/
│   ├── range_server.py   # 本地测试服务器（Range/限速/故障/ETag/Basic 认证）
│   ├── proxy_server.py   # 测试用 HTTP 转发代理
│   ├── ftp_server.py     # 最小 PASV FTP 服务器（SIZE/REST/RETR，可限速）
│   ├── socks_server.py   # 最小 SOCKS5 服务器（CONNECT，可选用户名密码）
│   ├── bench_report.py   # 连接数×分片×限速 基准矩阵（Markdown）
│   ├── bench_dynamic_split.py # 动态细分有/无耗时对比（Markdown 表格 + 条形图）
│   ├── run_tests.py      # 90 个端到端用例 + 基准（含 API、HLS、DASH r=-1/$Time$/Range/SegmentBase 与慢流、认证、Cookie、IPv6、通配符、FTP、SOCKS5、跨进程同名、resolver、diag、断线续传/换文件/镜像校验/无校验器抽样续传/-f 真重下/重试预算/压缩兜底/扩展自动分片迁移/302 凭据域隔离与非 Range 重试/404-429/卡死超时/并发 serve）
│   ├── engine/           # 托管引擎、DownloadManager、HTTP/2 Kestrel 测试与本地 API 测试（104 项；直接编译引擎/DownloadManager/后处理等 Lensing.Core 源码）
│   ├── state/            # 状态库/日志/诊断测试（141 项检查；SQLite 迁移与损坏重建、DPAPI、连接上限、自动分类规则/移动、媒体自动转 MP4 开关/任务字段、API 任务与网盘刷新字段持久化、日志轮转、诊断脱敏、并发写）
│   └── smoke_gui.py      # 发布版桌面应用与安装器冒烟测试（启动/下载/暂停/继续/取消/扩展注册）
├── scripts/              # 便携包、Inno Setup 安装包、CRX3 签名、扩展 zip、校验和、翻译表生成
├── docs/
│   ├── store/            # 扩展商店上架材料（隐私政策/文案/截图）
│   ├── benchmark.md      # 基准方法与原始数据
│   ├── transcript.md     # 典型运行输出样例
│   └── screenshots/      # 运行截图（CLI/GUI/扩展）
├── examples/usage.md     # 更多用法示例
├── VERSION               # 版本号单一来源（1.8.12）
├── CHANGELOG.md          # 版本变更记录
├── docs/releasing.md     # 发布手册（bump → CI → tag 自动发 Release）
├── README.md
└── LICENSE (MIT)
```

## 来源与 AI 使用声明

```text
使用工具：Qoder（Qoder 桌面 AI 编程智能体，由大模型参与编码、调试与文档编写；本机另提供
          只读审计的并行子代理辅助排查）。

参与环节：需求梳理与方案比较、命令行（调度/网络/续传/HLS/DASH/FTP/SOCKS5/抓取/后处理；1.4 起为 C# 实现）、
          C# / .NET 10 + WPF 桌面端（托管下载引擎、本地 API、界面与对话框、19 种语言表）、
          网盘解析器与外部提取器插件接入、浏览器扩展（MV3）、测试服务器与自动化测试、
          构建/打包/发布脚本、README/CHANGELOG/STATUS 等文档初稿。

本人完成的设计、修改与判断（Northern001）：
          - 选题与范围：面向「服务器按连接限速」的真实下载痛点，确定多连接分段 + 续传 + 校验
            的核心目标，并逐步扩展到浏览器接管、网盘解析与桌面应用；
          - 关键取舍与验收：0.x 小步发布与测试门槛 → 1.0 的每用户安装包 / DPAPI / 原子写 /
            跨进程文件名预留优先级；1.1 决定用 C# / .NET 8 + WPF 重写桌面端而保留 C++ CLI；
            1.2 网盘文件管理、回收站与趣味语言（文言 / 猫语）；1.3 交作业前全盘排查与修复；1.4 拍板把 C++ CLI 全部迁到 C#（抽出 `Lensing.Core`、新增 `Lensing.Cli`）后退役 C++ 实现；
          - 亲自使用每一版并给出验收结论与问题反馈：例如语言选择框「稍微一移开就消失」、
            滚动条「一动滚轮就消失 / 弹性不自然」、切换语言后开关仍显示旧值、旧式系统
            MessageBox 太丑等，都是本人在实际使用中截图反馈，由 AI 定位修复后本人复测确认；
          - 对 AI 的输出做审查：不直接接受未经验证的结论，要求每个修复都有可复现的测试或截图
            （如 1.3.0 的独立只读审计结果逐条复核后才修复）。
          日常答疑、验收反馈与最终提交决策由本人负责。

验证方法及结果（v1.3.0，2026-12-16/17）：
          - CLI：`py tests/run_tests.py` 54/54 通过（含 HLS/DASH、FTP/FTPS、SOCKS5、限速、
            跨进程同名、API 安全回归等）；16 MiB、每连接限速 2 MiB/s 基准 8 连接约为单连接的
            5–7 倍；
          - 桌面端：`dotnet run --project tests/engine -c Release` 22 项全部通过（分段、续传、
            HLS/AES-128、配对合并、限速、API 来源校验等）；`tests/smoke_gui.py` 在 CI 的新
            Windows 环境上验证发布版启动、API 下载/暂停/继续/取消与安装器扩展注册；
          - 安装与升级：静默安装 1.3.0 exit=0，`/api/ping` 返回 1.3.0，CRX/解包/注册表版本
            一致；覆盖升级保留 `Lensing.ini` 与任务；GitHub Actions 每次提交自动跑全部测试并
            产出安装包/便携包/扩展包；
          - 界面：关键界面截图与最终版本一致（docs/screenshots/gui-main.png 等）；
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

引用与复用的外部资源：WinHTTP / Win32 / Direct2D（1.4.0 退役的 C++ CLI 与旧版 GUI 时代）；.NET 10、WPF、WPF-UI
          4.3.0（Fluent 控件与 FluentWindow）、Microsoft.Web.WebView2、System.Security.
          Cryptography.ProtectedData（DPAPI，NuGet）；Python 标准库与 python-docx（仅用于
          本地生成交作业文档，不随程序分发）；ffmpeg 为可选外部工具（不随项目分发）；
          docs/store 中商店文案与隐私政策为自写。未复用其它下载器的源代码。
```

## 安全与参与

安全策略与威胁模型见 [SECURITY.md](SECURITY.md)；构建、测试、提交约定见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## License

MIT，见 [LICENSE](LICENSE)。

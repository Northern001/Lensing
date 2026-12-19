# 外部提取器（YouTube / X 等签名站点）

Lensing 的分段引擎只认直链；有些站点（YouTube、X、Instagram 等）不提供普通文件 URL，而是签名、短时有效、音视频分离的流。这类站点交给**外部提取器**：一个本机程序把页面 URL 换成直链/轨道，再交给 Lensing 的现有引擎下载、合并。

## 它是怎么工作的

外部提取器和网盘解析器使用同一套协议 v1：Lensing 启动命令，把一个 JSON 文件路径作为唯一参数传给它：

```json
{ "url": "https://www.youtube.com/watch?v=...", "cookie": "...", "password": "", "userAgent": "Lensing/1.1.17" }
```

提取器在 stdout 打印 TAB 分隔的行：

```text
OK
FILE<TAB>视频直链<TAB>文件名<TAB>字节数<TAB>Referer<TAB>Cookie<TAB>User-Agent<TAB>音频直链
NOTE<TAB>说明
```

- 第 8 个字段是可选的音频直链。存在时 Lensing 会分别下载视频和音频，再用 ffmpeg 合并为 MP4；不存在时就是普通单文件下载。
- 其余规则与网盘解析器相同：`UNHANDLED` / `ERROR<TAB>说明`、最多 500 个文件、120 秒、stdout 只放协议行。
- 提取器命令只能来自设置或程序目录自动发现，API 请求方不能传任意命令。

## 内置的原生 yt-dlp 运行器与一键安装（1.8.0）

`YtDlp.cs` 直接运行 yt-dlp，**不需要 Python**，规则与 `extractors\ytdlp.py` 一致：

1. 查找顺序：`LENSING_YTDLP` 环境变量（可带参数）→ 程序目录 `extractors\yt-dlp.exe` → PATH 的 `yt-dlp.exe` → `py -3 -m yt_dlp` → `python -m yt_dlp`；
2. 运行 `yt-dlp -J --no-warnings --no-playlist [--proxy <设置里的代理>] <url>`；
3. 选最佳组合格式；没有组合格式时选最佳视频 + 最佳音频（优先 http(s) 直链、MP4/H.264、M4A）；
4. 输出与协议 v1 相同的 FILE 行（含音频直链）与 NOTE。

一键安装 / 更新：设置 → 连接 → 「安装 yt-dlp」/「更新 yt-dlp」，或命令行 `lensing extractor install`（`lensing extractor status` 查看版本与来源）。它下载官方 `yt-dlp.exe`（GitHub Releases 最新版，可用 `LENSING_YTDLP_URL` 覆盖用于镜像/测试）到 `extractors\yt-dlp.exe`，**先运行 `--version` 校验通过再原子替换**；失败时保留旧文件并提示原因。

常见失败的中文提示：不支持该链接（Unsupported URL）、需要登录或人机验证、视频不可用、区域限制、HTTP 403、网络/代理无法访问；其他错误回退到 yt-dlp 的最后一行 stderr。`extractors\ytdlp.py` 包装器保留作为回退（也优先使用程序目录的 `yt-dlp.exe`），自定义提取器仍可在设置里填命令覆盖。

国内访问 YouTube 需要给 yt-dlp 代理：在 Lensing 设置里填好代理（会传给提取器），或设置环境变量 `LENSING_PROXY=http://127.0.0.1:7897`。

## 用法

0. 在 设置 → 连接 点「安装 yt-dlp」（或 `lensing extractor install` / `py -m pip install -U yt-dlp`），需要的话填好代理。
1. 新建下载里粘贴 YouTube / X 的页面链接；识别到这类站点会自动勾选「外部提取器」。
2. 点「开始下载」，yt-dlp 解析后弹出文件列表（名称/大小；有音频会一起合并）。
3. 勾选并添加任务；下载、暂停/继续、403 重新提取与普通任务一致。

设置 → 连接 → 外部提取器命令 可以替换成任意遵守协议的程序（`extract.exe`、`extract.py` 或你自己的包装器）；留空时自动查找程序目录的 `extractors`。

## API

```text
GET /api/extract?url=<页面链接>&cookie=...&password=...
```

返回与 `/api/resolve` 相同，但每个文件多一个 `audio` 字段（音频直链）。只使用本机配置的提取器，请求方不能传命令。

## 边界

- 提取器是消耗品：站点改版、签名变化都可能让它失效；升级 yt-dlp 通常就能修好。
- 签名直链会过期；Lensing 遇到 403 会重新运行一次提取器换新链。
- 只下载你有权访问的内容；YouTube 等平台的服务条款和版权规则由你自行遵守。本项目不提供 DRM 破解、付费内容绕过或登录绕过。

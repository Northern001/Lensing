# Lensing 当前状态与交接（STATUS）

> 更新：2026-12-24。这个文件是长期项目的「接续入口」：新会话先读它和 [ROADMAP.md](ROADMAP.md)，再动手。长期产品线与架构方向见 [docs/SUITE.md](docs/SUITE.md)。

## 快照

- 版本：**1.8.8**（2026-12-24：跳转安全与非 Range 底线——HTTP 探测/分片/单流/抽样改手动安全跟随 301/302/303/307/308（≤10 跳、仅 http/https、全程纳入 StallAsync 看门狗），手动 Cookie/Authorization/Proxy-Authorization/URL userinfo 只发往与原始 URL 同主机地址、跨主机自动剥离，各跳 Set-Cookie 由共享 CookieContainer 按 RFC 域规则收集合并，`--user` 凭据经 CredentialCache 绑定原始源站 URI；分片基础地址默认直连 probe.FinalUrl（主源失败重试回退 o.Url，主源按 src==0 判定），不再每个分片重走源站 302；不支持 Range/chunked 单流支持 `--retries` 任务内有界重试（严格 N+1 次完整请求，断流/超时/5xx/408/429/503 与 Retry-After 生效，4xx 与磁盘错快失败，成品字节数核对 Content-Length）并在写盘时流内算 SHA-256 免二次读盘；CLI 74→76、`tests/engine` 48→55、`tests/state` 141；main CI 51483468850 绿、tag CI 51484646534 绿）
- 平台：Windows 10/11 x64。桌面 `lensing-gui.exe`（`app/Lensing.App`）与 CLI `lensing.exe`（`app/Lensing.Cli`）都是 **.NET 10 自包含单文件**，共享 `app/Lensing.Core` 内核（无 WPF）；本机 SDK 10.0.405 与 8.0.428 并存于 `D:\Programs\dotnet`。1.6.0 起 Core 引用 `Microsoft.Data.Sqlite` 10.0.16（原生 `e_sqlite3.dll` 打进单文件：CLI 开 `IncludeNativeLibrariesForSelfExtract`）
- 仓库：https://github.com/Northern001/Lensing（Public，main）
- HEAD：本文件所在提交（`git log -1`）；tags：`v0.1-demo`、`v1.7.0`、`v1.6.1`、`v1.6.0`、`v1.5.0`、`v1.4.0`、`v1.3.2`、`v1.3.1`、`v1.3.0`、`v1.2.30`、`v1.2.29`、`v1.2.28`、`v1.2.27`、`v1.2.26`、`v1.2.25`、`v1.2.24`、`v1.2.23`、`v1.2.22`、`v1.2.21`、`v1.2.20`、`v1.2.19`、`v1.2.18`、`v1.2.17`、`v1.2.16`、`v1.2.15`、`v1.2.14`、`v1.2.13`、`v1.2.12`、`v1.2.11`、`v1.2.10`、`v1.2.9`、`v1.2.8`、`v1.2.7`、`v1.2.6`、`v1.2.5`、`v1.2.4`、`v1.2.3`、`v1.2.2`、`v1.2.1`、`v1.2.0`、`v0.2-demo`、`v0.3-demo`、`v0.3.1-demo`、`v0.4.0-demo`、`v0.4.1-demo`、`v0.4.2-demo`、`v0.4.3-demo`、`v0.4.4-demo`、`v0.4.5-demo`、`v0.4.6-demo`、`v0.4.7-demo`、`v0.4.8-demo`、`v0.5.0-demo`、`v0.5.1-demo`、`v0.5.2-demo`、`v0.5.3-demo`、`v0.5.4-demo`、`v0.6.0-demo`、`v0.7.0-demo`、`v0.7.1-demo`、`v0.7.2-demo`、`v0.7.3-demo`、`v0.7.4-demo`、`v0.8.0-demo`、`v0.8.1-demo`、`v0.9.0-demo`、`v0.10.0-demo`、`v0.10.1-demo`、`v0.10.2-demo`、`v0.11.0-demo`、`v0.11.1-demo`、`v0.11.2-demo`、`v0.12.0-demo`、`v0.13.0-demo`、`v0.14.0-demo`、`v0.14.1-demo`、`v0.14.2-demo`、`v0.15.0-demo`、`v0.16.0-demo`、`v0.16.1-demo`、`v0.17.0-demo`、`v0.18.0-demo`、`v0.18.1-demo`、`v0.18.2-demo`、`v0.19.0-demo`、`v0.19.1-demo`、`v0.20.0-demo`、`v0.21.0-demo`、`v1.0.0`
- 最新 Release：v1.8.8（正式版，id 495490730，5 个资产）：`Lensing-1.8.8-setup.exe`（82,877,693 B，sha256 30b01939…）、`Lensing-1.8.8-setup-lite.exe`（5,589,739 B，sha256 3c3b4db1…）、`Lensing-1.8.8-win64.zip`（107,463,622 B，sha256 53feebd1…）、`Lensing-extension-1.8.8.zip`（46,447 B，sha256 e0dfdb4e…） 与 `SHA256SUMS.txt`（535 B，sha256 fc19ecf9…）；tag `v1.8.8`（annotated，对象 d515ca6db62cb5a8cdaae04fcb467a61845a3bf7）由 release commit 5de79de7da 触发 tag CI 51484646534 构建并自动发布；安装包未签名。v1.8.7（id 495023458）及更早资产保留为历史（交作业提交的是 v1.3.0）
- CI：GitHub Actions `build`（`actions/setup-dotnet` 10.0.x；`node --check` 扩展脚本；`dotnet publish app/Lensing.Cli` 构建 CLI + 76 用例 + `tests/engine` 55 项 + `tests/state` 141 项 + .NET 10 发布桌面端（自包含与框架依赖 lite 两套，含 lite CLI）+ 便携包 + Inno Setup 7 完整/精简两套安装包 + `tests/smoke_gui.py` 对两套安装包各跑一次冒烟；tag 触发自动 Release（5 个资产））
- 测试：CLI `py tests/run_tests.py` → **76/76**（缺 ffmpeg 时合并/转码相关用例跳过；含真实 Akamai BBB MPD 手工实测、API 安全回归、双源镜像、FTP 续传、SOCKS5 认证/CONNECT、跨进程同名、resolver 多文件/UNHANDLED/ERROR），基准 8 连接 **5–7x**（多次运行波动）；`py tests/bench_report.py` 输出矩阵报告到 `docs/bench-report.md`；HTTP/2 用 raw.githubusercontent.com 实测（探测行显示 `(HTTP/2)`）。1.1 GUI 实测：24 MiB 分段哈希一致、暂停/继续（限速服务器 512 KiB/s×4）与取消清理、HLS master/media 串接哈希一致、ffmpeg 配对合并 h264+aac、API 令牌 401/200 与 DPAPI 重启、Host/Origin 403、native host `ensure`、托盘关闭/单实例激活、剪贴板自动建任务、自包含 exe 冷启动；1.1.14 网盘 E2E：fake resolver 两文件（含 per-file Cookie/UA）下载大小/哈希一致、`/api/resolve` ok/error/unhandled、403→自动重解析→完成（解析器调用 2 次）、自动勾选与 `?pwd=` 回填、安装目录 `resolvers\resolve.py` 自动发现
- 1.8.8 验证：CLI 76/76（181.9 s，6.2x）、engine 55、state 141（发版后又在 1.8.8 Release 构建上复跑 141/141 通过）；本机安装版升级 1.8.8（GitHub Release 大资产存储在本机网络限速约 108 KB/s，故本机安装包由同一已测源码经正式 `scripts/build_installer.py` 打包；CI Release 5 个资产官方 `digest` 与 `SHA256SUMS.txt` 交叉一致，CI 扩展 zip 已实际下载核对 SHA-256 与官方 `digest` 一致、11 个条目含 `chunk_setting.js` 且 manifest 为 1.8.8）。安装器 exit 0、GUI FileVersion 1.8.8.0、CLI FileVersion 1.8.8.0、`/api/ping` 1.8.8、SQLite `integrity_check=ok`、任务数 0、用户两个大文件大小不变（6,442,450,944 / 4,398,002,417 B）；安装目录 `extension\unpacked`（与仓库逐文件哈希零差异）与 `Lensing.crx` 已同步到 1.8.8（同步前备份到 `tmp/install_backup_ext_188`）。解锁状态下 Edge 运行中的未打包扩展已在新 helper 窗口（hwnd 6161696，严格可见窗口句柄差集）只对 Lensing 卡片 Invoke「重新加载」，卡片由「版本 1.8.7」变为 `Lensing 下载接管 版本 1.8.8 解压缩扩展 扩展开启`，helper 已关，原窗口句柄复核零丢失。
- 1.8.7 验证：CLI 74/74（174.6 s，6.1x）、engine 48、state 141；本机安装版升级 1.8.7（GitHub Release 大资产存储在本机网络限速约 108 KB/s，故本机安装包由同一已测修复源码经正式 `scripts/build_installer.py` 打包；CI Release 5 个资产官方 `digest` 与 `SHA256SUMS.txt` 交叉一致，CI 扩展 zip 已实际下载核对 SHA-256 与官方 `digest` 一致且内部含 `chunk_setting.js`、manifest 为 1.8.7）。安装器 exit 0、GUI FileVersion 1.8.7.0、CLI FileVersion 1.8.7.0、`/api/ping` 1.8.7、SQLite `integrity_check=ok`；安装目录 `extension\unpacked`（含新增 `chunk_setting.js`，与仓库逐文件哈希零差异）与 `Lensing.crx` 已同步到 1.8.7（同步前备份原扩展目录到 `tmp/install_backup_ext_187`）。后续说明：解锁后已先执行界面重载把 Edge 未打包扩展升到 1.8.7（卡片确认 `版本 1.8.7 解压缩扩展 扩展开启`），随后随 1.8.8 升级一并重载到 1.8.8（见上条）。
- 1.8.6 验证：CLI 73/73（177.3 s，6.5x）、engine 37（改接真实 DownloadManager 后 22→37）、state 141（137→141）；本机静默升级 1.8.6（GitHub Release 大资产存储在本机网络限速约 108 KB/s，故本机安装包由同一已测源码经正式 `scripts/build_installer.py` 打包；CI Release 5 个资产已核齐全且官方 digest 与 SHA256SUMS.txt 交叉一致，官方 CI `setup-lite` 实际下载 SHA-256 亦与 digest 完全一致）。安装器 exit 0、GUI FileVersion 1.8.6.0、CLI FileVersion 1.8.6.0、`/api/ping` 1.8.6、任务数升级前后均为 0、用户两个大文件大小不变（6,442,450,944 / 4,398,002,417 B）；安装目录 `extension\unpacked`（与仓库逐文件哈希一致）与 `Lensing.crx` 已同步到 1.8.6（同步前已备份原目录）；Edge 未打包扩展在新 helper 窗口 `2687728` 内只对 Lensing 卡片点「重新加载」，卡片由 1.8.5 变为 `Lensing 下载接管 版本 1.8.6 解压缩扩展 扩展开启`，helper 窗口已关，用户原窗口 526020 未动且 IsWindow 确认仍在。
- 1.8.5 验证：CLI 69/69（158.4 s，6.6x）、engine 22、state 137（新增下载中百分比不到 100% 的 3 项检查）；本机静默装 1.8.5（`/MERGETASKS=!browserext`）exit 0、FileVersion 1.8.5.0、ping 1.8.5、5 条任务保留（`PC.part1.rar` / `PC.part2.rar` 均已 100% 完成）、安装目录 extension 同步 1.8.5、Edge 未打包扩展重载到 1.8.5（helper 窗口 11340214 用完关闭，用户窗口 67186 未动）；UIA 实测主窗口两条迅雷任务显示 100% · 已完成。
- 1.8.4 验证：CLI 69/69（158.7 s，6.5x）、engine 22、state 134（新增 `PercentText` 刷新检查）；本机静默装 1.8.4（`/MERGETASKS=!browserext`）exit 0、FileVersion 1.8.4.0、ping 1.8.4、5 条任务保留、安装目录 extension 同步 1.8.4、Edge 未打包扩展重载到 1.8.4（helper 窗口 7145300 用完关闭，用户窗口 67186 未动）；重试两条迅雷任务后 UIA 实测主窗口显示「1.60 GB / 4.10 GB · 39%」「3.40 GB / 6.00 GB · 57%」，百分比与已下载量一致并随进度刷新。
- 1.8.3 验证：CLI 69/69（160.0 s，6.5x）、engine 22、state 132；本机静默装 1.8.3（`/MERGETASKS=!browserext`）exit 0、FileVersion 1.8.3.0、ping 1.8.3、5 条任务保留、安装目录 extension 同步 1.8.3（10 个文件与仓库一致）、Edge 未打包扩展重载到 1.8.3（helper 窗口 855492 用完关闭，用户窗口 67186 未动）；用 API `GET /api/tasks/12/resume`、`/api/tasks/13/resume` 重试两条迅雷任务：提示「直链已刷新，重新下载…」，url 换成新 `vod*` 直链并继续从断点下载（实测 ~320–550 KB/s，比之前单连接限速时快），解析器复用已有转存副本（sha256 799c4d42…，仓库与安装目录一致）无需额外云盘空间。
- 1.8.2 验证：CLI 69/69（159.3 s，6.6x）、engine 22、state 132（新增 `Secret.CookieForHeader` 检查）；本机静默装 1.8.2（`/MERGETASKS=!browserext`）exit 0、FileVersion 1.8.2.0、ping 1.8.2、5 条任务保留、安装目录 extension 同步 1.8.2、Edge 未打包扩展重载到 1.8.2（helper 窗口 9964062 用完关闭，用户窗口 67186 未动）。迅雷限速复测结论见 1.8.2 节。
- 1.7.0 验证：CLI 62/62（113.4 s，5.5x，含 4 个新用例与恢复的动态细分断言）；`tests/engine` 22 项；`tests/state` 99 项检查；`tests/smoke_gui.py dist/app-1.7.0/lensing-gui.exe` 通过（含退出后 SQLite 两条 API 任务 IsApi=true 校验）；`tests/bench_dynamic_split.py`：9 MiB/8 连接/1 MiB 分片/256 KiB/s/连接，关闭 8.01 s → 开启 5.99 s（约 25% 更快）
- 1.6.1 验证：CLI 58/58（108.7 s，4.7x）；`tests/engine` 22 项；`tests/state` 97 项检查；`tests/smoke_gui.py dist/app-1.6.1/lensing-gui.exe` 通过；本地构建 `lensing.exe` 39,065,512 B、`lensing-gui.exe` 183,906,060 B、本地 setup 82,779,010 B / zip 109,819,856 B
- 1.6.0 验证：CLI 55/55（101.3 s，4.7x）；`tests/engine` 22 项；`tests/state` 75 项检查（schema/DPAPI/迁移/日志轮转/诊断脱敏/并发写）；`tests/smoke_gui.py dist/app-1.6.0/lensing-gui.exe` 通过（含 Lensing.db 创建、ini 导入、删除 ini 后从库读设置、结构化 jsonl 校验）；本地构建 `lensing.exe` 39,061,515 B、`lensing-gui.exe` 183,895,820 B、本地 setup 82,744,500 B / zip 109,811,547 B
- 浏览器扩展：仓库与安装目录扩展版本 **1.8.8**（manifest / 重签 CRX / unpacked 已对齐 1.8.8，CRX 与商店 zip 均含 `chunk_setting.js`）；本机 Edge 开发者模式未打包扩展指向仓库 `D:\Downloads\Qoderfile\Lensing\browser-extension`（Secure Preferences `path` 已核），**Edge 界面中的未打包扩展已实际重载到 1.8.8**（卡片 `Lensing 下载接管 版本 1.8.8 解压缩扩展 扩展开启`，dev ID 固定 `nccabneokjklhpbchcnmfofhhngipjhp`）。商店：0.8.1（TurboGet 下载接管）Live；2026-12-19 提交的 **1.7.0 更新仍在审核中**（审核通过前商店 Live 仍是 0.8.1），1.8.x 商店包尚未提交。
- 本地 API：新版 `lensing-gui.exe` 内置（默认 8765，设置可关/改端口/令牌）；纯 CLI 仍可 `start-server.bat [目录]` 或 `lensing.exe serve`

## 1.8.8 跳转安全与非 Range 底线包（已发布，2026-12-24）

- **主题**：用户在 1.8.7 收尾留下的两个候选（DASH 修复包 vs 302 与非 Range 包）中指示「哪种最好选哪个」，选定安全底线更硬、收益更直接的 **302 与非 Range 包**。test-first：新测试先在旧 1.8.7 代码上跑出红灯——`tests/engine` 新增 7 项检查中 **6 项失败**：跨主机 302 `leakedCookie=True`（目标 9 次请求收到手动会话 Cookie）、分片源站 302 命中 `origin302Hits=9`（9 个分片全部重走源站跳转）、非 Range 断流 `--retries` 完全无效（`hits=1` 直接失败、持续断流也仅 1 次 GET、429 `Retry-After` 不生效 `elapsed=0.00s hits=1`）；CLI 对应 2 个新用例亦失败。
- **手动安全跳转（`Engine.cs` `SendWithRedirectsAsync`）**：新增 `CreateClient(..., bool manualRedirect = false)`（默认 false，HLS/DASH/FTP/镜像预检等既有调用完全不变）。探测、主源分片、非 Range 单流与无强校验器字节抽样统一传 `manualRedirect: true` 并改走 `SendWithRedirectsAsync`：
  - 手动跟随 301/302/303/307/308，最多 10 跳，非 `http/https` 的 `Location` 直接抛错拒绝；整个跳转链在调用方 `StallAsync` 超时看门狗与取消令牌内执行；`Range` 与 `If-Range` 头逐跳保留。
  - `SameHostAsOrigin` 忽略大小写比较 `Host`：`ApplyHeaders(hopReq, o, sendCreds)` 中 `sendCreds = credentials && SameHostAsOrigin(currentUri, o.Url)`——手动 `Cookie`、自定义头中的 `Cookie`/`Authorization`/`Proxy-Authorization` 与 URL `user:pass` 只在同主机跳发送，跨主机跳一律剥离（普通 Referer/UA/自定义头保留）。
  - 共享 `CookieContainer` 收集各跳 `Set-Cookie`（按域/路径/有效期规则校验归属，原域 Cookie 不会被带到其它域），下一跳把 `jar.GetCookieHeader(currentUri)` 与手动 `Cookie` 合并为单个 `Cookie` 头；探测与各请求共享同一 `cookieJar`。
  - `--user` 凭据：`manualRedirect` 且 `AuthUser` 非空时用 `CredentialCache` 将 Basic/Digest/NTLM/Negotiate 凭据只绑定到原始 `o.Url` URI，`PreAuthenticate=false` 保留源站 401 质询能力，跨域跳绝不携带。镜像请求仍一律匿名（`credentials=false`、`cookieJar=null`）。
- **分片直连最终 URL（`probe.FinalUrl`）**：`partBaseUrl` 取有效的 `probe.FinalUrl`（未跳转即 `o.Url`），作为分片主源地址、`SourceStats` 主源标签和抽样续传请求地址；主源判定从字符串比较改为按主源序号 `primarySource = src == 0`（更准确）。主源失败重试且 `currentUrl != o.Url` 时自动回退 `o.Url` 再试，避免 CDN 签名直链中途失效卡死。`If-Range` 与 206 强 ETag 一致性校验（1.8.6 防线）在所有主源请求保持不变。实测源站 302 命中由 **9 → 1**（仅探测 1 次，目标仍收到全部 9 个分片请求），目标 `destHits=9` 下 `leakedCookie=False leakedAuth=False`。
- **非 Range 单流重试与流内哈希（`DownloadWholeAsync`）**：从「单次尝试、失败即抛、完成后 `HashFile` 整盘再读一遍」改为任务内有界 `while (true)` 重试：
  - `--retries N` 严格对应首发 1 次 + 重试 N 次（共 N+1 次完整请求，每次从第 0 字节重写 `whole.bin`，提示 `retries Nx, no byte-level resume`）；断流/读取空闲超时（`StallAsync` 逐次 `ReadAsync` 看门狗）/5xx/408/429/503 进入重试，429/503 用 `RetryAfterException` 携带 `ParseRetryAfter` 优先于指数退避；404 等 4xx（除 408）抛 `FatalHttpException`、磁盘写抛 `DiskWriteException` 均立即失败不重试；用户取消立即退出。
  - 写盘同时 `SHA256.TransformBlock` 流内计算哈希（写完 `TransformFinalBlock` 得小写 hex），成功后核对写入字节数等于 `Content-Length`（已知长度时）再原子 `File.Move` 交付并清理 `stateDir`，不再 `HashFile` 二次整盘读取。
- **测试与实测数据**：`tests/engine` **48 → 55**（`TestServer` 支持指定监听 host，用 `127.0.0.1` 第二实例与 `localhost` 构成真跨主机测试）：绿灯实测跨主机下载哈希精确且目标 0 Cookie/Auth 泄露、`origin302Hits=1 destHits=9`；非 Range 断流 `--retries 2` 精确 `hits=2` 恢复且内联 SHA-256 精确、持续断流 `--retries 2` 精确 `hits=3` 后失败、429 遵守 `Retry-After` 实测 `elapsed=1.03s` 后 `hits=2` 成功。同主机 302 保留手动 Cookie 并合并 `Set-Cookie`（`hop=abc` + `user=KEEP_ME`）。CLI `tests/run_tests.py` **74 → 76**（新增 `302 cookie scope + FinalUrl direct parts` 与 `no-Range single-stream retries (--retries)` 两例；另把无校验器抽样续传测试在 kill 后等待 0.2s 让旧服务端线程排空再清零 `bytes_sent`，消除采样请求字节造成的 1 字节毛刺）。本机正式二进制实测 CLI **76/76（181.9s，6.2x）**、engine **55/55**、state **141/141**；CHANGELOG/README/CONTRIBUTING/docs/releasing.md 计数同步更新。
- **发布与落地**：release commit `5de79de7da2359ff8993e7769774db753ebe7ce7`（push_api，14 文件变更）→ main CI **51483468850** 绿 → annotated tag `v1.8.8`（对象 `d515ca6db62cb5a8cdaae04fcb467a61845a3bf7`）→ tag CI **51484646534** 绿 → Release **495490730**（5 资产官方 `digest` 与 `SHA256SUMS.txt` 交叉一致，CI 扩展 zip 下载核哈希且 manifest 1.8.8 / 11 条目）。本机静默安装 1.8.8 成功并复核通过；解锁状态下 Edge 未打包扩展界面重载到 **1.8.8** 成功（严格 hwnd 差集，仅操作新 helper，原窗口零丢失）。DASH 修复包留作后续候选。

## 1.8.7 提速专项：扩展自动分片 + 工作窃取 + 慢连接看门狗（已发布，2026-12-24）

- **主题**：按体检报告候选项「1（提速包）」执行，test-first（先在旧 1.8.6 产品代码上跑出新测试红灯：Node 扩展行为测试 5 项失败、CLI 包装用例失败、`tests/engine` 5 项失败——慢片 17.22s 无人窃取、`-t 1` 打印 `Dynamic split: +1`、滴流 20s 超时仅下 304 KB 且看门狗未启动、纯判定方法不存在）。
- **扩展自动分片与迁移（`chunk_setting.js` 新增，`background.js` / `popup.js` / `popup.html`）**：
  - 弹窗分片下拉框新增默认选中的「自动」（`value="0"`）；`DEFAULTS.chunkKiB` 从 `1024` 改为 `0`；`sendDownload` 用 `parseChunkKiB` 解析 `chunk` 参数，默认发 `chunk=0`。
  - 迁移走 `chrome.storage.sync.get(null)` 原始值（不能被 DEFAULTS 预填掩盖是否显式设置）：`chunkSettingVersion < 2` 时把旧默认 `1024`（或未设置）迁移为 `0`、保留显式非默认旧值（如 `512`），写 `chunkSettingVersion: 2` 幂等持久化；之后用户手动选 `1024` 因版本号已是 2 不再被改回。后台 `onInstalled` 也主动触发一次 `getSettings()` 迁移；弹窗 `loadSettings`/`saveSettings` 用同一纯函数模块保证一致。
  - 修掉 `popup.js` 两处 `Number($("chunk").value) || undefined` 把 `0` 吞成 `undefined` 的陷阱；四处 `p.set("chunk", ...)` 也统一规范化。
  - **打包列表补齐**：`scripts/build_extension_crx.py` 与 `scripts/build_extension_zip.py` 使用显式 `FILES` 清单，已把 `chunk_setting.js` 加入两处（已实测重签 CRX 内 zip 11 个条目含 `chunk_setting.js`、商店 zip 也含）；`Lensing.iss` 对 `browser-extension\*` 全量复制，安装目录 `unpacked` 自动包含。CI `build.yml` 增加 `node --check browser-extension/chunk_setting.js`。
- **工作窃取（`Engine.cs`）**：`PartState.End` 改 `Interlocked` 原子读写，新增 `[JsonIgnore]` 的 `Downloaded`（当前分片已落盘字节，Interlocked 读写）供窃取方算剩余量（不写进 `state.json`，序列化格式不变）。队列空且 `activeParts` 非空时，空闲 worker 在 `workLock` 内挑剩余最大的可窃取分片切出后半段 `tail`（`Start = mid`、`End = oldEnd`、独立新文件 `part-{partList.Count:D3}.bin`），原分片 `End = mid - 1`（保证 `mid-1 >= Start + Downloaded - 1` 绝不切进已落盘字节）；worker 取到件后在锁外做节流状态快照、登记进 `activeParts` 再下载，finally 移除 `activeParts`。`DownloadPartAsync` 每次循环重读 `part.Length` 并把 `remainingNow = part.Length - written` 作为读上限，`written` 同步更新 `part.Downloaded` 与 `counter`，到收缩边界即正常返回。空闲无块可切时最多等 `LENSING_IDLE_GRACE_MS`（默认 1000ms）宽限，`activeParts` 一空立即退出。`minStealRemaining = max(256 KiB, min(8 MiB, initialSpan/8))`、每任务窃取次数上限 `max(16, initialParts*2)` 与 4096 总分片上限防止碎片爆炸；`-t 1`（非自适应）下 `allowParallelSplit=false`，既不预切也不窃取（同时治好原 `-t 1` 自拆）。合并仍按 `state.Parts.OrderBy(Start)` 顺序拼接。
- **状态写盘安全**：`SavePartitionSnapshot` 在 `workLock` 内复制独立 `DlState`/`Parts` 快照，锁外通过专用 `stateSaveLock` 串行 `SaveState` 并按 1s 节流，消除 `List` 并发序列化与 `state.json.tmp` 同名碰撞，也不阻塞工作队列锁。
- **自研慢连接看门狗**：`SlowConnWatchdog` 按 `_interval`（默认 2s，`LENSING_WD_INTERVAL_SEC` 可调）在 `_gate` 内对各 `part.Downloaded` 增量计算滑窗速度并取对照同伴速度中位数；调用纯函数 `ShouldPreemptSlowConnection`（9 参数 `internal static`）+ 冷却检查，每轮最多 `_maxPerTick`（默认 2）条、每片上限 `_maxPerPart`（默认 3）次，更新惩罚记录后才 `Cancel` 各候选连接自己的 `attemptCts`。`DownloadPartAsync` 每轮 `attempt` 建链接到 `ct` 的 `attemptCts`，`StallAsync` 传 `attemptCts.Token`（空闲超时仍由 `watchdog` 计时器触发、判为可重试 `IOException`；看门狗触发则抛 `OperationCanceledException` 且 `attemptCts` 已取消而 `ct` 未取消 → 走专用 catch 不计失败重试、80ms 后 `continue` 断点重连；用户取消 `ct` 取消 → 原样抛出 130）。`o.LimitBytesPerSec > 0` 时看门狗整体不启用。workers 等待包在 `try/finally` 中，`finally` 里取消 `wdCts` 并 `await wdTask`，保证进合并前看门狗完全退出。完成备注输出 `Work steal: +N ranges claimed by idle workers` 与 `Slow watchdog: preempted N slow connection(s)`。
- **首跑 CI 暴露的并发竞态与修复（诚实记录）**：首个 release commit e7528bbba1 的 main CI（51389963763）在 4 核 runner 上跑出 72/74（`test_mirror_sources` 与 `test_resume_validator` 两处 `rc=0` 但哈希不匹配，本地 74/74 未复现）。按纪律未打 tag，推隔离临时分支用 `workflow_dispatch` 带审计日志取证，铁证显示原片内层循环已写完（`part.End` 仍为原值、文件已有全片字节）到从 `activeParts` 移除之间存在收尾窗口，被空闲 worker 误切 `End`，而合并按文件 EOF 读导致重复拼入区间；另用确定性测试实锤了“未落盘 state.json 的孤儿分片文件名被新分片复用、误把孤儿旧字节当续传前缀”。结构性修复：分片锁 `part.Sync` 内原子预留写盘游标并据此收缩边界、`Finished` 提前标记、合并按 `part.Length` 限长并校验总长、`state.json` WAL 先落盘再建文件、新分片随机后缀文件名、启动清理孤儿分片文件。无埋点正式代码在同一 GitHub CI runner 分支循环压测 **30× `test_mirror_sources` + 15× `test_resume_validator` 全过（0 失败）**，随后推送修复 commit 再跑 main CI。临时诊断分支已删除。
- **实测基准与测试**：默认参数（无环境变量覆盖）基准：1.8.5 体检同款慢片场景（8 MiB、8×1 MiB、首片 32 KiB/s 连续滴流，1.8.5 实测 32.26s）在 1.8.7 下 **1.84s** 完成（`Work steal: +9`，哈希一致）；2 MiB `-t 1` 16 KiB/s 滴流（理论 128s）由默认看门狗在约 15s 处掐断重连，**16.41s** 完成（`Slow watchdog: preempted 1`，慢流仅发出 320 KiB，哈希一致）。本地三套全绿：CLI **74/74（174.6s，6.1x）**、engine **48**、state **141**；CI main 与 tag 构建（含 74 CLI、48 engine、141 state、两套安装包冒烟）全绿。
- **发布**：release commit ec34827a0c（push_api）→ main CI 51401270675 绿 → tag `v1.8.7`（6bf35330）→ tag CI 51402800951 绿 → Release 495023458（5 资产齐全，官方 `digest` 与 `SHA256SUMS.txt` 交叉一致，CI 扩展 zip 实际下载核哈希且含 `chunk_setting.js`）→ STATUS docs 提交与本地树同步。本机桌面端已升级 1.8.7；扩展文件已同步 1.8.7，Edge 运行中未打包扩展待解锁后界面重载。

## 1.8.6 正确性底线补丁（已发布，2026-12-23）

- **主题**：按 1.8.5 只读体检报告的用户拍板「选项 1（正确性底线包）」执行，test-first（新测试先在旧 1.8.5 代码上跑出目标红灯：`tests/engine` 11 项失败、CLI 目标 5 项失败）再实现修复。
- **分片一致性（`Engine.cs`）**：所有主源分片请求（含 `have == 0` 新分片）带 `If-Range`（强 ETag 优先，否则 Last-Modified 日期）；主源响应带强 ETag 且与探测不符、或主源带 `If-Range` 的分片请求收到整文件 `200`（非伪装分段）时抛 `RemoteChangedException` 整轮立即中止（退出码 2，提示 `--force` 重下），绝不进入合并。镜像仍匿名、不带 `If-Range`。
- **`--force` 真重下**：HTTP `compatible` 与 HLS `resume` 加 `!o.Force`；DASH `.lensing-dash` sidecar 在 `-f` 下清空重建（并补 `index.txt` 存在性判断，避免缺索引直接抛异常）。
- **无校验器抽样续传**：无匹配强 ETag 且无匹配 Last-Modified（含弱 ETag / 无校验头）时，不直接删已下分片，而是从非空分片均匀抽最多 8 个区间（每段最多 64 KiB）与主站当前字节做 SHA-256 比对，全一致才复用并 `Resume:`，不一致或取样失败再清空重下（`VerifyPartialBySamplingAsync`，30s 总预算）；同地址强 ETag/Last-Modified 明确变化仍退出码 2 拒绝。
- **重试与降级边界**：`--retries N` 修正多算 1 次（无实质进展不计镜像预算时严格 N+1 次请求）；只有实质进展（≥64 KiB 或 ≥ 本次剩余 1/4 或已下完该片）才重置 `failedAttempts`，滴流字节不再能无限重试；`Retry-After` 优先于进展 100ms 快重试；416 与本地磁盘写入 `DiskWriteException` 快速失败不重试；`IsConcurrencyRejected` 收窄为 429/503、连接重置/中止与连接提前结束类（逐层异常消息匹配，DNS 失败/端口拒连不再误判）；`ServerBusyException` 降级临时改线程数后 `finally` 恢复 `o.Threads/ThreadsMin/ThreadsMax`，`retried.Seconds = sw.Elapsed.TotalSeconds` 累计所有轮次。
- **网盘任务管理（`CloudFilesWindow.xaml.cs`、`DownloadManager.cs`、`PanServices.cs`）**：内置「网盘文件」窗口建任务补 `ResolveUrl`（服务主页）/`ResolveCookie`/`Pending=cloudfile|<service>|<fileId>`/`Cleanup=file.Cleanup`/`AudioUrl`，403 时 `DownloadManager` 调 `Resolver.CloudDirectAsync` 重取直链（不改私有解析器、不改 DB schema），`AudioUrl` 非空才覆盖。经核对 `resolve.py` 源码更正体检报告：`cloud_direct` 直接读用户云盘已有文件、不建临时转存副本，所以该类任务原本无 `Cleanup` 残留问题，真正缺的是 403 重取直链。`ClearFinished` 对 `Cancelled`（及 `Cleanup` 非空 `Done`）补调 `ScheduleCleanup`。
- **压缩兜底（`PostProcess.cs`）**：`MakeZip` 支持 `LENSING_NO_TAR=1` 跳过 `tar.exe`，兜底改为 `ZipFile.Open` + `CreateEntryFromFile` 只打包输入文件单条目，失败删除半截 zip（修掉旧 `ZipFile.CreateFromDirectory` 把下载目录所有文件压进 zip 的问题）。
- **测试与发布**：`tests/engine` 改接真实 `DownloadManager.cs`/`Categories.cs`/`PanServices.cs`（`Stubs.cs` 补最小桩与 `Resolver` 钩子），22→37 项；`tests/state` 137→141；CLI 69→73（本地 73/73 通过，177.3s，6.5x；engine 37、state 141）。release commit 8d55b03c16（push_api）→ main CI 51335290399 绿 → tag `v1.8.6`（48fc91ad）→ tag CI 51336664862 绿 → Release 494588449（5 个资产齐全，GitHub API 官方 `digest` 与 `SHA256SUMS.txt` 交叉核验一致）→ STATUS docs 提交与本地树同步。本机已静默升级 1.8.6、扩展重载 1.8.6。

## 1.8.5 补丁：百分比不提前到 100%（已发布，2026-12-22）

- **问题**：用户截图 `PC.part1.rar` 显示「6.00 GB / 6.00 GB · 0 B/s · 直链已刷新，重新下载… 100%」，质疑「还在下载怎么就 100%，四舍五入有问题」。原因：`PercentText` 用 `{Percent:0}` 四舍五入，下载到 99.5% 以上（如 99.97%，还剩最后几 MB）就显示 100%；与此同时 `Fmt.Bytes` 两位小数也显示成 6.00 / 6.00 GB。
- **修复（`Infrastructure.cs`）**：`PercentText` 改为向下取整（`Math.Floor`），`Percent >= 100` 时只有 `State == TaskState.Done` 才显示 100%，否则显示 99%；因此下载中/收尾合并阶段不会提前 100%，完成后照常 100%。大小文字仍按两位小数四舍五入。
- **测试**：`tests/state` 134→137：99.6% 运行中显示 99%、运行中 `Done==Total` 仍显示 99%、只有 `Done` 状态才显示 100%。
- **发布**：release commit 45bde02507 → main CI 50957966093 绿 → tag v1.8.5（0e88c318…）→ tag CI 50958944730 绿 → Release 492186338（setup 82,859,744 B a724f05c…；setup-lite 5,571,878 B c74687fa…；zip 107,438,365 B 02fbadee…；ext 45,240 B 63457fab…；sums 535 B 56179b55…）→ STATUS docs 提交、本地同步 `sync: align local tree with v1.8.5`。本机装 1.8.5、扩展重载 1.8.5，两条迅雷大文件任务已下载完成（`D:\Downloads\新建文件夹\PC.part1.rar` 6,442,450,944 B、`PC.part2.rar` 4,398,002,417 B，.lensing 分片目录已清理）。

## 1.8.4 补丁：任务列表百分比实时刷新（已发布，2026-12-21）

- **问题**：用户截图进度一直停在 2%/3%（「下了这么多了怎么还是百分之三」）。排查：`TaskItem.Done`/`Total` 的 setter 只 `Raise(nameof(Percent))`，漏了 `Raise(nameof(PercentText))`；主窗口右侧百分比文字绑定的是 `PercentText`（`Percent:0` 格式化），因此只在 `State`/`Fraction` 变化（开始/暂停/完成等状态切换）时刷新一次。续传/刷新直链后大小、速度、ETA 正常更新（1.60 GB / 4.10 GB），百分比却停在状态切换瞬间的旧值（最初 2%/3%）；实际进度 API 显示 33%/52%，并非下载/进度计算错误。
- **修复（`Infrastructure.cs`）**：`Done`、`Total` setter 增加 `Raise(nameof(PercentText))`，百分比随进度/总大小实时刷新。
- **测试**：`tests/state` 132→134：`Done`、`Total` 变化触发 `PercentText`、`Percent` 变更通知，且 `PercentText` 分别为 25%、13%。
- **发布**：release commit 1828bf5b4a → main CI 50723613576 绿 → tag v1.8.4（28b340b8…）→ tag CI 50724367583 绿 → Release 490684314（setup 82,852,234 B 204a828e…；setup-lite 5,588,176 B 1797d2f4…；zip 107,438,325 B be137dba…；ext 45,240 B c8da01f6…；sums 535 B da910994…）→ STATUS docs 提交、本地同步 `sync: align local tree with v1.8.4`。本机装 1.8.4、扩展重载 1.8.4，两条迅雷任务已继续下载（~39% / ~57%）。

## 1.8.3 补丁：直链过期刷新提示 + 网盘临时副本回收（已发布，2026-12-21）

- **背景**：用户截图两条迅雷云盘大文件任务再次失败：`PC.part2.rar`（2.89 MB / 4.10 GB）与 `PC.part1.rar`（5.66 MB / 6.00 GB）报「无法获取链接（HTTP 403）」。排查：旧 `vod*.xunlei.com` 直链在 08:12 过期，09:41 续传 403；应用自动重新解析失败，但解析器错误被吞掉只留最初 403。实际原因是迅雷云盘空间不足——之前解析器转存的两份副本 `PC.part1.rar`（6,442,450,944 B，id `VP9JduQSsmp3QybEjeQ15fQOA1`）与 `PC.part2.rar`（4,398,002,417 B，id `VP9Jdu07hqGqpcv6IelOrnnJA1`）还留在云盘根目录，再转存同文件需要同等的额外空间。
- **解析器（本地 `resolvers/resolve.py`，不随公开仓库发布）**：`xunlei_direct(pending, credential, cleanup="")` 优先用 `cleanup` 里的已转存文件 id 调 `xunlei_user_file` 直接换新直链（必要时 `xunlei_rename_archive` 重命名别名），成功返回 `xunlei|<id>`，失败才回退转存；`op=direct` 传入 `cleanup`。仓库与安装目录两份都已更新（sha256 799c4d42…，备份 `resolve.py.bak_20261221_pre_reuse`）。实测 `op=direct` 对任务 12/13 0.9 s 返回新直链，不再报空间不足。
- **应用（`DownloadManager.cs`）**：① 重新解析失败时把解析器原因并入错误（`直链刷新失败：<why>`），异常也记录原因并写日志；② 重新解析得到的新副本替换旧副本时异步 `Resolver.RunCleanupAsync` 删除旧副本；③ 移除任务时若存在 `task.Cleanup` 也异步清理临时转存副本（避免孤儿副本占满网盘空间）。
- **发布**：release commit 54127e6059 → main CI 50709993623 绿 → tag v1.8.3（3547144695…）→ tag CI 50710798107 绿 → Release 490603773（setup 82,849,678 B ca61d939…；setup-lite 5,568,465 B bbd1e987…；zip 107,438,155 B 5e49f4ad…；ext 45,240 B a912882a…；sums 535 B d215e5ed…）→ STATUS docs 提交、本地同步 `sync: align local tree with v1.8.3`。本机装 1.8.3、扩展重载 1.8.3，两条迅雷任务已重试并恢复下载（直链已刷新）。

## 1.8.2 补丁：下载凭据隔离（已发布，2026-12-21）

- **背景**：排查迅雷云盘大文件超慢/失败时发现：解析结果建任务把解析器登录态 JSON（迅雷 `{"cookie","authorization","refresh_token"}`）整段存成任务 Cookie 并作为 `Cookie:` 头发给 `vod*.xunlei.com`。不是限速原因（暂停任务后单连接 ~8.6 KiB/s，有无 Cookie/Authorization 都一样），但属于凭据外泄风险。
- **修复**：新增 `Secret.CookieForHeader`（JSON 只取内层 `cookie`，无 `cookie` 字段返回空；纯 cookie 原样返回），用于 AddWindow 解析任务创建、`TaskStore.FromDto/Save`、`DownloadManager.RunEngineAsync`；`ResolveCookie` 保持 DPAPI 保存的原始凭据供 403 重新解析；旧任务下次加载/保存自动清洗。测试 `tests/state` 131→132。
- **迅雷限速结论（2026-12-21 复测，暂停其它任务后）**：单连接稳定 ~8.6 KiB/s（Range 206，无论是否带 Cookie/Authorization）；2 连接 17.3 KiB/s；4 连接 33.8 KiB/s；8 连接 5 个 206 + 3 个 503（~43.8 KiB/s）；hf-mirror 基线 785 KiB/s。属迅雷服务端按连接/账号限速（疑似非会员限速或并发风控），Lensing 1.8.1 已能自动降到 4/2 连接稳定续传；6 GB + 4.1 GB 按 ~50 KiB/s 需约 2.5 天，建议更换来源/检查迅雷账号或使用迅雷客户端，Lensing 侧无法绕过服务端限速。
- **发布**：release commit 4609a76ca7 → main CI 50662597278 绿 → tag v1.8.2（f42ef9f9…）→ tag CI 50663283165 绿 → Release 490293197（setup 82,877,661 B 6475bed5…；setup-lite 5,572,155 B b742bb34…；zip 107,436,849 B 485d2dc6…；ext 45,239 B 6f844d90…；sums 535 B 6ae55e9a…）→ STATUS docs 提交、本地同步 `sync: align local tree with v1.8.2`。本机装 1.8.2、扩展重载 1.8.2。

## 1.8.1 补丁：限并发服务器（迅雷云盘）下载失败自动降级（已发布，2026-12-21）

- **来源**：2026-12-21 用户截图：迅雷云盘分享的两个大文件 `PC.part1.rar`（6.00 GB）/ `PC.part2.rar`（4.10 GB）各下载到约 300–500 KB 即失败，报 `HTTP 503 Service Unavailable` 与 `An error occurred while sending the request.`。本机查 `Lensing.db` 与 `D:\Downloads\PC.part*.rar.lensing`：任务来自 `pan.xunlei.com` 解析出的 `vod*.xunlei.com` 临时直链（8 连接、192 MiB 分片，每片只写了 30–106 KB）；用保存的（仍有效的）直链复测：单条 Range 请求 206 正常，8 并发时部分请求 503/被断开，且该直链当时每连接仅约 1 KB/s（服务端限速/风控，单连接也慢）。结论：服务器限制并发连接/限流，旧引擎把 503/连接重置当作普通重试耗尽后直接失败，且外层错误只显示内层消息。
- **引擎修复（`Engine.cs`）**：① `ServerBusyException`：分片因 `RetryAfterException`(429/503)、`HttpRequestException`、`SocketException` 或连接重置/提前断开（`response ended prematurely`、`连接提前结束` 等）耗尽重试时抛出；`DownloadRangeAsync` 失败时记录本轮实际启动的连接数 `ActiveWorkers`；`DownloadAsync` 捕获后若当前连接数 >1，则把连接数减半（`o.Threads = max(1, min(o.Threads, ActiveWorkers)/2)`，清空 ThreadsMin/Max），延迟 300 ms 后递归重试（同输出路径与 `.lensing` 分片状态 → 断点续传），并输出备注 `Server refused concurrent connections (<原因>); retrying with N connection(s)`；成功后把该备注并入 `DownloadResult.Note`（桌面任务备注可见）；降到 1 连接仍失败则返回退出码 5。② 探测重试：`DownloadAsync` 的 Range 探测遇 `Status==0`（超时/连接错误）或 429/5xx 自动退避重试 4 次（0.5/1/1.5/2 s），避免上一轮并发连接刚被断开时误报“无法获取链接”。③ 可读错误：`DescribeRequestError` 拼接完整异常链（外层→内层），文本含 HTTP 503/429 时追加“服务器暂时不可用或限制了请求频率/并发连接；可稍后重试或减少连接数”；异常兜底 catch 也改用它（原 `ex.InnerException?.Message ?? ex.Message` 会丢掉外层说明）。
- **测试**：`range_server.py` 增 `max_inflight_reject`/`reject_close`/`always_503`；CLI 68→69（见上）；README 功能行“并发受限自动降级（1.8.1）”、测试表行、计数 69；CONTRIBUTING/docs/releasing 计数同步；CHANGELOG [1.8.1]。
- **发布**：release commit 84706b60c5 → main CI 50655722538 绿 → tag v1.8.1（对象 eeb6b045…）→ tag CI 50656471197 绿 → Release 490245019（setup 82,850,872 B 0d91f542…；setup-lite 5,567,884 B deda52ec…；zip 107,436,206 B cd242427…；ext 45,240 B 77bad736…；sums 535 B 93b5fa79…）；STATUS docs commit 见日志、本地同步 `sync: align local tree with v1.8.1`。本机装 1.8.1 后：6 条任务保留，Edge 未打包扩展重载 1.8.1（helper 窗口 17239278 用完关闭，用户窗口 67186 未动）。
- **给用户**：升级后可在任务列表对这两条失败任务点「重试 / 继续」（分片保留在 `D:\Downloads\PC.part*.rar.lensing`）；若直链已过期（`e` 参数）或迅雷账号触发限速（当前单连接也仅 ~1 KB/s），请重新解析/检查迅雷账号下载配额，或稍后再试。Edge 商店：0.8.1 Live、1.7.0 更新审核中、1.8.1 商店包未提交。

## 1.8.0 功能版本：P0 四项 + P1 四项（已发布，2026-12-19）

- **范围**：用户对比 TurboFetch / IDM 后确认的改进清单——P0 四项（P0-1 并发上限 64、P0-2 自动分类归档、P0-3 媒体自动转 MP4、P0-4 yt-dlp 体验加固）+ 发布前两轮排 bug（自适应连接起步数/退化、HLS `-o *.mp4` + 收尾、无界面迟到进度覆盖路径、注释分类规则、ini 多行规则转义）+ 用户决定「P1 四项并入 1.8.0」（P1-5 模型仓库下载、P1-6 计划任务、P1-7 精简安装包、P1-8 扩展媒体批量勾选）。
- **新增文件**：`app/Lensing.Core/Limits.cs`（`DownloadLimits` 1–64）、`Categories.cs`、`YtDlp.cs`、`ModelRepo.cs`；`tests/range_server.py` 增 `exact_inflight` / `routes` / `range_status_200`；`installer/Lensing.iss` 参数化（`AppPublishDir`/`CliSource`/`OutputBase`/`LiteBuild`，lite 运行时检测 + 官方下载页提示）；`scripts/build_installer.py --lite`。
- **关键行为**：自动分类默认关闭，`Folder: rule1, rule2…`（扩展名或 `example.com`/`*.example.com`），先匹配先用，重名 `名称 (1)`，后处理产物同目录，`AutoCategorize/CategoryRules` 存库；媒体转 MP4 默认关闭，任务 `FinalizeMedia` 三态 + 设置开关 + CLI `--finalize-mp4`，成功后更新路径/大小/SHA-256 并删原文件、失败保留原文件并备注；yt-dlp 查找顺序 env → `extractors\yt-dlp.exe` → PATH → `py -3 -m yt_dlp` → `python -m yt_dlp`，一键下载官方 exe（`LENSING_YTDLP_URL` 可覆盖）校验后原子替换，失败保留旧版；模型仓库 HF 官方失败自动 hf-mirror 列出（回退时不再把失败官方地址当镜像），HF LFS / ModelScope 期望 SHA-256（不符删坏文件 exit 3 / 任务失败），`/api/download` 任务 `ExpectedSha256`，ModelScope `200 + Content-Range` 分段兼容；计划任务 1 s 调度器（到点从 Paused/Done/Error/Cancelled 触发、Done+repeat 设 `Force` 覆盖重下、`Resume/Retry/Cancel` 清 `StartAt`、完成后写「下次计划」），API `start_at`/`repeat`（分钟可小数）；扩展弹窗媒体区 `#mediasend`、`mediaPicked`/`pairPicked`/`mediaSending`，默认全选且刷新保留，配对项勾选跳过单轨。
- **测试**：CLI 63→68（P0-1 `threads up to 64`、P0-3 `HLS auto-finalize to MP4`、P0-4 提取器 2 例、P1-5 `repo: HF/hf-mirror + ModelScope`、P1-6 `schedule: start_at + repeat`）；`tests/state` 102→131（连接上限、自动分类规则/移动/ini、媒体转 MP4/期望 SHA-256/计划字段、API 任务等）；`tests/engine` 22；`smoke_gui.py` 增自动分类端到端；CI 两套安装包冒烟 + `node --check`。
- **已知/待办**：Edge 商店 1.7.0 更新仍在审阅（Live 0.8.1），1.8.0 商店包待 1.7.0 过审后再提交；扩展 1.8.0 变更尚未在真实浏览器弹窗手动点测（仅 `node --check` + 代码走查）；P2（Firefox 扩展、杀毒扫描钩子、ARM、更多语言）未做。

## 1.7.0 可靠性版本：评审 v1.6.0 剩余问题全部修复（已发布，2026-12-19）

- **用户要求**：「把bug全修了」→ 承接 1.6.1（评审「一、先修四个」）之后，把老师评审 v1.6.0 剩下的「二、其次」与「三（动态细分回归 / README ✅ 核对）」全部修完；按节奏这是方向全部确认后的版本（1.6.0 → 1.6.1 → 1.7.0）。评语见 `docs/review-1.6.0.md`（PR #1 已合并）。
- **空闲超时（`Engine.cs`）**：新增 `StallTimeout`（默认 30 s，`LENSING_STALL_TIMEOUT` 环境变量可覆盖秒数）与 `StallAsync` 看门狗（等响应头 / 读响应体统一计时，每次等待重置；超时且非用户取消 → `IOException("连接超时/读取超时（N 秒没有数据）")`，分片路径按原重试逻辑断点续传）。`DownloadPartAsync` 的 `SendAsync`/`ReadAsStreamAsync`/`ReadAsync`、`DownloadWholeAsync`、HLS `FetchTextAsync`/`FetchBytesAsync`、DASH `FetchDashSegmentAsync` 全部接入。
- **HTTP 状态策略（`Engine.cs`）**：`FatalHttpException`（4xx 中除 408/429 → 立即失败，错误含 `HTTP 404 Not Found` 等）；`RetryAfterException`（429/503 + `ParseRetryAfter` 解析秒数或 HTTP 日期，等待上限 120 s 后再试）；`DownloadWholeAsync` 4xx 同样立即失败。400/416 原有语义保留。
- **HTTPS HTTP/2**：`ApplyHeaders` 对 https 请求设 `Version=2.0` + `VersionPolicy=RequestVersionOrLower`（ALPN 协商，服务器不支持回退 1.1；明文 http 保持 1.1）。
- **FTP 显式代理**：`Ftp.cs` 在 `--proxy` 非空时对 curl 进程清除 `NO_PROXY`/`no_proxy`（本会话测试机环境带 `NO_PROXY=127.0.0.1,...`，curl 因此绕过显式 `--proxy socks5://…` 导致 FTP-SOCKS 用例失败——复现并修复，`ClearNoProxy`）。
- **镜像匿名（`Engine.cs`）**：`ApplyHeaders(req, o, credentials:false)` 跳过 Cookie / `Authorization` / `Proxy-Authorization` 头 / 主 URL userinfo；`ProbeAsync(..., credentials)`；镜像探测与抽样用 `CreateClient(o, 3, includeAuth:false)` 匿名客户端；`DownloadPartAsync` 对非主源（`currentUrl != o.Url`）用匿名头；带 `--user` 且启用镜像时 `DownloadRangeAsync` 另建无凭据 `mirrorClient` 供镜像分片使用；`FetchRangeHashAsync(..., credentials)` 主源抽样带凭据、镜像抽样匿名。
- **serve 并发安全（`DownloadManager.cs`）**：`Ui/Ui<T>` 在 `_ui == null`（CLI serve）时用 `SemaphoreSlim _headlessGate` 串行化；重解析字段更新、进度回调、完成收尾都改走 `Ui(...)`（GUI 仍走 UI 线程）；RunAsync 收尾把后处理（`PostProcess.Run` 可能转码/归档）移到锁外的 await，再一次性在锁内落定 Done/Error/Cancelled、`SaveSoon/Changed/Pump`。20 并发 `/api/download` 不再丢任务/撞 ID。
- **扩展/API 任务持久化（`Infrastructure.cs`）**：`TaskStore.Save` 去掉 `.Where(t => !t.IsApi)`；`TaskDto` 增加 `IsApi`，`FromDto` 还原；桌面端里扩展/API 任务重启后保留（暂停、来源「扩展」）；CLI `serve`（`persist:false`）仍不读写桌面任务库（README 写明）。
- **动态细分恢复（`Engine.cs`）**：`parts` 改为共享工作队列 `work`（`Queue<int>` + `workLock`），启动时只入队未完成分片；worker 在 `work.Count == 0 && remaining >= 1 MiB` 时把剩余区间 `[Start+have, End]` 对半拆开：新 `part-NNN.bin` 追加进 `state.Parts`（名取当前 `partList.Count`），原分片 `End = mid-1`，`work.Enqueue(新下标)`，`SaveState` 持久化、`splits++`；自适应增长改为看 `work.Count > 0`；完成后 `Note("Dynamic split: +N parallel ranges")`；合并按 `OrderBy(p => p.Start)`；`LENSING_NO_DYNAMIC_SPLIT=1` 只给基准/回归做对照。恢复 `test_dynamic_split` 的 `"Dynamic split"` 断言与原名；新增 `tests/bench_dynamic_split.py`（9 MiB、8 连接、1 MiB 分片、256 KiB/s/连接：关闭 8.01 s vs 开启 5.99 s，约 25% 更快，哈希一致；结果写入 `docs/benchmark.md` 新节）。
- **README ✅ 审计**：逐条核对「已完成功能」表——改：HLS 缓存 `.lensing-hls`（原 `.parts`）；自动分片按 `max(256 KiB, 总大小/(连接数×4))`（旧「探针测速 256 KiB–4 MiB」1.4 已简化）；多源镜像=按源轮转+重试换源、续传在 `.lensing/`（原「最少在途+冷却 3 秒」「`.tgstate`」）；SOCKS5=.NET 原生（旧 WinHTTP CONNECT 桥退役）；通配符仅 CLI；完成动作仅 CLI `--on-complete`；HTTPS 走 SocketsHttpHandler/Schannel、HTTP/2 说明为 HTTPS ALPN；Direct2D 自绘与站点抓取向导标注为旧 Win32 GUI 已被 WPF 取代/未保留（状态不再 ✅）；「核心设计」章节加历史说明；功能表新增「可靠性加固（1.7.0）」行；多源镜像与 SOCKS5 小节规则改写为 C# 实际行为；测试计数 62/99 与目录树同步（`bench_dynamic_split.py`、`tests/state`）。
- **测试**：`tests/range_server.py` 加 `range_faults`（按 range 起点返回指定状态/`Retry-After`/发真实字节后卡住）、`fault_hits`、`saw_auth`/`saw_cookie`；`tests/run_tests.py` 58→**62**：`HTTP 404 fails fast + 429 honours Retry-After`（404 <3 s 失败且报 404；429 `Retry-After: 1` 等待 ≥0.85 s 后成功）、`stalled connection hits idle read timeout`（`LENSING_STALL_TIMEOUT=1.5`：206 头+4 KiB 后卡住 → 超时断点续传，1.3–15 s 成功且哈希一致）、`serve: 20 concurrent API adds keep all tasks/IDs`（20 线程并发 `/api/download`：ID 唯一、`/api/tasks` 20 个且 1..20）、`mirror never receives cookies or URL credentials`（主链接 `user:pass@`+`--cookie`，镜像仍被使用但 `saw_auth/saw_cookie` 均 False）；恢复 `dynamic split` 断言。`tests/state` 97→**99**：`ApiTaskPersistence`（IsApi=true/false 往返）。`tests/smoke_gui.py`：退出后 SQLite `tasks` 2 行且 `IsApi=true`。`.gitignore` 加 `tests/_work_split/`。
- **文档/版本**：CHANGELOG 1.7.0（日期 2026-12-19）；ROADMAP 1.6.1/1.7.0 记录；README/CONTRIBUTING/docs/releasing/docs/benchmark 更新；`bump_version.py 1.7.0`（CRX 重签 45,730 B sha256 83f8a3e7…）；浏览器扩展 1.7.0 仅版本对齐；商店包 `dist/Lensing-extension-1.7.0.zip`。
- **验证**：`tests/engine` 22 项；`tests/state` 99 项；CLI 62/62（113.4 s，5.5x）；`smoke_gui.py dist/app-1.7.0/lensing-gui.exe` 通过；`bench_dynamic_split.py` 实测 8.01 s → 5.99 s；本地 setup/zip 见下。
- **发布**：release commit（push_api）→ main CI 50424949009 绿 → tag v1.7.0（对象 d80438f396591559ebb7556383ef46a908211758）→ tag CI 50425557912 绿 → 自动 Release 488676444「Lensing 1.7.0」：setup 82,776,861 B（a445d882…）、win64 zip 107,345,289 B（237d2a18…）、ext 44,559 B（1466c789…）、SHA256SUMS 439 B（d8fe365a…）。
- **扩展商店更新（2026-12-19）**：用户告知「原来的扩展通过了」→ 0.8.1 已上架 Live。用用户已登录 Edge 的新窗口（hwnd 855558，全程不碰其学习标签页 67186；UIA + 物理点击，用完关闭）打开 Partner Center：概览显示 TurboGet 下载接管 在 Microsoft Store 中；点「更新」进草稿 → 程序包「替换」用 `dlg_setfile.ps1`（Edit id 1148 + Button id 1）上传 `dist/Lensing-extension-1.7.0.zip`（44,767 B, sha256 5a26a3fd…）→ 验证完成、清单名变「Lensing 下载接管」；可用性沿用 241 市场/公用；属性填网站与支持链接（UIA SetValue 生效并在重载后保留）；隐私页新增必填 `nativeMessaging`（228 字符）/`cookies`（321 字符）权限理由（`uia_set_in_group.ps1` 按 Group aid 找 TextArea SetValue，计数器 0→228/321）；Store 一览→编辑英语(美国)→说明替换为 Lensing 773 字符文案并「保存草稿」成功；提交页选 testerInfoYes、文本框需真实点击后剪贴板 Ctrl+V 粘贴（UIA SetFocus 失败）粘贴 1687/2000 字符英文认证说明 → 点「发布」显示正在发布 → 重返概览：**更新 Lensing 下载接管 1.7.0 正在审阅（预计 7 个工作日）**、Live 仍为 TurboGet 下载接管 0.8.1。
- **本机安装 1.7.0**：`/MERGETASKS=!browserext` 静默安装 exit=0，FileVersion 1.7.0.0；`--tray` 启动，ping → 1.7.0；沿用 `Lensing.db`（schema v1，settings 原样）；安装目录 `extension\unpacked` 与 `Lensing.crx` 同步 1.7.0；Edge 未打包扩展重载到 1.7.0；CLI `diag` 复检通过。

## 1.6.1 可靠性补丁 1：评审「先修四个」（已发布，2026-12-18）

- **来源**：老师评审 v1.6.0（PR #1 新增 `docs/review-1.6.0.md`，分支 `review/v1.6.0` 提交 `6a3eeac`，由 `GMYhf` 创建；已合并 PR #1 → main `7b7c6875`，本地同步 `52efbd0`）。按用户节奏约定：只修评语「一、先修这四个」，下一版不加新功能、只做可靠性；版本只进一格 1.6.0 → 1.6.1（其余「二、其次」「动态细分/README ✅」留待后续补丁，全部方向确认后再 1.7.0）。
- **Fix 1 断线重试保留进度（`Engine.cs` `DownloadPartAsync`）**：失败不再清空分片——保留已写字节，下一次 `Range: start+have-` 断点续传；本次尝试有进展（文件变长）就把 `attempt` 归零、退避 100 ms，没进展才 `attempt++` 并按 400 ms×n 退避，超 `Retries+Mirrors+1` 才报错。测试：`tests/range_server.py` 新增 `cut_bytes`（每段只发 N 字节后断开）与 `bytes_sent`；E2E `flaky disconnect keeps chunk progress`（2 MiB、`-t 1 -c 1024 --retries 2`、300 KiB 断线 → 成功且总流量 < 6 MiB）；旧 `flaky server -> per-chunk retries` 断言改为「同一故障起点只请求一次（重试从半截处继续）」。
- **Fix 2 续传/镜像强校验（`Engine.cs`）**：`ProbeInfo` 增 `LastModified`（`Content.Headers.LastModified` R 格式），`DlState`/state.json 增 `LastModified`；`IsStrongETag`（`"…"`）。同地址续传：强 ETag 双有须相等，否则（无强 ETag）Last-Modified 双有须相等；校验值变了（同地址同大小替换文件）→ exit 2「changed … use --force」；两者都没有 → 不复用旧分段（Note），从零重下；直链刷新（URL 变）同样只认强 ETag / Last-Modified 相等。镜像预检除大小外做内容校验：强 ETag 一致，或主/镜像头/中/尾各 64 KiB（≤192 KiB 整文件）Range 抽样 SHA-256 相等（`SampleRanges`/`FetchRangeHashAsync`），否则 `Mirror skipped (content mismatch / content check failed)`。测试：E2E 新增 `resume needs ETag/Last-Modified validator`（无 ETag：Last-Modified 变 → exit 2 + --force 成功；无任何校验值 → 无 `Resume:` 直接重下）、`mirror same-size content mismatch rejected`（同尺寸异内容镜像被跳过、成品哈希正确）；range_server 默认按 mtime 发 `Last-Modified`（`send_last_modified` 可关），原 `interrupt + resume` 走 Last-Modified 校验继续通过。
- **Fix 3 状态库健壮性（`Infrastructure.cs`、`StateDb.cs`）**：`TaskStore.Load` 迁移分支内层 try/catch——旧 `Lensing.tasks.json` 损坏时备份 `.bad`、记 `migrated.tasks=corrupt`、继续 `LoadFromDbRows()` 读库（迁移成功后也统一从库读行）；`StateDb.EnsureInitialized` 拆 `InitializeCore`，捕获 `StateCorruptException`（`PRAGMA quick_check != ok`）或 `SqliteException` 错误码 11/26（CORRUPT/NOTADB）→ `ClearAllPools` → `Lensing.db(-wal/-shm)` 改名 `Lensing.db.bad[-时间]` → 重建并写 `storage` 错误日志。`tests/state` 加 `CorruptLegacyTasksMigration`（坏 json → 空表 + 标记 corrupt + .bad + 之后 Save 的任务重启可读）、`CorruptDbRecovery`（垃圾字节 → 新库 + .bad 字节一致 + integrity ok + ini 重新导入 + 日志）→ 75 → 97 项。
- **Fix 4 诊断包脱敏（`Diagnostics.cs`）**：`SanitizeText`（已配置密钥字面值最长优先——`apiToken`、代理 userinfo/user/pass、每个网盘 Cookie 整串与各值、`onComplete` 的 `run:` 后命令；用户目录含正反斜杠 → `%USERPROFILE%`；URL 正则 → `scheme://host[:port]/path?<redacted>#<redacted>` 并去 userinfo；`token=/password=/secret=/cookie=` 等键值 → `<redacted>`；`dpapi:…` → `dpapi:<redacted>`）；`SanitizeJsonLines` 逐行 `JsonDocument` 解析只改字符串值（解析失败按文本清洗）；导出时 `log.jsonl`/`app.log` 均清洗；`settings.json` 的 `onComplete` 仅输出 `shutdown|sleep|run|custom`；`tasks.json` 的 `name/message` 同样脱敏；zip 内 README 说明日志已二次脱敏。测试扩展（state）：`onComplete=run:echo SUPER_SECRET_CMD --key LEAKEDCMD`、日志含 URL 令牌/用户目录/`dpapi:`/异常里的 `token=` → 断言 zip 全不出现且 `log.jsonl` 仍为合法 JSON。
- **文档/版本**：CHANGELOG 1.6.1；README（徽章与计数 58/58、97 项；安全续传与镜像校验条目更新；测试表加 3 行；目录树）、CONTRIBUTING、docs/releasing 同步；`bump_version.py 1.6.1`（CRX 重签 45,730 B sha256 e299efbf…）；浏览器扩展 1.6.1 仅版本对齐；商店包 `dist/Lensing-extension-1.6.1.zip`。
- **验证**：`tests/engine` 22 项；`tests/state` 97 项；CLI 58/58（108.7 s，4.7x；首轮 56/58 修了旧 `flaky_retry` 断言与测试里 `b.url` 方法误用）；`smoke_gui.py dist/app-1.6.1/lensing-gui.exe` 通过；本地 setup 82,779,010 B / zip 109,819,856 B。
- **发布**：release commit `2404d9fc26`（push_api）→ main CI 50318743392 绿 → tag v1.6.1（对象 ae6bda521bd354f602bbdf625ad81d33bbd03732）→ tag CI 50319855206 绿 → 自动 Release 488051299「Lensing 1.6.1」：setup 82,749,659 B（499f010c…）、win64 zip 107,335,255 B（1f23503c…）、ext 44,559 B（711e06f3…）、SHA256SUMS 439 B（4cb8e3b2…）。
- **本机安装 1.6.1**：`/MERGETASKS=!browserext` 静默安装 exit=0，FileVersion 1.6.1.0；`--tray` 启动，ping → 1.6.1；沿用 1.6.0 的 `Lensing.db`（schema v1 未重建，settings 23 行原样）；安装目录 `extension\unpacked` 与 `Lensing.crx` 手工同步 1.6.1；CLI `diag -o` 复检（zip 8 项、无 home/用户名/dpapi、log.jsonl 合法、integrity ok）；Edge 未打包扩展「重新加载」到 1.6.1（用 `tmp/open_url2.ps1` 校验前台后再发键，helper 窗口用完即关）。

## 1.6.0 SQLite 状态库 + 结构化日志与诊断包（已发布，2026-12-18）

- **用户要求**：「第四项开始」→ 第 4 项「状态与数据层换成 SQLite + 结构化日志」（含一键诊断包）。
- **SQLite 状态库（`app/Lensing.Core/StateDb.cs`）**：Core 新增 `Microsoft.Data.Sqlite` 10.0.16；`Lensing.db`（程序目录）三张表 `meta` / `settings` / `tasks`，`PRAGMA journal_mode=WAL`、`synchronous=NORMAL`、每连接 `busy_timeout=5000`（`Pooling=true, DefaultTimeout=5`），schema 版本写 `PRAGMA user_version`（当前 1）并按版本逐级迁移；`tasks`：id/pos/state/name/url/output_path/done/total/sha256/seconds/message/data(完整 JSON)/updated_at + `idx_tasks_pos`，`SaveTaskRows` 单事务 DELETE+INSERT；`SaveSettings` 逐键 UPSERT（未知键天然保留）；`meta`：`created_with`、`migrated.settings`、`migrated.tasks`；`IntegrityCheck/JournalMode/TableCounts/DbSizeBytes` 供诊断。`CoreEnv.AppDir` 改为可写属性（测试重定向用）。
- **一次性迁移（`Infrastructure.cs`）**：`Settings.Load()`：`EnsureInitialized` → `migrated.settings` 为空时读 `Lensing.ini`（`ReadIniMap`）→ `SaveSettings`（DPAPI 密文原样入库）→ 标记 `ini`/`none`；随后 `FromMap(map)` 解析（`apiToken/proxy` 走 `Secret.Unprotect`）。`TaskStore.Load()`：`migrated.tasks` 为空时 `LoadFromDiskLegacy`（`Lensing.tasks.json` → `Lensing.tasks`/`TurboGet.tasks`，后者校验改用本地 `LooksHttp` 以摆脱 Engine 依赖）→ `Save` → 标记 `imported`/`none`；之后按行反序列化 `TaskDto`（Running/Queued → Paused 与旧版一致）。原 `Lensing.ini` / `Lensing.tasks.json` / `.tasks` 全部原样保留作备份，清空任务后也不重复导入；DB 失败时退回 ini/JSON 读取（`WriteIni` 兜底），配置不丢。
- **结构化日志（`app/Lensing.Core/Logging.cs`，`AppLog`）**：`app.log`（`yyyy-MM-dd HH:mm:ss [level/cat] msg :: ExType: msg`）+ `Lensing.log.jsonl`（`ts/level/cat/msg/pid/ex`，`UnsafeRelaxedJsonEscaping`）；`MaxBytes=1 MB` 超限轮转为 `.1`；`Init(dir)` 后启用，GUI `App.OnStartup` 调 `AppLog.Init(CoreEnv.AppDir)`，CLI 默认不初始化（不产生文件），仅 `diag` Init。`CoreEnv.Log(msg)`→`AppLog.Info("core")`、`CoreEnv.Log(msg, cat, level)`、`App.Log(msg)`→`Info("app")`；未处理异常 `AppLog.Error("crash", "dispatcher:/domain:/task: …", ex)`。插桩：Resolver（写输入 ×2 warn、启动失败 ×2 error）、ApiServer（Start 失败 error、网盘登录保存 warn）、DownloadManager（cleanup / re-resolve / post warn、引擎异常 error、tasks save error）、App crash。
- **诊断包（`app/Lensing.Core/Diagnostics.cs`）**：`Export(path?)` → zip：`README.txt`、`info.json`（版本/运行时/OS/架构/exe 与 appDir 脱敏/语言/时间/pid）、`settings.json`（`apiTokenSet`、代理去账号、`netdiskLogins` 仅服务名、路径脱敏）、`tasks.json`（URL 只留 `scheme://host[:port]/path`，查询/片段 `<redacted>`；输出路径 `%USERPROFILE%` 缩写）、`db.json`（schema 版本/表计数/integrity/journal/size）、`env.json`（ffmpegFound、nativeHostRegistered、edge/chromeExternalExtRegistered、extensionFilesPresent、resolverConfigured、extractorConfigured）、`log.jsonl`/`app.log` 尾 256 KB。令牌、Cookie、密码、代理账号不入包。默认导出到 `Settings.DefaultDownloadDir()`（本机 `D:\Downloads`），`LENSING_DIAG_DIR` 可覆盖（测试用）。GUI：设置窗口新增「数据与诊断」卡片（说明 +「导出诊断包」按钮 + 提示）与 `Diag_Click`（`MessageDialog`「打开所在文件夹/关闭」→ `explorer /select`；失败 `ShowError` + `AppLog.Error("diag")`），底部文案改「设置保存在 Lensing.db」；CLI：`lensing diag [-o <zip>] [-h]`（先 `AppLog.Init` + `Settings.Load` + `TaskStore.Load` 触发迁移，再 `Export`，输出 `diagnostics: <path> (<n> bytes)`；未知参数 exit 1），`--help` 增该行；CLI csproj 加 `IncludeNativeLibrariesForSelfExtract=true`（发布目录仍只有 lensing.exe）。
- **i18n**：8 条新文案（数据与诊断 / 说明 / 导出诊断包 / 提示 / 诊断包已导出：{0} / 可把它发给开发者… / 设置保存在 Lensing.db / 导出诊断包失败：{0}）加入 `Loc.cs` En 与 17 个 `loc_src`（简中为源，lzh/lol 照风格译），`gen_loc.py` 重生成 273 条 ×17 表；`check_loc_xaml` 仍报 19 条老 PlaceholderText missing、`check_loc_cs` 1 条老 missing（与改前基线一致，新文案无缺）。
- **测试**：新增 `tests/state`（`StateTests.csproj` + `Program.cs` + `StubLoc.cs`；链接 CoreEnv/Infrastructure/Logging/StateDb/Diagnostics，引 Microsoft.Data.Sqlite + ProtectedData）**75 项检查全过**：fresh schema/WAL/integrity、设置往返+DPAPI 密文+未知键保留、ini 迁移（原文件字节不变、后续写库）、tasks.json 迁移（Cookie 密文存储、Running→Paused、清空不重导）、`.tasks` 旧格式迁移、日志 JSON 行/异常/轮转、诊断包 8 文件+六类秘密不泄露+路径脱敏+URL 查询脱敏、16 线程并发写。`tests/run_tests.py` 新增 `test_diag_cli`（拷贝 exe 到独立目录 + `Lensing.ini` → `diag`：数据库创建、ini 不动、`user_version=1`、settings 导入、未知键、integrity、zip 8 文件、密文不入包、结构化日志合法、`-o`、未知参数）**54 → 55**。`smoke_gui.py`：加 `Lensing.db` 存在/ini 保留/sqlite3 读 settings 校验、删除 ini 后继续从库运行、`Lensing.log.jsonl` 条目与 `app.log` 校验。`tests/engine/Stubs.cs` 加 `AppLog` 桩与 `CoreEnv.Log` 重载。CI 增 `Test state store, logs and diagnostics` 步骤；安装器卸载清理新增 `Lensing.db*`、`Lensing.log.jsonl*`、`app.log.1`；`.gitignore` 加状态库/日志/`tests/state/bin|obj`。
- **文档**：README（徽章 55/55、功能表新增状态库与诊断行、数据/日志与诊断两条、测试节与 `tests/state` 说明、目录树）、CONTRIBUTING（StateDb/AppLog 约定 + 测试命令）、docs/releasing.md、docs/portable-quickstart.txt（Lensing.db、diag）、docs/privacy.md（生效日期 2026-12-18、状态库与诊断包脱敏说明）、ROADMAP（SQLite 项打勾 + 1.6.0 记录）、CHANGELOG 1.6.0。
- **本地验证**：`tests/engine` 22 项全过；`tests/state` 75 项过；CLI 55/55（101.3 s，4.7x）；`tests/smoke_gui.py dist/app-1.6.0/lensing-gui.exe` 通过；发布：commit `b104027c49`（push_api）→ main CI 50282810333 绿 → tag v1.6.0（对象 46447005dd）→ tag CI 50283650620 绿 → 自动 Release 487784209（setup 82,759,944 B 16a3ad91…、win64 zip 107,326,739 B a5d02c83…、ext 44,559 B e9390695…、SHA256SUMS 439 B 7fadb4fb…）。
- **本机安装 1.6.0**：`/MERGETASKS=!browserext` 静默安装（PowerShell Start-Process）exit=0，FileVersion 1.6.0.0；`--tray` 启动，`/api/ping` → 1.6.0；旧 `Lensing.ini`（11,599 B）/`Lensing.tasks.json`（2 B `[]`）保留不动，`Lensing.db` 首次创建：user_version 1、WAL、integrity ok、settings 23 行（port 8765 / apiEnabled 1 / lang auto / maxConcurrent 1 / threads 8；netdiskCookies 为 dpapi 密文 11,302 字符），meta `created_with=1.6.0`、`migrated.settings=ini`、`migrated.tasks=none`；`Lensing.log.jsonl` 有启动与迁移条目。GUI 实测（UIA）：设置窗口出现「数据与诊断」/说明/「导出诊断包」/「设置保存在 Lensing.db」；Invoke 导出 → MessageDialog 显示路径与脱敏说明，`D:\Downloads\Lensing-diagnostics-1.6.0-20261218-191015.zip`（2,845 B，8 项，无 dpapi:/BDUSS/netdiskCookies/用户名路径；netdiskLogins 仅服务名；db integrity ok；env 检查项齐全）——测试 zip 已删；设置窗取消、主窗关回托盘，安装版保持运行。Edge 未打包扩展「重新加载」到 1.6.0。
- **踩坑/纪律**：①`tmp/open_url_paste.ps1` 这次 `SetForegroundWindow` 失败（fg 仍是 Typora）却照常发送 Ctrl+L/Ctrl+A/Ctrl+V/Enter，误改用户打开的 `assignmentB_解析.md`（Typora 标题出现 •，未落盘）；立刻向 Typora 连发两次 Ctrl+Z，标题 • 消失、文件 mtime 仍 2026-12-04/12,953 B 未变。新脚本 `tmp/open_url2.ps1`：ALT 解锁 + `AttachThreadInput` 强制前台并校验 `fg==hwnd`，否则 `ABORT-NOT-FOREGROUND` 不发键；之后用它重载扩展成功。②python heredoc 补丁里 `\\n`/`\\` 会被再剥一层（run_tests.py 插入串出现裸换行 syntax error，用 Edit 修；Lensing.iss 反斜杠模式同样，改写成 .py 文件再跑）。③bash 直接 `./setup.exe /VERYSILENT` 被 MSYS 路径转换（1.5.0 已遇），静默安装用 PowerShell `Start-Process -ArgumentList`。④GitHub Actions 排队约 10 分钟，watcher 照常等。

## 1.5.0 升级 .NET 10 LTS + Edge 扩展掉线修复（已发布，2026-12-18）

- **用户要求**：「第三个开始做，同时修复一下浏览器插件问题，插件掉了」→ 第 3 项（.NET 10 LTS）+ 修好本机 Edge 扩展。
- **扩展掉线诊断与修复**：Edge `Secure Preferences`（Default）里扩展条目为 location=3（外部注册 CRX `extension\Lensing.crx` 1.4.0，`HKCU\Software\Microsoft\Edge\Extensions\<id>` 指向安装目录），`disable_reasons=[256]`（DISABLE_NOT_VERIFIED，2026-12-18 18:08:25 更新时被置），`edge://extensions` 详情页开关 `en=False` 置灰、主列表「来自其他源」开关同样禁用——Edge 159 不再允许在扩展页启用外部注册的非商店 CRX。修复：删除 HKCU Edge 的 `Extensions\<id>`（Edge 自动卸载了被禁用的 CRX 条目；Chrome 注册键未动），在开发者模式（原先就开着）用「加载解压缩的扩展」选 `D:/Downloads/Qoderfile/Lensing/browser-extension`；`Secure Preferences` 现为 location=4、`disable_reasons=[]`、路径=仓库目录；打开 `chrome-extension://<id>/popup.html` 验证显示「扩展 1.4.0 · 程序 v1.4.0 服务在线 · 端口 8765」，bump 1.5.0 后在扩展页点「重新加载」变为 1.5.0。期间用 UIA 驱动自开的 Edge 窗口（hwnd 1444296，用完关闭；用户力扣窗口 67186 未动），Enter 受中文输入法影响改走剪贴板粘贴（`tmp/open_url_paste.ps1`），编辑框/按钮用 UIA + 窗口内鼠标坐标（`tmp/dlg_folder.ps1`、`tmp/dlg_goto.ps1`、`tmp/ext_toggle_probe.ps1`、`tmp/enum_win.ps1`、`tmp/mouse_click.ps1`）。README / `docs/portable-quickstart.txt` 补「Edge 159 开关置灰时改用开发者模式加载 `extension\unpacked\`」说明。
- **.NET 10 LTS**：安装 SDK 10.0.405（`dotnet-sdk-10.0.405-win-x64.zip`，sha512 校验一致，解压合并进 `D:\Programs\dotnet`，与 8.0.428 并存）；csproj TFM：Core/Cli/tests/engine → `net10.0`，App → `net10.0-windows`；新增 `global.json`（10.0.405，rollForward latestFeature）；CI setup-dotnet → `10.0.x`、步骤名改 .NET 10。`ProtectedData` 8.0.0 → 10.0.16（App 端按 NU1510 去掉显式引用，框架自带）；Core/tests 去掉冗余 `Microsoft.Win32.Registry` 5.0.0（NU1510，框架内置）；App 加 `NoWarn WFO0003`（保留 manifest PerMonitorV2 DPI）。文档：README 多处 .NET 8→.NET 10 + 1.5.0 更新块；CONTRIBUTING 按 C#/.NET 10 现状重写（原稿还是 C++17/make）；docs/signpath.md、portable-quickstart 同步。
- **验证**：本地 .NET 10：`tests/engine` 全过（22）；CLI 54/54（101.4 s / 101.0 s，8 连接 4.6x）；`lensing-gui.exe`（181,542,123 B）与 `lensing.exe`（37,843,102 B）发布成功；`tests/smoke_gui.py dist/app-1.5.0/lensing-gui.exe` 通过（先停掉已装 1.4.0）。本地便携包 107,338,934 B、安装包 80,672,059 B（CI 产物略小）。
- **发布**：main CI 50277318400 绿（release commit 426f455566，push_api）→ `release_tag.py --wait` 建 tag v1.5.0（对象 3a80dde5）→ tag CI 50278148346 绿并自动发布 Release 487746031「Lensing 1.5.0」，4 资产（setup 80,671,263 B / win64 zip 104,890,905 B / ext zip 44,559 B / SHA256SUMS 439 B）。
- **本地安装与运行**：`/MERGETASKS=!browserext` 静默安装（避免安装器再把 Edge 外部扩展注册写回去；bash 直传 `/VERYSILENT` 会被 MSYS 路径转换，需用 PowerShell `Start-Process`），exit=0；安装目录 `lensing-gui.exe` FileVersion 1.5.0.0；手工把 `extension\unpacked` 与 `Lensing.crx` 同步为 1.5.0；`--tray` 启动，`/api/ping` → `{"ok":true,"name":"Lensing","version":"1.5.0","tasks":0}`；Edge 外部扩展注册键保持不存在，Edge 未打包扩展到 1.5.0 已重载。

## 1.4.0 C++ CLI 退役，内核统一为 C#（已发布，2026-12-18）

- **用户要求**：「一件件开始做吧」→ 第 2 项「让 c++ 直接退役吧」；追问范围时选择「全部迁到 C# 再删 C++」。
- **内核抽库**：新增 `app/Lensing.Core`（net8.0，**无 WPF**；RootNamespace 仍 `Lensing.App`）：Engine / Hls / Pair / ApiServer / Resolver / Extractor / PanServices / DownloadManager（`DispatcherTimer`→`System.Threading.Timer`、UI 调度改构造时捕获 `SynchronizationContext`，`persist` 参数给 serve 用）/ Loc + Localization / Infrastructure 拆出 NativeHost（留 App）；`Settings.SaveLock` public；`SanitizeCookie` 移到 `PanServices`；`CoreEnv`（Version=EntryAssembly、AppDir、Config、Log/LogSink）；TaskItem 去掉 WPF 画刷/Visibility → App `TaskConverters.cs`（StateBrush/StateVisibility/BoolVisibility 转换器 + `UiBrushes.Of`，MainWindow.xaml 9 处绑定改 Converter）；App.OnStartup 设 `DispatcherSynchronizationContext` 后再建 Manager。tests/engine 链接 `CoreSrc` + 补 Stubs（CoreEnv、Fmt.Bytes、TaskRequest.Posts、PanServices.SanitizeCookie）。
- **C# CLI（`app/Lensing.Cli` → `lensing.exe`，自包含单文件 ~35 MB）**：与 C++ CLI 参数/退出码全平替：下载选项、`--threads-min/--threads-max` 自适应、`--user` 认证、`--mirror`（预检+按片轮转+Source stats）、`--post`、`--expect-sha256`、`--on-complete`、通配符批量、`--resolve/--resolve-only`、`grab`、`serve`（headless DownloadManager+ApiServer，不读写 GUI 任务库）、`--check-update/--update`（LENSING_UPDATE_API）。新增 Core 文件：`Dash.cs`（XDocument 解析 MPD：SegmentTemplate duration/Timeline、SegmentList、BaseURL；并发+续传 `.lensing-dash`；ffmpeg mux 失败/缺失 → 视频 + `<stem>.audio.m4a` + Note）、`Ftp.cs`（系统 curl，`-C -` REST 续传、`ftp failed (curl N)` exit 5、`Resume: from N bytes`）、`Grab.cs`（BFS、depth/accept/min-size、`<dir>/<host_port>/<path>`、`Done: N saved, ...`；含 `UrlPattern.Expand`）、`PostProcess.cs`（extract-audio/remux/transcode/archive(tar.exe)/scan，接入 DownloadManager：先跑后处理再置 Done，`/api/download?post=` 支持）、`UpdateCheck.cs`。
- **引擎/API 增强**：强 ETag 变化拒绝续传（exit 2，“changed”）；`EnforceExistsConflict`/`AutoRename`（exit 2 “already exists”）；跨进程输出名占位锁 `%TEMP%\Lensing-locks`（DeleteOnClose）；失败分片整片重试；`socks5h://`→`socks5://`（.NET 原生 SOCKS5）；Notes 过程提示（Plan/Resume/镜像/限速/回退）；Probe 支持 auth；Content-Disposition 原始 UTF-8 还原；ApiServer：允许 ftp(s) URL、重复 Host 403、Content-Length≠0 → 413、扩展 Origin 回显 + Vary: Origin。
- **测试迁移**：`tests/run_tests.py` 54 项迁到 C# CLI：resume/etag 改用 `.lensing/`（state.json + part-*.bin，torn = 追加垃圾到整片）；HLS 续传改 `.lensing-hls`/`seg-*`；SOCKS5 CONNECT 桥测试改「API over SOCKS5」；dynamic split 改大分片正确性；i18n 表检查改跑 `scripts/gen_loc.py`（gen_loc/check_loc 路径改 Core）。实跑 54/54（101.9s，8 连接 4.6x）。
- **删除 C++**：`src/`（61 文件：约 1.7 万行 C++ + 旧 Win32 GUI + 资源/i18n）、`Makefile`；`Lensing.iss` SetupIconFile 改 `..\app\Lensing.App\app.ico`；`build.yml` 去掉 MSYS2/MinGW，改 `dotnet publish app/Lensing.Cli` + 拷 `dist/cli-$ver/lensing.exe` 到根；`scripts/bump_version.py` 同步 3 个 csproj + `dist\app-` 反斜杠模式；`docs/releasing.md`/quickstart/ROADMAP/bench_report 更新；README CLI 章重写（C# CLI、自动分片规则、SOCKS5 原生、`.lensing*` 状态说明、目录树）。
- **踩坑**：`scripts/push_api.py` 解析 `git status` 的 `R  old -> new` 只取了新路径 → 远端残留 26 个旧 `app/Lensing.App/*.cs` 副本 → CI 编译 App 报 CS0436/CS0117（本地因文件已移走不暴露）；补发 fix 提交 `91c92c9d` 删 26 个旧路径，并修 push_api（R 时旧路径也删、`-uall` 展开未跟踪文件避免 bin/obj 混入）。CI 首次失败 run 50270450658，修复后 main CI 50271107888 绿。
- **资产**（CI 构建，自动发布）：setup 76,219,458 B（59ea07a7…）、win64 zip 98,989,129 B（bdb066af…，含 35 MB C# lensing.exe）、ext 44,558 B（dee8c470…）、sums 439 B；release commit 91c92c9d、tag v1.4.0（tag 对象 91ea42ff）、Release 487702354、tag CI 50271999272 绿。本地另装 1.4.0 验证。

## 1.3.2 发布流程入库（已发布，2026-12-17）

- **用户要求**：「你觉得我们这个项目长期化的话可以优化哪些部分」→「一件件开始做吧」；第 1 项：发布流程从 tmp 一次性脚本搬进仓库，并用新流程真实发一版验证。
- **新增**：`scripts/bump_version.py`（VERSION 单点 → csproj / manifest / README 当前版本与下载文件名，重签 CRX；CHANGELOG 节缺失即拒绝）、`scripts/build_release_notes.py`（CHANGELOG 节 + dist 产物 → `dist/RELEASE_NOTES_<ver>.md`：下载列表 / 大小 / SHA-256 表）、`scripts/release_tag.py`（经 API 建 annotated tag、校验远端 VERSION、`--wait` 跟踪 tag 工作流）、`scripts/push_api.py`（git push 不通时经 Git Data API 推工作区改动，行尾按远端 blob 归一）、`docs/releasing.md`（发布手册）；README 版本策略处加链接。
- **CI**：`.github/workflows/build.yml` 加 `on.push.tags: ["v*"]` 与 job `permissions: contents: write`；tag 运行先校验 `v<VERSION>` == tag，构建 / 测试 / 打包后跑 `build_release_notes.py` 再 `gh release create` 上传 4 个资产（正文为生成的 notes）；main 分支推送的运行行为不变。
- **验证（新流程实发 1.3.2）**：`bump_version.py 1.3.2`（11 处 README 替换 + CRX 重签 45,729 B sha256 9fda000b…）→ 本地 CLI 54/54（105.1s）/ engine 全过 → `push_api.py` 提交 `0fc90dda` → main CI 50236824448 绿 → `release_tag.py --wait` 建 tag（对象 4e2847fb）→ tag CI 50237522723 成功并自动发布 Release 487466591 "Lensing 1.3.2"（4 资产 + 生成的 notes）。**tag 用 API 创建也会触发 `on: push: tags` 工作流。**
- **资产**：setup 51,452,195 B（38599ef7…）、win64 zip 70,159,240 B（40ad2f24…）、extension 44,557 B（c10bcda4…）、SHA256SUMS 439 B。扩展 1.3.2 仅版本对齐。
- **说明**：旧 `dist/RELEASE_NOTES_*.md` 手工文件与 tmp 的 release_*/push_*/sync_tree_* 脚本退役（sync_tree 仅本机对齐用，不入库）。

## 1.3.1 修复网盘窗口状态栏截断长提示（已发布，2026-12-17）

- **用户反馈**（截图：网盘文件窗口底部「读取失败：百度网盘需要登录：回到新建下载会弹出登录窗口（会检查 BDUSS），登录一次后自动记住；也可以到 设置 →…」被截断）：「这个错误提示是不是有点问题，就是不是很全，看不到全部的字段」。
- **根因**：`CloudFilesWindow.xaml` 的 `StatusText` 是单行 `TextTrimming="CharacterEllipsis"`，解析器返回的长错误只显示前半句；且私有 `resolvers/resolve.py` 里百度/115 等登录提示仍指向旧界面（「设置 → 网盘登录」「回到新建下载会弹出登录窗口」）。
- **修复**：`CloudFilesWindow` 底部 `StatusText` 改 `TextWrapping="Wrap"`（去掉省略号），长错误自动折成多行完整显示、底栏按钮垂直居中；`NetdiskLoginWindow` 的 `StatusText` 同样换行。私有 `resolve.py` 登录指引统一改为当前入口：点「网盘文件」窗口右上角「管理网盘登录」→ 对应网盘 → 网页登录（百度检查 BDUSS），涉及百度、115、123 云盘、阿里云盘、迅雷云盘、移动云盘、天翼云盘（含天翼错误码表）；安装目录 `resolvers\resolve.py` 覆盖为新版（旧版备份 `resolve.py.bak_20261217_pre_131`）。扩展 1.3.1 仅版本对齐，CRX 重签（45,730 B，ID 不变）。
- **验证**：开发构建 + 测试桩 resolver 返回长登录错误：UIA 读到完整两行文案（981×48），PrintWindow 截图 `tmp/dev_131_cloud.png` 完整无省略；`tests/engine` 全过；CLI 54/54（111.4s）；静默安装 exit=0、`lensing-gui.exe` 1.3.1.0、扩展注册/CRX/解包 manifest 1.3.1、`/api/ping` 1.3.1；安装版网盘文件窗口切到百度网盘实测状态栏两行完整红字（UIA 全文 + 截图 `tmp/inst_131_cloud.png`），安装版留在运行。**用户百度登录态本身已失效（旧提示也是它触发的），需「管理网盘登录」→ 百度网盘 → 网页登录 恢复。**
- **资产**：setup 51,459,942 B（4f41973e…）、win64 zip 70,159,165 B（6f94e622…）、extension 44,558 B（e6acbb40…）、SHA256SUMS 439 B（CI 产物）；release commit 67045869；tag v1.3.1（annotated，tag 对象 840aca38）；Release 486126955；CI 50020821036 绿。

## 1.3.0 全面 bug 排查与修复（已发布，2026-12-16）

- **用户要求**：「重新排查一下bug，修复一下问题发1.3.0，准备交作业」。三路独立只读审计（UI 层 / 引擎与数据层 / 窗口·安装器·扩展）+ 人工复核，逐条验证后修复。
- **引擎**：HLS `#EXT-X-MEDIA-SEQUENCE:` 解析偏一位（`Substring(21)` 读到冒号）→ 取冒号后；`DownloadAsync` 先判 HLS 导致 `.m3u8`+独立音频被当单轨 → 先走 `DownloadPairAsync`；`CleanFileName` 保留设备名按第一个点前主名判断（`NUL.tar.gz` → `_NUL.tar.gz`）；`If-Range` 仅强 ETag；403 重解析传 `cts.Token`（暂停/取消立即停）。
- **API**：`/api/download` 的 `output`/`name` 与 GUI 文件名补 `ExplicitName`；HTTP 头结束按字节找 `CRLFCRLF`（`FindHeaderEnd`）；token 恒定时间比较（`CryptographicOperations.FixedTimeEquals`）；`/api/resolve` & `/api/extract` 解析错误透传（`resolved.Error`+0 文件 → Error）；`/api/tasks` 加 `seconds`（`TaskItem.Seconds`，随 `TaskStore` 持久化）；`Settings.SaveLock` internal，`ApplySettings` 与 `/api/netdisk-login` 共用锁。
- **界面**：MainWindow 搜索框内 Delete 不删任务（`SearchBox.IsKeyboardFocusWithin`/`TextBoxBase` 判断）；`NativeHost.ActivateExisting` 标题找不到时按进程名给同程序实例顶层窗口发 `ShowWindowMessage`；`UiLocalizer` 的 `HasBinding` 用 `GetBindingExpressionBase` 跳过 TemplateBinding、ToolTip 绑定不覆写、新增 `TranslateContainers` 并挂 `TaskList.ItemContainerGenerator.StatusChanged`（新生成/回收任务行也翻译）；SettingsWindow 端口仅在启用 API 时校验、Loaded 里 `UpdateLangDisplay` 恢复语言本名；`MainWindow.Settings_Click` 用 `Loc.Effective` 比较实际生效语言；CloudFilesWindow `SetStatus` 走 `Loc.T`；AddWindow 换直链阶段用独立 CTS（关闭即取消）+ `IsLoaded` 守卫；NetdiskLoginWindow 初始化 `_closed` 守卫 + 缺 WebView2 用单按钮 `MessageDialog`；`MessageDialog` 支持 `cancelText=null` 隐藏取消；网盘账号/登录窗口设置 `TitleBarControl.Title`；新增「关闭」「正在读取…」「登录网盘」3 条翻译（265 条 × 19 语言）。
- **扩展 1.3.0**：`floating.js` 阿里云盘改发 `localStorage.token` 整段 JSON、空值不发；`background.js` 阿里云盘不回退 Cookie；`finally` 里 `btn` 判空；`popup.js` seconds 兜底；manifest 1.3.0 + 重签 CRX（45,632 B，ID 不变）。
- **安装器/打包**：`IsLensingRunning` 改查单实例互斥体 `LensingAppGUI`（`OpenMutexW@kernel32`）；`build_portable.py` 忽略 `__pycache__`/`*.pyc`。`SUBMISSION.md` 版本行/摘要更新到 v1.3.0 与 C#/WPF 现状。
- **验证**：`tests/engine` 全部通过（新增 `reserved device names with extra dots`）；CLI 54/54（103.5s）；`lang=en` 开发构建截图 `tmp/fun_en_main.png` / `fun_en_settings.png` 全英文、开关本名；搜索框 Delete 实测（`tmp/verify_delete_key.ps1`）`searchValue='ello' tasksBefore=9 tasksAfter=9`；API 实测 `output=my-name.bin` → 落盘 `my-name.bin`、`seconds: 0.07`；便携 zip 无 `__pycache__` 且有 `Lensing-extension.crx`；扩展 `node --check` 通过；静默安装 exit=0、`lensing-gui.exe` 1.3.0.0、CRX/解包/注册表 version 均 1.3.0、`/api/ping` 1.3.0，安装版保持用户 `lang=lol` 留在运行。
- **资产**：setup 51,403,915 B（1256b223…）、win64 zip 72,264,124 B（8405fd72…）、extension 44,669 B（133f2124…）、SHA256SUMS 439 B；release commit 607cf7c5；tag v1.3.0；CI 49827827302 绿。

## 1.2.30 修复非中文界面下语言选择开关不更新（已发布，2026-12-16）

- **用户反馈**（猫语界面设置截图：列表里「简体中文」已打勾高亮，上方开关仍显示「跟着系统走 · 简体中文」）：「已经选中了，结果上面还显示是跟随系统」。
- **根因**：`LangToggleStyle` 模板内文字用 `{TemplateBinding Content}`；非中文界面（`Loc.NeedsTranslation=true`）窗口 `Loaded` 时 `UiLocalizer.TranslateTree` 扫描到该 TextBlock，`HasBinding` 只查 `BindingOperations.GetBindingExpression`，而 `TemplateBinding` 是 `TemplateBindingExpression`（返回 null）→ 被当静态文本 `text.Text = Loc.T(text.Text)` 写成局部值，**覆盖了模板绑定**。之后 `UpdateLangDisplay` 只改 `LangToggle.Content`，显示冻结在初始值（1.2.25 起所有非中文界面都有；中文界面 `NeedsTranslation=false` 跳过扫描，所以此前测试都是 zh 未暴露）。
- **修复**：`SettingsWindow.xaml` 模板文字改 `{Binding Content, RelativeSource={RelativeSource TemplatedParent}}`；`UiLocalizer.HasBinding` 增加 `BindingOperations.GetBindingExpressionBase(target, property) != null`（绑定/模板绑定驱动的属性一律跳过翻译扫描）。
- **验证**：`tmp/verify_langfix.ps1`：猫语界面打开设置（开关「猫语」）→ 展开列表滚到顶部点「简体中文」→ 开关立即变「简体中文」，重开列表勾选一致，截图 `tmp/langfix_after.png`；开发构建与安装版 1.2.30（临时 `lang=lol`）均通过；验证后恢复安装版 ini（`lang=auto`、`autoStart=1`）并重启留在运行。CLI 54/54（102.8s）；静默安装 exit=0、`lensing-gui.exe` 1.2.30.0、扩展注册仍 1.2.22、`/api/ping` 1.2.30。
- **资产**：setup 51,418,441 B（9fe7da1b…）、win64 zip 72,266,948 B（9090faee…）、extension 44,324 B（299fb157…）、SHA256SUMS 442 B；release commit 7930c665；tag v1.2.30；CI 49816351404 绿。

## 1.2.29 重启提示改用 Fluent 对话框（已发布，2026-12-16）

- **用户反馈**（截图：旧式系统 MessageBox「Lensing / 界面语言已更改，重启 Lensing 后生效。是否立即重启？ / 是(Y) 否(N)」）：「这个界面也做好看一点」。
- **实现**：新增 `MessageDialog.xaml/.cs`（WPF-UI `FluentWindow`，与 ConfirmDialog 同风格）：圆角窗口 + `ui:TitleBar`「Lensing」（无最小化/最大化）、浅蓝圆角徽标 + Segoe Fluent Icons 刷新图标 `\uE72C`（#0067C0）、14.5px SemiBold 提示文字自动换行、底部分隔线 + 「稍后」描边按钮 + 「立即重启」强调色主按钮（#0067C0/#005A9E/#004C87 圆角 8）；`SizeToContent=Height`、`ResizeMode=NoResize`、`CenterOwner`；Enter 立即重启（IsDefault）、Esc/关闭等同稍后（IsCancel），`DialogResult` 返回 true/false。
- **接线**：`MainWindow.Settings_Click` 的 `Msg.Show(...)` 改为 `new MessageDialog("界面语言已更改，重启 Lensing 后生效。是否立即重启？", "立即重启", "稍后", "\uE72C") { Owner = this }`，返回 true 时 `App.Restart()`。
- **翻译**：`Loc.cs` En 表 + 17 份 `scripts/loc_src/*.txt` 末尾追加「立即重启」「稍后」（260→262 条；文言「即重啟 / 且緩」，猫语「現在重開喵 / 等一下喵」），`gen_loc.py` 重新生成 17 张表，全部校验通过，`check_loc_cs.py` 缺失 0。
- **验证**：开发版中文触发保存 → 对话框 690×263@150%（截图 `tmp/restart_dialog.png`），「稍后」关闭后 dialogClosed=True、mainAlive=True；德语长文案自动三行、窗口 690×305，按钮 Später / Jetzt neu starten（`tmp/restart_dialog_de.png`）；安装版 1.2.29（猫语界面）触发 → 截图 `tmp/restart_dialog_lol.png`（「貓語換好了，重開 Lensing 才會生效喵。現在重開嗎？」+「等一下喵 / 現在重開喵」），点「現在重開喵」后旧进程退出、新进程 pid 31800 以文言启动（标题 Lensing 下載總管）、`/api/ping` 1.2.29；验证后按备份把安装版语言恢复为用户的 `lang=lol` 并重启留在运行。
- **资产**：setup 51,408,964 B（97961dcf…）、win64 zip 72,266,603 B（b870e1ba…）、extension 44,324 B（672ca568…）、SHA256SUMS 442 B；release commit 53eefe2a；tag v1.2.29；CI 49811297493 绿。

## 1.2.28 新增文言与猫语（已发布，2026-12-16）

- **用户要求**：「加点比较有意思的语言，比如文言，猫语，就像我的世界里一样」。
- **实现**：`Loc.Choices` 末尾加 `new Choice("lzh", "文言")`、`new Choice("lol", "猫语")`；`Loc.Initialize` switch 加 `"lzh" => LocTables.Lzh`、`"lol" => LocTables.Lol`；`scripts/gen_loc.py` LANGUAGES 加 `"lzh": "Lzh"`、`"lol": "Lol"`。
- **翻译**：新建 `scripts/loc_src/lzh.txt`（260 行文言：新下載 / 雲盤之文 / 尋任務 / 悉·方行·已成 / 默認保存之匣 / 解析不成 / 存·罷…）与 `scripts/loc_src/lol.txt`（260 行猫语：新抓魚 / 雲碗裡的魚 / 聞聞任務 / 全部喵·抓不停·吃到魚啦 / 預設存魚貓窩 / 每條魚的貓爪數 / 存好喵·算了喵 / 開機自己跑出來…），UTF-8 CRLF、260 行；由 `tmp/build_fun_loc.py` 生成并校验占位符/换行/反斜杠/首尾空格与英文键一致；`py -3 scripts/gen_loc.py` 生成 `Localization/LocTables.Lzh.cs`、`LocTables.Lol.cs` 且 17 张表全部通过；`check_loc_cs.py` 缺失 0。
- **验证**：开发构建分别以 `lang=lzh`、`lang=lol` 启动（`tmp/verify_fun_lang.ps1`）截图：主窗口、设置窗口文字完整无截断/乱码（`tmp/fun_lzh_main.png`/`fun_lzh_settings.png`/`fun_lol_main.png`/`fun_lol_settings.png`）；语言弹层含「文言」「猫语」（hasWenyan=True hasMaoyu=True）；安装版 1.2.28 同样验证；CLI 54/54（100.7s）；静默安装 exit=0、`lensing-gui.exe` 1.2.28.0、扩展注册仍 1.2.22、`/api/ping` 1.2.28，安装版留在运行。
- **资产**：setup 51,419,380 B（f83e9647…）、win64 zip 72,263,432 B（dca0f993…）、extension 44,324 B（0e7c5a13…）、SHA256SUMS 442 B；release commit e8b779a9；tag v1.2.28；CI 49806185107 绿。

## 1.2.27 去掉滚动条撞边弹性（已发布，2026-12-16）

- **用户反馈**：「这滑动条的弹性好不自然」——指 `ScrollBarFeel` 在内容撞到顶/底时把滑块沿滚动方向压到 0.88、保持 180 ms 再用欠阻尼弹簧回弹（过冲到 1.03）并略微横向鼓出的老动画（1.1.23–1.1.30 加的）。
- **修复**：`ScrollBarFeel` 重写为纯淡入淡出——去掉 `ScaleTransform`/弹簧逐帧循环/`Bump`/`EdgeHit` 订阅，滑块不再做任何压缩、拉伸或回弹；滚轮到顶/底或拖动到尽头直接停住。`ScrollSmoother` 去掉 `EdgeHit` 事件及触发；`ScrollBarFeel` 构造不再接收 `ScrollSmoother`（MainWindow、SettingsWindow×2、AddWindow、CloudFilesWindow×2、NetdiskAccountsWindow、ConfirmDialog、ResolveWindow 同步）。保留：滚轮平滑缓动、点轨道翻屏、悬停/拖动加粗 6 px、空闲 0.62 可见细条、滚动后保持全亮 1.4 s。
- **验证**：`tmp/verify_langpick7.ps1`（开发版 + 安装版 1.2.27）：语言弹层滚到底后继续滚轮，+60/+120/+220/+400/+900 ms 截图中滑块列（`x=1280`、宽 4 px、长 378 px）完全一致，无压缩/回弹/过冲；滚到顶后继续滚轮同样不变；弹层保持 19 行；滑块颜色 154（滚动中）→ 192（静止）。CLI 54/54（104.3s）；静默安装 exit=0、`lensing-gui.exe` 1.2.27.0、扩展注册仍 1.2.22、`/api/ping` 1.2.27，安装版留在运行。
- **资产**：setup 51,385,776 B（5204e2d0…）、win64 zip 72,251,574 B（51d05d36…）、extension 44,324 B（0d56bc1e…）、SHA256SUMS 442 B；release commit 745a565a；tag v1.2.27；CI 49801292389 绿。

## 1.2.26 修复滚动条滚完几乎看不见（已发布，2026-12-16）

- **用户反馈**：「那个语言选择的滑动条我一动滚轮就会消失，真的好难用」。
- **定位**：`ScrollBarFeel` 空闲不透明度 0.3 把 `#9A9A9A` 的 3 px 细条淡成 `#E1E1E1`，与弹层白底和卡片边框（`#E3E3E3`）几乎同色——弹层静止时滑块本来就基本看不见，滚轮滚动时 `Reveal()` 把它提到全亮（`#9A9A9A`）1.1 s，之后又淡回 `#E1E1E1`，看起来就是「一动滚轮，滚动条出现又消失」。实测像素（开发版/安装版一致）：滚动中 154，之后 225。
- **修复**：`ScrollBarFeel.IdleOpacity` 0.3→0.62（静止细条 `#C0C0C0`，滚动中仍 `#9A9A9A`、悬停 `#808080`、拖动 `#6A6A6A` 且悬停/拖动 6 px）；`_fade` 保持全亮时间 1.1 s→1.4 s。全局所有接入 `ScrollBarFeel` 的滚动条同步生效。
- **验证**：`tmp/verify_langpick5.ps1`（开发版 + 安装版 1.2.26）：打开弹层后 19 行；移入列表、滚轮 1 格/3 格、停止 1.85 s 后弹层一直展开（rows=19）；截图像素采样滚动条：静止 192（`#C0C0C0`）、滚动中 154（`#9A9A9A`）、停止后 192；截图 `tmp/l5_*.png`。CLI 54/54（102.0s）；引擎与 API 通过；静默安装 exit=0、`lensing-gui.exe` 1.2.26.0、扩展注册仍 1.2.22、`/api/ping` 1.2.26，安装版留在运行。
- **资产**：setup 51,409,524 B（98ef78d0…）、win64 zip 72,251,639 B（1fae79ef…）、extension 44,324 B（802460e0…）、SHA256SUMS 442 B；release commit c8e3e672；tag v1.2.26；CI 49797246150 绿。

## 1.2.25 语言选择弹层 + 滚动条统一（已发布，2026-12-16）

- **用户反馈**（设置页语言下拉截图）：「这个选择语言的框不稳定，稍微一移开就消失，能不能改改，这样很难受的，还有，那个滑动条也是很卡，建议所有滑动条都参照windows设置里面那样做」。
- **根因**：旧语言选择用自绘模板 `ComboBox`；WPF `ComboBox` 在 `OnLostMouseCapture` 时只要鼠标捕获不在其子树（自定义模板 + 弹层 `StaysOpen`/捕获在鼠标移开时丢失）就关闭下拉，表现为「稍微一移开就消失」。滚动条只有 `SlimScrollBarStyle` 的 4 px 细条，部分列表/弹层没接 `ScrollBarFeel`/`ScrollSmoother`。
- **实现**：
  - `SettingsWindow.xaml` 去掉 `LangComboStyle`/`LangItemStyle`，改为 `LangToggleStyle`（`ToggleButton` 300×36，圆角 8、白底 #E0E0E0 边、悬停 #C8C8C8、展开 #9CC3E5）+ `LangRowStyle`（语言行 `Button` 34 高、圆角 6 悬停 #F2F2F2）；`Popup x:Name="LangPopup" StaysOpen="False"` + `Border LangPopupCard` + `ScrollViewer LangListScroll MaxHeight=452` + `ItemsControl LangList`（`LangOption { Index, Name, Foreground, CheckVisibility }`，当前项强调色 #0067C0 + 勾）。
  - `SettingsWindow.xaml.cs`：`FillLanguages`/`LangNameAt`/`UpdateLangDisplay`（写入 `LangToggle.Content`）；`OpenLangPopup` 在代码里设置 `PlacementTarget=LangToggle`、`Placement=Bottom`、卡片宽度=开关宽度（弹层内容不在窗口可视树，`ElementName` 绑定取不到）并按 `PointToScreen`+DPI 计算屏幕下方剩余空间，`LangListScroll.MaxHeight = Clamp(room, 120, 452)`——否则 WPF 会把整个弹层挪到开关上方盖住开关；打开后 `Dispatcher.BeginInvoke(Loaded)` 把当前选中行滚到可见。
  - 关闭逻辑以 `ToggleButton.IsChecked` 为准：`StaysOpen=False` 会在弹层外按下时先收起，开关自身的这次 Click 的 IsChecked 已翻成 false，按「关」处理不会立刻重开（调试日志实测：Click 进入时 `open=False checked=False`）；选中、Esc、设置页滚动、窗口失焦、点弹层外都会把 `IsChecked` 复位。
  - 弹层列表专用 `_langSmoother`（`ScrollSmoother` 新增 `Wheel(int delta)`，44 步长）+ `_langFeel`（`ScrollBarFeel`）；`Window_PreviewMouseWheel` 在弹层打开时只滚语言列表并吃掉滚轮（避免带动后面设置页）。
  - `App.xaml` `SlimScrollBarStyle` 重做为 Windows 11 设置同款：热区 10 px；轨道 `Margin=2,2` #F0F0F0 圆角 4 仅悬停 0.9；滑块 3 px #9A9A9A 圆角 1.5、`MinHeight=26`，悬停/拖动/祖先 `ScrollBar.IsMouseOver` 时 6 px #808080/#6A6A6A 圆角 3；禁用时隐藏；无箭头。空闲 1.1 s 淡到 30% 仍由 `ScrollBarFeel` 负责。
  - 补齐滚动表面：`CloudFilesWindow` 列表 `ListView` 开 `VirtualizingPanel.ScrollUnit=Pixel`/`Recycling`/`IsDeferredScrollingEnabled=False`，`SetupListMotion()` 递归找 `ScrollViewer` 后接 `ScrollSmoother(48)`+`ScrollBarFeel`（最多重试 6 次 Dispatcher Loaded）；`ServiceBox` 模板里的 `ServiceListScroll` 接 44/Feel；`NetdiskAccountsWindow`、`ConfirmDialog`（`ItemsScroll`，40）补 `ScrollBarFeel`。
- **验证**：开发构建 + 安装版 1.2.25 均跑 `tmp/verify_langpick3.ps1`：展开 19 个可点元素（18 行+开关）；`english rect=857,1115 belowToggle=True`；鼠标移入列表/移开左侧/上方/远处、滚轮滚动后仍展开；选 English 后开关文字更新并收起；再次点开关收起（step 7 → 1）、再点展开（19）；Esc、点弹层外均收起。截图 `tmp/langpick3_open.png`/`langpick3_scroll.png`/`langpick3_idle.png`/`langpick3_after.png` 确认弹层在开关下方、同宽、细滚动条空闲淡出/悬停加粗；设置页 `tmp/settings_scroll.png`/`settings_idle.png` 同款滚动条。CLI 54/54（102.3s）；引擎与 API 全部通过；静默安装 exit=0、`lensing-gui.exe` 1.2.25.0、扩展注册仍为 1.2.22、`/api/ping` 返回 1.2.25，安装版留在运行。
- **资产**：setup 51,411,020 B（b8e984ab…）、win64 zip 72,251,447 B（2e09a902…）、extension 44,324 B（c347ee80…）、SHA256SUMS 442 B；release commit 13e79bcd；tag v1.2.25；CI 49791843363 绿。

## 1.2.24 升级保留扩展注册（已发布，2026-12-16）

- **原因**：Inno 的 `checkedonce` 会在升级时取消勾选上次选中的任务；`browserext` 未勾选时 `RemoveExtKeys` 删除扩展注册，所以 1.2.22→1.2.23 不带 `/TASKS=` 升级会丢扩展。`browserext` 不要再加 `checkedonce`。
- **修复**：升级沿用上次的选择；`RemoveExtKeys` 只删指向本安装目录或文件已不存在的注册。1.2.23 已丢失扩展的用户需重新勾选一次。
- **测试**：`tests/smoke_gui.py` 增加覆盖安装检查（故意不传 `/TASKS=`）；Lensing 正在运行、或测安装器时本机已安装 Lensing，会提示并退出。
- **发布**：tag 用 annotated（`git tag -a`）；v1.2.23 原为轻量 tag，已在同一提交 946875a 上重建。
- **未覆盖**：1.2.23→1.2.24 真机升级待复测（CI 只测同版本覆盖安装）。

## 1.2.23 可靠性与本地 API 安全（已发布，2026-12-16）

- **内容**：修复清单见 [CHANGELOG](CHANGELOG.md)。要点：API 按解析后的主机名校验来源并拒绝无 `Origin` 的跨站 GET；输出路径占用（`ReserveOutput`）避免同名任务共用分段目录；空响应有限重试；直链刷新后按强 ETag 续传；HLS 续传与限速。
- **扩展版本独立**：扩展没有改动时 `manifest.json` 与 CRX 保持原版本（现为 1.2.22），不用重新签名。`build_installer.py` 从 CRX 读版本传给 `/DExtVersion`；注册版本与 CRX 不一致时浏览器会拒绝安装。
- **测试**：`dotnet run --project tests/engine -c Release`（Windows / Linux）；`py tests/smoke_gui.py <lensing-gui.exe> [setup.exe]`（Windows，须在桌面会话里跑：SSH 会话发不出关闭窗口消息，「app closes cleanly」会失败）。
- **真机验证**（Windows 10 22H2）：冒烟 12 项、全新安装、1.2.22→1.2.23 升级保留设置与任务、卸载均通过。程序刚被强制结束就卸载时 `lensing-gui.exe` 可能仍被占用而残留，隔几秒再卸载即可。
- **未覆盖**：托盘菜单、批量添加的界面观感、网盘真实账号流程需人工确认。

## 1.2.22 安装包顺带装浏览器扩展（已发布，2026-12-16）

- **用户要求**：「安装包要能顺便装好扩展，就像IDM的安装包一样，一步到位」。
- **调研/实测事实**：①Chrome/Edge 的每用户外部扩展注册 `HKCU\Software\Microsoft\Edge\Extensions\<id>`、`HKCU\Software\Google\Chrome\Extensions\<id>` 的 `path`(crx)+`version` 免管理员即可生效（自动装入 location=3）；②但非商店外部扩展会被浏览器标 `disable_reasons=256 (DISABLE_NOT_VERIFIED)`，Edge 扩展页归在「来自其他源」并带启用开关 + 警告，用户需手动打开一次开关（浏览器安全限制，安装包无法静默启用；HKCU/HKLM 策略 `ExtensionInstallForcelist` 在非域加入机器上仅允许商店扩展，且 HKCU\Software\Policies 非提权写会被拒绝；`path` 指目录、`update_url` 本地 http 均同样 256）；③IDM 也是把 crx/本地消息宿主装进目录并把扩展挂商店（这里的 Chrome/Edge 注册表没有 IDM 外部扩展项，只有 `com.tonec.idm` native host）。
- **实现**：`scripts/build_extension_crx.py`（openssl 签 CRX3，优先 `--key`/`LENSING_EXTENSION_KEY`，默认 `D:\Downloads\Qoderfile\Lensing-extension-key.pem`；校验与 manifest `key` 同公钥；ID=nccabneokjklhpbchcnmfofhhngipjhp）→ 产物 `installer/ext/Lensing.crx`（提交进仓库供 CI 用，无需私钥）。`installer/Lensing.iss`：`#define ExtId`；`[Tasks]` 加默认勾选 `browserext`（「为 Microsoft Edge / Google Chrome 安装 Lensing 下载接管扩展」）；`[Files]` 加 `ext\Lensing.crx → {app}\extension`、`..\browser-extension\* → {app}\extension\unpacked`（Excludes README.md）；`[Code]` 加 EdgeExePath/ChromeExePath（App Paths + 常见路径）、RegisterExtKeys（写 HKCU 两处 path/version）/RemoveExtKeys；ssPostInstall 按任务勾选注册或移除；usUninstall 调 RemoveExtKeys；`[Run]` 加两个 postinstall 可选项（`{code:GetEdgeExe} edge://extensions/?id=<id>` 默认勾选、Chrome 同理 unchecked，Tasks: browserext + Check 浏览器存在）。`build_portable.py` 复制 `Lensing-extension.crx` 到 zip 根；`docs/portable-quickstart.txt`、README 安装/浏览器接管章节更新。
- **验证**：静默安装 1.2.22 exit=0：`extension\Lensing.crx`（45,286 B）+ `extension\unpacked\manifest.json` 存在，HKCU Edge/Chrome `Extensions\<id>` 写入 path/version=1.2.22；静默卸载后 exe/扩展目录/两处注册项移除、`Lensing.ini` 保留；重装恢复。Edge/Chrome 临时 profile 启动 12s：两边均自动装入 `Lensing 下载接管` 1.2.22（location=3, disable_reasons=[256]）；Edge 扩展页截图 `tmp/edge_ext_ui.png`（来自其他源 + 开关）。CLI 54/54（102.8s）；`/api/ping` 1.2.22。
- 资产：setup 51,402,345 B（2c8c1a13…）、win64 zip 72,248,668 B（1fd73a1d…）、extension 44,324 B（b9468d0a…）、SHA256SUMS 442 B；release commit f52ba306；tag v1.2.22；CI 49723486545 绿。**推送脚本 `tmp/push_1222.py` 在 push_1221 基础上展开 git status 的未跟踪目录（`?? installer/ext/` → 逐个文件）。**
- 后续（真·零点击）：扩展上架 Edge Add-ons / Chrome Web Store 后，把注册项改为 `update_url=https://edge.microsoft.com/extensionwebstorebase/v1/crx`（或 Chrome 的 clients2 地址）即可由商店静默安装启用。

## 1.2.21 界面语言去日语、加 6 种常用语言（已发布，2026-12-16）

- **用户要求**：「删除日语，然后加入一些常用语言」。
- **实现**：`Loc.Choices` 去掉 `ja`（日本語），新增 `vi` Tiếng Việt、`th` ไทย、`id` Bahasa Indonesia、`hi` हिन्दी、`tr` Türkçe、`nl` Nederlands（顺序：zh, zh-TW, en, ko, vi, th, id, hi, tr, nl, fr, de, es, it, pl, pt, ru，共 17 种）；删除 `scripts/loc_src/ja.txt`、`Localization/LocTables.Ja.cs`；`Loc.Initialize` 与 `scripts/gen_loc.py` 的 LANGUAGES 注册 Vi/Th/Id/Hi/Tr/Nl；新增 6 份手写翻译 `scripts/loc_src/{vi,th,id,hi,tr,nl}.txt`（各 260 行，保留占位符、`\n`、`\\` 路径，CRLF 与旧文件一致），`gen_loc.py` 生成 6 张表并通过全部校验。设置页语言下拉由 `Loc.Choices` 动态生成，自动生效；`auto` 按两字母代码匹配。README 界面语言章节/功能表/局限同步（17 种、`scripts/loc_src` + `gen_loc.py`）。
- **验证**：开发构建逐语言截图（`tmp/lang_{vi,th,id,hi,tr,nl}_{main,settings}.png`，脚本 `tmp/verify_1221_lang.ps1`）：主窗口与设置窗口标题、工具栏、筛选、设置分组无截断/乱码；越南语托盘菜单 5 项本地化（`tmp/tray_menu_vi_1221.png`）。安装版 1.2.21：备份 ini → 临时 `lang=hi` 启动，标题「Lensing डाउनलोड प्रबंधक」/「सेटिंग्स · Lensing」正常 → 恢复 `lang=auto` 后重启；CLI 54/54（103.4s）；静默安装 exit=0、`/api/ping` 1.2.21、GUI SHA `a56262d9…`。
- 资产：setup 51,323,392 B（ddbcc56c…）、win64 zip 72,203,051 B（5035e67b…）、extension 44,324 B（041474b2…）、SHA256SUMS 442 B；release commit 2d9b3f7；tag v1.2.21；CI 49609673930 绿。推送用 `tmp/push_1221.py`（在 api_push 基础上支持删除文件：tree entry sha=null）。

## 1.2.20 托盘右键菜单换 Fluent 样式（已发布，2026-12-16）

- **用户要求**（截图：托盘右键是 WinForms 方角菜单 打开 Lensing / 新建下载... / 全部暂停 / 全部开始 / 退出）：「这个右键菜单也给我整美观一点」。
- **实现**：`MainWindow.CreateTray` 去掉 `Forms.ContextMenuStrip`，改 `tray.MouseUp`（右键）→ `ShowTrayMenu`：用与任务列表右键菜单同一个 `CreateMenu()`（WPF-UI Fluent 样式，Segoe UI Variable Text 12px / #2B2B2B）现搭 5 项（`Item()` 走 `Loc.T`）；`Placement = MousePoint`、`PlacementTarget = _trayMenuHost`。`_trayMenuHost` 是 2×2 全透明 WPF 小窗（WindowStyle None + AllowsTransparency + ShowInTaskbar=false + MinWidth/MinHeight=0，否则会被钳到 460×320 DIP），弹出时移到光标处 `Show()/Activate()` + `NativeHost.ClaimForeground`，`Closed` 时 `EndMenuForeground`（WM_NULL）+ `Hide()`；主窗口隐藏到托盘也成立。`ShutdownEngine` 里关掉 host。
- **叠层/点击排查（非显然）**：①Win11 托盘溢出面板（`TopLevelWindowForOverflowXamlIsland`）右键后不会自己收 → `NativeHost.DismissTrayFlyout`：仅当前台类名含 `Overflow` 时发 Esc；②图标悬停提示（explorer 的 `Xaml_WindowedPopupClass`「主机弹出窗口」）会在菜单弹出后才冒出 → `NativeHost.CloseTrayTooltip` 在菜单开着时每 200ms×8 查一次，只对光标 ±420px 内 explorer 的那一个 `ShowWindow(SW_HIDE)`（WM_CLOSE 会让 explorer 销毁窗口扰动前台、菜单鼠标输入被吞）；③**真正吞点击的是「已隐藏到托盘」气泡**：Win11 把 `NotifyIcon.ShowBalloonTip` 画成 ShellExperienceHost 的 `Windows.UI.Core.CoreWindow`「新通知」toast（约 1970..2560×1300..1530 px），比 topmost 弹层还高，盖住菜单「退出/全部开始」区域并拦掉点击，SetWindowPos(HWND_TOPMOST) 也压不过 → `OnClosing` 删掉该气泡提示（`_trayHintShown` 也删），其它 `NotifyDone`/剪贴板气泡按原设置保留。
- **验证**（开发构建 + `tmp\tray_menu_test.ps1` 各模式）：隐藏/可见两态右键菜单 5 项齐全且 UIA 可读；相对鼠标移动/分步 SetCursorPos 到「退出」→ 进程退出；点「打开 Lensing」→ 主窗口出现并前台；「新建下载…」→ 对话框；点别处/Esc 收起；左键图标不弹菜单；键盘 ↓↓Enter 触发第二项；截图 `tmp\tray_menu_1220_final.png`（无溢出面板/无悬停提示叠在上面）。安装版 1.2.20：隐藏态「打开 Lensing」「退出」通过，截图同上；CLI 54/54（103.3s）；静默安装 exit=0、`/api/ping` 1.2.20、GUI SHA `09d88257…`。
- 资产：setup 51,295,573 B（badbd1e2…）、win64 zip 72,175,445 B（0d0944af…）、extension 44,325 B（e2a311d7…）、SHA256SUMS 442 B；release commit 7ad2c58；tag v1.2.20；CI 49602740318 绿。

## 1.2.19 网盘下拉只显示已登录的（已发布，2026-12-15）

- **用户要求**：「别人用的话一开始啥都没有，那就都不显示，登录一个显示一个吧」。`CloudFilesWindow.PopulateServices` 改为只把 `App.Config.NetdiskCookies` 里非空的已支持网盘加入 ServiceBox（去掉「（未登录）」后缀与占位）；`_service = pick?.Tag ?? ""`。Accounts_Click 保存后 `PopulateServices(_service)` 自动重刷：当前网盘仍在就保持，不在则选第一个已登录，登录一个就在下拉里出现一个。
- **空登录库处理**：构造里 `SetLoading(false)` 初始化控件可用态；`SetBusy`/`SetLoading` 统一按 `_service.Length > 0` 控制 ServiceBox（Items.Count>0）/TrashToggle/RefreshButton/UpButton；`UpdateSelectionButtons` 的 `idle` 增加 `_service.Length > 0`；`LoadAsync` 在 `_service==""` 时清空列表、隐藏空态、SetStatus「还没有登录任何网盘：请点右上角「管理网盘登录」登录。」并返回。
- **顺手修复**：`NetdiskLoginWindow.CaptureCredentialAsync` 阿里云分支读不到 `localStorage.token` 时原本会落到通用 Cookie 捕获并保存（登录库 aliyun 现为 `tfstk=...` Cookie，解析失败提示过期）→ 现在该分支直接 `return ""`，不再用 Cookie 覆盖 token。本机阿里云需用户网页登录一次重新写入 token。
- **验证**：安装版 1.2.19：正常状态下拉正好 6 项（无「（未登录）」）；备份 Lensing.ini → 临时清空登录库 → 重启：下拉 0 项且 combo/回收站/刷新禁用、状态「还没有登录任何网盘：请点右上角「管理网盘登录」登录。」；恢复登录库重启：6 项恢复（备份已删）。CLI 54/54（103.5s）；静默安装 exit=0、`/api/ping` 1.2.19、GUI SHA `7e831043…`。
- 资产：setup 51,296,312 B（580a3e05…）、win64 zip 72,173,934 B（00306d8c…）、extension 44,325 B（7a21d473…）、SHA256SUMS 442 B；release commit 4d3e53f；tag v1.2.19；CI 49590470129 绿。

## 1.2.18 百度回收站显示彻底删除/清空（已发布，2026-12-15）

- **用户反馈**（截图：下拉只有 6 家 + 百度回收站只有「恢复所选」）：①下拉只列了 6 家已接入文件管理的网盘（阿里/115/百度/迅雷/移动/天翼），夸克/UC/123云盘/蓝奏云 目前只做分享解析，未接入个人文件浏览（vault 里也只有这 6 家登录态）；②1.2.11 起把百度的彻底删除/清空藏掉了，只留恢复。
- **修复**：resolver `CLOUD_TRASH_CAPS["baidu"]=(True,True)`；新增 `_cloud_baidu_recycle_post` / `_cloud_baidu_trash_delete`（api/recycle/delete，fidlist JSON）/ `_cloud_baidu_trash_empty`（api/recycle/clear；实测 errno 132 authwidget → 抛「…需要先完成百度安全验证（百度官方限制，Lensing 无法代为验证）…」）。CloudFilesWindow：`UpdateCaps` 统一 `_canDelete=true`；`TrashHint()` 百度显示「· 彻底删除需在百度完成安全验证」；`RunTrashPurgeAsync` / `EmptyTrash_Click` 失败且是百度安全验证错误 → `HandleBaiduVerify` 弹 ConfirmDialog「需要百度安全验证 / 百度网盘彻底删除前需要安全验证 / 条目 / 说明 / 取消 + 打开百度网盘回收站」；确认用默认浏览器打开 https://pan.baidu.com/disk/main ，取消状态栏提示。新增 Loc 4 条（256→260）。
- **验证**：安装版 1.2.18（verify_1218.ps1，百度回收站遗留测试文件夹 LensingTempTestBD）：回收站显示 恢复所选/彻底删除/清空回收站，状态「回收站 · 共 1 项 · 彻底删除需在百度完成安全验证」；点彻底删除→确认框→errno132→弹出安全验证框（截图 baidu_verify_1218.png），取消后条目在、状态提示；CLI 54/54（100.8s）；静默安装 exit=0、`/api/ping` 1.2.18、GUI SHA `c1a0f030…`。
- 资产：setup 51,300,226 B（386ea511…）、win64 zip 72,174,263 B（c96f7168…）、extension 44,324 B（4aaf6d77…）、SHA256SUMS 442 B；release commit 05f248f；tag v1.2.18；CI 49585690727 绿。

## 1.2.17 网盘窗口非模态 + 禁最小化（已发布，2026-12-15）

- **用户反馈**（任务栏截图「网盘文件」小预览 + 「主界面点不了」）：现网进程复查 `EnumWindows`——CloudFilesWindow `5377306` 被最小化成 158×26（visible、enabled），主窗口 `4393892` `IsWindowEnabled=False`。根因：`MainWindow.Netdisk_Click` 用 `dialog.ShowDialog()` 模态打开（禁用主窗），CloudFilesWindow `ShowInTaskbar=False` 又有最小化按钮；一旦最小化就只剩任务栏小预览、没有还原入口，同时主窗被模态禁用 → 整个应用像卡死。
- **修复**：`MainWindow.xaml.cs` 加 `_cloudWindow` 字段，`Netdisk_Click` 改非模态单实例：已开则 `WindowState==Minimized→Normal` + `Activate()`；否则 `new CloudFilesWindow { Owner = this }` + `Closed` 清引用 + `Show()`。`CloudFilesWindow.xaml` TitleBar 加 `ShowMinimize="False"`；构造函数 `StateChanged` 中若 `WindowState==Minimized` 立即 `WindowState=Normal`。
- **验证**：安装版 1.2.17（Win32+UIA，verify_1217.ps1）：开窗后 `main enabled=True`、cloud enabled=True、1440×1020；二次点「网盘文件」cloud 窗口数仍 1、main enabled=True；`ShowWindow(SW_MINIMIZE)` 后 `IsIconic=False`、rect 1440×1020；关窗后 cloud 数 0、main enabled=True；ping 正常。CLI 54/54（103.4s）；静默安装 exit=0、`/api/ping` 1.2.17、GUI SHA `db6aee4f…`。
- 资产：setup 51,290,165 B（4fa6b6f8…）、win64 zip 72,175,546 B（f260c66a…）、extension 44,325 B（897b3259…）、SHA256SUMS 442 B；release commit bc55d18；tag v1.2.17；CI 49566974102 绿。

## 1.2.16 右键菜单样式与主界面统一（已发布，2026-12-15）

- **用户反馈**：网盘列表右键菜单跟主界面任务右键弹出来的不一样（1.2.15 自绘的扁平方角样式 vs 主界面 WPF-UI 默认 Fluent 圆角菜单）。要求一致、别搞半成品。
- **修复**：`CloudFilesWindow.xaml` 删除 `RowMenuItemStyle`/`RowMenuSeparatorStyle`/`RowMenuStyle` 三个自定义样式；`RowMenu` 不再设 Style，直接继承应用级 WPF-UI 4.3.0 ControlsDictionary 的 ContextMenu/MenuItem 样式，仅保留与 `MainWindow.ShowTaskMenu` 一致的 `FontFamily="Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"`、`FontSize=12`、`Foreground=#2B2B2B`；MenuItems/Separator 去掉 Style 属性。功能逻辑（MenuOpen/MenuDownload/MenuDelete/MenuRestore/MenuPurge/MenuEmpty/MenuRefresh、List_ContextMenuOpening）未改。
- **验证**：安装版 1.2.16：主界面任务右键菜单 300×289、网盘右键菜单 300×291，截图同为 WPF-UI Fluent 白色圆角卡片+阴影；菜单项状态与「打开」进入 Java电子书籍、双击「我的转存」、上一级返回均正常（verify_1215.ps1 复跑）；临时失败任务已用主界面右键菜单「移除任务」清理（tasks 回到 0）。CLI 54/54（102.5s）；静默安装 exit=0、`/api/ping` 1.2.16、GUI SHA `4bf3b890…`。
- 资产：setup 51,308,501 B（a56ceef9…）、win64 zip 72,175,577 B（b22c9309…）、extension 44,324 B（00847154…）、SHA256SUMS 442 B；release commit 8fdfbac；tag v1.2.16；CI 49540814684 绿。

## 1.2.15 右键菜单 + 双击/键盘打开（已发布，2026-12-15）

- **用户反馈**：有的网盘文件夹双击打不开（如迅雷「我的转存」）；要求加右键菜单并优化点击。核查：迅雷「我的转存」「我的资源」API 返回 files=[]（本身为空文件夹，`folder_type` 分别 RESTORE/DOWNLOAD），Java电子书籍有 3 项；空目录可正常进入。
- **打开逻辑**：移除 `MouseDoubleClick`/`List_MouseDoubleClick`（原来依赖 SelectedItem）；改为 `List_PreviewMouseDown` 中左键 `ClickCount == 2` 时 `FindListRow(OriginalSource)` 取命中行 `CloudRow` 直接 `OpenFolderAsync`（push + LoadAsync），并 `e.Handled = true`；中键删除共用 FindListRow。新增 `List_KeyDown`：Enter 打开选中的文件夹、Backspace 返回上一级。
- **右键菜单**：`ListView.ContextMenu`（`RowMenuStyle` 扁平白底 + `RowMenuItemStyle` 圆角 hover #F2F2F2 + 禁用 #B4B4B4 + 分隔线），项：打开/下载所选/删除所选/恢复所选/彻底删除/清空回收站/刷新（后几项复用既有 Click 处理器）。`List_PreviewMouseRightButtonDown` 右键行先选中（已选多选保留）；`List_ContextMenuOpening` 按 `_inTrash`/caps/idle 设 Header 本地化与显隐/可用：文件视图 打开(有目录)/下载所选(有文件)/删除所选/刷新；回收站视图 恢复所选/彻底删除/清空回收站/刷新（百度隐藏后两者）。空回收站均置灰。
- **本地化**：新增 1 条「打开 / Open」（255→256），10 套 loc_src 补齐；gen_loc.py 生成。
- **验证**：安装版 1.2.15（pid 6200 → 最终 14516）：双击「我的转存」→ 根目录 / 我的转存、共 0 项、up=True；Up 返回根目录；右键 Java电子书籍 → 弹窗 225×235，MenuOpen 可用/下载所选置灰/删除所选可用/刷新可用，恢复彻底删除清空不存在；Invoke MenuOpen → 根目录 / Java电子书籍（共 3 项、up=True）；回收站模式右键 → 只有 恢复所选/彻底删除/清空回收站/刷新（空回收站均置灰）。CLI 54/54（101.7s）；静默安装 exit=0、`/api/ping` 1.2.15、GUI SHA `51b7fec0…`。
- 资产：setup 51,290,616 B（1d49b7a1…）、win64 zip 72,174,964 B（1f04b566…）、extension 44,325 B（6c7f616d…）、SHA256SUMS 442 B；release commit 22f79b1；tag v1.2.15；CI 49538054455 绿。

## 1.2.14 鼠标中键删除（已发布，2026-12-15）

- **实现**：`ListView` 加 `PreviewMouseDown="List_PreviewMouseDown"`；中键（`MouseButton.Middle`）→ `FindListRow` 沿视觉树找 `ListViewItem` 取 `CloudRow` → `MiddleDeleteAsync(row)`。文件视图：直接 `CloudDeleteAsync([row.Id])` 移入回收站（不弹确认框），成功后 `RemoveRowsAfterSuccess` 本地移除，状态「共 N 项 · 已移入回收站 1 项」；回收站视图：弹 `ConfirmDialog`「彻底删除文件」→ `RunTrashPurgeAsync`（与 `Purge_Click` 共用，从 Purge_Click 抽出），状态「回收站 · 共 N 项 · 已彻底删除 1 项」；百度回收站内中键提示需官方安全验证。`_busy || _loading` 时不响应；空白/表头不动作。
- **验证**：安装版 1.2.14 实测（阿里云临时文件夹 Lensing中键测试，用后即删）：文件视图 `mouse_event` 中键点行 → 1→0 项、「共 0 项 · 已移入回收站 1 项」；切回收站见该行 → 中键 → 确认框 → 确认后 1→0 项、「回收站 · 共 0 项 · 已彻底删除 1 项」；CLI 54/54（100.5s）；静默安装 exit=0、`/api/ping` 1.2.14、GUI SHA `b85dc8c7…`。
- 资产：setup 51,310,759 B（466b4fc0…）、win64 zip 72,178,096 B（333097fc…）、extension 44,324 B（e7ba7c57…）、SHA256SUMS 442 B；release commit 1d3d0cd；tag v1.2.14；CI 49534314216 绿。

## 1.2.13 修复「上一级」按钮置灰（已发布，2026-12-15）

- **问题**：用户截图显示路径已是「根目录 / 我的转存」但「上一级」仍灰色不可点。根因是 1.2.12 把读取状态 `_loading` 与写操作忙碌 `_busy` 拆开后，`UpButton.IsEnabled = !_busy && !_inTrash && _stack.Count > 1` 只写在 `SetBusy` 里；双击进入子文件夹/带子目录切服务或回收站只走 `SetLoading`，所以 Up 保持进入前的禁用状态。
- **修复**：`SetLoading` 同步 `UpButton.IsEnabled = !_busy && !_inTrash && _stack.Count > 1`（进入子目录后可点，回根目录/回收站模式自动禁用）。
- **验证**：安装版 1.2.13 冒烟（打开窗口、切迅雷云盘根目录 共 3 项/上一级禁用、回收站切换正常；UIA 注入鼠标双击不稳定，子目录内 Up 状态未在自动化里复测）；CLI 54/54（103.2s）；静默安装 exit=0、`/api/ping` 1.2.13、GUI SHA `a525ffa9…`。
- 资产：setup 51,283,132 B（5431362a…）、win64 zip 72,175,658 B（df193e44…）、extension 44,324 B（db210c24…）、SHA256SUMS 442 B；release commit c1bda2d；tag v1.2.13；CI 49532018977 绿。

## 1.2.12 网盘文件窗口提速（已发布，2026-12-15）

- **常驻解析器进程**：`resolve.py` 加 `--worker`（stdin 逐行读请求 JSON 路径、stdout 每帧以 `@@LENSING-END@@` 结束并 flush）；`Resolver.cs` 在命令为 `py/python ... resolve.py` 且无代理时复用常驻进程（`TryRunInWorkerAsync`，SemaphoreSlim 串行；进程死/取消 → KillWorker + 回退一次性 ExecuteAsync；ProcessExit 清理）。worker 内 `_BAIDU_BDSTOKEN` 与 `_M139_CLOUD_HOSTS` 天然跨请求缓存。
- **迅雷验证码令牌缓存**：`xunlei_session_headers` 对 `get:` action 缓存 (device_id, token) 240 秒（key=action+sha256(cookie/auth)），实测同一令牌可重复 GET /files；写操作仍每次新取令牌。
- **CloudFilesWindow**：去掉 `cloud_trash_caps` 调用（本地 `UpdateCaps`：百度不可彻底删除）；目录缓存 20s / 回收站 8s（`_cache`，Refresh 强制绕过，删除/恢复/彻底删除/清空/换账号 `_cache.Clear()`）；`_loadCts` 可取消（切换服务/回收站/上一级/双击文件夹取消旧读取）；`LoadingPanel`（Indeterminate ProgressBar “正在读取…”）；成功后本地移除行（`RemoveRowsAfterSuccess`，状态栏如「共 1 项 · 已移入回收站 1 项」「回收站 · 共 0 项 · 已恢复 1 项」「回收站已清空」）不再二次整表读取；`_busy`（写操作，全禁用）与 `_loading`（读取，导航仍可点）分离。
- **计时（安装版 UIA）**：开窗→列表约 0.3s；切迅雷首次约 0.6s；进回收站约 0.38s；缓存命中切回/再进约 0.15s（UIA 轮询开销）；刷新 0.57s。worker 内单次：aliyun 0.17s、115 0.27s、baidu 0.22s（二次 0.15s）、139 0.41s、tianyi 0.25s、xunlei 0.39–0.41s（首次 0.76s）。
- **验证**：安装版 1.2.12 全流程回归（阿里云临时测试文件夹，用后即删）：删除→本地移除；回收站恢复→本地移除；再删→彻底删除；清空→空态；全部正确。CLI 54/54（102.9s）；静默安装 exit=0、`/api/ping` 1.2.12、GUI SHA `4a52cf6f…`；注意测试时多个残留网盘窗口会互相干扰 UIA（close_cloud.ps1 清理），非应用 bug。
- 资产：setup 51,306,516 B（d523320d…）、win64 zip 72,175,475 B（f9539287…）、extension 44,324 B（0659aa5b…）、SHA256SUMS 442 B；release commit 48c4f36；tag v1.2.12；CI 49529318270 绿。

## 1.2.11 网盘回收站（已发布，2026-12-15）

- **CloudFilesWindow 回收站模式**：工具栏加 `TrashToggle`（ToggleButton，垃圾桶图标 E74D，选中浅蓝底 #EEF5FC + 蓝字 #0067C0，Checked/Unchecked 事件驱动；UIA TogglePattern 也能切换）。进入后路径栏「回收站」+ 垃圾桶图标、表头第三列「删除时间」、行 `IsDeleted=true` 灰显（名称 #6B6B6B、图标块 #F2F2F2）、空态「回收站是空的」；底部按钮组改为 `RestoreButton 恢复所选` / `PurgeButton 彻底删除`（红字 #C42B1C）/ `EmptyTrashButton 清空回收站`（红字），隐藏 删除所选/下载所选；`_inTrash` 时禁用 上一级/双击进入/下载/普通删除。服务切换在回收站模式保持回收站视图；`CloudTrashCapsAsync` 按服务缓存 caps（百度 purge/empty 隐藏，状态栏提示到官方网页/App 操作）。
- **解析器协议**：新增 op `cloud_trash_caps`（`CAPS	<restore>	<delete>`）、`cloud_trash_list`（`CDIR`/`CFILE` 与目录列表同格式，mtime=移入回收站时间）、`cloud_trash_restore`、`cloud_trash_delete`、`cloud_trash_empty`；`Resolver.cs` 新增 `CloudTrashCapsAsync/CloudTrashListAsync/CloudTrashRestoreAsync/CloudTrashDeleteAsync/CloudTrashEmptyAsync`，抽出 `ParseCloudEntries` 与 `CloudCommandAsync`。
- **六家回收站接口（实测）**：迅雷 `GET /files?filters={"trashed":{"eq":true}}` 列表（用 `modified_time` 而不是 delete_time 到期时间）、`PATCH files/{id}/untrash` 恢复、`POST files:batchDelete` 彻底删除；`xunlei_captcha` 增 `action` 参数并从 OAuth JWT `sub` 取真实 user_id 写入 meta（此前 user_id=0 导致 POST/PATCH 均 400 code 9 captcha_invalid）；`cloud_delete` 迅雷改为 `PATCH files/{id}/trash` 移入回收站。阿里云盘 `POST /v2/recyclebin/list`、`/v2/recyclebin/restore`、`/adrive/v4/batch` 内 `/file/delete`；115 `GET webapi.115.com/rb`、`POST rb/revert`、`POST rb/clean`（rid[n]，实测无需密码）；天翼 `GET /api/open/file/listRecycleBinFilesV3.action`、批量任务 `RESTORE` / `CLEAR_RECYCLE` / `EMPTY_RECYCLE`（连续提交同任务偶发 HTTP 400 RequestResubmit 已重试）；移动云盘 `POST host/recyclebin/list`、`recyclebin/batchRestore`、`file/batchDelete`；百度 `GET pan.baidu.com/api/recycle/list`、`POST api/recycle/restore`（表单 `fidlist=[...]`）；百度 `recycle/delete|clear` 返回 errno 132 需安全验证 → resolver 给出明确提示，caps 标记不可彻底删除。
- **确认框**：彻底删除与清空回收站复用 `ConfirmDialog`（红色危险按钮）；`ConfirmDialog` 构造时同步窗口 `Title = Loc.T(title) + " · Lensing"`。新增本地化 11 条（244→255），10 套 loc_src 已补齐并 `gen_loc.py` 重新生成。
- **验证**：临时测试文件夹端到端（迅雷/阿里/天翼/115：移入回收站→列表→恢复→再移入→彻底删除→消失；用完即删；百度回收站遗留一个 2026-12-15 测试空文件夹 LensingTempTestBD 无法程序彻底删除）；安装版 1.2.11 UIA + PrintWindow：阿里回收站 3 项灰显、删除时间表头、选中启用恢复/彻底删除、确认框 690×339 窗口标题「彻底删除文件 · Lensing」、3→2 项、恢复 2→1 回根目录、清空 1→0 显示空态；切换迅雷回收站 2 项（时间 2026-12-15 17:52 正确），恢复 2→1、彻底删除 1→0；CLI 54/54（重建 CLI 1.2.11 后 101.0s）；静默安装 exit=0、`/api/ping` 1.2.11、安装版 GUI SHA `fea2c3d9…`。
- 资产：setup 51,289,223 B（2710aa6f…）、win64 zip 72,170,080 B（770eb4cb…）、extension 44,324 B（f7d0b439…）、SHA256SUMS 442 B；release commit 2838916；tag v1.2.11；CI 49515263205 绿。

## 1.2.10 网页登录 + 自动记录凭据（已发布，2026-12-15）

- **账号窗口「网页登录」**：`NetdiskAccountsWindow` 每行加蓝色描边圆角「网页登录」按钮（`WebLogin_<key>`），点击打开 `NetdiskLoginWindow(service.Key, service.Name)`；成功后读 `App.Config.NetdiskCookies[service]` 回填该行输入框并更新 `Cookies`。行头改为 名称(Auto)/提示(*，可省略)/操作(Auto 网页登录+清除) 三列避免长提示挤出按钮。
- **登录窗口自动捕获**：`NetdiskLoginWindow` 改 `ui:FluentWindow`（自定义标题栏/圆角网页容器/描边取消+蓝色完成登录）；对六家可校验服务（aliyun/115/baidu/xunlei/139/tianyi）启动 1.2s `DispatcherTimer` 轮询 `CaptureCredentialAsync(false)`：与首次导航完成时的 `_autoBaseline` 不同即保存 `App.Config.NetdiskCookies[_service]` + `Save()`，显示「已保存登录态（N 字符）。」，0.9s 后自动 `DialogResult=true` 关闭；旧登录态（与基线相同）不误触发；其余 quark/uc/123pan/lanzou 保留手动「完成登录」。天翼新增校验 cookie `COOKIE_LOGIN_USER`。阿里云轮询传 `allowNavigate=false` 不在非 alipan 页面跳转。
- **界面**：`NetdiskAccountsWindow` 也改 `ui:FluentWindow`（720×780，Fluent 标题栏、副标题「点『网页登录』在窗口里登录一次，或直接粘贴 Cookie；只存本机，用 DPAPI 加密。」、圆角网页容器；底部描边取消 + 主按钮保存）。新增本地化 3 条（241→244）：网页登录、账号副标题、登录窗口自动保存提示。
- **验证**：安装版 1.2.10 UIA + PrintWindow：账号窗口 10 行全部有「网页登录」；点百度「网页登录」弹出 1000×800 登录窗口并加载百度网盘登录页，取消可正常关闭；CLI 54/54（103.4s）；静默安装 exit=0、`/api/ping` 1.2.10、安装版 GUI SHA `46429e85…`。
- 资产：setup 51,282,140 B（7940ec89…）、win64 zip 72,160,539 B（400c5175…）、extension 44,325 B（b788bcc3…）、SHA256SUMS 442 B；release commit b83a1f8；tag v1.2.10；CI 49505458192 绿。

## 1.2.9 标题栏状态点对齐 + 状态栏精简（已发布，2026-12-15）

- 用户截图指出标题栏绿点与版本号不在一条线、状态栏「C# / .NET 8 · 分段引擎」多余。MainWindow.xaml：`ApiDot` 加 `RenderTransform TranslateTransform Y="1.3"`（文字墨迹中心比行框中心低约 1.3 DIP，像素实测修复前绿点中心 y=35.5、版本号文字 y=37.5，修复后两者均 37.5）；状态栏删除技术栈 TextBlock，仅保留 `StatusText`（`0 个任务 · 0 个活动 · 0 B/s`）与右侧 Northern001。
- 验证：安装版 1.2.9 PrintWindow 截图 + 像素测量绿点/版本号对齐、页脚干净；CLI 54/54（101.9s）；静默安装 exit=0、`/api/ping` 1.2.9、安装版 GUI SHA `fc3bd20e…`。
- 资产：setup 51,280,528 B（aa0c13d8…）、win64 zip 72,153,844 B（957861d3…）、extension 44,324 B（24b8227c…）、SHA256SUMS 439 B；release commit 4dcf370；tag v1.2.9；CI 49503006151 绿。

## 1.2.8 删除确认框 Fluent 化（已发布，2026-12-15）

- 用户截图反馈系统 MessageBox「删除网盘文件」非常老式。新增 `ConfirmDialog.xaml/.cs`（`ui:FluentWindow`）：460 宽、`MinHeight=0` + `SizeToContent=Height` 自适应高度，`ui:TitleBar` 仅关闭按钮（`ShowMinimize/ShowMaximize=False`）；内容区浅红圆角图标块 `#FDECEA` + 红色垃圾桶 `E74D`、加粗标题「删除选中的 N 项？」、白色圆角列表卡（ScrollViewer MaxHeight=120、最多前 4 项 + Loc.F「… 等共 {0} 项」）、提示语；底部白底灰边圆角取消按钮 + 红底白字删除按钮（`#C42B1C` / hover `#A6281B` / pressed `#8C1F15`）。`CloudFilesWindow.Delete_Click` 改用 `ConfirmDialog`，返回 true 才删除。
- 本地化新增 6 条（235→241）：删除、删除网盘文件、删除网盘文件 · Lensing、删除选中的 {0} 项？、删除后会移入网盘回收站，可在对应网盘里找回。、… 等共 {0} 项。
- 验证：安装版 1.2.8 实测 115「最近接收」点删除弹出 460×226 DIP 新确认框（修正前 460×320 有底部空白；去掉最小高度并隐藏最小化/最大化按钮后紧凑），UIA 文本完整，点取消对话框关闭且目录仍 1 项未删除；CLI 54/54（102.5s）；静默安装 exit=0、`/api/ping` 1.2.8、安装版 GUI SHA `8e93e64b…`。
- 资产：setup 51,293,995 B（6897431b…）、win64 zip 72,153,862 B（f95f2ce9…）、extension 44,324 B（8c0c5a88…）、SHA256SUMS 439 B；release commit 5cc52ff；tag v1.2.8；CI 49501089746 绿。本地 main 已同步 5cc52ff。

## 1.2.7 空目录文案（已发布，2026-12-15）

- 用户反馈「这个文件夹是空的」AI 味重。空目录提示改为 Windows 文件资源管理器同款「此文件夹为空」；`Loc.cs` 键与英文值更新为 `["此文件夹为空"] = "This folder is empty"`，`zh-TW` 译文改为「此資料夾為空」，10 套 loc_src 其余译文保持不变，`gen_loc.py` 重新生成 235 条表。
- 验证：安装版 1.2.7 PrintWindow 截图确认空目录图标下显示「此文件夹为空」；CLI 54/54（101.5s）；静默安装 exit=0、`/api/ping` 1.2.7、重启后干净运行。
- 资产：setup 51,279,691 B（8b040cf5…）、win64 zip 72,155,003 B（01638f0e…）、extension 44,324 B（272c0ae2…）、SHA256SUMS 439 B；release commit 1582362；tag v1.2.7；CI 49498330811 绿。本地 git HEAD 仍 cc8bb3a（fetch 偶发 reset），远端 main 1582362 + 本 docs 提交。

## 1.2.6 管理网盘登录按钮样式（已发布，2026-12-15）

- 用户截图反馈标题栏「管理网盘登录…」丑、无边框、省略号没必要。CloudFilesWindow 新增 `TitleActionButtonStyle`（白底、1px #D9D9D9 圆角 8 边框、Padding 10,0，悬停 #F8F8F8/#BDBDBD，按下 #EFEFEF）；`AccountsButton` 改用它，人形图标 #4A4A4A + 文字「管理网盘登录」（去掉省略号），ToolTip 同步改名。
- 本地化新增「管理网盘登录」（无省略号，234→235），由原「管理网盘登录…」各语言翻译去掉尾部省略号生成。
- 验证：安装版 1.2.6 PrintWindow 截图确认标题栏按钮为白底圆角边框 + 人形图标 + 完整「管理网盘登录」文字；账号窗口可正常开关；CLI 54/54（101.3s）；静默安装 1.2.6 exit=0、`/api/ping` 1.2.6、安装版 GUI SHA `c8c0ffba…`。
- 资产：setup 51,258,661 B（2ad432d6…）、win64 zip 72,155,018 B（1690d566…）、extension 44,324 B（d8b029cf…）、SHA256SUMS 439 B；release commit 2acc580；tag v1.2.6；CI 49495487902 绿。本地 git HEAD 仍 cc8bb3a（fetch 偶发 connection reset），远端 main 2acc580 + 本 docs 提交；下次先 fetch/reset。

## 1.2.5 修复下拉框文字截断（已发布，2026-12-15）

- 用户截图反馈网盘下拉框「阿里云盘」只显示上半截。像素分析确认文字被裁切到 15px 高；根因在自绘 ComboBox 模板用 `ContentPresenter` 呈现 `SelectionBoxItem` 且 ToggleButton 继承了隐式主题样式，在部分 DPI/字体环境下文字行高被约束。修复：`CloudFilesWindow.xaml` 的 `ServiceComboStyle` 与 `SettingsWindow.xaml` 的 `LangComboStyle` 中，ToggleButton 加 `Style="{x:Null}"`，`ContentPresenter` 换成显式 `TextBlock`（`Text="{Binding SelectionBoxItem, RelativeSource=AncestorType=ComboBox}"`、`VerticalAlignment=Center`、`TextTrimming=CharacterEllipsis`）。
- 验证：安装版 1.2.5 PrintWindow 截图确认网盘下拉框「阿里云盘」四字完整显示、设置页语言下拉框完整且左对齐；CLI 54/54（102.6s）；静默安装 exit=0、`/api/ping` 1.2.5、安装版 GUI SHA `452697a8…`。
- 资产：setup 51,276,058 B（49a5a190…）、win64 zip 72,154,512 B（e18b6998…）、extension 44,324 B（7264a710…）、SHA256SUMS 439 B；release commit e6bb3f7；tag v1.2.5；CI 49492726922 绿。本地 main 已同步 e6bb3f7（fetch 恢复正常）。

## 1.2.4 界面打磨：语言下拉框左对齐 + 网盘文件窗口重做（已发布，2026-12-15）

- **语言下拉框左对齐**：用户截图反馈语言 ComboBox 在卡片里居中、与「界面语言」标签不对齐。`LangComboStyle` 增加 `HorizontalAlignment=Left`；PrintWindow 截图确认其左边缘与标签/输入框左边缘齐平。
- **网盘文件窗口重做**（用户反馈“好老，和主界面一点都不搭”）：`CloudFilesWindow` 根改为 `ui:FluentWindow`，`ExtendsContentIntoTitleBar=True` + `ui:TitleBar`（标题「网盘文件」，TrailingContent 放 `AccountsButton`「管理网盘登录…」）；背景 `WindowBrush`、白色圆角 12 卡片、960×680（Min 760×520）。窗口资源新增 `ServiceComboStyle`/`ServiceItemStyle`（自绘圆角下拉框+阴影弹层+选中勾）、`CloudRowStyle`、`ColumnHeaderText`；工具栏用自绘下拉框 + 带图标「上一级」(`E74A`)/「刷新」(`E72C`) + 圆角面包屑路径条；列表从 `GridView` 改为自绘列头 + `ListView` `ItemTemplate`（46px 行、文件夹 `#EEF5FC` 底蓝色图标块/文件 `#F2F2F2` 底灰色图标块、悬停 `#F8F8F8`、多选 `#EEF5FC`），空目录显示 `EmptyPanel`（图标 + “这个文件夹是空的”）；底栏 Status + 删除所选/关闭文字按钮 + 蓝色主按钮「下载所选」（去掉底部重复刷新按钮；`SetBusy` 移除 `RefreshBottomButton`）。代码隐藏 `CloudFilesWindow : Wpf.Ui.Controls.FluentWindow`；`EmptyPanel` 在无登录/错误时折叠、成功读取空目录时显示；`ServiceName`/未登录后缀/TitleBar 标题改用 `Loc.T`。
- **本地化**：Loc.cs + 10 loc_src 追加 10 条（224→234）：上一级、刷新、下载所选、删除所选、名称、大小、修改时间、根目录、这个文件夹是空的、（未登录）。
- **验证**：安装版 1.2.4 截图目检空目录空状态、115 文件夹行/子目录 2 文件行；UIA 实测选中文件夹 Delete 可用/Download 禁用，选中文件两者均可用，双击进入「最近接收」路径/状态正确，标题栏 AccountsButton 可开关登录窗口；CLI 54/54（102.1s）；静默安装 1.2.4 exit=0、`/api/ping` 1.2.4、安装目录解析器同步（`3b800089…`）。
- 资产：setup 51,294,168 B（1fe990dc…）、win64 zip 72,154,514 B（99df0586…）、extension 44,324 B（aaae665b…）、SHA256SUMS 439 B；release commit f022319；tag v1.2.4；CI 49489637059 绿。

## 1.2.3 工具栏入口 + 语言下拉框修复（已发布，2026-12-15）

- **网盘文件入口上移**：用户反馈「网盘查看功能为啥放设置里面」→ `MainWindow.xaml` 工具栏在「新建下载」右侧新增 `NetdiskButton`（E8B7 文件夹图标 +「网盘文件」，浅灰胶囊 `#F2F3F5`），`MainWindow.Netdisk_Click` 直接 `ShowDialog` CloudFilesWindow；`Grid` 列数 7→8，搜索/筛选/设置列右移。`CloudFilesWindow` 头部改为 Grid：左边标题/说明，右上角 `AccountsButton`「管理网盘登录…」，点击弹出 `NetdiskAccountsWindow`，返回 true 后更新 `App.Config.NetdiskCookies`、`Save()`、`PopulateServices(_service)` 并重新 `LoadAsync()`；`_rebuilding` 防止重建下拉时触发 SelectionChanged；未登录提示改为“请点右上角「管理网盘登录…」登录”。设置页「连接」卡片移除 `AccountsButton`/`CloudFilesButton` 及相关 handler。
- **语言下拉框“分裂”修复**：复现：打开语言下拉后滚轮滚列表，事件穿透滚动后面的 Settings `ScrollViewer`，ComboBox 上移而 `Popup` 停在屏幕原位置（分离 200+ 像素）。修复：`LangComboStyle` 的 ToggleButton 加 `HorizontalAlignment/VerticalAlignment=Stretch`（之前只渲染文字宽度而不是 300 DIP）；弹层 `ScrollViewer` 命名 `LangListScroll` 并挂 `PreviewMouseWheel=LangList_PreviewMouseWheel`；Settings 构造函数挂 `PreviewMouseWheel += Window_PreviewMouseWheel` 兜底（`LangCombo.IsDropDownOpen` 时调用 `ScrollLangList`：只滚模板内 `LangListScroll` 或直接 `e.Handled=true`）；`Scroll.AddHandler(ScrollViewer.ScrollChangedEvent, Scroll_ScrollChanged)` 在设置页自身滚动时关闭下拉。实测滚轮在列表上两次后 ComboBox 位置不变、状态仍 Expanded，弹层与控件对齐。
- **本地化**：`Loc.cs` En 字典与 10 个 `loc_src/*.txt` 追加 `网盘文件`、`网盘文件 · Lensing`（222→224 条），`gen_loc.py` 重新生成 `LocTables.*`。
- **验证**：CLI 54/54；主界面/CloudFilesWindow/语言下拉截图目检；设置页 UIA 无 AccountsButton/CloudFilesButton；安装版 1.2.3 主界面 NetdiskButton 直接打开六家窗口（默认选中已登录的阿里云盘、无未登录后缀），右上角账号窗口可开可关；静默安装 1.2.3 exit=0、`/api/ping` 1.2.3；安装目录解析器最新（`3b800089…`）。
- 资产：setup 51,282,376 B（590c191f…）、win64 zip 72,150,575 B（ea27a581…）、extension 44,324 B（a6efff10…）、SHA256SUMS 439 B；release commit 8221889；tag v1.2.3；CI 49486671935 绿。

## 1.2.2 统一网盘文件窗口（六家，已发布，2026-12-15）

### 2026-12-15 迅雷压缩包直链热修（解析器，私有，已同步安装版）

- **现象**：下载迅雷分享里的 zip 报「迅雷云盘空间不足，无法转存该文件」。根因有两层：①迅雷对 zip/rar/7z 等压缩包不在分享接口（列表与 `/share/file_info`）返回直链（`web_content_link` 为空），必须转存到自己云盘后才能取直链；②旧逻辑转存的是 `file_ids=[root_id]`（顶层文件夹），会把整个分享目录一起转存，远大于单个文件所需空间。
- **修复**：`xunlei_resolve` 为每个文件记录祖先目录链（新 pending 字段 `c`），`xunlei_direct` 改为 `share/restore` 只转存当前文件：`file_ids=[file_id]` + `ancestor_ids=[顶层文件夹..., 直接父文件夹]`（旧 pending 无 `c` 时回退 `[root_id, folder_id]`），转存后直接取该文件直链并清理副本；实测目标 `甜心降临/进不了群的加1125138476/进不了群的1125138476.zip` 258 B：转存 258 B、Range 206、清理后活动根目录恢复 3 项。安装版解析器已同步（`3b800089…`）。仍有 849,474,004 B 的模拟器 zip 需要等大空间，无法绕过迅雷转存限制。
- **附带修复**：迅雷 `/drive/v1/files` 会把 `trashed=true` 的回收站条目也返回，`xunlei_list_user_folder` 现过滤 `trashed`，窗口只显示正常文件。当前用户迅雷回收站里有约 59 个旧转存测试副本（合计很大，占用云盘配额）；需在迅雷云盘回收站清空才能释放空间，未擅自清空用户回收站。

- **统一窗口**：`CloudFilesWindow` 顶部 `ServiceBox` 列出六家支持网盘（阿里云盘 / 115 网盘 / 百度网盘 / 迅雷云盘 / 移动云盘 / 天翼云盘），默认选中第一家已登录，未登录标注「未登录」；切换服务重置根目录并读取；同一套目录浏览/多级进入/多选下载（保留原名，`ExplicitName`）/多选删除（MessageBox 二次确认）。窗口宽 1170 物理像素（190 DIP 下拉框）。
- **解析器六家实现**（`resolvers/resolve.py`，私有；安装目录需同步）：Xunlei 沿用。Aliyun：`adrive/v3/file/list`（分页 marker）、`adrive/v2/file/get_download_url`、`v2/recyclebin/trash`，`aliyun_ensure_access` 自动 refresh。Tianyi：`open/file/listFiles.action`（folderId=-11 为根，`ao.count` 或 100 条分页）、`getFileDownloadUrl.action?dt=1`→`tianyi_finalize` 302→CDN（无需 cookie）、`batch/createBatchTask.action` form `type=DELETE&taskInfos=[{fileId,fileName,isFolder}]` + 轮询 `batch/checkBatchTask.action`（taskStatus 4 完成/2 冲突）；id 令牌 `fileId|isFolder|name`，修正 id=0 文件夹被跳过。115：`webapi.115.com/files?...&cid&limit=115&offset`（fc=0 文件夹 cid；fc=1 文件 fid/pc/s）；`files/download?pickcode=<pc>&dl=1` → `file_url_302`（dl.115cdn.net，CookieJar 捕获 `.115cdn.net` cookie）→ JSON `file_url` → Range 206，返回 CDN cookie 作为 FILE cookie；`rb/delete` form `fid[n]`；id 令牌 `fid|pickcode`。Baidu：`api/gettemplatevariable` 取 bdstoken（进程内缓存）、`api/list?dir&page&num=100`（id 令牌 `fsId|path`）、`api/filemetas{fsids|target}&dlink=1`、`api/filemanager?opera=delete&async=1` form `filelist=[paths]`；dlink 返回完整 cookie + `BAIDU_DL_UA`。139：`route/qryRoutePolicy` 取 personal `httpsUrl`（host 缓存）、`/file/list`（parentFileId=root，pageCursor 分页）、`/file/getDownloadUrl`（cdnUrl/url）、`/recyclebin/batchTrash`（fileIds），PC 风格头 + `mcloud-sign`（现有 `m139_sign`）。
- **删除实测**（每家用临时文件夹 `LensingTempTest115/TY/ALI/BD/139` 走 创建→列表→删除→确认消失，全部清理、未碰用户原文件）：115 `files/add` form pid/cname + `rb/delete`；天翼 `createFolder.action?folderName&parentFolderId=-11` POST query + batch DELETE；阿里云盘 `adrive/v2/file/createWithFolders` + `v2/recyclebin/trash`（202）；百度 `api/create?a=commit` form path/isdir=1/block_list=[]/size=0/rtype=1 + filemanager delete；139 `/file/create` + `/recyclebin/batchTrash`。迅雷删除沿用 `files:batchDelete`（需 OAuth）。
- **只读实测**：六家 `cloud_list` 根项数 0 / 1 / 1 / 61 / 2 / 8（阿里/115/百度/迅雷/139/天翼）；115 进入子目录 2 文件，`checklist.chk` 262 B 直链 Range 206；天翼 `欢迎使用天翼云盘.pdf` 11,496,566 B 直链 Range 206；安装版 UI 实测切换六家并显示 0/1/1/61/2/8 项，115 经 UI 下载 `checklist.chk` 完成 262 B 且文件名正确（测试文件与任务已清理）。
- **未接入文件管理**：夸克、UC、123 云盘、蓝奏云（当前无登录态，尚未反查接口）；六家覆盖了登录库现有全部服务。
- CLI 54/54；安装版静默安装 1.2.2 exit=0，`/api/ping` 1.2.2，安装目录解析器与私有源同步（`1897ce5e…`）。临时参考源码目录 `tmp/alist_ref` 已删除。

## 1.2.1 网盘文件管理与自动续期（已发布，2026-12-15）

- **网盘文件管理（仅迅雷云盘已接入）**：`CloudFilesWindow`（780×640，设置 → 连接 → 网盘文件…）。`Resolver.cs` 新增 `CloudListAsync`/`CloudDeleteAsync`/`CloudDirectAsync`，解析器协议 v1 新增 `op=cloud_list`/`cloud_delete`/`cloud_direct`（`CDIR`/`CFILE` 行；`FILE` 行沿用原格式）。窗口支持双击目录进入、上一级、刷新、多选文件「下载所选」、多选文件/文件夹「删除所选」（MessageBox 二次确认，列出项目名；`POST /files:batchDelete` 移入回收站）。下载任务新增 `TaskRequest/TaskItem.ExplicitName`，`RunEngineAsync` 在 `ViaExtractor || ExplicitName || ResolveUrl` 时用任务名作输出文件名，修复网盘文件下载被直链域名命名的问题。实测：根目录 61 项、子目录 3 项（2 文件夹 + 1 个 107,547 B jpg）；下载所选添加 1 个任务并完成，输出为原名 `.jpg`；删除确认弹窗点「否」后目录不变；测试文件与任务已清理。
- **迅雷 OAuth 自动续期**：`NetdiskLoginWindow` 捕获 `credentials_*` 时同时保存 `authorization` 与 `refresh_token`（JSON 进 DPAPI 登录库）；解析器新增 `xunlei_session_credential`（读 `xunlei_session.dat`，按原始 `refresh_token` 键做 SHA-256 索引，DPAPI 加密缓存新令牌）、`xunlei_refresh_access`（`POST xluser-ssl.xunlei.com/v1/auth/token`，`grant_type=refresh_token`，带 Chrome131 桌面头、`X-Client-Id`、`X-Device-Id`）。`access_token` 过期/将过期时先刷新并缓存，刷新失败或旧登录态无 `refresh_token` 时自动退回 Cookie-only；1.2.0 旧登录库需重新登录一次以写入 `refresh_token`。本机现有迅雷登录态（1133 B 字符，来自 12:19 捕获）尚无 `refresh_token`。
- **扩展同步**：`floating.js` 迅雷读取 `localStorage.credentials_*` 的 `access_token/refresh_token`，同步标记带 10 分钟时间桶，增加每 30 秒 + `visibilitychange` 检查；`background.js` `tg-login-sync` 合并 `cookieHeaderFor` + `authorization` + `refresh_token` 为 JSON；其他网盘仍同步 Cookie（阿里云同步 `localStorage.token`）。
- CLI 54/54；安装版静默安装 exit=0，`/api/ping` 1.2.1；安装目录解析器与私有源一致（159,630 B）。其他网盘的文件浏览/删除管理尚未接入，后续版本逐家补齐。

## 1.2.0 网盘解析与修复（已发布，2026-12-15）

- **蓝奏云解析（私有 `resolvers/resolve.py`，不随安装包发布）**：2026-12-15 接入并全链路验证。①分享页 `/<id>`（或文件夹 `/b...`）可能返回 `acw_sc__v2` JS 挑战（`var arg1=...`），解析器本地按固定置换 + XOR 算出 Cookie 重试；②单文件：分享页 iframe `/fn?...` → `ajaxfiles.php?file=<fid>`（`websignkey/signs/sign/kd/ves`）拿 `dom`/`url` → 下载节点再过一次 `acw_sc__v2`（`Range: bytes=0-0` 探测）并跟随 302 到最终 CDN；③带提取码单文件：`apifile2.woozooo.com/ajaxfile.php`（`action=downprocess&sign=isngis&kd&p`）；④文件夹：`filemoreajax.php?file=<fid>` 分页（50/页，`pwd` 提取码，`zt=1/2/3/4`），逐个文件按单文件流程；⑤实测：公开单文件 38,963,609 B、带密码 30 B 小文件、公开文件夹 6 个文件、带密码文件夹 38/50 个文件；安装版 Lensing 实跑 30 B 与 1.2 MB 文件夹补丁包下载完成；⑥解析器对蓝奏云固定直连（绕过系统代理，避免 Clash SSL 超时）；⑦应用 `AddWindow` 不再把蓝奏云列入强制登录列表（1.1.38 安装版尚未包含，下次发版生效）。登录态/Cookie 不进仓库。
- **天翼云盘解析（私有 `resolvers/resolve.py`，不随安装包发布）**：2026-12-15 接入并全链路验证。①匿名列表：`open/share/getShareInfoByCodeV2.action`（`fileId/fileName/isFolder/needAccessCode/shareMode/shareId`），需提取码时 `checkAccessCode.action?shareCode&accessCode&uuid` 取 `shareId`，`listShareDir.action` 递归目录（100 条/页，`accessCode` 携带提取码；公开分享 `shareId` 在分享信息里）；实测公开单文件、公开文件夹 3 个文件、带提取码分享 44 个文件、错误提取码提示；②直链：登录 Cookie（`COOKIE_LOGIN_USER` + `JSESSIONID`）调 `open/file/getFileDownloadUrl.action?fileId&dt=1&shareId` 取 `fileDownloadUrl`（`download.cloud.189.cn`）→ 302 → 对象存储 CDN；`getNewVlcVideoPlayUrl.action` 仅部分类型可用，作为备选；③**天翼云盘会话绑定 IP**：系统代理（Clash 127.0.0.1:7897）会改变出口 IP，触发 `check ip error - curIp=..., cookiesIp=...`；解析器对天翼接口优先 `ProxyHandler({})` 直连，IP 校验失败再退回系统代理；`tianyi_finalize` 同样先直连后代理；④实测：安装版 `/api/resolve` 44 个文件，安装版解析器 `op=direct` 拿直链，`/api/download` 下载 `背包九讲2.0.pdf` 241,211 B 完成且 `%PDF` 头正确；另 3 个直链 Range 206；⑤用户登录态（352 字符 Cookie）已通过 `/api/netdisk-login` 写入安装版 1.1.38 DPAPI 登录库（`tianyi` 352）；⑥应用内登录 URL 改为 `https://cloud.189.cn/web/login.html`（WebView2 默认 Cookie 捕获即含 `COOKIE_LOGIN_USER`/`JSESSIONID`，无需改捕获逻辑；下次发版生效）；临时 Edge/明文凭据已删除。
- **移动云盘解析（私有 `resolvers/resolve.py`，不随安装包发布）**：2026-12-15 接入并全链路验证。①匿名列表：AES-128-CBC（key `PVGDwmcvfs1uV3d1`、`hcy-cool-flag`/`x-deviceinfo`/`x-huawei-channelsrc`/`x-mm-source` 头）加密 `share-kd-njs.yun.139.com/.../getOutLinkInfoV6`，`caLst`（文件夹）+ `coLst`（文件/`coType==2` 文件夹）递归、分页 200/页、提取码 9188 提示；实测 `2v3EzdcAAyc5b` 14 个文件、`2zwShxe2GsCg3` 2 个文件、需提取码分享返回 9188。②直链：`dlFromOutLinkV3` 需 Cookie 中 `authorization`（`Basic base64(pc:account:token)`）或 `Os_SSo_Sid+RMKEY`，带 `mcloud-sign`（编码排序→base64→md5 链）；账号从 `Basic` 或 `ORCHES-I-ACCOUNT-ENCRYPT`/`Login_UserNumber` 提取；实测安装版登录库凭据 70 B txt 与 191 B txt Range 206、长度一致。③应用内登录：`NetdiskLoginWindow` 对 139 改用移动版 `https://yun.139.com/m/#/login` + 移动 UA，合并提取 `mail.10086.cn` 与 `yun.139.com` Cookie（要求 authorization 或 Os_SSo_Sid+RMKEY）；build 通过。④已把用户 139 登录态经 `/api/netdisk-login` 写入安装版 1.1.38 DPAPI 登录库（139 1831 字符），安装版解析器已同步并实测「解析→直链 Range」通过；临时 Edge/明文凭据已删除。登录态/Cookie 仅本机 DPAPI，绝不进仓库。
- **迅雷云盘解析（私有 `resolvers/resolve.py`，不随安装包发布）**：2026-12-14/15 接入并全链路验证。①匿名列表：`api-pan.xunlei.com/drive/v1/share`（根）与 `/share/detail`（子目录）递归，本地 MD5 盐链 captcha 令牌（`Xqp0kJBXWhwaTpB6` / 1.92.89），支持提取码 `PASS_CODE_EMPTY`/`PASS_CODE_ERROR`、分页游标、文件夹递归；实测单文件 1 个、文件夹 13 个文件。②非压缩包直链：`/share/file_info` 匿名可换（jpg 实测 Range 206、全长 107547 B）。③压缩包：登录后 `/share/restore` → `trace_file_ids` → `/files/{id}?usage=CONSUME`；zip/rar/7z 无直链时 `PATCH /files/{id}` 追加 `.%03d` 改名再取；实测 699,567,337 B 单文件和 421,573 B 子目录 zip 均 Range 206；`/files:batchDelete` 清理转存副本（进回收站），测试副本已清理。④应用内登录：`NetdiskLoginWindow` 对迅雷同时保存 Cookie 与 `localStorage.credentials_*` 的 `Authorization`（JSON 进登录库，DPAPI）；已构建通过；安装版 1.1.38 已通过本机 API 注入登录态并实测「解析→转存→改名→直链 Range→清理」全通。⑤已同步安装版 `resolvers/resolve.py`。登录态/令牌仅存本机 DPAPI，绝不进仓库。
- **百度网盘解析（私有 `resolvers/resolve.py`，不随安装包发布）**：2026-12-15 完成登录后直链验证（十家全部实测）。①列表（匿名已验）：2026-12 分享页 `locals-data` / `yunData` 取 `shareid/share_uk/uk/loginstate/file_list`；`/share/list` 根 `root=1`、子目录 `dir=<path>`，无需 sign（旧页面兼容 sign/timestamp）；提取码 `share/verify`、失效检测、文件夹递归；注意登录后 `uk` 是登录者、`share_uk` 才是分享者，`/share/list` 与直链表单都优先 `share_uk`。②登录后带提取码分享页首次仍返回“请输入提取码”（即使 `loginstate=1` 且无 `file_list`），必须每次都先 `share/verify` 换 `BDCLND` 再取页。③直链：2026 版 `locals-data` 不再带 `sign/timestamp`；点下载时页面先请求 `share/tplconfig?surl=<完整分享码>&fields=sign,timestamp,jsToken&view_mode=1&...&bdstoken=...`（`surl` 用完整分享码，含开头的 1；去掉 1 会 errno 140），`sign/timestamp` 取自返回 `data`；`jsToken` 从页面内联 `eval(decodeURIComponent(...fn("...")))` 脚本提取（128 hex）；`sekey` 由 `BDCLND` URL 解码。`POST /api/sharedownload?sign&timestamp&bdstoken&jsToken...` 表单 `encrypt=0&product=share&uk=<share_uk>&primaryid=<shareid>&fid_list=[fs_id]&path_list=[path]&type=dlink&extra={"sekey":...}`，返回 `d.pcs.baidu.com` 直链。④实测：登录 Cookie（BDUSS 192 字符 + STOKEN/PANPSC 等 1901 字符）已通过 `/api/netdisk-login` 写入安装版 DPAPI 登录库 `baidu`；公开分享 `1yeT0OVTrmQMME8C7Zwg9aQ` / 提取码 z8uj 解析 31 个文件，安装版 1.1.38 解析器 `op=direct` 换直链、`/api/download` 下载 `Go编程基础/Go编程基础-课堂讲义.pptx` 507,364 B 完成（PK 头正确，Range 206）。⑤大文件限制：`1182YwpjhaqwoLjEvUeM_9g`/jxdb 的 1.7 GB iso 网页提示“下载内容超限，请使用百度网盘客户端下载”，`sharedownload` 返回 `errno=0` 但 `list` 是加密字符串；解析器明确提示是百度网页端大文件/额度限制，非解析故障。⑥临时 Edge/明文 Cookie 已删除；登录态只在本机 DPAPI。

## 已完成（简）

- 1.1.38（2026-12-14，十二语言 + 下拉框）：设置语言从 3 项扩到 12 项（跟随系统 + 简体中文/繁體中文/English/日本語/한국어/Français/Deutsch/Español/Italiano/Polski/Português/Русский）。①`Loc` 改为多语言表：`LocTables.*.cs` 由 `scripts/gen_loc.py` 从 `scripts/loc_src/*.txt` 生成，11 套手写翻译各 222 条，占位符逐条校验；旧英文表保留在 `Loc.cs`，未命中回退英文。②三枚胶囊改为自绘 ComboBox（圆角/悬停/选中勾/弹出阴影，宽 300），下拉 13 行显示本名；自动项显示系统实际语言；`--restart` 交接不变。③跟随系统按文化匹配，Hant/zh-TW/HK/MO → 繁體中文，未知回退 English。④代理/解析器/提取器占位文字入表；网盘登录标题改 `登录 {0}`。实测 7 种语言主窗口/设置/新建下载，发布版与安装版中英日切换后重启生效，安装覆盖保留设置与登录库；CLI 54/54；CI 49264391729 绿。
- 1.1.37（2026-12-14，开机自启 + 界面语言）：设置新增「启动与语言」卡片。①开机自启：`AutoStart.cs` 写 `HKCU\...\Run\Lensing` = `"<exe>" --tray`，启动时 `AutoStart.Sync(Config.AutoStart)` 修复路径/关闭删除；`--tray` 启动用 `EnsureHandle()+Hide()` 只驻留托盘，第二实例 `ShowFromTray` 恢复 `ShowInTaskbar`。②语言：`Loc.cs` 中文原文→英文词典（约 220 条）+ `UiLocalizer` 在 Window.Loaded 递归翻译静态控件；语言胶囊「跟随系统/简体中文/English」，保存 `lang`，切换后提示并 `App.Restart()`；新进程用 `--restart` 等旧单实例锁释放；英文覆盖主窗口/新建下载/设置/解析/网盘登录/托盘/任务状态/常见错误。③卸载器 `RegDeleteValue` 清理 Run 值。实测中英切换+自动重启、`--tray` 隐藏/第二实例唤起、安装版 Run 值写入/删除、英文截图；CLI 54/54。
- 1.1.36（2026-12-14，Inno Setup 安装向导）：NSIS → Inno Setup 7；`installer/Lensing.iss` + `installer/art/wizard.bmp`（328×628 淡金光束插画）+ `make_art.py`；欢迎/完成页带品牌图，目录可改（默认 `%LOCALAPPDATA%\Programs\Lensing`，lowest 权限），任务页桌面快捷方式默认不勾/开始菜单默认勾选，完成页可直接运行。覆盖旧 NSIS 安装时删除旧卸载键、开始菜单文件夹、旧 `uninstall.exe`，桌面快捷方式跟随勾选；数据与 `resolvers` 保留；卸载询问是否删数据、始终清 native host。静默参数改 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`；CI 下载 Inno 7.1.1 并静默安装后编译。实测逐页截图、旧版覆盖、数据保留、CLI 54/54；安装包 51.2 MB。
- 1.1.35（2026-12-14，浏览图标 + 焦点框）：设置/新建下载「浏览…」改为 `E838` 文件夹图标按钮（`IconButtonStyle` 34×34，ToolTip「浏览文件夹…」），与主界面「打开所在文件夹」同款；设置/新建下载/解析结果 `ScrollViewer` 与任务/解析 `ListBox` 加 `FocusVisualStyle="{x:Null}"`，点击空白/切换窗口/关闭目录选择框不再突然出现黑色焦点框。实测两窗口 PrintWindow 目检图标与布局正常、无黑框；CLI 54/54。
- 1.1.34（2026-12-14，滚动条自动淡出）：滚动条空闲 1.1s 后 `DoubleAnimation` 淡到 30%（`ScrollBarFeel.FadeTo`），悬停/滚动 120ms 恢复全亮，离开再淡出；鼠标进入整条 10px 热区即把滑块 4→6px（Thumb 模板内 `DataTrigger` 绑定祖先 `ScrollBar.IsMouseOver`）；缓动时间常数 60→75ms（一格约 260ms）。实测 30 任务滚轮 6 格：滚动中滑块清晰，停手 1.9s 后 PrintWindow 截图里淡到接近背景。CLI 54/54。
- 1.1.33（2026-12-14，硬件渲染 + 逐帧滚动 + 细滚动条）：用户对照 Windows 设置反馈“一卡一卡”。根因：1.1.3 起强制 `RenderMode.SoftwareOnly`（当时为压缩单文件白屏兜底），且滚动用 15ms `DispatcherTimer`。①默认恢复硬件渲染（本机 Tier 2），`LENSING_SOFTWARE_RENDER=1` 保留软件兜底；实测首启、最小化/恢复、关闭到托盘→第二实例唤出都正常，无白屏。②`ScrollSmoother` 改 `CompositionTarget.Rendering` 逐帧缓动，同一 `RenderingTime` 去重；1px 收敛 + 最后输入 1.2s 强制落位（像素虚拟化量化会让 0.4px 阈值永远达不到）；实测 30 任务滚轮 8 格：127 帧、avg 6.7ms、max 22.4ms、slow20=2；未去重时同操作 120,314 次回调。③`ScrollBarFeel` 弹簧改真实帧 dt。④滚动条 8→4px（悬停/拖动 6px）、命中 12→10px、默认更浅，轨道仅悬停出现。CLI 54/54。
- 1.1.32（2026-12-14，十家内嵌登录）：`AddWindow.LoginServices` 改为由 `PanServices.All` 生成，百度/123/迅雷/139/蓝奏/天翼缺少登录态时同样在解析前弹出对应登录页；`NetdiskLoginWindow` 对百度校验 `BDUSS`（未登录不保存游客 Cookie）。实测：百度 `pan.baidu.com`、天翼 `cloud.189.cn`、蓝奏 `www.lanzou.com` 登录页均正常加载；百度点「完成登录」保持窗口并提示“还没有读到登录态”，关闭后新建下载显示“百度网盘 下载需要先登录”。CLI 54/54；安装版升级后登录库（阿里云 + 115）仍在。
- 1.1.31（2026-12-14，应用内登录 + 115 解析）：①新增 `NetdiskLoginWindow`（WebView2 1.0.2592.51，持久化配置目录 `%LOCALAPPDATA%\Lensing\WebView2`）：夸克/UC/阿里云盘/115 缺登录态时，新建下载在解析前直接弹窗；点「完成登录」读取该站点 Cookie（阿里云读取 `localStorage.token`）写入 DPAPI 登录库，取消有明确提示。②115 解析：`share/snap` 递归列目录（含 `cid` 文件夹、`fid/s` 文件）、`share/downurl` 换直链；网页接口实测 25+ 文件，含 `?password=` 提取码。③换直链失败提示带文件名；NOTE 按网盘区分。实测：开发版与安装版 `/api/ping` 均 1.1.31；开发版空登录库时弹窗加载 115 首页、未登录点「完成登录」保持窗口并提示；种子登录库后解析→勾选 `LLaMA/tokenizer.model`（488.0 KB）→ 直链下载 `done=499723`，SHA-256 `9e556afd4421…` 与独立解析器一致；安装版同样跑通。CLI 54/54。
- 1.1.30（2026-12-14，软弹簧）：用户反馈 1.1.29 太卡/太硬。去掉瞬间 0.84 snap；Bump 后保持 180ms 目标 0.88（约 10%），弹簧 k=400/c=30（ζ≈0.75，响应约 0.4s），连续滚轮只延长保持、不重置硬跳。实测 UIA 到底：基准 389 → 70ms 364 → 140ms 359 → 260ms 381 → 480ms 389，无跳变。
- 1.1.29（2026-12-14，回弹增强）：按用户反馈把边界压缩从 10% 提到 16%（撞边直接压到 0.84，再交给 k=800/c=18 低阻尼弹簧回弹），ScaleX 反向 0.45。实测 UIA 滚到底：基准 389px → 25ms 340 → 140ms 403（过冲约 3.6%）→ 260ms 383 → 稳定 389。
- 1.1.28（2026-12-14，任务鼠标手势）：TaskList.PreviewMouseDown 处理中键/右键：中键移除任务（`Remove(task,false)`，保留文件），右键选中行并在鼠标位置打开原任务菜单（`ShowTaskMenu(task,null)` 用 PlacementMode.MousePoint）。实测开发版：右键第一行菜单正常展开；中键点另一行，API 任务数 9→8。
- 1.1.27（2026-12-14，非客户区焦点）：1.1.26 只处理 PreviewMouseDown，点上边框/标题栏不触发；HwndSource 钩子补 WM_NCLBUTTONDOWN / WM_NCLBUTTONDBLCLK / WM_NCRBUTTONDOWN，清除搜索焦点。实测聚焦后点上边框、点标题行，HasKeyboardFocus 都 true→false。
- 1.1.26（2026-12-14，搜索框聚焦）：用户截图点击别处后搜索框仍亮蓝边。WPF 点击背景/任务行等非可聚焦区域不会移走键盘焦点；窗口 `PreviewMouseDown` 在焦点位于搜索框且点击不在 `SearchCard` 内时 `Keyboard.ClearFocus()`，占位文字恢复。实测 UIA：聚焦 true→点击列表后 false，边框回灰。
- 1.1.25（2026-12-14，滚轮越界即压缩）：用户仍反馈只有点过滚动条才压缩。根因是 ScrollSmoother 时间缓出的最后吸附 <0.5px，而 ScrollBarFeel 只在 VerticalChange>0.5 且 offset≥max-0.5 时触发；滚轮事件发生时 offset 还没到 max，之后又没有事件。修复：ScrollSmoother 新增 `EdgeHit` 事件，在滚轮/翻页目标越过 max/0 时直接通知 ScrollBarFeel；ScrollChanged 改为 >0.01px、容差 2px。压缩 12%→10%、弹簧更近临界。实测不点滚动条、滚轮 12 格到底停手：90ms 时滑块底端固定向上缩约 25px 后回弹；到顶同理。
- 1.1.24（2026-12-14，滚轮边界修复）：用户反馈不点滚动条时滚轮到底不压缩。根因：ScrollBarFeel 用 AddHandler(handledEventsToo) 注册在 ScrollSmoother 之后，实际收不到已标记 Handled 的滚轮；改为普通 PreviewMouseWheel 且在 ScrollSmoother 之前构造。压缩 20%→12%、弹簧 k 420/c 36（近临界），滚轮步长 68→56（对话框 48），ScrollSmoother 改为 Stopwatch 时间基准指数缓出（τ≈60ms）。实测鼠标停在列表中央滚到底：滑块底端固定向上缩约 17px 后回弹，未点滚动条。
- 1.1.23（2026-12-14，边界压缩）：按用户反馈去掉“滚动时拉长”，正常滚动滑块保持原长；ScrollBarFeel 改为边界 squash：滚轮/拖动撞到顶或底时，以该边为锚点把滑块压缩约 20% 并变宽，阻尼弹簧回弹。实测 UIA 滚到底：滑块底端固定向上缩约 27px，随后恢复；主界面/设置/新建下载/选择器一致。
- 1.1.22（2026-12-14，对话框滚动）：设置与新建下载的 `ScrollViewer` 接入 `ScrollBarFeel`，滚轮步长 56px；滑块拉伸/回弹与主界面一致。实测设置窗口 UIA 滚动 0→45%，内容与滑块正常移动。
- 1.1.21（2026-12-14，滚动体验）：任务列表从整行跳改为 `VirtualizingPanel.ScrollUnit=Pixel` + Recycling 虚拟化，滚轮接入 `ScrollSmoother`（68px/格，约 200ms 缓出），拖滑块/点轨道为像素级；新增 `ScrollBarFeel`：内容移动时滑块沿轨道拉伸、略变窄（最多约 1.42 倍），停下用阻尼弹簧回弹并轻微挤压，只动 RenderTransform 不影响布局/点击；文件选择器同步。实测 50 任务：滚轮 10 格平滑移动约 6 行，滑块高度 70→84px 后回弹；拖动滑块从任务 19 区域到 27 区域，滑块拉伸后回落。
- 1.1.20（2026-12-14，UI 细节）：①图标按钮（更多操作/打开所在文件夹/设置）的 ToolTip 继承了 `Segoe Fluent Icons`，中文提示全变 □；新增全局 ToolTip 样式（界面字体、12px、白底浅边框圆角卡片）。②搜索框用主题 TextBox 模板，聚焦时出现粗蓝色下划线并与圆角外框错位；改为无边框文本宿主 + 外层圆角卡片，悬停/聚焦仅改变 1px 边框色（浅灰/浅蓝），光标与选区用主题色。实测：聚焦搜索框为干净浅蓝圆角边框，无粗下划线；任务列表搜索过滤正常。
- 1.1.19（2026-12-13，登录同步 + 阿里云盘）：①扩展浮动条在 alipan.com / 夸克 / UC / 123 等站点自动把阿里云 `localStorage.token` 或当前站点 Cookie 交给 `/api/netdisk-login`，DPAPI 存入登录库；②阿里云盘分享改为勾选后逐个转存到用户云盘、换 CDN 直链下载，完成后自动删除转存副本，403 复用同一副本刷新直链；access_token 过期会自动用 refresh_token 续期（无需重新登录）；协议新增 `pending`/`cleanup` 字段与 `op=direct|cleanup`；③解析器不再继承全局代理（仅提取器/yt-dlp 使用代理）；④扩展浮条过期提示改为重新加载扩展并刷新本页。实测：Wonder3D 官方分享 `T4rLUNAVq6V` 的 `model_index.json` 524 B 经 GUI 转存→下载→哈希 `be5d4974…` 一致→云盘根目录清理为 0 项；开发构建与安装版各跑一遍，安装版 `/api/ping` 报 1.1.19、登录库同步后 `/api/resolve` 返回 6 个 pending 文件。
- 1.1.18（2026-12-13，扩展外部提取）：①`/api/extract` 新增 `add=1`，解析后直接批量建任务并返回 ids，任务带 `ViaExtractor`（403 重提取）；②扩展浮动条在 YouTube/youtu.be/X/Twitter/Instagram/TikTok/Vimeo/Facebook/Twitch 页面无普通媒体时自动调用外部提取器建任务；新增 `tg-extract` 消息、自动带 Cookie、失败拉起桌面程序。实测 API add=1 在 YouTube「Me at the zoo」建任务并完成 744,412 B（自动改名）。
- 1.1.17（2026-12-13，通用外部提取器）：①新建下载新增「外部提取器」勾选，YouTube/youtu.be/X/Twitter/Instagram/TikTok/Vimeo/Facebook/Twitch 自动勾选；设置→连接新增提取器命令（留空自动查找 `extractors\ytdlp.py|extract.exe`）。②内置 `extractors\ytdlp.py`：`yt-dlp -J` 选最佳组合或视频+音频，FILE 第 8 字段带音频直链；引擎下载双轨后 ffmpeg 合并。③`/api/extract`（只认本机配置）；403 自动重提取；配置代理传给提取器/yt-dlp。④修复解析任务不用文件列表名落盘（YouTube 曾存成 videoplayback.mp4）。实测：YouTube「Me at the zoo」19s 下载 744,412 B，ffprobe 显示 h264+aac，文件名正确；GUI 自动勾选/选择器/合并通过。
- 1.1.16（2026-12-13，任务菜单字体修复）：任务行「…」按钮使用 `Segoe Fluent Icons`，代码弹出的 `ContextMenu` 继承了图标字体，所有中文菜单项变成 □；现在菜单显式指定界面字体（Segoe UI Variable Text / Microsoft YaHei UI），实测「打开下载目录 / 复制下载地址 / 复制 SHA-256 / 移除任务」正常显示。
- 1.1.15（2026-12-13，网盘登录一次）：①`PanServices` 注册表识别十家分享域名（quark/uc/baidu/aliyun/115/123/xunlei/139/lanzou/tianyi，含 `drive.quark.cn`、`fast.uc.cn`、蓝奏备用域名），新建下载自动勾选；未接入解析的网盘明确提示。②设置 → 连接 →「管理网盘登录…」：每家 Cookie 存一次，`netdiskCookies` 用 DPAPI 加密进 ini；新建下载、403 重解析与 `/api/resolve` 都按域名自动取用（高级选项手填优先）。③私有 `resolve.py` 同步识别全部域名，实际解析仍为夸克/UC。④实测：账号库填写→保存→ini 只有 `dpapi:` 密文；不填任务 Cookie 时解析器收到登录库 Cookie（真实夸克链接从「请填 Cookie」变为「Cookie 无效」，证明取用成功）；API 同样生效；账号窗口截图目检。
- 1.1.14（2026-12-13，网盘解析接入 GUI）：①`Resolver.cs` 在 C# 侧重实现协议 v1（JSON 输入文件、stdout 解析、120 s 超时/4 MiB/500 文件上限、自动发现 `resolvers\resolve.exe|.py`）；②新建下载新增「网盘分享链接」勾选与提取码：常见网盘域名自动勾选、`?pwd=` 自动填；开始下载时异步解析，弹出 `ResolveWindow` 文件勾选（全选/已选大小/平滑滚动），按所选文件批量建任务，每文件应用解析器给的直链/Referer/Cookie/UA；③任务新增 `ResolveUrl`/`ResolveCookie`/`Password`/`UserAgent`，Cookie 与提取码 DPAPI 持久化，403 时自动重解析并按文件名匹配新直链重试一次；④`/api/resolve`（只使用 ini/自动发现命令，请求方不能传命令）；⑤设置 → 连接新增解析器命令；⑥探测请求改用任务 UA；⑦E2E：fake resolver 两文件（含 per-file Cookie/UA）下载哈希与大小一致、API resolve ok/error/unhandled、403→重解析→完成（解析器调用 2 次）、自动勾选与提取码回填实测。
- 1.1.13（2026-12-13，搜索框光标修复）：搜索框聚焦时 `SearchHint` 与光标重叠；改为聚焦隐藏提示、失焦且为空时恢复（`SearchBox_FocusChanged` + `UpdateSearchHint`）。
- 1.1.12（2026-12-13，滚动条统一）：①细滚动条样式移到 App.xaml 并作为全局隐式 ScrollBar 样式，设置/新建下载/主列表一致；②新增 `ScrollSmoother` 共享类（滚轮约 200 ms 缓出、点轨道平滑翻屏、拖滑块不变），设置与新建下载都接入；③新建下载收起时的滚动回卷改用共享器；④两个对话框实测滚动都有中间帧。
- 1.1.11（2026-12-13，折叠缓存）：①收起时长 240→160 ms；②展开/收起期间给 `AdvPanel` 加 `BitmapCache`，折叠按缓存位图裁切，减少逐帧重绘，结束清除保持原生文字；③滚动状态下收起仍平滑回卷；④实测 120→0 约 200 ms，折叠有明显中间帧。
- 1.1.10（2026-12-13，滚动状态下收起修复）：收起高级选项时若表单已滚动，布局高度减少会让 ScrollViewer 把位置从 120 px 瞬间夹到 0；现在收起动画同步把滚动位置按 0.32 系数平滑滑回新最大值（实测 120→0 约 200 ms，结尾仅 1 px 修正）。
- 1.1.9（2026-12-13，平滑滚动）：①滚轮改成约 200 ms 缓出滑动（DispatcherTimer 每 15 ms 逼近目标，0.32 系数），高分辨率滚轮/触控板同样平滑；②点击滚动条空白轨道向上/向下平滑翻一屏；③拖动滑块与输入框自身滚动保持原行为；④本地展开后滚轮/翻页/拖动实测通过。
- 1.1.8（2026-12-13，弹性展开 + 滚动条）：①「高级选项」展开改为 520 ms 关键帧弹性动画（内容 -26 px→+9 px→-3 px→0）＋380 ms 裁切展开，收起 240 ms 裁切；②滚动条重做：12 px 热区、8 px 圆角滑块（最小 30 px）、悬停显示浅色轨道并加深滑块、拖动更深；③槽位固定，展开不横向跳动；④字段与下载逻辑不变，本地 1 MiB 下载 SHA-256 一致。
- 1.1.7（2026-12-12，新建下载卡顿修复）：①「高级选项」的 WPF `Expander` 在软件渲染下每次展开/收起 100–500 ms，来回点明显卡顿；改为轻量自绘 ToggleButton + 面板显隐（`AddWindow.xaml` 的 `AdvancedHeaderStyle` / `SlimScrollBar`），对话框打开后 `WarmAdvanced` 后台预热一次，实测预热后连续展开/收起 15–47 ms（冷启动首次约 0.2 s）；②右侧固定 10 px 滚动条槽位、未溢出时自动隐藏，展开不再横向跳动；③高级选项字段与下载逻辑不变，实测本地 1 MiB 下载 SHA-256 一致。
- 1.1.6（2026-12-12，圆点修正）：1.1.5 空闲圆点被宽度 18 裁半；空闲宽度改 24，完整圆点居中；悬停弹性展开不变。
- 1.1.5（2026-12-12，API 状态弹性展开）：空闲只显示小绿点，悬停立即弹性展开 `API :端口`（ElasticEase 回弹），移出缩回；关闭隐藏；失败红字直接展开。保留 1.1.4 托盘修复。
- 1.1.4（2026-12-12，托盘恢复白屏修复）：第二个实例用 Win32 ShowWindow 显示已隐藏的 WPF 窗口，WPF 不知道已显示 → 整窗纯白；改为 `Lensing.ShowWindow` 窗口消息，由运行中的实例自己 Show/Activate，实测隐藏→第二实例→界面正常。保留未压缩单文件＋软件渲染。
- 1.1.3（2026-12-12，白屏修复）：压缩单文件首次冷启动/遮挡时可能整窗纯白；发布改为未压缩自包含单文件（安装包 LZMA 后约 49.8 MB），并启用 WPF 软件渲染；本机实测首启、遮挡/恢复内容不丢；托盘恢复不再 Topmost 闪烁。
- 1.1.2（2026-12-12，标题栏 API 状态）：①API 正常时只显示小绿点，悬停显示 `127.0.0.1:端口` 与「仅本机可用（浏览器扩展 / 脚本）」；②API 关闭时整块隐藏；③仅启动失败显示红点 +「API 启动失败」，悬停显示错误；④本机安装 1.1.2。
- 1.1.1（2026-12-12，桌面端补丁）：①卸载器始终删除 native host manifest 与 Edge/Chrome 注册键；静默安装/卸载遇到运行实例直接退出（不再弹窗卡住）；②native host 优先注册已安装目录，便携/开发副本不再抢占浏览器自动拉起；③HLS 支持 `EXT-X-BYTERANGE` 与 `EXT-X-MAP` 的 `BYTERANGE`，并校验 Range 响应长度；④限速标注改为「每任务限速」；⑤桌面 QA：Range/无 Range/chunked/0 字节/CD 改名/404/自动改名/force/probe、限速暂停重启续传、HLS AES+byte-range、双源镜像、HTTP 代理；安装→静默升级→卸载（注册键清理）→重装实测。
- 1.1.0（2026-12-12，桌面端重写）：①全新 C#/.NET 8 + WPF（WPF-UI Fluent）桌面应用，托管分段引擎（Range 并发、`.lensing` 状态续传、ETag/If-Range、重试/镜像、限速、SHA-256、CD/RFC5987 文件名、自动改名/覆盖）；②HLS（master/media、AES-128、fMP4、并发切片）与音视频配对 + ffmpeg 合并；③应用内置本地 API（ping/probe/download/tasks/pause/resume/cancel，token、Host/Origin 校验、CORS），扩展无需 `serve`；④队列/暂停/继续/取消/重试、托盘、关闭到托盘、单实例、剪贴板、通知、搜索筛选、设置窗口；⑤自包含单文件发布，旧 `Lensing.tasks` 自动导入，配置/任务/令牌 DPAPI 延续；⑥修复只读进度绑定崩溃、二实例覆盖 ini、默认下载目录、ffmpeg 临时扩展名；⑦CLI 保留并补 54/54 与 resolver。
- 1.0.1 + 网盘 resolver 骨架（2026-12-11/12）：①全量更名 Lensing（仓库/Release/安装包/exe/命令/配置迁移/native host/文档/截图/报告 PPT）；②扩展 manifest 加 `key` 固定 dev ID（ncca…），native host 白名单同步，商店包构建剥离 key；③CLI 网盘解析插件：`lensing resolve <url>`、`--resolve`/`--resolve-only`/`--resolver`/`--password`，外部解析器协议 v1（JSON 输入；OK/UNHANDLED/ERROR + FILE 行），解析出的多文件直链交给切片引擎；`docs/netdisk.md` + `resolvers/example.py`；测试 53→54。主版本仍 1.0.1（resolver 在 Unreleased）
- 1.0.0（稳定版收口）：①NSIS 每用户安装包（`%LOCALAPPDATA%\Programs\Lensing`，开始菜单/桌面快捷方式、标准卸载项、静默 `/S`；升级保留 ini/tasks，卸载默认保留数据）；②`Lensing.ini` 的 apiToken 与含账号代理、`Lensing.tasks` 的 FTP 密码改为 DPAPI 密文（`dpapi:`），旧明文自动迁移；任务 URL 只写 `ftp://user@host`，完整地址进 `urlsecret`；③任务列表/配置/`.tgstate` 头改为临时文件 + `FlushFileBuffers` + `MoveFileEx` 原子替换；④跨进程文件名预留（`%TEMP%\Lensing-locks`，`FILE_FLAG_DELETE_ON_CLOSE`，孤儿 1 小时清理），CLI 新增 `--auto-rename`；⑤exe 写入 VERSIONINFO 1.0.0；⑥测试 53/53，GUI E2E 验证加密迁移/重启鉴权/FTP 密码脱敏，安装/升级/卸载实测；⑦安装包未签名，1.0.0 只算“未签名稳定版”，签名/Store/Core 服务化留给 1.x
- 0.21.0（FTP/FTPS + SOCKS5）：①FTP/FTPS 走系统 `curl.exe`（Schannel）：`ParseFtpUrl` 支持 URL 内嵌凭据与 `--user`；`-I` 取 Content-Length、PASV/EPSV、`REST` 续传、错误码 33 时删半截重下一次、`--limit-rate`、轮询文件大小报进度、取消 TerminateProcess；②SOCKS5：`src/socks_bridge` 在 127.0.0.1 随机端口起 HTTP→SOCKS5 桥，支持无认证/RFC1929、IPv4/IPv6/域名（ATYP=3，交给代理解析）、普通 HTTP absolute-URI 改写为 origin-form 并强制 close、HTTPS CONNECT 纯字节隧道；`HttpClient::Init` 识别 `socks5://`/`socks5h://` 后把 WinHTTP 指向桥；③`DownloadOptions.proxy` 传给 curl（FTP 也走代理）；GUI/API/CLI 全部接入；④GUI 地址校验接受 ftp(s)，设置代理提示更新（i18n 12 语言）；⑤API 新增 `/api/tasks/<id>/resume`；⑥FTP 暂停/取消不再被“无 `.tgstate` 强制重下”删掉半截，GUI `StartTask` 与 API `ResumeTask` 对 FTP 跳过 force；⑦新增 4 例测试（FTP 下载/续传/错误+经 SOCKS5 的 FTP、API FTP 取消→REST 续传、SOCKS5 认证/匿名/错密码、CONNECT 隧道），48→52；GUI 实测 FTP 任务完成并持久化 `state=done`；FTP 经 SOCKS5 实测 3 条连接；本机回环目标会被 WinHTTP 绕过代理，SOCKS 测试改用非回环地址
- 0.20.0（多源镜像）：`DownloadOptions.mirrors`；主地址探测后逐个 Prob(mirror) 校验（同大小 + Range），否则跳过；分段获取时 `acquireSource` 选在途最少、picks 最少的源（全部冷却则取最早恢复），`releaseSource` 记录 ranges/bytes/fails，失败冷却 3s；`If-Range` 只对主地址发送；结束打印 `Source stats`。CLI `--mirror`、API `mirror=`（≤8、去重、校验）、GUI 新建下载「镜像」输入框（逗号/空格分隔、≤8），随任务 `mirrors=` 持久化（`|` 分隔）。新增测试（双源分片/哈希/坏源跳过）47→48；GUI 实测两服务器 served 32/35、4MB 哈希一致；API 实测 mirror= 下载哈希一致
- 0.19.1（并发/API 边界排错）：①`CancelTask` 对 queued 任务立即置 cancelled（此前排队任务没有 worker 消费 cancelRequested，会占着队列槽位，GUI 还可能在轮到时启动再取消）；②`url`/`audio` 含 NUL 直接 400（WinHTTP 会截断成另一个地址）。压测：max=1 三任务排队/取消/补位、GUI+API 混合队列、20 并发 ping、120 头(400)/70KB 头(431)/小写方法(405)/空体、30 任务批量+清空；测试 47/47
- 0.19.0（API 安全）：①`Host` 必须回环名（127.0.0.1/localhost/[::1]），重复 Host/伪造域名 403（防 DNS rebinding）；②带 Origin 的请求只接受 `chrome-extension://`/`moz-extension://`，网页 Origin/Referer 403；无 Origin 的本地工具不受影响；③CORS 只回显允许的扩展 Origin（去掉 `*`），OPTIONS 支持私网预检与 Allow-Headers 回显，401 也带 CORS；④请求行 ≤16KiB(414)、头 ≤64KiB(431)、拒绝请求体(413)、仅 GET/OPTIONS(405)；⑤`url`≤8KiB、`output`≤255 且只取文件名固定在下载目录、`header`≤32 条并过滤控制字符/CRLF、`cookie` 控制字符过滤、`post`≤16 条；⑥新增安全测试 1 例（Host/Origin/Referer/重复 Host/预检/方法/请求体/超长 URL/穿越/头注入），46→47；⑦顺带修快速双击「新建下载」会叠出第二个对话框（模态期间主窗忽略命令）。扩展与商店 0.8.1 无需改动（Origin 为 chrome-extension://）；真实扩展流程用 Origin 模拟实测 probe/download/hash 通过
- 0.18.2（第二轮审计修复）：①设置调高同时任务数后不泵队列 → ApplySettings 末尾 PumpQueue；②运行中 API 任务暂停按钮被禁用 → UpdateButtons 不看 api；③API 任务取消后继续在单流站失败 → ResumeTask 检测无 `.tgstate` 半截并置 force；④四个弹窗 Esc 不关闭 → 模态循环 `ModalEscapePressed`（下拉展开时让 ComboBox 自己处理）；⑤新建下载把剪贴板任意文本当预填 → 仅 IsHttpUrlW 时预填；⑥退出确认只取消 GUI 任务 → 同时取消 running 的 API 任务；⑦帮助/托盘「检查更新」无处理分支 → 补 `case CMD_CHECK_UPDATE: CheckUpdates(true)` 与托盘分支（实测提示已是最新）。覆盖：队列并发、API 暂停/继续/取消（哈希）、详情重试/刷新/复制、Esc、剪贴板监视、run: 完成动作、通配符、托盘最小化、零字节、抓取无匹配、手动更新。测试 46/46
- 0.18.1（全盘审计修复）：①暂停→继续在无 Range 单流站/自适应测速阶段失败（`output file already exists`）：StartTask 发现 output 存在且无 `.tgstate` 时 `force` 重下；②右键「重新下载」启用条件反了（运行中可用、完成后灰）→ 仅 done/error/paused 可用；③运行中重下的旧 worker 会覆盖新状态/`dl` → `runGen` 代号，过期 worker 不再回写；④窄窗 + 德语 100% 工具栏「打开文件」被「设置」压住 → Layout 按按钮实际宽度计算 `minWindowW_` 并自动加宽（实测 820 请求被抬到 942，无重叠）。审计还覆盖：46 例、真实 HTTPS/HTTP2、更新检查、GUI 新建/暂停/继续/重下/详情/删除（含文件）/托盘/单实例/退出确认/语言切换/通知/重启持久化/站点抓取/内置 API。测试 46/46
- 0.18.0（站点抓取向导）：`tg::RunGrab()` 从 CLI 单体中拆出（观察者回调 + `atomic<bool>` 取消，当前文件约 100ms 内中止；CLI 输出/退出码不变）；GUI 工具栏「站点抓取」+ 对话框（起始网址/目录/深度 0-1-2-3-5/文件类型/大小上限/仅同站；最大页 100、文件 200 固定）；`GuiTask.isGrab` 任务复用列表：扫描中→抓取中、文件进度 `done/total 文件`、速度按聚合字节、暂停/继续/删除（只删该站点镜像目录）/重新下载(force)/详情；`Lensing.tasks` 新增 `type=grab` + depth/accept/maxsize/anyhost，重启恢复可续；暂停时单流半截文件无 `.tgstate` 会被清理，续跑重下（分段文件仍走 `.tgstate`）。i18n 156→175 键；`docs/screenshots/gui-grab.png`。GUI 实测：pdf+上限1M 深度1 镜像 2 个 PDF；慢站暂停→继续哈希一致。测试 46/46
- 0.17.0（逐任务后处理）：新建下载对话框加「下载后处理」5 个勾选（提取音频/无损封装/转码/归档/扫描），初始值从全局 `post=` 预填并保留 remux/transcode 的 mp4/mkv；勾选只作用于本任务，写入 `Lensing.tasks` 的 `post=` 行（显式全不勾 = `post=` 空，覆盖全局；无该键的旧任务/拖放/剪贴板继续用全局）。GUI 实测：全局空 + 勾归档 → 生成 zip 且任务行 `post=archive`；全不勾 → `post=` 空且无产物；`post=remux:mkv` 全局时对话框预勾「无损封装」，重启恢复的 paused 任务仍按自身 `post=archive` 归档。对话框 320→390 高、勾选两行，德/俄 100% 不截断；i18n 151→156 键。测试 46/46
- 0.16.1（模态闪烁）：新建下载/设置/任务详情关闭（X / 取消 / 确定）时，主窗口菜单与标题栏会闪一下——改为先 EnableWindow+SetForegroundWindow 交还 owner 再 DestroyWindow，消息循环尾部只在状态不对时恢复（避免重复激活/两次重绘）；逐帧截屏 A/B（旧版关闭瞬间菜单区近 2 万像素异常帧，新版 0 异常帧），关闭后 owner 必为启用且前台。测试 46/46
- 0.16.0（下载后处理）：新增 src/postprocess（extract-audio/remux/transcode/archive/scan）；CLI 重复 --post、API post=（serve 默认 + 任务覆盖）、GUI 设置“下载后处理”字段并作用于 GUI/API 任务；归档用 Windows tar、扫描用 Defender MpCmdRun；失败只记 warning；顺带修复 0.15.0 漏存 uiScale。测试 46/46（4 个新例）
- 0.15.0（紧凑 UI）：主窗口工具栏改横向紧凑按钮（图标+文字、36 单位高）；设置新增「界面缩放」（跟随系统/100/125/150%，写 ini `uiScale=`，重启生效；本机 125%）；新增两条 i18n 文案；gui-main/hero 重出。测试 42/42
- 0.14.2（对话框统一）：新建下载/设置/任务详情字体改 17px；确定/取消/粘贴/浏览/关闭/重试改自绘扁平圆角（主操作蓝底、次要白底描边、悬停/按下/焦点、禁用态），Enter/Esc 行为保留（编辑框 Enter 显式走 IDOK）；标签背景与对话框同色。测试 42/42
- 0.14.1（界面收尾）：删除主窗口顶部快捷输入条（占位+下载按钮），新建下载/拖放/剪贴板/扩展不受影响；新建下载对话框调整右侧间距（输入框与按钮 10、按钮与窗口右缘 20），长语言按钮不截断；文档截图 hero/gui-main 重出。测试 42/42
- 0.14.0（多语言界面）：设置新增「界面语言」12 种（简繁中/英日韩/德法西葡俄意波，可跟随系统），切换立即作用于主窗口/菜单/列表/托盘，写入 ini `lang=`；`src/i18n` + `src/lang/*.tsv`（中文源串为键，英文回退）+ `scripts/gen_i18n.py` 生成；工具条/快速栏/列宽按 DirectWrite 实测文字自适应，设置与新建对话框加宽重排；快速栏占位去掉「回车开始」改为「粘贴下载链接…」。测试 42/42（新增 i18n 表校验）
- 0.13.0（大件前两项）：①Site Grabber `lensing grab`——静态 HTML 广度优先（`--depth`）、`--accept/--reject`、`--min-size/--max-size`（探测过滤）、页/文件上限、同站默认、`<dir>/<host>/<path>` 镜像、已存在跳过（有 `.tgstate` 则续传）、每文件复用完整引擎（Cookie/Referer/限速）；②自适应连接数 `--threads-min/--threads-max`——周期 +1 探测，吞吐增益 ≥12% 保留，无增益回退冻结，错误/骤降 −1；固定 `-t` 不变。测试 41/41（新增 grab 2 例、自适应 1 例）
- 0.12.0（协议补齐）：HLS 分片并发 + 断点续传（`<输出>.parts` 完成段缓存 + 清单指纹）；DASH/mpd（SegmentTemplate duration/Timeline、SegmentList、多级 BaseURL、最高带宽视频+音频；有 ffmpeg 合并 MP4，没有则视频落地 + 音频旁路 `.audio.m4a`）；扩展嗅探 `.mpd`；URL 解析保留末尾斜杠（修复 BaseURL ./）；HLS/DASH 带 `--header`/`--cookie` 与限速；媒体错误退出码 6。测试 38/38（新增 HLS 并发/续传、DASH 三模板）
- 0.11.2（登录态修复）：浏览器扩展全提交路径自动附带站点 Cookie（`cookies` 权限，含 HttpOnly；只发本机 127.0.0.1），修复 GitHub `settings/...` 等私有链接匿名 404；新增 `/api/probe`（只探测不建任务），「接管浏览器下载」先探测再取消，失败保留浏览器原下载并提示；页面链接批量改走后台提交（带 Referer，可自动拉起 GUI）；401/403/404 建议文案补充登录说明。测试 33/33（新增私有文件 404/Cookie、API 探测+Cookie 下载）
- 0.1：多连接分段、续传、重试、SHA-256、回退、单测 12 项
- 0.2：`serve` 本地 API、Edge/Chrome 扩展、下载接管、`--header`、任务进度/取消
- 0.3：文件名解析（Content-Disposition/RFC 5987/最终 URL/CT、GBK/Latin-1 乱码回转）、serve 自动重名
- 0.3.1：接管前探活（serve 离线保留下载、交接失败恢复）、`start-server.bat`、免安装 zip + 校验和、CI、SignPath 申请指南
- 0.4：探针测速 + 分片自适应（含续传沿用旧分片）、`-c 0` 自动；**原生 Win32 GUI**（列表/进度条/暂停续传/删除/打开/设置/托盘/剪贴板监视/内置 API）；16/16 通过
- 0.4.1：程序图标改为透明底、淡金四束光汇聚成下载箭头（白热芯 + 光晕，无背景色块）
- 0.4.2：GUI 按 Windows 11 重做（圆角卡片、Fluent 图标工具条、快速地址栏、圆角进度、自适应列宽）；闪烁/空闲重绘优化
- 0.4.3：扩展弹窗同步 GUI 外观（Win11 浅色卡片、Fluent 开关、同款淡金图标）；功能与 API 不变
- 0.4.4：接管可见性——工具栏角标显示活动任务数（运行/排队，30 秒刷新）；同一链接重复点击不重复建任务，浏览器下载取消并提示已有任务编号
- 0.4.5：GUI 列表合并扩展/API 任务——同一进程共享任务句柄，进度/速度/状态实时刷新；可删除（取消）、打开文件/目录、复制地址；取消任务保留真实总大小
- 0.4.6：同时任务数新增「不限制」（`maxConcurrent=0`）；并发输出文件名进程级预留，避免多任务抢同名文件；Makefile 加头文件依赖（-MMD -MP），避免改头文件后的 ABI 不一致
- 0.4.7：去掉任务完成的托盘弹窗（连续任务打扰、通知图标被系统缓存成旧版）
- 0.4.8：完成提示改为应用内自绘轻提示（右下角卡片、新图标、4 秒消失、点击关闭）；设置新增「任务完成后弹出通知」默认开启，本机配置关闭（notifyDone=0）；GUI 与扩展任务完成都会提示
- 0.5.0：GUI 细节补齐——任务列表持久化到 `Lensing.tasks`（重启保留，未完成可续传）、剩余时间列、任务详情对话框（可重试/打开/复制）、多选与全部开始/暂停/清除完成、批量链接粘贴；扩展/API 任务也可暂停与继续；输出路径经 `onOutput` 即时记录
- 0.5.1：GUI 与扩展/API 任务共享统一并发队列（受同时任务数限制，超出显示排队，结束自动补位）；窗口位置/大小记忆；任务详情每 500ms 自动刷新
- 0.5.2：重试分类——4xx（除 408/429）不再盲目重试、429 按 Retry-After 等待、5xx/网络错误指数退避；详情新增中文失败建议；下载失败也有应用内轻提示（红色标题）
- 0.5.3：进度条丝滑化——下载中 33ms（约 30fps）刷新、空闲 250ms；进度胶囊缓动插值与亚像素宽度，速度/剩余时间同步平滑
- 0.5.4：新增 `LensingGUI` 互斥体实现单实例，重复启动只激活已有窗口，避免多实例叠出多个完成提示
- 0.6.0：HLS/m3u8 视频下载——master/media 播放列表、相对地址、AES-128（BCrypt）、fMP4（EXT-X-MAP）、EXT-X-BYTERANGE；CLI/API/GUI 直接可用；扩展「页面媒体」检测 m3u8/mp4/webm；测试 18/18
- 0.7.0：扩展网页媒体嗅探（参考猫抓）——`webRequest` 记录每标签页的 m3u8/mp4/m4s/webm/flv 与 Referer/UA/Origin/Cookie；弹窗实时列表 + 清空；B 站 `.m4s` 视频/音频配对，API `audio=` 任务用 ffmpeg `-c copy` 合并 MP4（无 ffmpeg 时保留视频、音频另存并备注）；页面扫描支持 iframe 与 m4s；测试 20/20（合并成功/无 ffmpeg 回退）
- 0.7.1：修复 B 站 `data.bilibili.com/log/web?...` 统计 URL 因查询串含 `.m4s` 被当视频（返回 2 字节 `ok`，导致 2 字节 mp4+完整音频）：媒体判定改为只看 URL 路径；API 拒绝 <4KB 或 text/html/json 的视频响应并在下载后再验大小；扩展读 `__playinfo__` 显示 1080P/480P、配对优先最高分辨率、480P 时提示登录切画质；测试 21/21
- 0.7.2：扩展扫描从隔离世界改到页面主世界（`world: "MAIN"`），可读取油猴脚本（如 beefreely）改写的 `__playinfo__`；不支持时回退。实测匿名会话下该脚本的 `qn=80&try_look=1` 仍只返回 852×480，1080P 需登录；`videoWidth` 可验真实分辨率
- 0.7.3：B 站 4K 探测——主世界读 `__INITIAL_STATE__` 的 bvid/cid，带页面 cookie 请求 playurl `qn=120&fnval=4048&fourk=1&platform=pc&high_quality=1`，把返回的全部画质加入列表；页面只播 1080P 也能选 4K（需账号权限）。4K 仍走 m4s 分段+ffmpeg；平台/UP 水印属源内容
- 0.7.4：README/扩展 manifest 描述/扩展 README/弹窗提示去掉 B 站专属表述，统一为「网页媒体嗅探 / HLS/DASH / 分离音视频配对合并」；功能不变
- 0.8.1：全仓库去 IDM 措辞：README/仓库描述/扩展 README/CHANGELOG/quickstart/STATUS/SUBMISSION/CLI help；内部菜单 IDM_*→CMD_*；功能不变，22/22
- 0.11.1（修正）：①「已暂停」换暖橙（#CA5010 点/文字、#E98542 胶囊 + 深色百分比），并统一状态点/胶囊两处琥珀色；②修复持久化恢复把 cancelled 当 paused 的 bug（LoadTasks 增加 cancelled 分支，已用构造任务文件实测四态：done/paused/cancelled/error 渲染正确）；③D2D 设备丢失恢复（EndDraw==D2DERR_RECREATE_TARGET 时释放并重建 RT/画刷）；④DPI 切换字体改为退役延后释放（防对话框悬空句柄）；⑤最大化时 WM_DPICHANGED 不再改窗口矩形。扩展 0.11.1 仅对齐版本。测试 31/31
- 0.11.0（渲染实验）：`src/d2d_util`（D2D/DWrite 渲染层，DCRenderTarget 绑定现有 DC，画刷/格式缓存，GDI 回退）；任务行/按钮/主窗口背景/状态栏/完成提示卡改 AA 自绘；manifest PerMonitorV2 + WM_DPICHANGED（重建字体/重排）；扩展版本对齐 0.11.0。Mica 暂缓（标准控件无法透出，等全自绘列表）；虚拟列表未替换（owner-draw 只绘可见行）。测试 31/31；人工截图核验主界面/选中态/下载中行
- 0.10.2：平台表述全面统一为 Windows x64（win64）——README 顶部/环境/局限、GUI「关于」、CLI help、商店说明；Makefile 增加 64 位构建守卫（非 x86_64 直接报错）。测试 31/31
- 0.10.1：修复浮条 “Failed to fetch”——扩展经 native messaging（com.lensing.host）自动拉起 gui 并重试；GUI 启动时写 manifest+HKCU 注册（Edge/Chrome），并识别 Edge 传入的 `chrome-extension://…` 首参为 host 模式（manifest 不能自定义参数）；sendDownload/接管/弹窗提交同一路径重试一次；令牌 401 与启动失败有明确文案。扩展 0.10.1（nativeMessaging 权限）。测试 31/31（此链路人工实测：关掉 GUI 点浮条 → GUI 自启 → 任务完成）
- 0.10.0：体验与协议补齐——①网页悬浮浮条（floating.js，跟随最大 video，后台选最佳流并投递）；②弹窗「页面链接」批量扫描/勾选/提交；③通配符批量 `[001-200]`（CLI/GUI，上限 1000，--output 互斥）；④完成动作 `--on-complete shutdown|sleep|run:<cmd>` 与 GUI「全部完成后」（命令等执行完）；⑤所有请求协商 HTTP/2（探测行回显），IPv6 `::1` 实测；⑥`--user user:pass` 401 挑战后按方案重放（Basic/Digest/NTLM/Negotiate）。测试 31/31（新增通配符/认证/IPv6/完成动作）
- 0.9.0：可靠性 + 调度收尾——①ETag/Last-Modified 写入 `.tgstate`，续传前比对、分片带 `If-Range`，资源变化拒绝续传（退出码 2，提示 --force）；②`--limit`（CLI/GUI/API/serve 默认值）共享排程限速，多连接合计严格不超限，HLS 分段同样受限；③`--proxy`（会话级 WinHTTP 代理，注意回环地址会被 WinHTTP 绕过）与 `--cookie`/`cookie=`；④API 令牌 `--token`（所有调用需 `token=`，否则 401；扩展弹窗新增令牌输入）；⑤动态细分：队列见底时大区间折半给空闲连接，chunk 可由多个子区间拼完；⑥`tests/bench_report.py` 矩阵报告。27/27（新增 5 例：ETag 变更拒绝、限速、令牌、细分、代理转发）
- 0.8.0：版本检测与一键更新——`src/update.cpp` 解析 GitHub Releases、语义版本比较、下载 win64 zip、校验 SHA256SUMS、tar/PowerShell 解压、PowerShell 原位替换并重启；CLI `--check-update`/`--update`，GUI 启动 6s 静默检查 + 帮助/托盘「检查更新」；更新后写 `Lensing.extension-updated`，GUI 提示开发者模式重载扩展。扩展弹窗显示扩展/程序版本，不一致黄色提示；底部「检查更新」查询 Release（商店版自动更新）。测试 22/22，新增 fake release 检查用例
- 文档：README（GUI 章节与截图）、CHANGELOG、docs/signing.md、docs/signpath.md、docs/benchmark.md、docs/transcript.md

## 环境与命令（本机 Windows，重要）

```powershell
cd D:\Downloads\Qoderfile\Lensing
make                          # MinGW-w64 g++ 16.2；-static，一次生成 lensing.exe + lensing-gui.exe
py tests/run_tests.py         # 21 个端到端用例 + 基准
py scripts/build_portable.py  # dist\Lensing-<VERSION>-win64.zip + SHA256SUMS.txt
.\lensing.exe serve --port 8765 --dir D:\Downloads
.\lensing-gui.exe            # 桌面 GUI（内置 API，配置文件 Lensing.ini）
```

**Git 推送的 TLS 坑**：本机 Qoder 自带 MSYS2 git 在 Windows Schannel 下会报
`CRYPT_E_NO_REVOCATION_CHECK`。解决：把系统根证书导出为 PEM，再用 OpenSSL 后端推送：

```powershell
# 一次性导出（%TEMP%\win-roots.pem，重启后可能消失）
$out = Join-Path $env:TEMP 'win-roots.pem'
$sb = New-Object System.Text.StringBuilder
foreach ($store in @('Cert:\LocalMachine\Root','Cert:\CurrentUser\Root')) {
  Get-ChildItem $store | ForEach-Object {
    [void]$sb.AppendLine('-----BEGIN CERTIFICATE-----')
    [void]$sb.AppendLine([Convert]::ToBase64String($_.RawData, 'InsertLineBreaks'))
    [void]$sb.AppendLine('-----END CERTIFICATE-----')
  }
}
[IO.File]::WriteAllText($out, $sb.ToString())
```

```powershell
git -c http.sslBackend=openssl -c http.sslCAInfo="$env:TEMP\win-roots.pem" push origin main
```

**中文提交作者**：不要用 bash 直接传中文环境变量（会被存成 GBK 乱码）。用 Python `subprocess` 设置
`GIT_AUTHOR_NAME=Northern001 / GIT_AUTHOR_EMAIL=Northern001@users.noreply.github.com` 提交，或提交后重写。
GCM 凭据已缓存；API 操作用 `git credential fill` 取 token，勿落盘。

**GUI 自动化测试经验**：跨进程改 EDIT 内容用 `SendMessage(WM_SETTEXT, 0, L"…")`——`SetWindowText`
可能返回成功但控件缓冲区没变；读回用 `SendMessage(WM_GETTEXT)`（系统消息会跨进程编组），
`GetWindowText` 读到的是标题缓存。按 pid + 窗口类名找句柄；`WM_COMMAND`/`WM_CLOSE` 用 PostMessage。
模态窗必须逐个关掉再开下一个，否则对禁用主窗再发 IDC_ADD 会嵌套出第二个对话框。
路径用正斜杠避免 Python 转义成 `\t`。截图用 `SetProcessDPIAware()` 后 `GetWindowRect + CopyFromScreen`；
验证瞬态闪烁要逐帧截屏（PrintWindow 会把非客户区渲染成正常态）。

**扩展调试**：改 `browser-extension/` 后在 `edge://extensions` 的卡片点「重新加载」；重启 Edge 若提示
“关闭开发人员模式下的扩展”，选「以后再说」。

**与其它下载接管扩展**：两者都有浏览器接管，二选一。测 Lensing 接管时关闭对方的 Edge 集成，或只保留一种接管。

## 待办（人）

1. **Canvas 提交**：PDF + `.md/.docx` + 仓库链接；仓库已公开。PDF 仍是 v0.3-demo 快照，需重出或注明。
2. **AI 声明**：README 与 SUBMISSION 里「本人完成的设计、修改与判断」需按实际填写；
   交前亲自跑一遍测试、读 `src/downloader.cpp` / `src/filename.cpp` 关键段。
3. **SignPath（可选）**：见 `docs/signpath.md`；证书未申请。审核看外部声量，先积累真实使用。

## 下一步（代码）：0.22 计划

协议层已补齐（API 安全 0.19、多源镜像 0.20、FTP/FTPS+SOCKS5 0.21）：

1. **大作业报告/演示重做**（优先）：报告从 v0.3 快照更新到 0.21，补架构/调度算法/基准/52 例测试/截图/AI 声明；docx + PDF + 5 分钟演示 PPT
2. **每任务限速/优先级 + 速度曲线统计**：新建下载里可选本任务限速与优先级，队列按优先级补位；统计页显示总速度曲线
3. 跨进程输出名预留（GUI + 独立 serve 同开）；嗅探列表跨标签聚合与排序
4. 验收：报告与最终代码一致；新增调度测试全过

## 文件地图

```text
src/            main / gui / downloader / http_client / socks_bridge / secret(DPAPI) / api_server / filename / sha256 / progress / util
src/app.ico     GUI 图标；src/lensing.rc 资源脚本
browser-extension/  MV3 扩展（背景、弹窗、图标）
tests/          range_server.py（Range/限速/故障/CD/ETag）、proxy_server.py、ftp_server.py、socks_server.py、
                bench_report.py、run_tests.py（52 用例，含 HLS/AES/令牌/代理/限速/FTP/SOCKS5）
scripts/        build_portable.py / build_installer.py（Inno Setup 7 每用户安装包）
docs/           signing.md、signpath.md、benchmark.md、transcript.md、portable-quickstart.txt、SUITE.md、screenshots/
ROADMAP.md      长期路线与验收标准
STATUS.md       本文件
VERSION         1.0.0
CHANGELOG.md    版本记录
```

## 已知环境清理

- 测试用 `demo_server.py`（127.0.0.1:18080，512 KiB/s 限速、64 MiB `demo.bin`）可能仍在后台，属于测试工件，可随时结束。
- GUI 测试下载的 `D:\Downloads\demo*.bin`、`gui1.png` 可删除。

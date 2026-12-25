# Changelog

本项目的所有重要变更都记录在这里。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循“0.x = demo/预览，1.0 = 稳定”的策略。

## [1.8.12] - 2026-12-25

**PDF 嗅探与下载包：扩展把网页里「看得到的 PDF」都能找出来并交给 Lensing 多连接下载——直接打开的标签页 PDF（含浏览器内置 PDF 阅读器）、iframe / `<embed>` / `<object>` 嵌入 PDF、XHR/fetch 加载的无后缀 PDF、以及页面里还没点击的 PDF 链接（`.pdf` 路径、`type="application/pdf"`、`download="…pdf"`、链接文字以 `.pdf` 结尾），全部自动带上浏览器 Cookie / Referer 与正确 `.pdf` 文件名。**

### Added

- **扩展 PDF 实时嗅探（`browser-extension/pdf_sniff.js`、`background.js`）**：
  - 新增共享纯函数模块 `pdf_sniff.js`（UMD：扩展内挂 `globalThis.LensingPdfSniff`，Node 测试可 `require`），统一 PDF 判定、文件命名与链接候选规则；CRX 与商店 zip 的显式文件清单、`popup.html`、`background.js`（`importScripts` 带 `LensingPdfSniff` 存在性 guard）与 CI `node --check` 均已纳入。
  - `webRequest` 嗅探类型 `SNIFF_TYPES` 由 `media / xmlhttprequest / other / object` 补上 **`main_frame` 与 `sub_frame`**：此前直接在标签页打开 PDF（包括 Edge/Chrome 内置 PDF 阅读器）或 iframe PDF 时根本收不到响应头。现在 `main_frame`（标签页 PDF）、`sub_frame`（iframe PDF）、`object`（`<embed>/<object>`）、`xmlhttprequest`（阅读器 XHR/fetch 分段）全覆盖。
  - PDF 响应判定 `isPdfCapture(url, contentType, statusCode)`：只收 `http(s)` 且状态码在 `200–399` 的响应；`application/pdf` / `application/x-pdf`（兼容 `; charset=...` 参数）直接认；路径以 `.pdf` 结尾时仅在 Content-Type 为空或 `application/octet-stream`（或 `binary/octet-stream`）时认，**`.pdf` 路径返回 `text/html` 的登录页绝不误当 PDF**。反向地，query 里出现 `a.pdf` 的统计/埋点地址若无 PDF Content-Type 一律不收；即使伪造 `application/pdf` 头，响应总大小 `< 512 B`（`Content-Length` 或 `Content-Range` 总大小）的微型桩响应也过滤。PDF 在列表中的 `kind` 为独立的 `"pdf"`（不再落入默认 `"video"`），显示 `PDF` 徽标、大小与按 URL 真实文件名（如 `072298-01.pdf`）命名的下载项；无后缀 PDF（如 `/api/book/download?id=991`）用链接文字/标题生成合法单个 `.pdf` 文件名（去 Windows 非法字符、避免 `.pdf.pdf`、截断 120 字）。
  - **PDF 阅读器翻页不再清空嗅探列表**：`tabs.onUpdated` 改为只在「去掉 `#` 后的基础文档 URL 真正变化」（或全新无 `#` 文档 URL 且基址未知）时清空该标签页列表并记录 `tabBaseUrls`；`#page=2`、`#t=120` 等页内 fragment 变化以及不带 `info.url` 的 `status` 更新保留已抓资源；真正导航到不同文档仍立即清空。`tabBaseUrls` 在标签关闭/替换时清理。

- **页面可见 PDF 扫描与弹窗交互（`popup.js`、`popup.html`）**：
  - 弹窗「页面媒体」更名「**页面媒体与 PDF**」，自动列出 + 「检测当前页」主世界扫描 `scanFn`（自包含，不引用外部闭包）新增抓取：性能资源里路径 `.pdf` 的已加载 PDF、`a[href]` 中符合 `isPdfLinkCandidate`（路径 `.pdf`、`type` 为 PDF、`download` 属性 `.pdf` 或链接文字以 `.pdf` 结尾）的 PDF 链接（连同链接文字作为命名 `title`，排除 query 诱饵）、`<embed src>` / `<iframe src>` / `<object data>` 中路径 `.pdf`（或 embed/object 的 `type` 为 PDF）的嵌入 PDF，相对地址以 `document.baseURI` 正确解析。扫描结果与 `webRequest` 抓包按 URL 合并（保留 `title`、`size`），排序中 PDF 独立归类不抢占视频配对。
  - **内置 PDF 阅读器标签页兜底**：浏览器内置 PDF 查看器禁止扩展注入 `executeScript`。`mergedEntries()` 现在额外检查当前 `tabInfo.url` 本身是否 PDF（路径 `.pdf`），若是则自动作为 PDF 条目放入列表；`scanPage` 注入失败回退 ISOLATED 再失败时也不再只显示「无法检测此页面」，而是渲染已抓与当前标签 PDF 列表。
  - **PDF 下载交接**：弹窗单条「交给 Lensing」与批量「下载勾选」对 PDF 条目显式设置 `output = pdfNameFor(entry)`（保留 `.pdf` 路径真实文件名，无后缀用标题/链接文字），沿用 `addHeaders`（Referer/User-Agent/Origin/Cookie）+ `submitDownload` 的 `chrome.cookies.getAll` 兜底 Cookie。「页面链接」区扫描额外读取链接 `type` 与 `download` 属性识别 PDF 并默认勾选，批量提交走后台 `sendDownload` 时通过 `options.output` 传中文 `.pdf` 文件名。后台 `sendDownload` 补上转发 `options.output`（清理非法字符与换行、截断 200 字）到 `/api/download` 的 `output` 参数；右键菜单对 PDF 候选链接也传对应 `output`。
  - 悬浮「Lensing」按钮 `pickBestMedia`：**混合页面优先视频/音频而不再被大体积 PDF（如 20 MB PDF 压过 1 MB 视频）抢占**；在纯 PDF 页面（没有其它媒体时）仍能回退选中 PDF，并通过 `tg-panel` 带上 `output`（PDF 文件名）与 Cookie/Referer 提交。

### Tests

- 新增 Node 扩展沙箱测试 `tests/ext_pdf_sniff_test.cjs`（**35 项检查**），由 CLI 用例 `test_pdf_sniff_extension_and_crx` 调用并连带校验 CRX 包内 `pdf_sniff.js` 与仓库逐字节一致、`popup.html` 在 `popup.js` 前加载 `pdf_sniff.js`、商店 zip 清单含 `pdf_sniff.js`：
  - 纯函数边界：`.pdf` 直链 / 无后缀 `application/pdf` / 大写 `.PDF`+octet-stream 判定，HTML 登录页、404、query 嵌 `.pdf`、非 http(s) 排除；文件名保留真实名 / 标题回退单后缀 / 非法字符清理；链接候选（路径/type/download/文字）与 query 排除；`sameBaseUrl` 忽略 `#`。
  - 真实 `background.js` 在带 `webRequest` filter 分发、`storage.session`/`cookies`/`fetch` mock 的 `vm` 沙箱运行：`main_frame`/`sub_frame` 订阅、3 类真实 PDF 抓为 `kind='pdf'`（含 Content-Range 总大小解析与 Cookie）、三类诱饵排除、`#page=2` 翻页保留与换文档清空、`#t=120` 普通媒体保留、混合页 `pickBestMedia` 选视频 / 纯 PDF 页选 PDF、`sendDownload` 转发 `output` 与 Cookie/Referer。
  - 真实 `popup.js` 在 vm 沙箱运行：按清华出版社图书页真实结构（`<a class="item" href="/upload/books/yz/072298-01.pdf">…样章下载…</a>`）与无后缀 `type=application/pdf` 链接、相对 `<embed>`、`performance` PDF 资源扫描全部命中且 query 埋点不误报；内置 PDF 阅读器禁注入时仍由标签 URL 兜底渲染 `072298-01.pdf`；弹窗批量下载 PDF 向 `/api/download` 提交 `output=.pdf` 与 Cookie；页面链接 PDF 批量下载向 worker 传中文 `output`。
- 新增 CLI 端到端用例 `test_pdf_download_via_api_like_extension`（`tests/run_tests.py` **88 → 90**，全本地 `127.0.0.1` HTTP 服务器，CI 不依赖外部网站）：模拟扩展两条提交链路——① 弹窗 `header=Cookie:` / `header=Referer:` 直链 `.pdf` 多线程分片下载（校验每个非探测 Range 分片请求都收到 Cookie、文件名精确、SHA-256 一致、`.lensing` 清理）；② worker `cookie=` 参数 + 无后缀 `/dl?id=7` + 中文 `第七章-样章.pdf` 文件名；③ 服务器忽略 Range 恒回 200 时自动单流回退且哈希精确。1.8.11 基线实测：扩展用例 RED（Node 9 项失败），API PDF 下载 3 场景 PASS（作为回归护栏）。

## [1.8.11] - 2026-12-24

**边界正确性与收尾加固包：Pair 暂停保留已下视频轨与真实容器后缀回退、代理 `NO_PROXY`/`ProxyOverride` 绕过列表、401/403 有界自动刷新与解析器代理常驻 worker、`--expect-sha256` 先验后处理与删坏文件、删除运行中任务清理竞态消除、合并空间预检与实时合并进度、自适应边际增益判定、FTP 凭据走 stdin 与实时速度。**

### Fixed

- **Pair 独立音视频合并暂停丢已下视频与无 ffmpeg 后缀造假（`Pair.cs`）**：
  - 此前每次新建随机 `.lensing-pair-<GUID>` 目录并在 `finally` **无条件删除**，子任务还写死 `Force = true`：音轨下到一半暂停/取消、或音轨下载失败时，已花半小时下完的视频轨被直接删掉，下次从 0 重下。现改为固定缓存目录 `<输出>.lensing-pair`，`index.txt` 记录视频/音频 URL 路径指纹（不含签名 query，链接刷新可续传；路径变了或 `-f` 才重建）。子任务 `Force=false`、`ResumeOutput=true`，已完成的轨道写 `<轨道>.done`（大小 + SHA-256）并在续传时核对文件实际大小一致后**直接复用（0 次重下、不重新 `HashFile`）**；未完成轨道保留子任务 `.lensing` 分片继续断点续传。只有完整交付成功（合并或回退）才清理 `.lensing-pair`；失败/取消保留，`DownloadManager` 取消/移除时由 `CleanupTemps` 清理。
  - `Clone` 此前漏拷 `AuthUser/AuthPass`（Basic/NTLM 音轨会 401/403）、`ThreadsMin/ThreadsMax`、HTTP/2 池与窗口参数、`ResumeOutput` 等，现已全部补齐（音频子任务仍清空视频镜像列表）。
  - **无 ffmpeg / 合并失败回退不再把 WebM/MKV 伪装成 `.mp4`**：按视频源真实容器后缀保存（`.webm`→`.webm`、`.mkv`→`.mkv`、`.mov`→`.mov`、`.mp4`/`.m4s`→`.mp4`），若用户指定的输出名后缀与真实容器不一致则自动改用真实后缀（不覆盖已有同名文件），备注明确写出视频实际文件名与旁边单独保存的 `<名称>.audio.m4s`；直接复用子任务已算好的 `Sha256` 不再二次整读。`FindFfmpeg` 新增 `LENSING_FFMPEG` 显式指定路径与 `LENSING_NO_FFMPEG=1` 测试/调试禁用开关。
- **系统/环境代理忽略绕过列表（2.4，`Engine.cs` `DetectSystemProxy` / `BuildProxyBypassList`）**：此前只设 `BypassProxyOnLocal=true`，忽略 `NO_PROXY`/`no_proxy` 和 Windows 注册表 `ProxyOverride`。现在环境代理读取 `NO_PROXY`/`no_proxy`、系统代理读取 `ProxyOverride`，统一转为 `WebProxy.BypassList` 正则数组：逗号/分号分隔，支持 `*` 全绕过、`<local>`（交 `BypassProxyOnLocal`）、前导 `.` 或 `*.` 匹配该域及子域、裸域名/IP 精确匹配、`host:port` 端口限定、IPv6 方括号；每条正则用 `://` 锚定协议分隔并以 `(?=[/?#]|$)` 收尾（因 .NET `BypassList` 是对完整 URI 做非锚定匹配，未锚定的 `example\.com` 会误中 `notexample.com`）。实测 `sub.example.com` 绕过而 `notexample.com`、`sub.exact.test`（裸 `exact.test` 只匹配精确主机）不绕过，端口 `example.org:8443` 不影响 443。
- **403/401 自动重解析薄弱点（2.2，`DownloadManager.cs`）**：
  - `IsAuthExpiredError` 改为精确匹配 `HTTP 401`/`HTTP 403`（含 `HTTP/1.1 401/403`）状态码令牌，替代 `result.Error.Contains("403")`：新增 **HTTP 401** 过期自动重取直链，路径里含裸 `403`（如 `C:\403\dir\a.bin`）不再误判，同时不会误配 `HTTP 4030`。
  - 单次 `if` 改为**最多 2 次有界自动刷新循环**（首发 1 次 + 最多 2 次刷新下载，共最多 3 次引擎尝试；第 2 次刷新前递增退避 1s 防刷接口，退避期间用户取消立即按取消处理）；仅当刷新返回了新直链才重下，刷新本身失败记录原因、循环结束后统一附一次 `直链刷新失败：<原因>`，不重复堆叠错误串。
- **解析器代理透传与常驻 worker 隔离（2.3，`Resolver.cs`、`DownloadManager.cs`、`AddWindow.xaml.cs`、`Program.cs`）**：
  - `Resolver.RunAsync` 默认 `useProxy` 改为 `true`，`RunDirectAsync`、`CloudDirectAsync`、云盘文件管理 `RunRawAsync`、`RunCleanupAsync` 以及分享重解析、GUI 解析、CLI `--resolve` 全部改为传 `useProxy: true`——用户配置 `Config.Proxy`（或 CLI `--proxy`，CLI 现在同步写入 `CoreEnv.Config.Proxy` 供解析器读取）时，网盘解析、换直链、云盘管理与清理子进程统一带上代理环境变量（`HTTP_PROXY`/`HTTPS_PROXY`/`LENSING_PROXY`），不再静默绕过代理直连。CLI `serve` 新增把命令行已有的 `--resolver` 参数写入 `Config.Resolver`（仅本地启动命令行指定，HTTP 请求方依然无法指定程序，API 安全边界不变）。
  - 常驻 `--worker` 此前在 `proxy.Length != 0` 时直接绕过、每次冷启动 Python。现去掉该限制，worker 复用 key 扩展为 `(argv, AppDir, proxy)`，`StartWorker` 与一次性进程共用 `ApplyProxyEnv` 注入完全相同的代理环境变量——**配置代理后连续多次解析仍复用同一常驻 Python 进程**（实测两次 `/api/resolve` 返回解析器自报 PID 相同且 `LENSING_PROXY` 与配置一致），不同代理切换则安全重启对应环境的新 worker。
- **CLI `--expect-sha256` 校验顺序与遗漏（2.8，`app/Lensing.Cli/Program.cs`）**：此前先打印 `Saved:`、跑完 `--post` 压缩/转码/解压后才比对哈希，不符只 `return 3` 却**不删坏文件**；`--resolve` 多文件时静默忽略哈希参数。现改为在打印 `Saved:`、执行 `--post` 或 `--on-complete` **之前**先校验：不一致即删除坏文件与分片缓存目录（`.lensing`/`.lensing-hls`/`.lensing-dash`/`.lensing-pair` 等）并退出码 3（保留 `SHA-256 mismatch` 提示，格式与旧测试兼容），不产 zip、不跑后处理/关机动作；`--resolve` 结果非单文件或通配多 URL 带 `--expect-sha256` 时**在下载前直接明确报错拒绝**（指出只适用于单文件）。GUI 路径哈希不符清理的 sidecar 后缀列表同步补齐 `.lensing-dash`、`.lensing-pair`。
- **删除/清理竞态与 UI 线程写库小项（2.5、2.9）**：
  - `Remove` 运行中任务此前先 `cts.Cancel()` 不等 worker 退出就立刻在 UI 线程同步 `CleanupTemps` 删目录，文件句柄未关导致 `Directory.Delete` 失败被吞、留下孤儿 `.lensing`。现改为 `_pendingTempCleanup` 集合与 `RunAsync` 的 `finally` 共用同一把 `_gate` 锁做**无死锁交接**：`Remove` 立即从列表移除、取消任务并做尽力清理，若任务仍在 `_running` 中则登记清理标记，`RunAsync` 在 worker 与引擎全部退出后的 `finally` 里原子取出标记再执行 `CleanupTemps`（不在 UI 线程阻塞 `Wait`）。`CleanupTemps` 目录/文件清单补齐 `.lensing-pair` 与 `.muxing.mp4`（暂停路径依旧不调用、保留续传缓存）。
  - `ScheduleCleanup` 云盘副本清理完成回调原在 `Ui(...)` 里调同步全表写盘 `SaveNow()`，改为防抖 `SaveSoon()`。
- **合并阶段空间预检、写穿刷盘与“假卡住”进度（3.4，`Engine.cs`、`Hls.cs`）**：合并前先清旧 `.lensing-merge` 残留并检查目标盘可用空间（读 `DriveInfo.AvailableFreeSpace` 失败不阻塞；纯判定 `IsMergeSpaceInsufficient` 仅在已知 `freeBytes >= 0` 且小于合并所需字节数时拒绝）——不足时立即给出明确中文提示（`磁盘剩余空间不足…已保留全部分片，腾出空间后重试即可续传合并`），**不写 `.lensing-merge`、保留全部已下分片供续传**，避免下到 100% 后白写一遍再因盘满失败。合并落盘 `outFs.Flush(true)`（强制物理写穿刷盘）改为 `await outFs.FlushAsync(ct)`（HTTP 与 HLS 合并一致，仍由关闭句柄保证文件内容完整交付）。合并拷贝循环按已合并字节实时计算百分比，每次整数百分比变化上报 `Note = 正在合并 x%`、`Done`/`Fraction` 同步更新（GUI 经现有 `p.Note → task.Message` 回调直接显示合并进度，不再干显示 100%/99% · 0 B/s）。
- **自适应增长“每秒动 1 字节就加一路”（3.5.1）**：旧增长循环条件 `if (speed >= 1) Spawn()` 单位是字节/秒，注释写“速度不降就再加”却从不比较吞吐增益。现由纯判定 `ShouldGrowAdaptiveConnections` 控制：上次刚加过路时要求当前窗口吞吐较上一窗口提升 **≥12%** 才继续加，队列空（`remainingParts == 0`）**立即 `break` 退出增长循环**（开发自测中曾因只返回 false 漏写 `break` 导致 `await growth` 在队列空且 `started < maxWorkers` 时挂起，被 CLI 全量测试抓出并修复），仍保持仅在显式 `--threads-min/--threads-max` 自适应模式下运行，固定 `-t` 行为完全不变。
- **FTP 密码命令行暴露与引号转义损坏、进度无速度（2.9 校准确认真 bug）**：`Ftp.cs` 此前用单字符串 `new ProcessStartInfo(curl, argsString)` 拼 `-u "user:pass"`——密码既暴露在进程命令行中，密码含双引号/反斜杠时还会打乱 Windows argv 引号配对（实测密码含 `"` 时 curl 直接报 `option -C -`/`no URL specified` 参数解析错乱）。现改为：`ProcessStartInfo.ArgumentList` 逐项传参（路径含空格无需手工加引号），凭据改由 `curl -K -` 从 stdin 读取 `user = "<escaped>"` 配置（`BuildCurlUserConfig` 对 `\` 与 `"` 加反斜杠转义并剥离 CR/LF 防配置注入），写完即关闭 stdin 并同时排空 stdout/stderr；续传偏移从 `-C -` 改为明确数值 `-C <localBytes>`（避开 `-` 被当参数解析的歧义，协议仍发 `REST <offset>`）。下载循环进度回调补真实 `Speed` 与 `Eta`（此前不填导致 FTP GUI 速度恒显 `0 B/s`）。`FindCurlExe` 支持可选 `LENSING_CURL` 指定 curl 路径。

### Tests

- `tests/engine` **89 → 104**（+15 项；本地 TLS HTTP/2 测试服务器连接统计升级为按 `PartPeakTcp` 只统计「处理过本次非探测分片请求且仍打开」的 TCP 连接峰值，消除探针 socket 关闭延迟造成的偶发 +1 毛刺）：`NO_PROXY` 域/端口/负例与 `*`、`ProxyOverride` `<local>`/端口/`*.` 转换、`IsAuthExpiredError` 真假表、真实 `DownloadManager` 401 自动刷新成功（解析调用 1 次）、持续 403 有界 2 次刷新（3 个不同 query URL）、`Pair.Clone` 字段完整、Pair 音轨中途取消保留视频缓存且续传 **0 次视频重下**、WebM 无 ffmpeg 回退真实后缀与双哈希、`.lensing-pair`/`.muxing.mp4` 清理开关、运行中 `Remove` 后孤儿 `.lensing` 自动清空且不复生、合并空间纯判定与空间不足保留分片后释放空间续传成功、合并 `正在合并 x%` 到 100% 实时进度与精确哈希、自适应边际增益表、FTP stdin 配置转义与 CR/LF 注入剥离。
- CLI `tests/run_tests.py` **84 → 88**（+4 例）：`--expect-sha256` 先验后处理且删坏文件（坏 `.zip` 不产生、正确哈希 + `--post archive` 成功）、多文件 `--resolve` 带 `--expect-sha256` 在下载前拒绝、解析器代理常驻 worker 复用（`serve --proxy --resolver` 起真进程，两次 `/api/resolve` 返回同 worker PID 且带正确 `LENSING_PROXY` 环境变量）、含引号/反斜杠特殊 FTP 密码经 stdin 完整传输（本地 `ftp_server.py` 记录精确 `PASS` 行且文件哈希一致）。既有 Pair ffmpeg 合并、无 ffmpeg 回退（改用 `LENSING_NO_FFMPEG=1` 确定性触发）、FTP 续传/取消续传、自适应增长等全部通过。

## [1.8.10] - 2026-12-24

**HTTP/2 高上限包：HTTP/2 初始流窗口默认从 64 KiB 提到 1 MiB（高 RTT 链路提速不加连接数），并新增可控多 TCP 连接池（K 个独立 `HttpClient`，`auto` 自适应默认开启 + `--http2-pool` / `--http2-window-kib` 手动档位与窗口配置）。**

### Changed

- **HTTP/2 流窗口 `InitialHttp2StreamWindowSize` 默认提到 1 MiB（`Engine.cs` `CreateClient`）**：此前未设置该属性，使用 .NET 默认 `65535` 字节（约 64 KiB）；模拟 WAN RTT ~40ms 下实测默认窗口单 TCP 多路复用仅约 56 MiB/s、单流约 8.7 MiB/s（5 次中位数）。现默认设为 **1 MiB**（`DownloadOptions.Http2StreamWindowKiB = 1024` 或 CLI `--http2-window-kib <64..32768>`，纯函数 `ResolveHttp2WindowBytes` 自动按 16 KiB 粒度向下对齐并限制在 64–32768 KiB）。该设置**只对 HTTP/2 连接生效**，HTTP/1.1 忽略；同时显式固定 `EnableMultipleHttp2Connections = false`，让每个 `HttpClient` 各自精确维护 1 条 HTTP/2 连接，池大小完全可控（不再依赖服务器 `MaxConcurrentStreams` 决定溢出几条）。

### Added

- **HTTP/2 多 TCP 连接池（`DownloadOptions.Http2PoolSize` 与 `--http2-pool <mode>`）**：针对「HTTPS 协商到 HTTP/2 后 8 个分片流全挤在同一条 TCP 上，一旦 CDN/服务器按单 TCP 限速，多连接加速失效」的问题（实测单 TCP 限速 2 MiB/s 下旧配置 16 MiB 要 7.92s、仅开 `EnableMultipleHttp2Connections` 完全不变）：
  - **模式三档**（`auto` 默认 / `off` 单连接多路复用 / 显式整数 `N`）：CLI `--http2-pool auto|off|N`（`N` 取 `1–16`；非法字符串如 `bogus` 明确报错退出码 1，帮助信息含 `--http2-pool` 与 `--http2-window-kib`）；也可用环境变量 `LENSING_HTTP2_POOL`（`auto`/`off`/`force`/`0`/`1`/整数）覆盖默认。
  - **`auto` 触发条件（纯函数 `ResolveHttp2PoolSize`）**：仅当探测响应确认协商为 **HTTP/2**（`ProbeInfo` 新增 `HttpMajor`，取 `resp.Version.Major`，只有 `== 2` 才允许池 >1；HTTP/1.1、HTTP/3 一律保持单客户端）、目标为 HTTP 地址、**线程数 ≥ 4**、文件大小 **≥ 16 MiB**、**未开启用户整体限速**（`LimitBytesPerSec <= 0`）且**剩余待下分片数 ≥ 4** 时启用；auto 池大小 `K = clamp(threads/2, 2, 4)`（4 线程 → 2 条 TCP，8 线程及以上 → 最多 4 条 TCP，克制成小池不对服务器做 8–64 条 h2 TCP 冲击）。不满足条件时静默保持原有单连接多路复用。
  - **显式指定 `N`（`--http2-pool 2..16`）**：用户明确要求多 TCP 时不再套 auto 的文件大小/限速软限制，但仍受 `min(threads, 16, 剩余分片数)` 封顶（分片数少于 N 时按分片数开，绝不开空连接）；无论 auto 还是显式，遇到非 HTTP/2 服务器一律回落单客户端（HTTP/1.1 原有连接数逻辑完全不变）。
  - **实现方式**：额外创建 `K - 1` 个与主客户端完全同配置的 `CreateClient(o, …, manualRedirect: true)` 实例（独立 `SocketsHttpHandler` 各自池化 1 条 HTTP/2 TCP），worker `workerId` 启动时**固定绑定** `primaryClients[(workerId - 1) % K]` 终身使用该客户端。任务内共享同一个 `CookieContainer` 引用与各请求的手动 `Cookie`/`If-Range`/`If-Range` 强 ETag 校验、1.8.8 手动安全 302 与域隔离、1.8.7 工作窃取与慢连接看门狗（`attemptCts` 只取消单条 HTTP/2 流，不杀同连接上其它流）；镜像仍走独立匿名客户端/无凭据请求。额外客户端由 `ClientListGuard` 在 `DownloadRangeAsync` 退出（含异常/取消/提前返回）时统一 `Dispose`。启用池时输出备注 `HTTP/2 pool: K TCP connections (stream window 1024 KiB)`。GUI/下载管理器走默认 `DownloadOptions` 即自动获得 1 MiB 窗口与 `auto` 池策略（无需改数据库 schema 或 19 语言界面字符串）。

### Tests

- `tests/engine` **77 → 89**（+12 项；`EngineTests.csproj` 引入 `Microsoft.AspNetCore.App` 框架引用以在本机起 **Kestrel HTTPS HTTP/2** 测试服务器，`ListenOptions.Use` TCP 中间件精确统计真实 socket 峰值并发连接数；`LocalH2Server` 支持按单 TCP 连接令牌桶限速、Cookie/If-Range 统计；测试进程内临时生成自签证书并仅通过 `CreateClient` 的 `internal static` 测试钩子 `OnCreateHandlerForTests` 注入**严格 Thumbprint 相等**的信任回调，**绝不写入系统/用户根证书库**）：
  - 纯策略与窗口：默认窗口 1024 KiB（handler 实测 `InitialHttp2StreamWindowSize = 1 MiB`）、自定义 512 KiB 与 100/1 KiB 边界对齐；`ResolveHttp2PoolSize` auto 表（K 值、`threads<4`、`<16 MiB`、限速、`parts<4`、HTTP/1.1/HTTP/3 回落）与显式表（显式 N 绕过软限制、线程/分片封顶、`off`、非 h2 回落）。
  - 端到端真 TLS HTTP/2：auto 精确 **4 TCP** 且哈希一致；`off` 精确 **1 TCP**（单 TCP 限速 4 MiB/s 下 16 MiB 实测 **4.02s**）；**auto 池在单 TCP 限速下实测 1.03s vs 单路 4.02s（3.9× 提速、用时比 0.26）**；显式 `6` 精确 **6 TCP**；显式 `12` 只有 4 个分片时精确封顶 **4 TCP**；多 TCP 池 24 个分片请求全部携带手动 Cookie 与 `If-Range` 且 0 丢失、哈希精确；`--limit` 8 MiB/s 下 auto 保持 1 TCP 且实测 **2.11s**（≈16 MiB ÷ 8 MiB/s）；手动取消池下载 **0.05s** 返回 `Cancelled/130` 且 500ms 后服务器侧活跃 TCP 归零；HTTP/1.1 显式设池也完全不触发（旧 77 项含全部 1.8.6–1.8.9 防线全数保持绿）。
- CLI `tests/run_tests.py` **82 → 84**（+2 例）：`HTTP/2 pool CLI flags + HTTP/1.1 fallback`（`--http2-pool 4/off/auto` 下载哈希精确、`bogus` 明确按参数值错误拒绝而非 unknown option）与 `HTTP/2 window CLI flag + help`（`--help` 含两个新参数、`--http2-window-kib 2048 --http2-pool off` 正常下载哈希精确）。

## [1.8.9] - 2026-12-24

**DASH 修复包：彻底修好 `r="-1"` 静默截断、duration 模式 `$Time$`/`presentationTimeOffset`、`SegmentList` Range 解析与 `SegmentBase` on-demand（sidx），分片改逐次 `ReadAsync` 看门狗流式落盘、实时进度与 ETA，DASH/HLS 统一 `o.Retries` 预算重排重试与 4xx/`Retry-After` 策略。**

### Fixed

- **`SegmentTimeline` `r="-1"` 只下 1 段还报成功（静默截断，`Dash.cs`）**：此前把 `r < 0` 一律当 `0`，MPD 规范里「重复到下一个显式 `<S t>` 或 Period/MPD 结束」的 `r="-1"` 只下载首段。现在严格按边界展开：有后续显式 `t` 的 `<S>` 时展开到下一个 `t` 起点之前（整数向上取整 `(boundary - t + d - 1) / d` 的无溢出写法），最后一个 `<S>` 展开到 `Period@duration`（缺省回退 `MPD@mediaPresentationDuration`）换算的 `timescale` 终点；缺时长且无后续 `t` 时明确报错而非漏下。实测 10 秒双 `<S r="-1">` 用例旧代码只下 2 段报成功，现在精确 5 段哈希一致。
- **`duration` 模式 + `$Time$` 与 `presentationTimeOffset`（`Dash.cs`）**：非 Timeline 分支此前 `hasTime: false` 导致 `$Time$` 原样拼进 URL（实测请求字面 `/t-$Time$.m4s` 全 404），也没处理 `presentationTimeOffset`。现在按时长模式第 `i` 段的媒体时间 `presentationTimeOffset + i * duration`（`timescale` 单位）替换 `$Time$`，`hasTime: true`；段数改用整数向上取整（避免浮点误差多算一段），`startNumber` 同时传给初始化分片模板。
- **`SegmentList` / `SegmentBase` Range 解析（`Dash.cs`）**：
  - `Initialization` 支持 `range="a-b"`（此前只读 `sourceURL`，会把整个 init/媒体文件拉下来拼在所有分片前面）；`sourceURL` 为空时回退该轨 `BaseURL`。
  - `SegmentURL@mediaRange` 接受合法单字节区间 `N-N`（此前 `b > a` 把它拒成不带 Range 拉全文件），非空但格式非法（如 `500-100`）直接报错、**绝不静默去掉 Range 拉整文件**。
  - **新增 `SegmentBase` on-demand（单文件 DASH）支持**：按 `indexRange` 用 Range 请求拉取 `sidx` box（上限 4 MiB，支持 version 0/1 与 64 位 box 大小），解析 `first_offset` 与各 `reference` 的 `referenced_size` 展开精确分片字节区间（嵌套子 `sidx` 明确报不支持），`Initialization` 按其 `range`/`sourceURL` 拉取；只带 `Range` 下载索引与各段，绝不整文件下载。请求带 Range 时严格校验 `206`（或带匹配 `Content-Range` 的 200）、起止偏移与 `Content-Length`，读流字节数不超过预期长度并核对总量，服务器忽略 Range 回 200 整文件时**读响应头即拒绝、零正文下载**。
- **分片「空闲超时」误当「整片总时长限制」掐断活跃流（`Dash.cs`）**：此前一次 `StallAsync` 包住整个 `ReadAsByteArrayAsync`，30 秒传不完的大分片即使每 50ms 都有数据到也会被掐断丢弃重拉，直到重试耗尽失败（`LENSING_STALL_TIMEOUT=1.5` 下 3 秒持续慢流旧代码 3 次尝试全被误杀）。现在与普通 HTTP 分片一致，**每次 `ReadAsync` 单独过 `StallAsync` 空闲看门狗**，直接流式写入 `<目标>.tmp` 再原子 `File.Move` 成正式分片文件，内存不再缓冲整片 `byte[]`，`--limit` 限速也在分片流式循环逐块生效。实测 192 KiB 分片每 0.25s 发 16 KiB（约 3s 传完）在 1.5s 空闲超时下一次请求成功（`hits=1`、耗时 3.2s、哈希一致）。
- **DASH 进度全程百分比空白、进度条不动、`OutputPath` 缺失**：此前 `ProgressPump` 传 `Total=0`、`Fraction=null`，且 `ProgressPump` 自身从不填 `OutputPath`。现在 DASH 在下载前解析两轨分片计划确定总单元数，`Fraction` 实时报告「已完成分片/总单元数」，`Done` 按落盘字节实时累加（失败尝试回滚已计字节）并据已完成单元估算 `Total` 以提供真实剩余时间 `Eta` 与 `Speed`；`ProgressPump` 新增可选 `outputPath` 参数，DASH/HLS 每次进度上报都带 `OutputPath`。实测慢分片下载中多次采样到 `0 < Fraction < 1`、`Speed > 0`、`OutputPath` 非空。
- **DASH/HLS 分片状态码、`--retries` 预算与重排补拉（`Hls.cs` 共享实现）**：
  - 状态码统一：429/503 抛带 `ParseRetryAfter` 的 `RetryAfterException`（退避优先用 `Retry-After`，50ms–120s）；4xx（除 408）抛 `FatalHttpException` **立即失败不重试**（404 不再重试 4 次）；408/5xx/断流/超时按瞬时故障重试，退避 `min(8000, 400*attempt) + 0–149ms` 抖动避免多 worker 惊群；本地磁盘写入/改名失败抛 `DiskWriteException` 立即失败不耗网络重试。
  - **HLS 真正遵守 `o.Retries`**：此前写死 `attempt <= 3`（恒 4 次尝试且最后一次失败后还多睡 1.4s，完全无视 `o.Retries`）。现在 DASH/HLS 每个分片共享严格 `o.Retries + 1` 次总尝试预算。
  - **失败分片排回队尾而非立刻取消整轨**：瞬时失败且预算未用完的分片带退避后重新入队到**队尾**，让健康分片先下载（实测 1 连接下请求顺序为 `seg0, seg1(失败), seg2, seg3, seg1(重试)...`），避免一个坏分片阻塞或拖死正常分片；预算真正耗尽才标记失败并取消剩余队列，404/磁盘错误/Range 被拒立即中止。每次重排计数结束后统一打印 `deferred retry pass` 提示。
  - **HLS Range 不校验 206**：此前 `#EXT-X-BYTERANGE` 或 `EXT-X-MAP BYTERANGE` 带 `Range` 却不看状态码，服务器忽略 Range 回 200 会先整个读进内存再报长度不符并重试 4 次。现在响应头阶段即校验 `206` + `Content-Range` 匹配（兼容带精确 `Content-Range` 的 200），不符合立即 `FatalHttpException` 中止（实测 256 KiB 文件 `Range: bytes=0-65535` 被回 200 时服务器只收到 1 次请求、客户端立即报错）。
  - **HLS 分片不再整片进内存**：未加密分片直接流式写 `.tmp` 再改名；AES-128 分片先把密文流式落临时文件、再在本地经 `CryptoStream` 文件到文件流式解密成明文 `.bin`（内存只保留 64 KiB 缓冲），AES 密钥用 `SemaphoreSlim` 串行首拉并缓存 16 字节结果（同一密钥并发分片不重复下载）。
- **DASH sidecar 续传与缓存可靠性（`Dash.cs`、`Engine.cs`、`DownloadManager.cs`）**：
  - `index.txt` 读取加异常容错（读取失败/损坏视为不匹配安全重建，HLS `index.txt` 同样加固）；开启缓存时清理残留 `*.tmp`。
  - **指纹规则修正**：旧指纹含完整 `o.Url`（带签名 query，链接一刷新缓存全废）却不含分段 Range 列表（分段范围变了仍复用旧分片）。新指纹（SHA-256）只含 `RepId`、init 与每个分片的 `AbsolutePath`（不含 query）、`Offset`、`Length`——链接刷新只换 token 参数时可继续复用已完成分片（实测 `?tok=AAA` 部分失败后换 `?tok=BBB` 续传，已完成分片 0 次重下），而分段 `mediaRange` 变化立即失效重建。
  - **续传分片长度校验**：有 Range 的分片与 init 核对预期 `Length`；`SegmentTemplate` 等无预知长度分片在 sidecar 追加写 `sizes.txt`（分片改名完成后记录实际字节数），续传发现文件大小与记录不符（如异常截断成 10 字节）自动重下，不再把残片拼进成品。
  - **init 先拉先校验**：在媒体分片 worker 启动前完成 init 下载并核对长度，init 地址错误立即失败不白下整轨分片。
  - **输出名预留与收尾清理**：DASH 改用与 HTTP/HLS 一致的 `ReserveOutput`/`ReleaseOutput`（`OutputTaken` 纳入 `.lensing-dash` 目录），修复两个同输出路径 DASH 并发任务共用 `.lensing-dash` / `.tmp` 互相删除覆盖报错的问题；`.assembling` 失败/取消即删；拼接用 `CopyHashedAsync` 边写边算 SHA-256，单轨与未走 ffmpeg 重封装的回退直接复用拼接哈希，去掉完成后 `HashFile` 二次整盘读取（仅 ffmpeg 重新封装出的成品需对成品算一次哈希）。
  - `DownloadManager.CleanupTemps` 补齐 DASH 的 `.lensing-dash`、`.video.mp4.lensing-dash`、`.audio.m4a.lensing-dash` 目录及 `.video.mp4`/`.audio.m4a`/`.assembling`/`.source.ts` 临时文件清理（仅取消/移除时调用，暂停保留续传缓存）。
- **HLS `Speed` 与进度实时性**：`bytes` 改为分片落盘块实时累加（失败尝试回滚），慢分片下载中途 `Done`/`Speed` 持续刷新而非整片完成才跳变，`Total` 按已完成分片均值估算提供 `Eta`；`!o.Force` 真重下与完成拼接内联 SHA-256 此前版本已具备，保持不变。

### Tests

- `tests/engine` **55 → 77**（+22 项；`TestServer` 新增通用 `Files`/`Rules` 故障与慢流注入、`PathHits`/`FullGetPaths`/`RecordedRanges`/`RequestLog` 记录）：覆盖 `r="-1"` 到 Period 末与到下一个 `S@t`、`$Time$`+PTO、`Initialization@range` 与单字节 `N-N`、非法 `mediaRange` 零请求拒绝、`SegmentBase` sidx 只拉区间、下载中 `Fraction`/`Speed`/`OutputPath`、404 1 次快失败、429 按 `Retry-After` 等待、队尾重排交错顺序与精确 3 次预算、query token 刷新续传零重下已完成分片、截断缓存按 `sizes.txt` 重下、Range 变更指纹失效、并发同名 `ReserveOutput` 隔离；HLS `o.Retries` 0/2 精确 1/3 GET、404 快失败、Range 忽略回 200 拒绝且 1 次请求、正常 206 `BYTERANGE` 正例、慢分片实时 `Speed`、队尾重排恢复、`CleanupTemps` 取消清/暂停留。
- CLI `tests/run_tests.py` **76 → 82**（+6 例，独立 `QuietServer` 夹具）：`r="-1"` 双 `<S>` 边界展开、duration `$Time$`+PTO、SegmentList init/单字节 range、`SegmentBase` sidx 端到端、持续 0.25s 间隔慢流不被 1.5s 空闲超时误杀（实测 `hits=1`、约 3.2s 成功、哈希一致）、DASH/HLS 状态码与 `--retries`/`Retry-After` 端到端预算核验。本地开发构建三套全绿：CLI 82/82、engine 77/77、state 141/141。

## [1.8.8] - 2026-12-24

**302 与非 Range 底线：手动跟随跳转严格防止跨域泄露 Cookie/Authorization，分片直连最终直链减少重复跳转，不支持 Range 的单流下载支持 `--retries` 自动重试与流内哈希。**

### Fixed

- **302 跨域跳转泄露手动 Cookie / 凭据（`Engine.cs` 新增 `SendWithRedirectsAsync`）**：此前 `SocketsHttpHandler` 开 `AllowAutoRedirect=true` 自动跳转，`UseCookies=false` 时手动塞进请求头的 `Cookie` 在跨主机 302 后不会剥离（体检实测 302 跨域后 18/18 请求把会话 Cookie 带给目标主机）。现在探测、分片与单流请求统一走手动安全跳转器（跟随 301/302/303/307/308，上限 10 跳，拒绝 `file:`/`ftp:` 等非 http/https 跳转）：
  - 手动 `Cookie`、`Authorization`（含自定义 `Headers` 中的 `Authorization`/`Proxy-Authorization`）以及 URL 内嵌 `user:pass` **只发往与原始 URL 同主机（Host 忽略大小写相等）的地址**，跨主机跳自动剥离；
  - 各跳 `Set-Cookie` 由共享 `CookieContainer` 按 RFC 域/路径/有效期规则收集与匹配发送（`CookieContainer` 内部校验 Domain 归属，原域 Cookie 不会被带到其它域），与手动 Cookie 合并为一个干净的 `Cookie` 头；
  - `--user` 的 Basic/Digest/NTLM 凭据在手动跳转模式下通过 `CredentialCache` 只绑定到原始源站 URI（`PreAuthenticate=false`，保留源站 401 质询登录能力，跨域跳绝不携带）；`CreateClient` 新增可选 `manualRedirect` 参数（默认 `false`，HLS/DASH/FTP/镜像预检等其它调用行为不变）；
  - 跳转链整体纳入各调用点的 `StallAsync` 超时看门狗，`Range` 与 `If-Range` 在每一跳保留；镜像请求仍一律匿名（镜像自身的跳转也不带主站 Cookie/凭据）。

### Changed

- **分片直连探测到的最终 URL（`probe.FinalUrl`）**：此前分片请求一律使用入口地址 `o.Url`，遇到「短链 → 302 → CDN 签名直链」时每个分片都会重走一遍源站 302 跳转（实测 9 个请求 9 次打源站跳转地址）。现在分片的基础主源地址使用探测得到的最终 URL（未跳转时即 `o.Url` 本身），分片请求直达最终落地地址；**若 `FinalUrl` 与 `o.Url` 不同且主源重试过仍未下成，主源重试自动回退 `o.Url` 再试**，避免签名最终直链中途失效卡死。主源判定改为按主源序号（`src == 0`）而非字符串比较 URL。无强校验器续传的字节抽样请求同样走安全跳转器并共享 CookieContainer，也直连最终地址。`If-Range` 与 206 响应强 ETag 一致性校验（1.8.6 防线）在所有主源请求上保持不变。
- **不支持 Range（含 chunked 未知长度）的单流回退支持 `--retries` 自动重试与流内哈希**：旧版 `DownloadWholeAsync` 无重试循环——`--retries 5` 下断流一次也直接失败（`rc=5`），408/429 也直接按致命 4xx 报错，完成后还要 `HashFile` 把成品临时文件整盘再读一遍。现在：
  - 加入任务内有界重试循环：`--retries N` 严格对应首发 1 次 + 重试 N 次（共 N+1 次完整请求；不支持 Range 时协议上无法字节级续传，每次重试从第 0 字节重写 `whole.bin`，提示文案明确 `no byte-level resume`）。断流、空闲读取超时、5xx、408、429/503 均触发重试且尊重 `Retry-After`；404 等 4xx 与本地磁盘写入错误立即失败不重试；用户取消立即退出。完成后校验实际写入文件字节数与 `Content-Length`（已知长度时）一致再交付，半成品绝不会当成功交付。
  - 写盘同时通过 `SHA256.TransformBlock` 流内计算哈希，去掉完成后的 `HashFile` 二次整盘读取。

### Tests

- `tests/engine` **48 → 55**（新增 7 项检查；`TestServer` 支持自定义监听 host 以 `127.0.0.1` 第二实例与原 `localhost` 构成真跨主机）：跨主机 302 下载哈希精确、目标主机 0 条手动 Cookie/Authorization 泄露、分片直连 FinalUrl 使源站 302 命中 ≤3（实测仅 1 次）而目标分片请求充足；非 Range 断流在 `--retries 2` 下重试成功且内联哈希与文件大小精确（精确 2 次 GET）、持续断流在 `--retries 2` 下精确 3 次 GET 后失败、非 Range 429 遵守 `Retry-After` 后重试成功。
- CLI `tests/run_tests.py` **74 → 76**（新增 2 例）：`302 cookie scope + FinalUrl direct parts`（双 Python 服务器不同 Host：跨主机手动 Cookie 与自定义 `Authorization` 头零泄露、FinalUrl 直连减少源站 302；同主机保留手动 Cookie 且合并继承各跳 `Set-Cookie`、分片不重复打跳转地址）与 `no-Range single-stream retries (--retries)`（忽略 Range 恒回 200 的服务器首请求断流：`--retries 2` 恢复成功且打印的内联 SHA-256 与源一致、精确 2 次请求；持续断流下 `--retries 0`/`2` 分别精确 1/3 次请求后失败）。

## [1.8.7] - 2026-12-24

**提速专项：浏览器扩展默认改为自动分片（含老用户默认 1 MiB 设置一次性迁移），引擎支持空闲连接真·工作窃取与自研慢连接看门狗，`-t 1` 不再自拆碎片。**

### Changed

- **浏览器扩展默认自动分片（`background.js`、`popup.js`、`popup.html`、新增 `chunk_setting.js`）**：此前扩展弹窗分片下拉框只有 `512 KiB / 1 MiB / 2 MiB` 且默认 `1024`，弹窗、右键菜单、下载接管、嗅探发送等所有入口都固定发 `chunk=1024`，绕过了引擎自动分片（实测同文件同 TTFB 下 1 MiB 固定片比自动片慢 3.2 倍、请求多 7 倍，6 GB 文件约产生 6,144 个分片文件与数千次请求）。现在弹窗新增默认选中的「自动」选项（`value="0"`），所有入口在默认情况下发送 `chunk=0` 由引擎按文件大小与连接数自动分片。保留固定 512 KiB / 1 MiB / 2 MiB 手动选项。

### Added

- **空闲 worker 真·工作窃取（`Engine.cs`）**：工作队列见底但仍有其它 worker 在爬慢分片时，空闲 worker 不再立即退出，而是在锁内认领剩余字节最大的可窃取在途分片的**后半段**（独立新分片文件 `part-NNN.bin`，原分片 `End` 通过原子写收缩到新边界，原 worker 每轮读取前重算当前 `part.Length` 并在新边界干净停下，绝不会两个连接写同一文件或产生重叠/空洞区间）。有最小可切剩余阈值（避免小片碎切）与总分片数/窃取次数上限；合并仍按 `Start` 排序拼接、各分片写盘前仍受 `If-Range` 与 206 ETag 校验保护。分片边界与已下游标在同一把分片锁 `part.Sync` 内对齐，写盘前先原子预留本次确切写入字节数、窃取方只按已预留游标收缩（下完立即标记 `Finished` 防收尾窗口误切）；合并前校验分片总长 == 文件总长，且严格按每个 `part.Length` 限长读取（多不读、不足报错，绝不静默拼错）。
- **自研慢连接看门狗（`SlowConnWatchdog` + `ShouldPreemptSlowConnection`，不依赖第三方代码）**：按周期（默认 2s，可用环境变量微调）统计活跃连接的滑窗速度与当前分片剩余量，对明显掉队的连接只取消**该连接自己的请求令牌**，从已落盘字节偏移 `part.Start + have` 断点重连（已写盘字节与进度计数原样保留，不消耗失败重试预算，仍带 `If-Range`）。保护规则：
  - 连接太年轻（默认 `<15s`，进入最后 15% 收尾阶段放宽到 `<6s`）或分片剩余太小（默认 `<1 MiB`）不动作；
  - **整体限速保护**：有其它对照连接时，只有同伴速度中位数健康（≥2 倍下限且 ≥2.5 倍候选速度）且候选明显更慢时才判定掉队；同伴也一起变慢时不盲目重连；
  - 只剩最后一条尾巴连接时，仅当速度低于绝对下限（默认 32 KiB/s）才尝试断点重连碰运气；
  - 每片预抢占次数上限（默认 3 次）、冷却时间（默认 10s）、单轮最多掐断数（默认 2 条）与代码层硬上限多重兜底；**用户主动设置限速（`LimitBytesPerSec > 0`）时看门狗完全关闭**。完成备注输出 `Slow watchdog: preempted N slow connection(s)`。

### Fixed

- **`-t 1` 单连接不再自拆**：原有动态细分在 `work.Count == 0` 时对 `-t 1` 也会不断对半拆自己的片（实测 `-t 1` 打出 `Dynamic split: +7`），零并行收益纯制造碎片。现在动态细分与窃取只在多连接（或自适应会增长连接）时启用。
- **`SaveState` 移出工作锁并采用 WAL 落盘顺序防孤儿分片文件**：原先拆分时在 `workLock` 内直接序列化并写 `state.json` 会阻塞所有进出队 worker；现在锁内只复制独立快照、锁外用专用保存锁串行写盘。布局变更（拆片/窃取新增分片）先强制落盘 `state.json` 快照（WAL，不走节流跳过）再让 worker 创建新分片文件，避免崩溃/取消后磁盘残留 `state.json` 未记录的孤儿分片文件；新拆/窃取分片文件名同时带随机后缀不复用序号，续传启动时还会删除不在 `state.Parts` 中的孤儿 `part-*.bin`，从根上杜绝新分片误把孤儿旧字节当成自己的前缀续写。
- **扩展弹窗 `0` 值被吞**：原 `popup.js` 的 `Number($("chunk").value) || undefined` 会把合法值 `0`（自动）当成假值变成 `undefined`；改用统一的 `parseChunkKiB` 显式解析，四处直接 `p.set("chunk", ...)` 也统一走规范值。

### Migration

- **老用户分片设置一次性迁移**：`chrome.storage.sync` 里存了旧默认值 `chunkKiB: 1024` 的用户（无论是打开弹窗、右键下载还是后台接管触发 `getSettings()`），首次读取时自动迁移为 `0`（自动）并写入 `chunkSettingVersion: 2` 标记持久化；迁移幂等，**迁移完成后用户再手动改选 1 MiB（1024）会保留不再被覆盖**，原先显式选过 512 / 2048 KiB 等非默认值的设置也原样保留。`chunk_setting.js` 已加入 CRX 与商店 zip 的打包文件清单。

### Tests

- 新增 `tests/ext_chunk_setting_test.cjs`（在 Node `vm` 沙箱中以内存 `chrome.storage.sync` 与记录型 `fetch` 执行**真实 `background.js`** 和 `chunk_setting.js`）：验证 `parseChunkKiB` 边界、旧 1024→0 迁移、迁移幂等、非默认旧值 512 保留、迁移后显式再选 1024 不被覆盖、真实 `sendDownload()` 默认发 `chunk=0` 且显式 1024 发 `chunk=1024`、弹窗有 `value="0"` 选项且无 `|| undefined` 写法。CI 语法检查加入 `node --check browser-extension/chunk_setting.js`。
- CLI `tests/run_tests.py` **73 → 74**（新增调用上述 Node 行为测试的端到端包装用例，本机 Node 或 CI 自带 Node 均可运行）。
- `tests/engine` **37 → 48**（新增 11 项检查）：空闲工作窃取把受控慢片尾段显著缩短且合并哈希/大小精确（实测同场景旧代码 ~17.2s → 新代码 ~4.2s）；`-t 1` 不出现 `Dynamic split`/`Work steal` 分片记录；16 KiB/s 连续滴流在旧代码 20s 超时取消（只收到 ~300 KB）而新代码由看门狗掐断重连后 ~2–3s 完成且哈希精确、只重发少量慢流字节；用户限速时不触发看门狗、续传不采用磁盘孤儿分片文件字节（手工植入孤儿文件确定性测试）；`ShouldPreemptSlowConnection` 正例、整体限速保护、健康/过新/小剩余跳过、次数预算 4 组纯判定规则。

## [1.8.6] - 2026-12-23

**正确性底线修复：杜绝下载中途换文件拼出坏文件，`--force` 真正重下，无强校验器改为抽样比对续传，收紧重试与并发降级边界，补齐内置网盘文件窗口的直链过期重取与云盘副本清理。**

### Fixed

- **下载中途远端换同尺寸文件不再拼出混合坏文件（`Engine.cs`）**：此前只有续传分片（`have > 0`）带 `If-Range` 且只认强 ETag，`206` 响应从不核对响应 ETag——远端中途换成同尺寸新文件时，新分片照拿新字节并合并报成功。现在所有主源分片请求（含 `have == 0` 新分片）都带 `If-Range`（强 ETag 优先，否则 Last-Modified 日期）；主源响应带强 ETag 且与探测不一致、或主源带 `If-Range` 的分片请求收到整文件 `200`（非伪装分段）时立即中止整轮，以退出码 2 报错并提示用 `--force` 重下，**绝不进入合并**。镜像源仍不带 `If-Range`、不比对主源 ETag（镜像内容在预检阶段已按大小与抽样哈希校验）。
- **`--force`（`-f`）真正丢弃旧分片从零重下**：HTTP `compatible` 加入 `!o.Force`，HLS 缓存 `resume` 同样加入 `!o.Force`，DASH `.lensing-dash` sidecar 在 `-f` 下清空重建（同时补上 `index.txt` 存在性判断，目录在但索引缺失时不再抛 `FileNotFoundException`）。此前 `-f` 在 ETag 不变时会照样打印 `Resume:` 接着旧分片下。
- **无强校验器续传改为抽样字节比对（不再直接清零）**：无匹配的强 ETag 且无匹配的 Last-Modified（包括只有弱 ETag `W/...`、或完全不带校验头）时，不再直接把已下分片删掉重下；改为从非空分片均匀抽取最多 8 个区间（每段最多 64 KiB）与主站当前字节做 SHA-256 比对，全部一致才复用并正常 `Resume:`，不一致或取样失败才清空重下；`-f` 不做抽样复用。同地址 Last-Modified/强 ETag 明确变化仍在续传前拒绝（退出码 2）。
- **重试次数与边界修正**：修正退出条件多算一次（此前 `--retries 0` 无镜像实际发 2 次请求、`--retries 2` 发 4 次）；现在无实质进展且不计镜像 failover 预算时 `--retries N` 严格为首发 1 次 + 重试 N 次（共 N+1 次请求）。「有进展就清零重试计数」改为只有**实质进展**（本次新写入 ≥64 KiB，或 ≥ 本次剩余区间的 1/4，或已把分片下完）才重置，服务器每次只发几字节就断开的滴流连接不再能无限重试挂住任务；429/503 的 `Retry-After` 优先于进展快速重试；416 与本地磁盘写入失败（磁盘满/权限等）不再当网络错误退避重试，直接快速失败。
- **并发降级误伤与参数/耗时污染修正**：`IsConcurrencyRejected` 不再把所有 `SocketException`、所有非 Fatal `HttpRequestException`（含 DNS 失败、端口拒连）和宽泛的「响应」字样判成限并发；现在只对 429/503（`RetryAfterException`）、连接重置/中止（`ConnectionReset`/`ConnectionAborted`）与明确的连接提前结束文案判为可尝试降并发。`ServerBusyException` 降级递归前临时改线程数、完成后在 `finally` 恢复调用方的 `Threads/ThreadsMin/ThreadsMax`；`Seconds` 用外层 `Stopwatch` 累计全部轮次耗时（此前只算最后一轮，导致最终平均速度虚高）。
- **内置「网盘文件」窗口发起的下载支持 403 自动重取直链（`CloudFilesWindow.xaml.cs`、`DownloadManager.cs`、`PanServices.cs`）**：此前从该窗口点下载建任务时漏传刷新所需字段，直链过期 403 只能失败。现在建任务写入 `ResolveUrl`（对应网盘服务主页，供 `PanServices.Of` 识别服务商与读取已存 Cookie）、`ResolveCookie`、以及持久化在既有 `Pending` 字段中的 `cloudfile|<service>|<fileId>` 标记（不改数据库 schema、不需要改仓库外的解析器脚本）；403 重解析遇到该标记时调用 `Resolver.CloudDirectAsync` 按原服务与文件 ID 重取直链（不重新转存），非空 `AudioUrl` 才覆盖旧值防呆。附注更正：核对私有解析器 `resolve.py` 后确认 `cloud_direct` 直接读取用户云盘已有文件、本身**不创建临时转存副本**（`Cleanup` 为空），因此这类任务原本不存在「临时转存副本残留」问题，体检报告中那一条推测以此更正为准；真正缺的是 403 直链自动重取，本版已补齐。
- **「清除已完成」补做云盘临时副本清理（`DownloadManager.cs`）**：`ClearFinished` 移除 `Cancelled`（以及 `Cleanup` 尚未清掉的 `Done`）任务前补调 `ScheduleCleanup`，避免取消过的网盘分享任务在清除列表后把临时转存副本留在网盘里。
- **压缩后处理兜底只打包输入文件本身（`PostProcess.cs`）**：`MakeZip` 在 `tar.exe` 不可用/失败或设置 `LENSING_NO_TAR=1` 时，不再调用 `ZipFile.CreateFromDirectory` 把整个下载目录压进 zip，改用 `ZipFile.Open` + `CreateEntryFromFile` 只写输入文件这一个条目，并在失败时删除半截 zip。

### Tests

- `tests/run_tests.py` **69 → 73**：`test_resume_validator` 扩展为「有校验器拒绝变更 + 无校验器对一致内容抽样复用且不重拉旧字节 + 对同尺寸新内容抽样拒绝拼接 + 弱 ETag 抽样续传」；新增 4 例：`--force` 在 ETag 不变时丢弃残留（HTTP 不出现 `Resume:`、HLS 重拉全部切片）、下载中途换同尺寸新 ETag 文件（`206` 带新 ETag）退出码 2 且不产成品、`--retries 0/2` 精确请求次数（1 / 3 次）、`LENSING_NO_TAR=1` 强制走压缩兜底时 zip 只含输入文件不含目录里的干扰文件。
- `tests/engine` **22 → 37**：编译真实 `DownloadManager.cs` / `Categories.cs` / `PanServices.cs` 替换对应测试桩，新增 15 项检查覆盖中途换文件（206 新 ETag 与 If-Range 200）拒绝合并、`--retries` 精确次数、滴流进展不无限重置重试、`IsConcurrencyRejected` 对 DNS/拒连不误判、限并发 503 降级恢复 `o.Threads` 且 `Seconds` 累计、zip 兜底与默认路径只含输入文件、真实 `DownloadManager` 的 cloudfile 403 `cloud_direct` 重取与 `ClearFinished` 清理取消任务云盘副本。
- `tests/state` **137 → 141**：`PanServices.cs` 纳入编译，新增 4 项检查（`cloudfile|` 标记、`ResolveUrl`、`ResolveCookie`、`Cleanup` 经 `TaskStore` 持久化往返一致；六家网盘服务主页 URL 被 `PanServices.Of` 正确识别）。

## [1.8.5] - 2026-12-22

**补丁：下载中的百分比不再四舍五入成 100%。**

### Fixed

- **99.5%+ 提前显示 100%（`Infrastructure.cs`）**：`PercentText` 原用 `{Percent:0}` 四舍五入，下载到 99.5% 以上（如 99.97%，界面已是 6.00 GB / 6.00 GB、仍在写最后几 MB）时显示成 100%，看起来像已完成。现在改为向下取整，且只有 `State=Done` 才显示 100%；下载中最多显示 99%（`Done==Total` 但仍在收尾/合并时也显示 99%）。

### Tests

- `tests/state` 134 → 137：99.6% 运行中显示 99%、运行中 `Done==Total` 仍显示 99%、只有 `Done` 状态才显示 100%。

## [1.8.4] - 2026-12-21

**补丁：任务列表百分比实时刷新（修复进度数字停在旧值）。**

### Fixed

- **百分比文字不随进度刷新（`Infrastructure.cs`）**：`TaskItem.Done` / `Total` 更新时未触发 `PercentText` 变更通知，任务列表右侧百分比只在状态切换（开始/暂停/完成）时刷新一次；续传或刷新直链后大小、速度、ETA 都在变，百分比却停在最初的 2%/3%。现在 `Done`、`Total` 变化也会刷新 `PercentText`。

### Tests

- `tests/state` 132 → 134：进度/总大小更新会触发 `PercentText`、`Percent` 变更通知且数值正确。

## [1.8.3] - 2026-12-21

**补丁：直链过期自动刷新的错误提示与网盘临时副本回收（配合解析器复用已转存副本，避免“空间不足”导致刷新失败）。**

### Fixed

- **重新解析失败原因可见（`DownloadManager.cs`）**：403 触发自动重新解析但失败时（例如迅雷云盘空间不足、登录过期），不再只显示最初的「无法获取链接（HTTP 403）」，而是追加「直链刷新失败：<解析器原因>」；异常同样写入该原因并记日志。
- **临时转存副本回收**：重新解析得到的新副本替换旧副本时，异步调用解析器 cleanup 删除旧副本；移除任务时也会异步清理解析器在网盘里保留的临时副本（成功完成时仍按原逻辑清理），避免多个孤儿副本占满网盘空间。
- **配套解析器（本地 `resolvers/resolve.py`，不随公开仓库发布）**：迅雷云盘重新解析时优先复用 `cleanup` 指向的已转存副本直接换取新直链（`xunlei_user_file`，必要时重命名别名），不再重复转存，因此云盘空间已满时也能刷新过期直链。

## [1.8.2] - 2026-12-21

**补丁：下载凭据隔离——不再把网盘解析器的登录态 JSON（含 token）当作 Cookie 头发给下载服务器或存库。**

### Fixed

- **Cookie 头只带内层 cookie（`Infrastructure.cs` / `DownloadManager.cs` / `AddWindow.xaml.cs`）**：网盘解析器（如迅雷）的登录态可能是 `{"cookie":"…","authorization":"…","refresh_token":"…"}` JSON；此前用解析结果建任务时会把整段 JSON 作为任务 Cookie 保存，并在请求里作为 `Cookie:` 头发给 `vod*.xunlei.com` 等下载服务器。现在新增 `Secret.CookieForHeader`，在任务创建、加载、保存与引擎发包前统一只提取内层 `cookie`（没有 `cookie` 字段则发空，不发送任何 token）；重新解析仍使用 DPAPI 保护的 `ResolveCookie`，不影响 403 自动换链。已保存的旧任务在下次加载/保存时自动清洗。

### Tests

- `tests/state` 131 → 132：解析器 JSON 凭据只提取内层 cookie（纯 cookie 原样通过，只有 authorization 的 JSON 返回空）。

## [1.8.1] - 2026-12-21

**补丁：修复迅雷云盘等限制并发连接的服务器上大文件下载失败（HTTP 503 / 连接被重置），并让错误信息可读。**

### Fixed

- **并发受限自动降级（`Engine.cs`）**：分片下载因 503/429、`HttpRequestException`、连接重置或提前断开（例如 `An error occurred while sending the request.`、`The response ended prematurely.`）耗尽重试时不再直接失败，而是把连接数减半（如 8→4→2→1）并从已有分片断点续传重试；每轮输出 `Server refused concurrent connections (...); retrying with N connections` 备注，成功后的任务备注也保留该说明。
- **探测重试**：下载前的 Range 探测遇到短暂 503/429/5xx 或连接错误（例如上一轮并发连接刚被服务器断开）会自动退避重试（0.5/1/1.5/2 秒），不再直接报“无法获取链接”。
- **错误信息**：分片/任务失败保留完整异常链（外层说明 + 内层网络原因）；HTTP 503/429 追加“服务器暂时不可用或限制了请求频率/并发连接；可稍后重试或减少连接数”，不再只显示裸状态码或通用发送失败。

### Tests

- `tests/range_server.py` 新增 `max_inflight_reject`、`reject_close`、`always_503` 故障模式。
- CLI 68 → 69：`connection fallback on 503 / reset`（限 2 并发服务器上 503 与直接断连两种模式都自动降到 2 连接并从分片续传完成、哈希一致；持久 503 单连接退出码 5，错误含 HTTP 503 与并发提示）。

## [1.8.0] - 2026-12-19

**功能版本（P0 四项 + P1 四项，补齐与 TurboFetch / IDM 对比发现的差距）：连接上限 64、自动分类归档、媒体自动转 MP4、yt-dlp 一键安装与原生运行器、模型仓库下载、计划任务、精简安装包、扩展媒体批量勾选。**

### Added — P0

- **连接上限 32 → 64**：新增 `DownloadLimits`（1–64，默认 8）统一 CLI / API / 桌面 / 设置 / 旧任务导入；HLS/DASH 分片并发与客户端连接上限同步放宽。
- **自动分类归档**：设置 →「自动分类」（`AutoCategorize` / `CategoryRules`，默认关闭）；完成后按扩展名或来源域名（`*.example.com` 含子域名）移入下载目录下的分类子目录，默认规则 Video / Audio / Programs / Archives / Documents / Images，可自定义「文件夹: 规则1, 规则2…」；重名自动 `名称 (1)` 不覆盖；下载后处理产物落在同一分类目录；任务路径与 SQLite 同步；CLI 独立下载不参与。
- **媒体自动转 MP4**：设置 →「行为」或新建下载逐任务勾选（`FinalizeMedia` 三态）+ CLI `--finalize-mp4`；HLS `.ts` 与非 MP4 视频容器用 ffmpeg 无损换封装为 MP4（`-map 0 -c copy -movflags +faststart`），更新输出路径 / 大小 / SHA-256 并删除原文件；失败或缺少 ffmpeg 时保留原文件并在任务备注提示；HLS 显式 `-o x.mp4 --finalize-mp4` 先写 `.source.ts` 再换封装，不再把 TS 字节塞进 `.mp4`。
- **yt-dlp 体验加固**：设置 →「连接」自动检测 yt-dlp（`LENSING_YTDLP` → 程序目录 `extractors\yt-dlp.exe` → PATH → `py -3 -m yt_dlp` → `python -m yt_dlp`）并可一键安装 / 更新官方 `yt-dlp.exe`（先 `--version` 校验再原子替换，失败保留旧版）；新增不依赖 Python 的 `YtDlp.cs` 原生运行器；常见失败给出中文提示（不支持链接 / 登录或人机验证 / 视频不可用 / 区域限制 / 403 / 网络代理）；CLI `lensing extractor [status|install]`；`extractors\ytdlp.py` 优先使用程序目录的 exe。

### Added — P1

- **模型仓库下载**：HuggingFace（官方 API 失败自动改用 `hf-mirror.com` 列出，下载时两基址互为主备，可带 `/tree/<rev>`）与 ModelScope（`/models/<owner>/<repo>`）链接列出文件、多选批量入队并保留仓库子目录；HF LFS（`lfs.oid`）与 ModelScope（`Sha256`）按期望 SHA-256 校验（不符删除坏文件，CLI 退出码 3 / 任务失败）；引擎兼容 ModelScope 的 `200 + Content-Range` 分段响应（可多连接 / 续传）；CLI `lensing repo <url> [--download] [--only <substr>] [--dir] [--threads] [-f]`；测试/自建镜像可用 `LENSING_HF_ENDPOINT` / `LENSING_HF_MIRROR` / `LENSING_MS_ENDPOINT` 覆盖。
- **计划任务**：新建下载 → 高级选项「计划开始」+「重复间隔（分钟，0=不重复）」；到点自动开始（应用未运行时下次启动补跑），完成后按间隔自动再次排队并覆盖旧文件（周期重同步）；`StartAt` / `RepeatMinutes` 随任务存入 SQLite，重启保留；API `/api/download` 支持 `start_at`（Unix 秒或时间字符串）与 `repeat`（分钟，可为小数）。
- **精简安装包**：新增可选 `Lensing-<ver>-setup-lite.exe`（本地构建约 5.3 MB；含框架依赖版 GUI 与 CLI，需 .NET 10 Desktop Runtime，约 55 MB）；安装器检测运行时（注册表 / `C:\Program Files\dotnet` / `DOTNET_ROOT`），缺失时提示并打开微软官方下载页；与完整版共用 AppId / 安装目录 / 数据，可随时用完整版覆盖升级；CI 同时构建两套安装包并各跑一次冒烟，Release 增加第 5 个资产。
- **扩展媒体批量勾选**：弹窗「页面媒体」每条与「视频 + 音频合并下载」配对项前增加复选框（默认全选、1.5 秒刷新后保留；配对项已勾选时跳过其视频/音频单轨避免重复），「下载勾选 (n)」一次批量提交（单次最多 50 项）；CI 增加 `node --check` 检查扩展脚本。

### Fixed — 发布前两轮排 bug

- 自适应连接 `--threads-min/--threads-max` 起步连接数误用 `-t` 默认值（8），提示“1 -> 8”不实；`min == max` 也会回落到 8。现从 ThreadsMin 起步、按进展逐路增加；计划行显示真实起步数；README 去掉不存在的“骤降回退”。
- 无界面 `serve` 下 `Progress<T>` 回调乱序迟到时，会把自动分类 / 转 MP4 后同步好的 `OutputPath` 覆盖回旧路径；任务非 Running 时丢弃进度事件。
- 仅注释 / 空行的分类规则误报第 1 行格式错；现在按空规则使用内置默认规则。状态库不可用回退 `Lensing.ini` 时多行 `categoryRules` 被写坏；现在 `\n` 转义并在读回时还原。
- 取消尚未到点的计划任务后会被调度器再次唤醒；取消时清空 `StartAt`（测试覆盖）。
- 测试稳健性：调度用例改为用「下次计划」时间戳变化判定第二次运行。

### Tests / Docs

- CLI 68 用例（新增：yt-dlp 原生提取与失败提示、yt-dlp 状态/安装/更新、模型仓库 HF+镜像+ModelScope、计划任务 `start_at`+`repeat`）、`tests/engine` 22 项、`tests/state` 131 项（新增：连接上限 64、自动分类规则/移动/ini 转义、媒体转 MP4 开关/任务字段/期望 SHA-256/计划字段往返）；`smoke_gui.py` 覆盖自动分类、完整版与精简版安装包；`tests/range_server.py` 增加 `routes`、`range_status_200`、`exact_inflight`。
- README 增补 1.8.0 功能行、「模型仓库下载」章节、CLI 示例与测试表；校正下载后处理说明（WPF 界面无后处理勾选/全局默认，仅 CLI `--post` / API `post=`）；docs/extractor.md、docs/releasing.md、CONTRIBUTING.md、browser-extension/README.md 更新。

## [1.7.0] - 2026-12-19

**可靠性版本（评审 v1.6.0 的剩余问题全部处理）：空闲超时、4xx/429 重试策略、serve 并发安全、镜像匿名请求、扩展/API 任务持久化、动态细分恢复与 README 核对。**

### Added / Fixed — 网络与重试

- **空闲超时**：等响应头与读响应体都受 30 秒看门狗保护（`StallAsync`，`LENSING_STALL_TIMEOUT` 可覆盖秒数用于测试）；连接卡住不再无限等待——已写入的半截分片保留并按断点重试，单流回退同样生效；HLS 播放列表/分片与 DASH 分片的请求/读取也套用同一超时。
- **HTTP 状态策略**：404 等 4xx（408、429 除外）立即失败并报告状态码，不再退避重试约 8 秒；429 与 503 读取 `Retry-After`（秒数或 HTTP 日期，上限 120 s）等待后再重试；5xx 仍按原有退避重试；主请求失败/单流回退路径同样对 4xx 快速失败。
- **镜像匿名请求**：镜像探测、内容抽样与分片下载不再携带主链接的 Cookie、`Authorization`、URL 里的 `user:pass` 或 `--user` 凭据（`ApplyHeaders(..., credentials: false)`；带 `--user` 时镜像用独立的无凭据客户端）。
- **HTTP/2**：HTTPS 请求经 ALPN 协商 HTTP/2（`RequestVersionOrLower`，服务器不支持时自动回退 HTTP/1.1）；明文 http 仍为 HTTP/1.1，与 README 的 HTTP/2 说明对齐。
- **FTP 显式代理**：指定 `--proxy` 时清除传给系统 `curl.exe` 的 `NO_PROXY` / `no_proxy` 环境变量——否则机器上若有 `NO_PROXY=127.0.0.1,...`，curl 会绕过显式指定的 SOCKS/HTTP 代理直连（本地回归测试环境里复现并修复）。

### Fixed — 任务队列与状态

- **`lensing serve` 并发安全**：无界面模式下 `DownloadManager.Ui/Ui<T>` 用 `SemaphoreSlim` 串行化任务新增/暂停/取消/进度/完成回调/队列推进，20 个并发 `/api/download` 请求不再丢任务或撞 ID；后处理（转码/归档）在锁外执行，不阻塞其它请求。
- **扩展 / API 任务持久化**：`TaskStore.Save` 不再过滤 `IsApi` 任务，`TaskDto` 保存 `IsApi`；桌面端里浏览器扩展 / API 发来的任务重启后仍保留（暂停状态，来源仍显示「扩展」）。无界面的 `lensing serve`（`persist:false`）仍不读写桌面任务库（README 已写明）。
- **动态细分恢复**：`DownloadRangeAsync` 的工作分配改为共享工作队列——拿到分片时若队列已空且该分片剩余 ≥1 MiB，就把剩余区间对半拆开，后半段作为新的 `part-NNN.bin` 入队并持久化 `state.json`（崩溃/暂停后可继续，合并按 Start 排序）；完成后输出 `Dynamic split: +N parallel ranges`。`tests/dynamic split (12 MiB, 4 MiB chunks, 8 conns)` 恢复 `Dynamic split` 断言；新增 `tests/bench_dynamic_split.py`（9 MiB、8 连接、1 MiB 分片、256 KiB/s/连接：关闭 8.01 s → 开启 5.99 s，约 25% 更快）。

### Docs — README ✅ 核对

- 修正与当前 C# 实现不符的条目：HLS 缓存是 `<输出>.lensing-hls`（非 `.parts`）；自动分片按 `max(256 KiB, 总大小/(连接数×4))`（旧版「探针测速 256 KiB–4 MiB」已在 1.4 简化）；多源镜像为按源轮转 + 重试换源（非「最少在途 + 冷却 3 秒」），续传在 `.lensing/`；SOCKS5 为 .NET 原生（旧 WinHTTP CONNECT 桥已退役）；通配符批量仅 CLI 支持；完成动作仅 CLI `--on-complete`（桌面端暂无界面开关）。
- 旧 Win32 GUI 专属功能不再标 ✅：Direct2D 自绘界面（已被 1.1 C#/WPF 界面取代）；站点抓取向导（当前仅 CLI `lensing grab`）；「核心设计」章节加注说明其为 0.x–1.0 WinHTTP/C++ 历史实现。
- 新增「可靠性加固（1.7.0）」功能行；更新测试计数（CLI 62、state 99）与目录树（`bench_dynamic_split.py`、`tests/state`）。

### Tests

- `tests/range_server.py`：`range_faults`（按 range 起点返回指定状态 / `Retry-After` / 发送真实字节后卡住）、`saw_auth` / `saw_cookie` 记录。
- `tests/run_tests.py` 58 → 62：`HTTP 404 fails fast + 429 honours Retry-After`、`stalled connection hits idle read timeout`、`serve: 20 concurrent API adds keep all tasks/IDs`、`mirror never receives cookies or URL credentials`；恢复动态细分的 `Dynamic split` 断言并改回原名。
- `tests/state` 97 → 99：API 任务持久化与 `IsApi` 往返；`smoke_gui.py` 校验退出后 SQLite 里有 2 条 API 任务且 `IsApi=true`。
- 浏览器扩展 1.7.0（仅版本对齐，逻辑同 1.6.1）；CRX 重签。

## [1.6.1] - 2026-12-18

**可靠性补丁（先修评审指出的四个问题）：断线重试保留进度；续传与镜像做内容校验，不再拼出坏文件；旧任务文件/状态库损坏时能自愈；诊断包对日志与 `onComplete` 二次脱敏。**

### Fixed — 下载正确性

- 分片重试不再清空半截数据：失败后保留已写入的字节，下一次从断点续传；本次尝试有进展就把重试计数归零（服务器每传一段就断开的链路也能一段段下完），完全没进展才消耗重试额度并退避（`Engine.cs` `DownloadPartAsync`）。修复 1.4.0 回归——此前每 1.5 MiB 断开一次时 32 MiB 文件传了 42 MiB 仍失败。
- 续传校验不再只看「有没有 ETag」：`ProbeInfo` 记录 `Last-Modified`，`state.json` 保存 `LastModified`。同地址续传要求强 ETag 相等，或（没有强 ETag 时）Last-Modified 相等——校验值变了（同大小替换文件）返回退出码 2 并提示 `--force`；两者都没有就不复用旧分段（Note 提示），从零重下，绝不把新旧字节拼在一起。直链刷新（地址变化）同样只认强 ETag / Last-Modified 相等。
- 镜像不再只比大小：预检除大小外还比对内容——强 ETag 一致，或对主链接与镜像的头/中/尾各 64 KiB（小文件整文件）做 Range 抽样 SHA-256 比对；不一致或抽样失败则 `Mirror skipped (content mismatch / content check failed)`，不会把同尺寸的另一个文件拼进成品。
- 测试：`tests/range_server.py` 增加 `cut_bytes`（每段只发 N 字节就断开）、按文件 mtime 的 `Last-Modified` 与 `bytes_sent` 统计；`tests/run_tests.py` 新增 3 例（`flaky disconnect keeps chunk progress`、`resume needs ETag/Last-Modified validator`、`mirror same-size content mismatch rejected`），并把 `flaky server -> per-chunk retries` 的断言改为「重试从半截处继续（同一故障起点只请求一次）」；CLI E2E 55 → 58。

### Fixed — 状态库健壮性

- 旧 `Lensing.tasks.json` 损坏时：备份 `.bad`、记录 `migrated.tasks=corrupt` 标记并继续从 `Lensing.db` 读取任务——不再每次启动都卡在迁移分支、读不到库里已有的新任务；迁移/导入后统一从数据库读行（单一数据源）。
- `Lensing.db` 损坏时自愈：`StateDb.EnsureInitialized` 捕获 `SQLITE_CORRUPT / SQLITE_NOTADB` 或 `PRAGMA quick_check` 失败 → 清理连接池 → 把 `Lensing.db`（含 `-wal`/`-shm`）改名为 `Lensing.db.bad[-时间]` 留证 → 重建新库并写 `storage` 日志（设置按旧 `Lensing.ini` 重新导入）。
- `tests/state` 75 → 97 项检查：新增损坏旧任务迁移后新任务仍可读、损坏数据库备份重建与日志断言等。

### Fixed — 诊断包脱敏

- `Diagnostics` 对打包内容做二次脱敏：`log.jsonl` 逐行解析只清洗字符串值（保持合法 JSON；解析失败的行按纯文本处理），`app.log` 按文本清洗；规则覆盖已配置的密钥字面值（API 令牌、代理凭据、网盘 Cookie 各值、`onComplete` 命令）、用户目录（→ `%USERPROFILE%`）、URL 的 userinfo/查询串/片段（`?<redacted>`）、`dpapi:` 密文，以及 `token= / password= / secret=` 等键值形式。
- `settings.json` 的 `onComplete` 只保留模式（`shutdown` / `sleep` / `run` / `custom`），不输出命令文本；`tasks.json` 的 `name` / `message` 也走同一脱敏；`README.txt` 同步说明日志已二次脱敏。
- 测试扩展：设置 `onComplete=run:echo SUPER_SECRET_CMD…`，并在日志中写入 URL 令牌、用户目录、`dpapi:` 与异常堆栈里的 `token=`，断言导出 zip 中全部不出现且 `log.jsonl` 仍是合法 JSON。
- 浏览器扩展 1.6.1（仅版本对齐，逻辑同 1.6.0）；CRX 重签。

## [1.6.0] - 2026-12-18

**状态与数据层：设置与任务迁到 SQLite 状态库 `Lensing.db`（schema 版本迁移，旧 ini/JSON 自动导入并保留备份）；新增结构化日志与一键脱敏诊断包。**

### Added — 状态库、日志与诊断

- `app/Lensing.Core/StateDb.cs`：SQLite 状态库（`Microsoft.Data.Sqlite`，WAL + `synchronous=NORMAL` + `busy_timeout`），三张表：`settings`（键值；令牌/Cookie 等仍是 DPAPI 密文，未知键原样保留）、`tasks`（一行一个任务：常用列 + `data` 完整 JSON）、`meta`（一次性迁移标记）；schema 版本记在 `PRAGMA user_version` 并按版本逐级迁移；保存任务为单事务整体替换。数据库在程序目录，GUI 与 CLI `diag` 共用。
- 一次性迁移：`Settings.Load()` 首次启动把 `Lensing.ini` 导入 `settings` 表并写 `migrated.settings` 标记；`TaskStore.Load()` 把 `Lensing.tasks.json`（或更早的 `Lensing.tasks` / `TurboGet.tasks`）导入 `tasks` 表并写 `migrated.tasks` 标记；原文件保持不动作为备份，清空任务后也不会再次导入；状态库不可用时退回旧的 ini/JSON 读取，配置不会丢。
- `app/Lensing.Core/Logging.cs`（`AppLog`）：同时写 `app.log`（人类可读，`时间 [级别/类别] 消息 :: 异常`）和 `Lensing.log.jsonl`（JSON Lines：ts / level / cat / msg / pid / ex 堆栈），超过 1 MB 轮转保留 `.1`；GUI 启动时初始化，命令行默认静默，只有 `diag` 初始化；下载引擎、解析器、清理/后处理、API、网盘登录保存、存储与崩溃等失败路径带上类别与异常（engine / resolver / post / api / netdisk / storage / crash / core）。
- `app/Lensing.Core/Diagnostics.cs` + GUI/CLI 入口：设置窗口新增「数据与诊断」→「导出诊断包」（导出后应用内提示，可直接打开所在文件夹）；CLI 新增 `lensing diag [-o <zip>]`。诊断包含 `info.json`（版本/运行时/系统/脱敏路径）、`settings.json`（令牌只留布尔、代理只留协议与主机端口）、`tasks.json`（URL 只留协议/主机/路径、查询串 `<redacted>`、输出路径 `%USERPROFILE%` 缩写）、`db.json`（schema 版本、表计数、`PRAGMA integrity_check`、日志模式）、`env.json`（ffmpeg / 解析器 / 提取器 / native host / 扩展文件检查）、`log.jsonl` 与 `app.log` 近 256 KB、`README.txt`；令牌、Cookie、密码与代理账号不会进入 zip。默认导出到下载目录（可用 `LENSING_DIAG_DIR` 覆盖）。
- 设置窗口「数据与诊断」分区（8 条新文案 × 19 种语言，翻译表 265 → 273 条，重新生成 `Localization/LocTables.*.cs`）；底部文案改为「设置保存在 Lensing.db」。

### Changed

- 设置保存改走 `StateDb.SaveSettings`（失败时退回旧的原子 ini 写入）；任务保存改走 `StateDb.SaveTaskRows`（单事务）；`CoreEnv.AppDir` 可重定向（测试用），`CoreEnv.Log` 转发到 `AppLog` 并新增 `CoreEnv.Log(message, category, level)`；桌面端未处理异常经 `AppLog.Error("crash", …)` 记录（保留 `dispatcher:` / `domain:` / `task:` 前缀）。
- 命令行单文件发布开启 `IncludeNativeLibrariesForSelfExtract`，SQLite 原生库打进 `lensing.exe`（仍是单文件）。
- 安装器卸载清理新增 `Lensing.db` / `-wal` / `-shm`、`Lensing.log.jsonl`（及 `.1`）、`app.log.1`；`.gitignore` 忽略状态库与日志文件。
- 测试：新增 `tests/state`（75 项检查：schema/完整性/WAL、设置与 DPAPI 往返、ini 迁移、tasks.json 与 `.tasks` 迁移及不重复导入、日志 JSON 与轮转、诊断包脱敏、并发写）；CLI E2E 54 → 55（新增 `diag: SQLite migration + bundle`）；`smoke_gui.py` 增加 `Lensing.db` 创建、ini 导入及删除 ini 后从库启动、结构化日志校验；CI 增加 `tests/state` 步骤。
- 文档：README（功能表 / 数据 / 日志与诊断 / 测试 / 目录）、CONTRIBUTING（StateDb 与 AppLog 约定、测试命令）、docs/releasing.md、docs/portable-quickstart.txt、docs/privacy.md、ROADMAP 同步。
- 浏览器扩展 1.6.0（仅版本对齐，逻辑同 1.5.0）；CRX 重签。

## [1.5.0] - 2026-12-18

**技术栈升级：桌面端、内核与命令行统一升到 .NET 10 LTS（运行时 10.0.16 / SDK 10.0.405）；补充新版 Edge 下浏览器扩展外部注册失效的说明。**

### Changed — .NET 10 LTS

- `app/Lensing.Core`、`app/Lensing.Cli`（`net10.0`）与 `app/Lensing.App`（`net10.0-windows`）全部切到 .NET 10，`tests/engine` 同步；产物仍是自包含单文件（`lensing-gui.exe` 约 181 MB、`lensing.exe` 约 37.8 MB），用户无需另装 .NET。
- 新增 `global.json` 固定 SDK 特性带（10.0.405，`rollForward: latestFeature`）；CI `actions/setup-dotnet` 改为 `10.0.x`。
- `System.Security.Cryptography.ProtectedData` 升到 10.0.16（桌面端改为框架自带，不再显式引用）；移除 .NET 10 下提示冗余的 `Microsoft.Win32.Registry` 包引用（框架已内置）。
- README / CONTRIBUTING / docs 同步到 .NET 10（CONTRIBUTING 按 C# 现状重写）；浏览器扩展 1.5.0（仅版本对齐，逻辑同 1.4.0），CRX 重签。

### Fixed — 浏览器扩展说明（Edge 159）

- 新版 Edge 对外部注册（`HKCU\Software\Microsoft\Edge\Extensions\<id>`）的非商店扩展标记 `disable_reasons=256` 且启用开关置灰，无法在 `edge://extensions` 里打开，扩展因此从工具栏消失。README 与 `docs/portable-quickstart.txt` 补充说明：改用 `edge://extensions` 的「开发人员模式」→「加载解压缩的扩展」，选择安装目录下的 `extension\unpacked\`（或仓库的 `browser-extension/`）。

## [1.4.0] - 2026-12-18

**C++ CLI 退役：下载内核统一为 C#（`Lensing.Core`），命令行改由 C# 前端 `Lensing.Cli` 实现，`src/` 与 `Makefile` 删除。**

### Changed — 内核统一

- 新增 `app/Lensing.Core` 类库（.NET 8，不依赖 WPF）：下载引擎、HLS、音视频配对、DASH、本地 API、解析器/提取器、任务队列、设置与任务存储、19 种界面语言的 Loc 表都从这里导出；原 `App` 的静态环境（版本号 / 程序目录 / 配置 / 日志）收进 `CoreEnv`；`TaskItem` 只保留数据，界面用的画刷/可见性搬到应用端转换器（`TaskConverters.cs`）。
- 新增 `app/Lensing.Cli`（输出 `lensing.exe`，自包含单文件，复用 `Lensing.Core`）：命令行参数与旧 C++ CLI 对齐，覆盖下载选项、`--threads-min/--threads-max` 自适应连接、`--user` 认证、`--mirror` 镜像、`--post` 后处理、`--expect-sha256`、`--on-complete`、通配符批量、`--resolve / --resolve-only`、`grab`、`serve`、`--check-update / --update`；退出码 0 / 1 / 2 / 3 / 5 / 6 / 10 / 130。
- 新增 `Dash.cs`（MPD 解析：SegmentTemplate + duration / SegmentTimeline、SegmentList、BaseURL；最高带宽音视频轨并发下载与续传；有 ffmpeg 合并，没有或失败时保留视频并把音频另存 `<stem>.audio.m4a`）、`Grab.cs`（整站抓取 + 通配符展开）、`PostProcess.cs`（extract-audio / remux / transcode / archive / scan，并接入任务队列与 `/api/download?post=`）、`UpdateCheck.cs`、`Ftp.cs`（系统 curl，续传 / 代理）。
- 引擎增强：分段下载支持 `--user`（Basic/Digest/NTLM）；跨进程输出名占位锁（`%TEMP%\Lensing-locks`，进程退出自动释放）；失败分片整片重试；强 ETag 变化拒绝续传（退出码 2，`--force` 重下）；已有文件冲突（退出码 2）与 `--auto-rename`；`socks5h://` 按 `socks5://` 处理；过程提示（Plan / Resume / 镜像 / 限速 / 回退）经 `DownloadOptions.Notes` 输出。
- 本地 API：允许 `ftp(s)://` 任务；重复 `Host` 头 → 403；请求体 `Content-Length` 非 0 → 413；扩展来源回显 `Origin` 并带 `Vary: Origin`；`/api/download` 支持 `post=`。
- 删除 C++ 实现（`src/` 约 1.7 万行、`Makefile`）；CI 去掉 MSYS2/MinGW，改为 `dotnet publish app/Lensing.Cli` 构建 CLI；`tests/run_tests.py` 54 项迁到 C# CLI（分段状态目录 `.lensing/`、HLS 缓存 `.lensing-hls`、SOCKS5 走 .NET 原生代理、翻译表检查改跑 `scripts/gen_loc.py`）。
- 浏览器扩展 1.4.0（仅版本对齐，逻辑同 1.3.2）；CRX 重签。

## [1.3.2] - 2026-12-17

**发布流程入库：版本号单点更新 + tag 触发的 CI 自动 Release；桌面端与 CLI 行为不变。**

### Changed — 发布工程

- 新增 `scripts/bump_version.py`：一条命令把 `VERSION` 同步到 `Lensing.App.csproj`、扩展 `manifest.json`、`README.md` 的当前版本与下载文件名，并重签 `installer/ext/Lensing.crx`（需要仓库外私钥）；`CHANGELOG.md` 缺对应节时直接拒绝。
- 新增 `scripts/build_release_notes.py`：从 `CHANGELOG.md` 对应节 + `dist/` 构建产物生成 Release 说明（下载列表、文件大小、SHA-256 表），CI 发布前自动运行。
- 新增 `scripts/release_tag.py`（经 API 建 annotated tag `vX.Y.Z`，校验远端 VERSION 与本地一致；`--wait` 跟踪 tag 工作流）与 `scripts/push_api.py`（`git push` 不通时经 Git Data API 推送工作区改动的兜底）。
- `.github/workflows/build.yml`：`push` 触发器新增 `tags: ["v*"]`；tag 运行先校验 `v<VERSION>` 与 tag 一致，构建/测试完成后自动 `gh release create` 上传 4 个资产、正文取生成的 Release 说明（job 权限 `contents: write`）。
- 新增 `docs/releasing.md` 发布手册（bump → 构建测试 → 提交推送 → tag → 自动 Release → 收尾），README 版本策略处加链接。
- 浏览器扩展 1.3.2（仅版本对齐，逻辑同 1.3.1）；CRX 重签。

## [1.3.1] - 2026-12-17

**界面修复：网盘文件窗口的状态栏不再截断长提示；网盘登录相关的错误提示改为当前界面的操作路径。**

### Fixed — 桌面界面

- 「网盘文件」窗口底部状态栏原来只显示一行并带 `CharacterEllipsis`，解析器返回的长错误（例如百度网盘需要登录时的完整指引）只显示到半句、后面变成 `…`。现改为自动换行（`TextWrapping="Wrap"`），完整内容分多行全部显示；底栏按钮保持垂直居中。
- 「登录网盘」窗口底部状态栏同样去掉单行省略并改为自动换行（WebView2 初始化失败等长错误也能看全）。
- 解析器（`resolvers/resolve.py`，不随仓库分发）里一批登录相关提示仍指向旧界面（「设置 → 网盘登录」「回到新建下载会弹出登录窗口」「设置 → 管理网盘登录」等），统一改为当前路径：点「网盘文件」窗口右上角「管理网盘登录」→ 对应网盘 → 网页登录（百度会检查 BDUSS）。涉及百度、115、123 云盘、阿里云盘、迅雷云盘、移动云盘、天翼云盘。

### Changed

- 浏览器扩展升到 1.3.1（仅版本对齐，逻辑未变），`installer/ext/Lensing.crx` 用原私钥重签（扩展 ID 不变）。

## [1.3.0] - 2026-12-16

**稳定性版本：全面排查并修复引擎、本地 API、桌面界面与安装器的一批实际问题；浏览器扩展同步修复并升到 1.3.0。**

### Fixed — 引擎与传输

- HLS：`#EXT-X-MEDIA-SEQUENCE:` 的解析偏了一位（`Substring(21)` 把冒号也读进去，`TryParse` 永远失败），媒体序号恒为 0；非零序号的 AES-128 播放列表会算错默认 IV。现改为取冒号后的数字。
- 音视频配对：`DownloadAsync` 先判断 HLS 再判断 `AudioUrl`，`.m3u8` 视频 + 独立音频轨会被当成普通 HLS 只下视频；现优先走配对（配对里的两路仍会各自识别 HLS）。
- 保留设备名：`NUL.tar.gz`、`CON.a.b` 这类多点文件名只检查了最后一段；改为按第一个点之前的主名判断并加下划线前缀。
- `If-Range` 只对强 ETag 发送（RFC 9110）；弱 ETag（`W/…`）不再进入条件请求，避免服务器返回 200 导致分段续传被判「忽略了 Range」。
- 403 自动重新解析过程中改用任务自己的取消令牌：解析器等待期间点暂停/取消可立即停止，不再最长卡到 120 秒超时。

### Fixed — 本地 API

- `/api/download` 的 `output` / `name` 与 GUI「文件名（可选）」从未设置 `ExplicitName`，实际落盘仍按服务器 / URL 命名；现在显式文件名优先生效。
- HTTP 请求头结束位置改为按字节查找 `CRLFCRLF`（原先把 UTF-16 字符下标当字节长度，请求头含非 ASCII 字符时会截断）。
- API 令牌改为恒定时间比较（`CryptographicOperations.FixedTimeEquals`）。
- `/api/resolve` / `/api/extract`：解析器输出有错（文件过多、缺少 URL、没有文件）时仍返回 `ok:true, files:[]` 把错误吞掉；现在返回 `ok:false` 与 `error`。
- `/api/tasks` 增加 `seconds` 字段（与 CLI `serve` 一致），并随任务持久化；扩展弹窗的已完成任务不再显示 `NaN s`。
- 设置窗口保存配置与 `/api/netdisk-login` 同步登录态共用同一把锁，字典复制、换配置、写盘原子完成，不再互相覆盖刚同步的登录态。

### Fixed — 桌面界面

- 主窗口：搜索框里按 Delete 会删掉选中的任务而不是删字；现在键盘焦点在文本框时不触发删除任务。
- 非中文界面下再次启动 Lensing：按本地化后的窗口标题找不到已有主窗口，新实例静默退出；改为按进程名向运行中实例的顶层窗口发显示消息（隐藏到托盘时也能唤出）。
- `UiLocalizer` 翻译扫描不再覆写任何绑定驱动的属性（包括 `{TemplateBinding}`，此前会冻结任务行 `ToolTip="{Binding Message}"` 等）；窗口加载后才生成/回收复用的任务行容器也会翻译（`ItemContainerGenerator.StatusChanged`）。
- 设置：语言切回实际生效语言相同（例如系统为英文时从「跟随系统」改选 English）不再误弹重启提示；关闭 API 时不再因端口框为空/无效阻止保存。
- 网盘文件窗口：底栏「关闭」与加载中「正在读取…」补上翻译，状态栏统一经 `Loc.T`；网盘登录 / 账号窗口的标题栏文字按当前语言设置。
- 新建下载：解析后换取直链阶段关闭窗口不再向已关闭窗口设置 `DialogResult`（关闭即取消换链并安全返回）；「浏览文件夹」对话框描述翻译。
- 网盘登录窗口：WebView2 初始化期间关闭窗口不再继续操作已释放控件；缺少 WebView2 的提示改为应用内 `MessageDialog`（新增单按钮用法）并翻译。
- 修复非中文界面下语言选择开关文字被翻译成译名的问题（加载后恢复语言本名，与列表行一致）。
- 新增「关闭」「正在读取…」「登录网盘」三条翻译，共 265 条 × 19 种语言。

### Fixed — 浏览器扩展 1.3.0

- 阿里云盘登录同步：`floating.js` 之前只把裸 `access_token` 发给桌面端并覆盖整段登录 JSON，导致 `default_drive_id` / `refresh_token` 丢失、云盘解析与令牌续期失败；现在原样发送 `localStorage.token` 整段 JSON，未登录时不发送；`background.js` 对阿里云盘不再回退 Cookie 覆盖已保存的令牌。
- 浮动按钮异步提交期间被销毁时 `finally` 空引用，已加保护；弹窗完成时间对缺失的 `seconds` 兜底为 0。
- manifest 升至 1.3.0 并重新签名 CRX。

### Fixed — 安装器与打包

- 安装器运行中检测 `IsLensingRunning` 只认中文窗口标题，非中文界面下检测不到；改为先检查应用单实例互斥体 `LensingAppGUI`（`OpenMutexW`），标题匹配仅作兜底。
- 便携 zip 不再打包 `extractors/__pycache__/*.pyc`。

### Verified

- `dotnet run --project tests/engine -c Release` 全部通过（新增多点保留设备名用例）。
- 开发构建 `lang=en` 截图（`tmp/fun_en_main.png` / `fun_en_settings.png`）：主窗口与设置页完整英文，语言开关保持本名；`tmp/verify_delete_key.ps1` 实测搜索框内 Delete 删字不删任务（任务数保持 9）。
- 本地 API 实测：`/api/download?...&output=my-name.bin` 落盘为 `my-name.bin`，`/api/tasks` 返回 `seconds`。
- 扩展 `node --check` 三个脚本通过；CLI 54/54；CI 绿；静默安装 1.3.0 exit=0，`/api/ping` 返回 1.3.0。

## [1.2.30] - 2026-12-16

**修复非中文界面下在语言列表里选中新语言后，上方开关仍显示旧值（如选了简体中文仍显示「跟随系统 · 简体中文」）。**

### Fixed

- 根因：语言开关模板里的文字用了 `{TemplateBinding Content}`。非中文界面（`Loc.NeedsTranslation=true`）窗口触发 `Loaded` 时，`UiLocalizer` 的翻译扫描用 `BindingOperations.GetBindingExpression` 判断属性是否有绑定，而 `TemplateBinding` 产生的是 `TemplateBindingExpression`（不是 `BindingExpression`，该调用返回 null），于是被当成静态文本把当时显示的语言名写成了局部值，覆盖掉模板绑定。之后选中其他语言只更新 `LangToggle.Content`，模板里的文字不再跟着变（1.2.25 起所有非中文语言都存在；中文界面跳过翻译扫描，所以之前测试没有暴露）。
- 修复：`SettingsWindow.xaml` 的开关模板文字改为 `{Binding Content, RelativeSource={RelativeSource TemplatedParent}}`；`UiLocalizer.HasBinding` 增加 `BindingOperations.GetBindingExpressionBase(...) != null`，任何由绑定（含模板绑定）驱动的属性都不再被翻译扫描覆盖。

### Verified

- 猫语界面（`lang=lol`）打开设置：开关显示「猫语」，展开列表并选中「简体中文」后，上方开关立即变为「简体中文」，重新展开列表时勾选与开关一致（截图 `tmp/langfix_after.png`）；开发构建与安装版 1.2.30 均验证。
- CLI 回归 54/54；引擎与本地 API 21/21；静默安装 1.2.30 exit=0，`/api/ping` 返回 1.2.30。

## [1.2.29] - 2026-12-16

**语言切换后的重启提示改为应用内 Fluent 对话框（不再弹旧式系统 MessageBox）。**

### Changed

- 新增 `MessageDialog`（WPF-UI `FluentWindow`，与网盘确认框同款风格）：圆角窗口 + 标题栏「Lensing」、浅蓝圆角徽标内的刷新图标、加粗提示文字、底部「稍后」描边按钮与「立即重启」强调色主按钮（`#0067C0`，悬停/按下加深）；Enter 触发立即重启，Esc 或标题栏关闭等同「稍后」，多语言长文案自动换行并加高窗口。
- `MainWindow.Settings_Click` 的语言变更提示由 `Msg.Show(...)`（系统 MessageBox，旧式 是(Y)/否(N) 方框）改为应用内 `MessageDialog`；选「立即重启」仍调用 `App.Restart()`。
- 新增文案「立即重启」「稍后」到 `Loc.cs` 英文表与 17 份 `scripts/loc_src/*.txt`（共 262 条），所有语言同步翻译（含文言「即重啟 / 且緩」、猫语「現在重開喵 / 等一下喵」），`gen_loc.py` 重新生成 `LocTables.*.cs`。

### Verified

- 开发构建触发语言切换并保存：弹出应用内对话框（标题 Lensing，含图标、提示语、「稍后」、「立即重启」），截图 `tmp/restart_dialog.png`；点「稍后」后对话框关闭、主窗口继续运行（dialogClosed=True mainAlive=True）。
- 德语长文案（`lang=de`）：提示自动换成三行、窗口加高（690×305 @150%），按钮「Später / Jetzt neu starten」完整显示，截图 `tmp/restart_dialog_de.png`。

## [1.2.28] - 2026-12-16

**新增两种趣味界面语言：文言（`lzh`）与猫语（`lol`），界面语言共 19 种。**

### Added

- 设置 → 启动与语言 → 界面语言新增「文言」（`lzh`）与「猫语」（`lol`），列在语言列表末尾；`Loc.Choices` 与 `Loc.Initialize` 注册新表，`scripts/gen_loc.py` 的 `LANGUAGES` 增加 `lzh` / `lol`。
- 两份手写翻译表各 260 条：`scripts/loc_src/lzh.txt`（仿古文言：「新下載」「默認保存之匣」「解析不成」「存 / 罷」…）与 `scripts/loc_src/lol.txt`（猫语：「新抓魚」「雲碗裡的魚」「吃到魚啦」「存好喵」「算了喵」…）；技术词（Lensing、HTTP/HTTPS、DPAPI、API、yt-dlp、Cookie 等）与 `{0}` 占位符、换行、反斜杠路径全部保留；生成 `Localization/LocTables.Lzh.cs`、`Localization/LocTables.Lol.cs`（260 行、CRLF，`gen_loc.py` 行数与占位符校验通过）。
- 语言选择弹层自动列出两项；README 界面语言章节与功能表同步（共 19 种）。

### Verified

- 开发构建分别以 `lang=lzh`、`lang=lol` 启动：主窗口（新下載 / 新抓魚、雲盤之文 / 雲碗裡的魚、尋任務 / 聞聞任務、悉 / 全部喵、方行 / 抓不停、已成 / 吃到魚啦）、设置窗口（設置 / 喵置、啟動與言 / 啟動與貓語、存 / 存好喵、罷 / 算了喵）无截断、无乱码；截图 `tmp/fun_lzh_main.png` / `fun_lzh_settings.png` / `fun_lol_main.png` / `fun_lol_settings.png`；语言弹层包含「文言」「猫语」。

## [1.2.27] - 2026-12-16

**滚动条不再有撞边压缩回弹的弹性动画：滑到顶/底直接停住，滑块长度和粗细始终不变，和 Windows 11「设置」一致。**

### Changed

- `ScrollBarFeel` 去掉撞到顶/底时滑块的压缩—弹簧回弹（`ScaleTransform` 压到 0.88、180 ms 保持、再以欠阻尼弹簧回弹并横向鼓出），改为纯淡入淡出：静止为可见的 3 px 淡灰细条（`#C0C0C0`），悬停/滚动恢复全亮（`#9A9A9A`，悬停 `#808080`、拖动 `#6A6A6A` 且加粗到 6 px）；滚轮到顶/底或拖动到尽头都不再变形。
- `ScrollSmoother` 去掉 `EdgeHit` 事件及触发；`ScrollBarFeel` 构造不再接收 `ScrollSmoother`（主窗口任务列表、设置、语言弹层、新建下载、网盘文件列表与服务下拉、网盘账号、确认框、解析结果同步）。
- 保留：滚轮平滑缓动（逐帧、按时间基准）、点轨道翻屏、悬停/拖动加粗、滚动结束后保持全亮 1.4 s 再淡回静止、静止细条清晰可见。

### Verified

- 开发构建 `tmp/verify_langpick7.ps1`：语言弹层滚到底后继续滚轮，+60 / +120 / +220 / +400 / +900 ms 截图中滑块列（`x=1280`、宽 4 px、长 378 px）完全一致，无压缩/回弹/过冲；滚到顶后继续滚轮同样保持不变；弹层保持展开（rows=19）；滑块颜色 154（滚动中）→ 192（静止）。

## [1.2.26] - 2026-12-16

**修复：语言选择弹层的滚动条滚完一轮后几乎看不见（像是消失），现在静止时也保持和 Windows 11「设置」一样的可见细条。**

### Fixed

- `ScrollBarFeel` 的空闲不透明度由 0.3 提到 0.62：`#9A9A9A` 的 3 px 细条在静止时从 `#E1E1E1`（与弹层白底/边框 `#E3E3E3` 几乎同色，视觉上消失）变为 `#C0C0C0` 的淡灰细线，滚动中/悬停/拖动仍恢复全亮（`#9A9A9A` / `#808080` / `#6A6A6A`，悬停与拖动加粗到 6 px）。
- 滚动结束后保持全亮的时间由 1.1 s 延长到 1.4 s 再淡回静止状态；设置页、网盘列表、账号窗口、确认框等所有接入 `ScrollBarFeel` 的滚动条同步受益，静止时都能看清滑块位置。

### Verified

- 开发构建逐帧截图 + 像素采样（`tmp/verify_langpick5.ps1`，输出 `tmp/l5_*.png`）：弹层滚轮前/滚动中/停止后 1.85 s 的滑块颜色分别为 `#C0C0C0`（静止）/ `#9A9A9A`（滚动中）/ `#C0C0C0`（停止后），滚轮多次后弹层保持展开、滚动条一直可见；弹层位置与交互行为与 1.2.25 一致。

## [1.2.25] - 2026-12-16

**设置里的语言选择不再「鼠标一移开就消失」；所有滚动条统一为 Windows 11「设置」同款细滚动条（空闲淡出、悬停/拖动变粗、平滑滚动、撞边回弹）。**

### Changed

- 设置 → 界面语言：由自绘 ComboBox 改为开关按钮 + 独立弹层（`ToggleButton` + `Popup StaysOpen=False`，不再依赖下拉框的鼠标捕获）。鼠标移进/移出列表、移到框外都不会收起；只有选中一项、按 Esc、点击弹层外的设置页/其他窗口、或再次点击开关本身才会收起。弹层始终向下展开、与开关同宽，当前语言用强调色 + 勾选标出，打开后自动把当前项滚到可见位置。
- 屏幕下方空间不够时弹层会限制列表高度并在内部滚动（系统原先把整个弹层挪到开关上方、盖住开关）；弹层打开时滚轮只滚语言列表，不带动后面的设置页。
- 滚动条视觉按 Windows 11「设置」重做（`App.xaml` 的 `SlimScrollBarStyle`，全窗口生效）：平时为 3 px 细圆条、空闲淡到 30%，悬停/滚动恢复全亮；鼠标进入热区或拖动时加粗到 6 px 并加深；去掉上下箭头；禁用时隐藏。
- 补上遗漏的滚动表面：网盘文件窗口的文件列表（像素级虚拟化 + 回收模式）、网盘服务下拉列表、网盘账号窗口、确认对话框的长文本列表，都接入 `ScrollSmoother` + `ScrollBarFeel`；`ScrollSmoother` 新增 `Wheel(int delta)` 供弹层里的列表复用滚轮缓动。

### Verified

- 开发构建 UIA + 真实鼠标/滚轮脚本（`tmp/verify_langpick3.ps1`）：展开后 18 个语言行齐全；鼠标移入列表、移到左侧/上方/远处、滚轮滚动后弹层保持展开；选中 English 后开关文字更新并收起；再点开关收起、再点展开；Esc 与点击弹层外均收起；弹层位于开关下方（`belowToggle=True`）且与开关同宽；截图 `tmp/langpick3_open.png` / `langpick3_scroll.png` / `langpick3_idle.png` / `langpick3_after.png`（细滚动条空闲淡出、悬停加粗）与设置页 `tmp/settings_scroll.png` / `settings_idle.png`。

## [1.2.24] - 2026-12-16

**安装器修复：覆盖升级不再丢失 Edge / Chrome 的扩展注册。**

### Fixed

- 安装器：覆盖升级时「浏览器集成」会被自动取消勾选，并删除 Edge / Chrome 的扩展注册；现在沿用上次的选择。已经因升级到 1.2.23 丢失扩展的，需在安装向导里重新勾选一次（静默安装加 `/TASKS=startmenuicon,browserext`）。
- 安装器：取消勾选或卸载时，只移除指向本安装目录（或文件已不存在）的扩展注册，不再误删装在其他目录的 Lensing 的注册。

### Changed

- `tests/smoke_gui.py`：Lensing 正在运行、或测安装器时本机已安装 Lensing，会直接提示并退出，不改动本机；新增覆盖安装后扩展注册仍在的检查；运行后恢复本机的开机自启项。

## [1.2.23] - 2026-12-16

**可靠性与安全修复：堵住网页操控本地 API 的漏洞，修复同名任务互相破坏、空响应无限重试等下载问题；HLS 支持暂停续传与限速。**

### Security

- 本地 API 来源校验改为比对解析后的主机名（原先的前缀比对会放过 `http://localhost.evil.com`），并拒绝网页不带 `Origin` 的跨站 GET（如 `<img>`）。此前任意网页可以添加下载任务或覆盖已保存的网盘登录态，建议所有用户升级。

### Fixed

- 同名文件同时下载会共用分段目录、互相删除数据；现在各自占用不同的输出路径。
- 服务器返回空分段时无退避地无限重试；现在有退避和次数上限，并校验 `Content-Range`。
- 音视频配对下载时，音频分段会用视频轨的镜像地址补齐。
- HLS：不支持的加密方式（如 SAMPLE-AES）明确报错，不再存成无法播放的文件；选画质按 `BANDWIDTH` 而不是误读 `AVERAGE-BANDWIDTH`。
- 合并分段或重新解析直链时点暂停/取消，不再显示为失败；已暂停的任务可以取消。
- 设置窗口打开期间扩展同步的网盘登录态不再被旧值覆盖；任务列表文件损坏时先备份为 `Lensing.tasks.json.bad`；网盘任务重启后保留指定的文件名。

### Changed

- 直链刷新后，强 ETag 与大小一致时保留已下载分段；HLS 暂停后保留已完成切片。
- 限速对 HLS 生效，低限速更准确。
- 批量添加/暂停时合并存盘与列表刷新，减少界面卡顿。
- 浏览器扩展没有改动，版本仍为 1.2.22；安装器改为登记 CRX 自身的版本号，扩展不必随主程序每次重新签名。

### Verified

- 新增 `tests/engine`（下载引擎与本地 API，21 项）和 `tests/smoke_gui.py`（在 Windows 上启动发布版，走下载/暂停/继续/取消/退出，并核对安装器的扩展注册），均已接入 CI。

## [1.2.22] - 2026-12-16

**安装包顺带装好浏览器扩展：默认的「浏览器集成」任务把随包的 Lensing 扩展装进 Microsoft Edge 与 Google Chrome（不用开发者模式），完成页可一键打开扩展页。**

### Changed

- 新增 `scripts/build_extension_crx.py`：用仓库外的私钥（`--key` / `LENSING_EXTENSION_KEY`，默认 `D:\Downloads\Qoderfile\Lensing-extension-key.pem`）把 `browser-extension/` 打包签名为 CRX3（ID 由 manifest `key` 固定，与开发版同为 `nccabneokjklhpbchcnmfofhhngipjhp`），产物提交在 `installer/ext/Lensing.crx`，CI 无需私钥即可打安装包。
- `installer/Lensing.iss`：新增默认勾选任务「为 Microsoft Edge / Google Chrome 安装 Lensing 下载接管扩展」；安装时随包复制 `extension\Lensing.crx` 与 `extension\unpacked\`（解包版），并写入每用户外部扩展注册 `HKCU\Software\Microsoft\Edge\Extensions\<id>`、`HKCU\Software\Google\Chrome\Extensions\<id>` 的 `path` / `version`（无需管理员权限）；卸载时删除注册项与扩展文件，取消勾选该任务再安装也会移除。
- 安装完成页新增可选项「重启后打开 Edge / Chrome 扩展页启用 Lensing 扩展」（检测到对应浏览器才显示；Edge 默认勾选、Chrome 默认不勾），直接打开 `edge://extensions/?id=…` / `chrome://extensions/?id=…`。
- 便携包附带 `Lensing-extension.crx`；`docs/portable-quickstart.txt` 与 README 同步安装扩展说明。

### Verified

- 静默安装 1.2.22：注册表 HKCU Edge / Chrome 的 `Extensions\<id>` 含 `path={app}\extension\Lensing.crx`、`version=1.2.22`，`extension\Lensing.crx` 与 `extension\unpacked\manifest.json` 存在；静默卸载后注册项与扩展文件移除、用户配置保留；重新安装恢复。
- 浏览器临时配置实测：Edge 与 Chrome 启动后都会自动装入该扩展（外部扩展位置，版本 1.2.22），Edge 扩展页「来自其他源」出现「Lensing 下载接管」并带启用开关。
- CLI 54/54；`/api/ping` 返回 1.2.22。

### Note

- 非商店扩展无法被第三方安装包直接静默启用：Chrome / Edge 会先把外部扩展列为关闭状态并提示「不是来自已知来源」，需要用户在扩展页把开关打开一次（与从商店点一次「添加扩展」同量级）。若以后扩展上架 Edge Add-ons / Chrome Web Store，把注册项换成商店 `update_url` 就能连这一次点击也省掉。

## [1.2.21] - 2026-12-16

**界面语言更新：去掉日语，新增越南语、泰语、印尼语、印地语、土耳其语、荷兰语，共 17 种。**

### Changed

- `Loc.Choices` 移除 `ja`（日本語），删除 `scripts/loc_src/ja.txt` 与 `Localization/LocTables.Ja.cs`。
- 新增 6 种常用语言（与现有语言同样为手写翻译表，各 260 条）：Tiếng Việt（vi）、ไทย（th）、Bahasa Indonesia（id）、हिन्दी（hi）、Türkçe（tr）、Nederlands（nl）；菜单顺序：简体中文 / 繁體中文 / English / 한국어 / Tiếng Việt / ไทย / Bahasa Indonesia / हिन्दी / Türkçe / Nederlands / Français / Deutsch / Español / Italiano / Polski / Português / Русский。`Loc.Initialize` 与 `scripts/gen_loc.py` 同步注册新语言表；`auto` 跟随系统按两字母代码自动识别。
- 设置里的语言下拉框由 `Loc.Choices` 动态生成，自动出现 6 个新选项、不再有日语；主窗口/设置/托盘菜单/对话框与所有提示均随新语言表翻译（含占位符、换行与反斜杠路径）。

### Verified

- 开发构建逐语言实测（`tmp/verify_1221_lang.ps1`，PrintWindow 截图 `tmp/lang_<code>_main.png` / `lang_<code>_settings.png`）：6 种新语言主窗口与设置窗口标题、工具栏、筛选、设置分组、语言下拉框均正确显示，无截断/乱码；越南语托盘右键菜单为 5 项本地化文案（`tmp/tray_menu_vi_1221.png`）。
- `py -3 scripts/gen_loc.py`：15 张表 × 260 条全部通过行数与占位符校验；CLI 54/54；静默安装 1.2.21 exit=0，`/api/ping` 返回 1.2.21。

## [1.2.20] - 2026-12-16

**系统托盘的右键菜单重做：换成和主界面任务列表同一套 WPF-UI Fluent 圆角菜单，并修掉被系统通知/托盘提示盖住、点不动的问题。**

### Changed

- 托盘图标右键不再用 WinForms 的方角 `ContextMenuStrip`，改用与主窗口任务右键菜单同一个 `CreateMenu()` 的 WPF-UI Fluent 菜单（圆角白卡、高亮胶囊、分隔线，Segoe UI Variable Text 12px / #2B2B2B）：打开 Lensing / 新建下载… / 全部暂停 / 全部开始 / 退出，文案按当前界面语言实时生成。
- 弹出时用一个 2×2 全透明小窗口当宿主并取得前台（主窗口隐藏到托盘时也成立），菜单项才收得到点击、点别处/Esc 才会收起；弹出前先让 Win11 托盘溢出面板收起（否则会与菜单叠在一起并冒出图标提示）；菜单开着时短暂把光标附近冒出来的资源管理器图标悬停提示隐藏（SW_HIDE，只动光标附近那一个，不关掉它，避免扰动前台）。
- 关窗口到托盘时不再弹「Lensing 仍在运行」的系统气泡/通知：Win11 把它画成右下角 toast，正好压住托盘菜单并吞掉菜单右下角的点击（此前隐藏到托盘后立刻右键菜单，最下面两项点不动就是它盖着）。

### Verified

- 开发构建（Win32 输入模拟 + 截屏）：隐藏到托盘后右键托盘图标，菜单 5 项齐全、与主窗口任务右键菜单同样的 Fluent 样式；鼠标分步/相对移动落到「退出」单击 → 退出；单击「打开 Lensing」→ 主窗口出现并回到前台；「新建下载…」→ 打开新建下载对话框；点别处、Esc 均收起菜单；左键单击图标不弹菜单；键盘 ↓ ↓ Enter 触发第二项；托盘溢出面板与悬停提示都不再叠在菜单上。
- CLI 54/54；静默安装 1.2.20 exit=0，`/api/ping` 返回 1.2.20。

## [1.2.19] - 2026-12-15

**网盘文件的服务下拉只显示已登录的网盘：登录一个显示一个，没登录的一个都不占位。**

### Changed

- `CloudFilesWindow.PopulateServices` 只把「登录库里有凭据（非空）」的已支持网盘加入下拉：不再显示未登录网盘，也不再有「（未登录）」后缀；已登录的按固定顺序列出。从「管理网盘登录」保存返回后自动重刷下拉：当前选中的网盘还在就保持选中，不在了就自动选第一个已登录的，一个都没有时清空选择。
- 无任何已登录网盘时：下拉为空并禁用，回收站 / 刷新 / 上一级 / 其它操作按钮禁用，状态栏提示「还没有登录任何网盘：请点右上角「管理网盘登录」登录。」；登录并保存后自动出现并开始加载。
- `SetLoading` / `SetBusy` 同步下拉、回收站、刷新、上一级的可用状态（`_service.Length > 0`）。
- 顺手修复 `NetdiskLoginWindow.CaptureCredentialAsync`：阿里云盘页面里读不到 `localStorage.token` 时直接返回空（视为未登录成功），不再落到通用 Cookie 捕获去保存一条无法解析的 Cookie（会把原本可用的 token 覆盖掉）。

### Verified

- 安装版 1.2.19 实测：6 家已登录时下拉正好 6 项（阿里云盘 / 115 网盘 / 百度网盘 / 迅雷云盘 / 移动云盘 / 天翼云盘），没有「（未登录）」；临时备份并把本机登录库 `netdiskCookies` 清空后重启：下拉 0 项且禁用、回收站/刷新禁用、状态栏「还没有登录任何网盘：请点右上角「管理网盘登录」登录。」；恢复登录库后重启下拉恢复 6 项（备份文件已删除）。
- CLI 54/54（重建 CLI 1.2.19 后）；静默安装 1.2.19 exit=0，`/api/ping` 返回 1.2.19。

### Note

- 本机登录库里阿里云盘那条已变成普通 Cookie（之前自动捕获读到空 token 时误存），所以打开默认阿里云盘会提示登录过期；在 管理网盘登录 → 阿里云盘 → 网页登录 重新登录一次即可（修复后只会保存带 access_token 的 token）。

## [1.2.18] - 2026-12-15

**百度网盘回收站不再隐藏「彻底删除」「清空回收站」：按钮正常显示并调用百度接口，遇到百度安全验证时弹出说明并可一键打开百度网盘网页版。**

### Changed

- `CLOUD_TRASH_CAPS` 百度改为 (可恢复, 可彻底删除)：`cloud_trash_delete` / `cloud_trash_empty` 真正调用百度 `api/recycle/delete`、`api/recycle/clear`；返回 errno 132 / authwidget（百度官方安全验证）时给出「百度网盘…需要先完成百度安全验证（百度官方限制，Lensing 无法代为验证）…」的明确错误。
- 网盘文件窗口：`UpdateCaps` 六家统一 `_canRestore / _canDelete = true`，百度回收站现在显示 恢复所选 / 彻底删除 / 清空回收站，右键菜单同样可用；状态栏提示改为「· 彻底删除需在百度完成安全验证」。彻底删除/清空被百度安全验证拦下时弹出 `ConfirmDialog`「需要百度安全验证」：列出所选条目、说明百度限制，确认按钮「打开百度网盘回收站」用默认浏览器打开 https://pan.baidu.com/disk/main ，取消则状态栏提示需完成验证。
- 新增本地化 4 条（256→260）：需要百度安全验证、百度网盘彻底删除前需要安全验证、这是百度网盘的限制，Lensing 无法代为验证；可以打开百度网盘网页版回收站手动彻底删除。、打开百度网盘回收站。

### Verified

- 安装版 1.2.18 实测（百度网盘，回收站里之前遗留的测试文件夹 LensingTempTestBD）：回收站视图显示 恢复所选/彻底删除/清空回收站，状态栏「回收站 · 共 1 项 · 彻底删除需在百度完成安全验证」；选中后点彻底删除 → 确认框 → 百度接口返回 errno 132 → 弹出「需要百度安全验证」框（标题/列表/说明/取消/打开百度网盘回收站），点取消后条目仍在、状态栏提示「百度网盘彻底删除需要完成百度安全验证」。
- CLI 54/54（重建 CLI 1.2.18 后）；静默安装 1.2.18 exit=0，`/api/ping` 返回 1.2.18。

## [1.2.17] - 2026-12-15

**修复网盘文件窗口最小化后主界面点不了：网盘文件改为非模态单实例窗口，并禁止最小化。**

### Fixed

- 「网盘文件」窗口原先用 `ShowDialog()` 模态打开，且 `ShowInTaskbar=False`、标题栏带最小化按钮：一旦被最小化（点最小化按钮、Win+Down 或系统菜单），窗口缩成任务栏上的一张小小「网盘文件」预览且没有还原入口，同时主窗口因模态被禁用（`IsWindowEnabled=False`），整个应用看起来卡死、点不了。
- `MainWindow.Netdisk_Click` 改为非模态单实例：第一次点「网盘文件」用 `Show()` 打开（`Owner = this` 保持置顶关系，主窗口保持可用可点击）；已开着时再点只把已有窗口还原并 `Activate()`，不会重复开窗；关闭后引用清空可再次打开。
- `CloudFilesWindow` 标题栏 `ShowMinimize=False` 去掉最小化按钮，并监听 `StateChanged`：若仍被外部最小化（Win+Down / `ShowWindow(SW_MINIMIZE)`）立即恢复为 `Normal`，不会缩没。

### Verified

- 安装版 1.2.17 实测（Win32 + UIA）：打开「网盘文件」后主窗口 `IsWindowEnabled=True`（可点击）、网盘窗口正常可用；再点一次「网盘文件」窗口数仍为 1；对网盘窗口 `ShowWindow(SW_MINIMIZE)` 后 `IsIconic=False`、尺寸回到 1440×1020；关闭网盘窗口后窗口数 0、主窗口仍可用；`/api/ping` 正常。
- CLI 54/54（重建 CLI 1.2.17 后）；静默安装 1.2.17 exit=0，`/api/ping` 返回 1.2.17。

## [1.2.16] - 2026-12-15

**右键菜单样式与主界面统一：网盘文件列表的右键菜单改用和主界面任务右键菜单同一套 WPF-UI Fluent 菜单样式。**

### Changed

- 去掉 1.2.15 自绘的扁平方角右键菜单样式（`RowMenuStyle` / `RowMenuItemStyle` / `RowMenuSeparatorStyle`）；`RowMenu` 直接用 WPF-UI 默认的 ContextMenu / MenuItem 样式（白色圆角卡片 + 阴影 + Fluent 悬停、禁用项浅灰），并和主界面任务右键菜单（`ShowTaskMenu`）一样设置 `Segoe UI Variable Text`、12px、`#2B2B2B` 前景色。两处菜单弹窗宽度同为 300px。
- 菜单项与行为不变：打开 / 下载所选 / 删除所选 / 恢复所选 / 彻底删除 / 清空回收站 / 刷新，按视图显隐与置灰。

### Verified

- 安装版 1.2.16 实测：主界面任务右键菜单（300×289）与网盘列表右键菜单（300×291）截图对比，同为 WPF-UI Fluent 圆角浅色卡片；右键「Java电子书籍」行菜单项状态正确，点「打开」进入 根目录 / Java电子书籍（共 3 项、上一级可用）；双击「我的转存」与上一级返回仍正常。
- CLI 54/54（重建 CLI 1.2.16 后）；静默安装 1.2.16 exit=0，`/api/ping` 返回 1.2.16。

## [1.2.15] - 2026-12-15

**网盘文件列表：修复部分文件夹双击打不开（改为按双击所在行直接打开，不再依赖选中状态），新增右键菜单与键盘操作。**

### Added

- 文件列表右键菜单（扁平浅色样式；右键某行会先选中它，多选时右键已选行保留多选）：
  - 文件视图：打开（选中文件夹时可用）、下载所选（有文件时可用）、删除所选、刷新；
  - 回收站视图：恢复所选、彻底删除、清空回收站、刷新；
  - 不可用项自动置灰；回收站视图隐藏 打开/下载/删除，百度回收站隐藏不可用的彻底删除/清空。
- 键盘操作：列表选中行后按 Enter 打开文件夹，按 Backspace 返回上一级。
- 新增本地化 1 条（255→256）：打开 / Open。

### Changed

- 打开文件夹的判定从 `MouseDoubleClick` + `List.SelectedItem` 改为 `PreviewMouseDown` 中 `ClickCount == 2` 时按鼠标下的那一行（`FindListRow` 沿视觉树找 ListViewItem）直接进入：双击行内图标、名称或空白处都可进入，不再依赖第一下点击是否已把 SelectedItem 更新到位；中键删除共用同一套行命中逻辑。
- 空文件夹（如迅雷云盘的「我的转存」「我的资源」当前确实为空）会正常进入并显示「此文件夹为空」，路径栏显示 根目录 / 我的转存、上一级可用。

### Verified

- 安装版 1.2.15 实测（UIA + 注入鼠标）：迅雷云盘双击「我的转存」→ 路径 根目录 / 我的转存、状态 共 0 项 · 双击文件夹进入、上一级可用；点上一级回到根目录；右键「Java电子书籍」行 → 菜单弹出（225×235）：打开可用、下载所选置灰、删除所选可用、恢复/彻底删除/清空不出现、刷新可用；点「打开」进入 根目录 / Java电子书籍（共 3 项、上一级可用）；回收站模式右键 → 仅 恢复所选/彻底删除/清空回收站/刷新（空回收站均置灰）。
- CLI 54/54（重建 CLI 1.2.15 后）；静默安装 1.2.15 exit=0，`/api/ping` 返回 1.2.15。

## [1.2.14] - 2026-12-15

**网盘文件列表支持鼠标中键快速删除。**

### Added

- 在文件列表任意一行上按鼠标中键：文件视图直接把该行移入网盘回收站（可恢复，不弹确认框，状态栏显示「共 N 项 · 已移入回收站 1 项」）；回收站视图触发该行「彻底删除」，仍走原有红色确认框（不可恢复）。列表加载中/写操作进行中不响应；中键点在空白处不动作。

### Verified

- 安装版 1.2.14 实测（阿里云临时文件夹，用后即删）：文件视图鼠标中键点击一行 → 列表 1→0 项、状态「共 0 项 · 已移入回收站 1 项」；切到回收站看到该行 → 中键 → 弹出确认框 → 确认后 1→0 项、状态「回收站 · 共 0 项 · 已彻底删除 1 项」。
- CLI 54/54（重建 CLI 1.2.14 后）；静默安装 1.2.14 exit=0，`/api/ping` 返回 1.2.14。

## [1.2.13] - 2026-12-15

**修复进入子文件夹后「上一级」按钮仍不可点的问题。**

### Fixed

- 1.2.12 把读取状态（`_loading`）和写操作忙碌状态（`_busy`）拆开后，「上一级」按钮的可用状态只在 `SetBusy` 里更新；双击进入子文件夹（或带着子目录路径切换服务/回收站）只走 `SetLoading`，导致路径已是「根目录 / 我的转存」时「上一级」仍显示灰色不可点。现在 `SetLoading` 里同步 `UpButton.IsEnabled = !_busy && !_inTrash && _stack.Count > 1`：进入子目录后可用，回到根目录后自动置灰，回收站模式下保持禁用。

### Verified

- 1.2.13 安装版冒烟：打开网盘文件窗口、切换迅雷云盘、根目录（`共 3 项`，上一级禁用）、回收站切换均正常；CLI 54/54（重建 CLI 1.2.13 后）；静默安装 1.2.13 exit=0，`/api/ping` 返回 1.2.13。

## [1.2.12] - 2026-12-15

**网盘文件窗口提速：常驻解析器进程、列表短时缓存、加载可打断，并改善加载反馈。**

### Changed

- 常驻解析器进程：`resolve.py` 新增 `--worker` 模式（stdin 逐行传请求文件路径，stdout 以 `@@LENSING-END@@` 分帧）；`Resolver` 在命令是 `py/python … resolve.py` 时复用一个常驻 Python 进程，省去每次请求约 0.2 秒的启动开销；进程异常退出/请求取消时自动重启或回退到一次性进程；带代理的请求仍走一次性进程。
- 迅雷云盘只读 GET 请求复用验证码令牌（约 4 分钟，同一账号），列表与回收站列表少一次换令牌请求（约 0.2 秒）。
- 网盘文件窗口进入回收站时不再调用 `cloud_trash_caps` 解析器（能力固定：百度不可程序彻底删除，其余可），改为本地判断。
- 目录/回收站列表加入短时内存缓存（目录 20 秒、回收站 8 秒）：上一级、来回切换服务/回收站立即显示；「刷新」按钮与删除/恢复/彻底删除/清空操作会绕过或清空缓存。
- 删除/恢复/彻底删除/清空成功后直接在列表里移除对应行并更新状态栏（如「共 1 项 · 已移入回收站 1 项」「回收站 · 共 0 项 · 已恢复 1 项」「回收站已清空」），不再做第二次整表读取。
- 加载可打断：切换服务、进入回收站、上一级、双击文件夹会取消上一次读取并立即开始新读取（取消会终止旧解析器进程）；读取时清空旧列表并显示居中进度条「正在读取…」；读取期间不再禁用导航控件，写操作进行中仍禁用全部控件避免并发。

### Verified

- 解析器常驻 worker 实测：迅雷首次 0.76s、复用验证码令牌后 0.39–0.41s；阿里云盘 0.17s、115 0.27s、百度 0.22s（同进程第二次 0.15s，bdstoken 缓存）、移动云盘 0.41s、天翼 0.25s；1.2.11 每次约 0.4–0.85s。
- 安装版 1.2.12 UIA 计时：打开窗口到空闲约 0.3s；切换迅雷云盘约 0.6s；进回收站约 0.38s；切回文件/再进回收站（缓存命中）约 0.15s（主要是 UIA 轮询开销）；刷新（绕过缓存、走常驻进程）约 0.57s。
- 安装版 1.2.12 回收站全流程回归（临时阿里云测试文件夹，用后即删）：删除→本地移除并显示「已移入回收站 1 项」；回收站恢复→本地移除并显示「已恢复 1 项」；再删除→彻底删除→显示「已彻底删除 1 项」；清空回收站→显示「回收站已清空」与空态；全程服务、计数、状态栏正确。
- CLI 54/54（重建 CLI 1.2.12 后，102.9s）；静默安装 1.2.12 exit=0，`/api/ping` 返回 1.2.12。

## [1.2.11] - 2026-12-15

**网盘文件窗口新增「回收站」：普通删除先移入网盘回收站，回收站里可恢复、彻底删除或清空。**

### Added

- 网盘文件窗口工具栏新增「回收站」切换按钮（垃圾桶图标，激活时浅蓝底蓝字）：切到回收站后路径栏显示「回收站」、表头改为「删除时间」、行项目灰显并带删除时间；底部按钮切换为「恢复所选」「彻底删除」「清空回收站」；空回收站显示「回收站是空的」。
- 解析器协议新增回收站操作：`cloud_trash_caps`（返回各服务能否恢复/彻底删除）、`cloud_trash_list`（`CDIR`/`CFILE` 行，格式同目录列表）、`cloud_trash_restore`、`cloud_trash_delete`、`cloud_trash_empty`。六家网盘均可在 Lensing 里查看回收站并恢复；阿里云盘 / 115 / 迅雷 / 移动云盘 / 天翼云盘支持在应用内彻底删除与清空回收站；百度网盘彻底删除/清空需要百度安全验证，界面会提示到百度网盘网页版或 App 中操作。
- 彻底删除与清空回收站使用应用内 Fluent `ConfirmDialog` 红色危险按钮二次确认；`ConfirmDialog` 同时把窗口标题同步为对话框标题（如「彻底删除文件 · Lensing」）。
- 新增本地化 11 条（244→255）：回收站、恢复所选、彻底删除、清空回收站、删除时间、回收站是空的、清空回收站里的 {0} 项？、清空后文件将被彻底删除，无法恢复。、彻底删除文件、彻底删除选中的 {0} 项？、彻底删除后无法恢复，文件将从网盘永久移除。

### Changed

- 迅雷云盘「删除」改为 `PATCH /drive/v1/files/{id}/trash` 移入回收站（之前用的 `files:batchDelete` 是彻底删除，会跳过回收站）；迅雷验证码令牌改为按接口动作申请并在 meta 中携带真实 user_id（从 OAuth JWT 的 sub 读取），写操作（移入回收站/恢复/彻底删除）才能通过验证。
- 迅雷云盘回收站列表用 `filters={"trashed":{"eq":true}}` 读取，显示移入回收站时间（`modified_time`，不是 10 天后的自动清理时间）；恢复用 `PATCH files/{id}/untrash`，彻底删除用 `POST files:batchDelete`。
- 115 回收站：`rb` 列表、`rb/revert` 恢复、`rb/clean` 按 rid 彻底删除（无需账号密码）；阿里云盘：`v2/recyclebin/list`、`v2/recyclebin/restore`、`adrive/v4/batch` 的 `/file/delete` 彻底删除；移动云盘：`recyclebin/list`、`recyclebin/batchRestore`、`file/batchDelete`；天翼云盘：`open/file/listRecycleBinFilesV3.action` 列表，`RESTORE` / `CLEAR_RECYCLE` / `EMPTY_RECYCLE` 批量任务恢复、彻底删除与清空；百度网盘：`api/recycle/list` 列表、`api/recycle/restore`（`fidlist=[...]`）恢复。

### Verified

- 解析器端到端（临时测试文件夹，用后即删）：迅雷 / 阿里云盘 / 天翼云盘 / 115 各跑通 移入回收站 → 回收站列表 → 恢复 → 再移入 → 彻底删除 → 确认消失；六家 `cloud_trash_list` 均正常返回；百度彻底删除/清空返回「需要百度安全验证」提示。
- 安装版 1.2.11 UIA + PrintWindow：阿里云盘回收站 3 项灰显列表、「删除时间」表头、选中后恢复/彻底删除按钮启用；「彻底删除文件」确认框（690×339）、确认后 3→2 项；恢复后 2→1 项并回到根目录；「清空回收站」确认框确认后 1→0 项并显示「回收站是空的」；切换迅雷云盘回收站（2 项，删除时间 2026-12-15 17:52）、恢复 2→1、彻底删除 1→0；「回收站」切换按钮经 UIA Toggle 触发（Checked/Unchecked 事件）。
- CLI 54/54（重建 CLI 二进制带 1.2.11 版本号后，101.0s）；静默安装 1.2.11 exit=0，`/api/ping` 返回 1.2.11。

## [1.2.10] - 2026-12-15

**网盘登录：每个网盘加「网页登录」按钮，登录后自动记录所需凭据并自动保存关闭。**

### Added

- `NetdiskAccountsWindow` 每行新增「网页登录」按钮（蓝色描边圆角按钮），点击弹出 `NetdiskLoginWindow` 内嵌网页；登录成功后自动读取该网盘所需全部凭据并写入本机 DPAPI 登录库，同时回填该行 Cookie 输入框：普通 Cookie 网盘、阿里云 `localStorage.token`、迅雷 Cookie+`Authorization`+`refresh_token`、移动云 `mail.10086.cn`/`yun.139.com` 合并 Cookie；百度校验 `BDUSS`、115 校验 UID/SEID、天翼新增校验 `COOKIE_LOGIN_USER`。
- `NetdiskLoginWindow` 自动识别登录态：对可校验的六家（阿里云盘 / 115 / 百度 / 迅雷 / 移动云盘 / 天翼云盘）每 1.2 秒检查一次，凭据与打开窗口时的基线不同即自动保存、显示「已保存登录态（N 字符）」并在 0.9 秒后自动关闭（换号登录同样触发）；窗口打开时已有的旧登录态不会误触发。其余网盘仍可点「完成登录」手动保存。
- 网盘账号管理窗口与内嵌网页登录窗口统一改成 `ui:FluentWindow` 风格：自定义标题栏、圆角卡片、描边「取消」+ 蓝色主按钮、圆角网页容器；账号管理副标题改为「点『网页登录』在窗口里登录一次，或直接粘贴 Cookie；只存本机，用 DPAPI 加密。」。新增 3 条本地化（241→244）。

### Verified

- 安装版 1.2.10 实测（UIA + PrintWindow）：网盘登录窗口 10 行均出现「网页登录」按钮；点百度「网页登录」弹出 1000×800 内嵌网页窗口并加载百度网盘登录页，点「取消」正常关闭；账号管理窗口为 Fluent 风格；CLI 54/54；静默安装 1.2.10 exit=0，`/api/ping` 返回 1.2.10。

## [1.2.9] - 2026-12-15

**标题栏绿点与版本号对齐；状态栏去掉多余的技术栈描述。**

### Changed

- 主窗口标题栏：`ApiDot` 增加 `TranslateTransform Y="1.3"`，将绿色/红色 API 状态点在视觉上下移约 1.3 DIP，与右侧版本号及展开后的 API 文字对齐（数字/字母墨迹中心比行框几何中心略低，之前绿点看起来偏高 2px）。
- 状态栏去掉「 · C# / .NET 8 · 分段引擎」的冗余描述，仅保留 `0 个任务 · 0 个活动 · 0 B/s` 与右侧 Northern001。

### Verified

- 安装版 1.2.9 PrintWindow 截图 + 像素测量：绿点外接框中心 y=37.5 与版本号文本墨迹中心 y=37.5 对齐；状态栏仅显示任务统计与署名。
- CLI 54/54；静默安装 1.2.9 exit=0，`/api/ping` 返回 1.2.9。

## [1.2.8] - 2026-12-15

**「删除网盘文件」确认框重做为应用内 Fluent 风格。**

### Added

- 新增 `ConfirmDialog`（`ConfirmDialog.xaml/.cs`，`ui:FluentWindow`）：460 DIP 宽、随内容自适应高度，标题栏仅保留关闭按钮（`ShowMinimize/ShowMaximize=False`）；内容区浅红圆角图标块 + 红色垃圾桶图标（`E74D`）、加粗标题「删除选中的 N 项？」、白色圆角文件列表卡片（最多列前 4 项，超出显示「… 等共 N 项」，长列表可滚动）、灰色提示语；底部「取消」为白底灰边圆角 8 按钮，「删除」为红底白字主按钮（`#C42B1C`，悬停 `#A6281B`，按下 `#8C1F15`）。
- `CloudFilesWindow.Delete_Click` 不再调用系统 `MessageBox.Show`，改用 `ConfirmDialog`，仅在返回 true 时执行删除。
- 本地化新增 6 条（235→241）：删除、删除网盘文件、删除网盘文件 · Lensing、删除选中的 {0} 项？、删除后会移入网盘回收站，可在对应网盘里找回。、… 等共 {0} 项（含英文与 10 套手写翻译）。

### Verified

- 安装版 1.2.8 实测（UIA + PrintWindow）：在网盘文件窗口选中 115 的「最近接收」点「删除所选」，弹出 460×226 DIP 新确认框，文本与按钮正确；点「取消」后对话框关闭、目录仍为 1 项，未执行删除。
- CLI 54/54；静默安装 1.2.8 exit=0，`/api/ping` 返回 1.2.8。

## [1.2.7] - 2026-12-15

**空目录提示改成 Windows 风格文案。**

### Changed

- 网盘文件窗口空目录提示从「这个文件夹是空的」改为「此文件夹为空」（与 Windows 文件资源管理器用词一致），对应的英文与 11 套翻译条目同步替换（文案「这个文件夹是空的」改为「此文件夹为空」；繁體中文「此資料夾為空」）。

### Verified

- 安装版 1.2.7 PrintWindow 截图：「此文件夹为空」正常显示在空目录图标下方。
- CLI 54/54；静默安装 1.2.7 exit=0，`/api/ping` 返回 1.2.7。

## [1.2.6] - 2026-12-15

**网盘文件窗口标题栏的「管理网盘登录」按钮加边框、去省略号。**

### Changed

- 标题栏按钮「管理网盘登录…」改为「管理网盘登录」：新增 `TitleActionButtonStyle`（白底、1px `#D9D9D9` 圆角 8 边框，悬停 `#F8F8F8`/`#BDBDBD`，按下 `#EFEFEF`），人形图标 + 深色文字，不再是无边框灰字加省略号。
- 本地化新增「管理网盘登录」（无省略号）一条（234→235），由原「管理网盘登录…」各语言翻译去掉省略号生成。

### Verified

- 安装版 1.2.6 PrintWindow 截图：标题栏按钮为白底圆角边框、带人形图标与完整「管理网盘登录」文字；点击仍正常打开/关闭「网盘登录 · Lensing」窗口。
- CLI 54/54；静默安装 1.2.6 exit=0，`/api/ping` 返回 1.2.6。

## [1.2.5] - 2026-12-15

**修复网盘下拉框文字被截断。**

### Fixed

- 网盘文件窗口顶部网盘下拉框与设置页语言下拉框：已选文字改为显式 `TextBlock` 直接绑定 `SelectionBoxItem`（不再经 `ContentPresenter` 默认呈现），并去掉 `ToggleButton` 继承的隐式主题样式（`Style="{x:Null}"`），修复「阿里云盘」等中文在部分 DPI/字体环境下下半截被裁切的问题；文字垂直居中、过长省略。

### Verified

- 安装版 1.2.5 PrintWindow 截图：网盘下拉框「阿里云盘」四字完整显示；设置页「跟随系统 · 简体中文」完整且左对齐。
- CLI 54/54；静默安装 1.2.5 exit=0，`/api/ping` 返回 1.2.5。

## [1.2.4] - 2026-12-15

**界面细节：设置页语言下拉框左对齐；「网盘文件」窗口按主界面风格重做。**

### Changed

- 设置 → 启动与语言：界面语言下拉框改为左对齐（与标签、上方输入框左边缘齐平，之前因固定宽度加默认拉伸而居中，显得突兀）。
- 「网盘文件」窗口重做为与主界面一致的 Fluent 风格：`ui:FluentWindow` 自定义标题栏（右侧保留「管理网盘登录…」）、窗口底色 `#F3F3F3`、白色圆角 12 列表卡片；自绘网盘下拉框（圆角、阴影弹层、选中勾）；「上一级 / 刷新」带图标，路径改为带文件夹图标的圆角面包屑条；列表去掉旧式 GridView 表头，改为自绘列头 + 46px 行（文件夹浅蓝图标块、文件浅灰图标块、悬停/多选高亮）；空目录显示「这个文件夹是空的」空状态；底栏「下载所选」改为蓝色主按钮（选中文件才可用），删除/关闭为文字按钮；窗口 960×680、最小 760×520。
- 本地化新增 10 条（224→234）：上一级、刷新、下载所选、删除所选、名称、大小、修改时间、根目录、这个文件夹是空的、（未登录）；网盘文件窗口标题栏、服务名、空状态与未登录后缀同步翻译。

### Verified

- 安装版 1.2.4 截图目检：网盘文件窗口为 Fluent 标题栏 + 圆角卡片 + 自绘行，空目录空状态正常；115 根目录显示文件夹行，进入「最近接收」显示 2 个文件行，选中文件夹时删除可用、选中文件时下载/删除可用；主界面工具栏「网盘文件」仍直接打开该窗口。
- 设置页语言下拉框左边缘与「界面语言」标签齐平（PrintWindow 截图 + UIA 坐标核对）。
- CLI 54/54；静默安装 1.2.4 exit=0，`/api/ping` 1.2.4。

## [1.2.3] - 2026-12-15

**「网盘文件」搬到主界面工具栏；修复设置页语言下拉框错位与宽度异常。**

### Changed

- 主界面工具栏「新建下载」旁边新增「网盘文件」按钮（文件夹图标 + 文字，浅灰胶囊），直接打开统一的网盘文件窗口，不再需要先进设置。
- 「管理网盘登录…」按钮从设置移到「网盘文件」窗口右上角；在窗口内登录/保存后立即保存登录库（DPAPI）并重新读取当前网盘目录，未登录的服务可直接切换后点右上角登录。设置页「连接」卡片移除这两个按钮。
- 语言下拉框修复：ToggleButton 显式拉伸，完整显示 300 DIP 宽度（之前只有文字宽度）；语言列表的滚轮事件不再穿透滚动后面的设置页（之前滚一下滚轮，设置页上移而下拉弹层留在原地，看起来像「分裂」了），弹层内滚轮只滚动语言列表；设置页自身滚动（拖滚动条等）时自动收起语言下拉框。
- 本地化：`网盘文件`、`网盘文件 · Lensing` 加入 11 套手写翻译表（222→224 条）。

### Verified

- 主界面工具栏与设置页截图目检；语言下拉框 300 DIP 宽，在弹层内滚轮两次保持展开并与控件对齐，拖设置页滚动会收起。
- 安装版 1.2.3 使用现有六家登录库打开网盘文件窗口：六家切换、右上角管理网盘登录可用；CLI 54/54。

## [1.2.2] - 2026-12-15

**网盘文件管理升级为统一窗口：一个界面切换六家网盘（阿里云盘 / 115 网盘 / 百度网盘 / 迅雷云盘 / 移动云盘 / 天翼云盘）。**

### Added

- 设置 → 连接 → 「网盘文件…」下拉框列出六家网盘，默认选中已登录的第一家，未登录的标注「未登录」；切换后自动回到根目录读取。六家统一支持目录浏览（多级文件夹）、多选文件「下载所选」（保留原名与扩展名）、多选文件/文件夹「删除所选」（二次确认后移入网盘回收站）。
- 解析器 `cloud_list` / `cloud_delete` / `cloud_direct` 扩展到全部六家实现：阿里云盘（`adrive/v3/file/list`、`adrive/v2/file/get_download_url`、`v2/recyclebin/trash`，token 过期自动 refresh）；115 网盘（`webapi.115.com/files` 列表、`files/download?dl=1` → dl302 JSON + CDN cookie jar → Range 206、`rb/delete` 表单 `fid[n]`）；百度网盘（`api/list`、`api/filemetas`、`api/filemanager?opera=delete`，`bdstoken` 缓存）；移动云盘（`user-njs.yun.139.com/user/route/qryRoutePolicy` 取个人云 host、`/file/list`、`/file/getDownloadUrl`、`/recyclebin/batchTrash`，带 mcloud-sign）；天翼云盘（`open/file/listFiles.action`、`getFileDownloadUrl.action` + 302、`batch/createBatchTask.action` DELETE 任务并轮询 `checkBatchTask.action`）。
- 需要附带元数据的文件使用不透明 id 令牌：天翼 `fileId|isFolder|name`、115 `fid|pickcode`、百度 `fsId|path`；窗口只透传，解析器在删除/下载时还原。天翼列表修正了文件夹 id 为 0 时被当作空值跳过的问题。

### Verified

- 六家 `cloud_list` 实测：阿里云盘根 0 项、115 根 1 文件夹（子目录 2 文件）、百度根 1 文件夹、迅雷根 61 项（18 文件夹 + 43 文件）、移动云盘根 2 文件夹、天翼根 8 项（6 文件夹 + 2 文件）。115 直链 Range 206（262 B `checklist.chk`）；天翼直链 Range 206（11,496,566 B `欢迎使用天翼云盘.pdf`）。
- 删除接口用各网盘临时测试文件夹（`LensingTempTest115/TY/ALI/BD/139`）逐一验证：创建 → 列表确认 → 删除 → 列表确认消失，全部清理，未触碰用户原有文件；迅雷删除沿用 `files:batchDelete`。
- CLI 54/54。

## [1.2.1] - 2026-12-15

**迅雷网盘自动续期 + 网盘文件管理（查看 / 下载 / 删除）。**

### Added

- 设置 → 连接新增「网盘文件…」：查看迅雷云盘里的文件与文件夹，双击进入目录、`上一级` 返回，支持勾选文件「下载所选」、勾选文件/文件夹「删除所选」（删除前二次确认，移入网盘回收站）。解析器协议新增 `op=cloud_list` / `op=cloud_delete` / `op=cloud_direct`。
- 迅雷 OAuth 自动续期：应用内登录同时保存 `refresh_token`；解析器在 `access_token` 过期/快过期时自动调用迅雷网页版刷新接口换取新令牌，并用当前用户 DPAPI 加密缓存在解析器目录，不再每 12 小时要求重新登录；刷新失败时自动退回 Cookie-only（列表和小文件直链仍可用）。
- 浏览器扩展登录态同步增强：迅雷同步 Cookie + OAuth `Authorization` + `refresh_token`；访问已登录网盘页面时每 10 分钟（或令牌变化时）自动重新同步登录态到本机登录库。

### Fixed

- 迅雷错误码 9 按消息区分「云盘空间不足」与「验证码令牌失效」，空间不足时明确提示需要清理迅雷云盘空间，不再误报为验证码问题。
- 「网盘文件…」下载所选文件时保留网盘原文件名（含扩展名），不再退回用直链域名当文件名；新增任务显式文件名标记 `ExplicitName`（下载管理器/任务模型）。

## [1.2.0] - 2026-12-15

**十家网盘（夸克 / UC / 123 / 阿里 / 115 / 百度 / 迅雷 / 移动 / 天翼 / 蓝奏）分享解析全部接入并实测；修复系统代理切换后连接超时，YouTube 等悬浮按钮改走 yt-dlp。**

### Added

- 私有网盘解析器接入迅雷云盘：分享与子目录递归、提取码、分页；非压缩包文件可直接换直链；登录后普通分享自动转存，zip/rar/7z 等压缩包按需改名后取直链，下载完成清理转存副本。
- 迅雷云盘应用内登录同时保存 Cookie 与 OAuth `Authorization`（加密存本机），供转存取直链使用。
- 私有解析器接入移动云盘：AES 匿名列目录/子目录/提取码/分页；登录后带 `mcloud-sign` 换直链；应用内登录改用移动版登录页并合并 `mail.10086.cn`/`yun.139.com` Cookie。
- 私有解析器接入天翼云盘：匿名 `getShareInfoByCodeV2` 读取分享信息、`checkAccessCode` 校验提取码并取 `shareId`、`listShareDir` 递归列目录（100 条/页）；登录 Cookie 调用 `getFileDownloadUrl.action` 拿 `fileDownloadUrl` 并跟随 302 到 CDN 直链；天翼接口优先直连（绕过系统代理），IP 校验失败时退回系统代理。
- 私有解析器接入蓝奏云：分享页 iframe → `ajaxfiles.php` 换直链 / 带提取码单文件走 `ajaxfile.php` / 文件夹走 `filemoreajax.php` 分页（50 条/页）；本地解 `acw_sc__v2` JS 挑战并取最终 CDN 直链；公开分享免登录。
- 私有解析器接入百度网盘直链：2026 版分享页登录后带提取码仍需先 `share/verify`（`BDCLND`），再用 `share/tplconfig` 取 `sign`/`timestamp`、页面内联脚本取 `jsToken`、`BDCLND` 得 `sekey`，`POST /api/sharedownload` 换 `d.pcs.baidu.com` 直链；登录后 `uk` 是登录者、必须用 `share_uk`。实测 31 个文件的公开分享、507,364 B pptx 在安装版下载完成；超限大文件返回明确提示。
- 新建下载不再为蓝奏云强制登录（公开分享免登录）；天翼云盘应用内登录页改为直接打开 `https://cloud.189.cn/web/login.html`。
- 修复：Windows 系统代理（如 Clash）在 Lensing 启动之后才开启/切换/关闭时，下载引擎仍按进程启动时缓存的设置直连，导致 YouTube 等需要代理的链接报「无法获取链接（连接超时）」；现在每次创建下载/探测连接都会重新读取系统代理（注册表 `ProxyEnable`/`ProxyServer`）与常见代理环境变量。
- 扩展悬浮「Lensing」按钮：YouTube/X/Instagram/TikTok 等提取站点优先走 yt-dlp 外部提取（音视频合并、不会拿过期且绑定代理出口 IP 的无声音视频轨），提取失败才回退页面嗅探。
- 文档：新增 `docs/privacy.md` 与 `docs/code-signing-policy.md`，README/Release 加入 SignPath Foundation 署名，并记录 SignPath 申请进度。

## [1.1.38] - 2026-12-14

**界面语言扩展为 12 种，语言选择改成下拉框。**

### Added

- 设置 → 启动与语言 → 界面语言：简体中文、繁體中文、English、日本語、한국어、Français、Deutsch、Español、Italiano、Polski、Português、Русский（与 0.x GUI 的 12 语言一致）。点击后展开一屏列出全部语言，条目使用各语言本名；保留「跟随系统」，并显示系统实际解析到的语言。
- 跟随系统按 Windows 显示语言自动匹配：`zh-TW`/`zh-HK`/`zh-MO`/Hant → 繁體中文，其余按两字母代码落到对应语言，未知语言回退 English。
- 12 套手写翻译表（简体中文为原文，另有 11 套），覆盖窗口、按钮、提示、任务状态、网盘名称、解析器与引擎错误，共 222 条；占位符与原文一一对应，术语沿用旧版 12 语言表（設定/下載、ダウンロード、다운로드、Téléchargement、Download、Descarga、Download、Pobieranie、Download、Загрузка），不是机器翻译。
- 设置里的代理、解析器、提取器占位文字也会随界面语言翻译。

### Changed

- 三枚语言胶囊改为自绘下拉框：圆角、悬停、选中勾、弹出阴影；展开后 13 行（跟随系统 + 12 语言），宽度 300，避免日/德长文案截断。
- `Loc` 从「中文→英文」单表改为多语言表；`UiLocalizer` 对除简体中文外的所有语言生效。
- 网盘登录标题改为格式串 `登录 {0}`，语序可随语言调整（如 Connexion à {0}、{0} にログイン）。

### Verified

- 目检 日本語、繁體中文、English、Русский、Deutsch、Français、한국어 的主窗口、设置与新建下载；下拉框展开、选择、保存与重启生效（`lang=fr`）。
- CLI 54/54。

## [1.1.37] - 2026-12-14

**设置里新增开机自启与界面语言切换。**

### Added

- 设置 → 启动与语言：勾选「开机自动启动（登录后最小化到托盘）」后，写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Lensing`，值为 `"<exe>" --tray`；启动时自动修复路径，关闭时删除该值。`--tray` 启动只留托盘图标，不弹主窗口。
- 设置 → 启动与语言 → 界面语言：跟随系统 / 简体中文 / English。语言保存到 `Lensing.ini` 的 `lang`，下次启动生效；在设置里切换会提示并可直接重启，重启后的实例会等旧实例释放单实例锁再接管。
- 英文界面覆盖主窗口、新建下载、设置、解析结果、网盘登录/账号、托盘菜单、任务状态和常见错误提示；新增 `Loc.cs`（中文原文→英文）与 `UiLocalizer`（窗口加载时翻译静态控件）。
- 安装程序卸载时同时清理开机自启的 Run 值。

### Changed

- 任务状态、底部统计、错误提示等动态文本改为经 `Loc` 输出，英文界面下不会回退成中文。
- 设置里的语言选择用三枚圆角胶囊代替下拉框，与现有 Win11 风格一致。

## [1.1.36] - 2026-12-14

**安装程序换成现代向导（Inno Setup 7）。**

### Changed

- 安装程序从 NSIS 换成 Inno Setup 7：左侧品牌插画（淡金光束 + Lensing 字标）、欢迎/完成页、现代按钮；完成页可直接勾选「运行 Lensing」。
- 安装路径可修改，默认 `%LOCALAPPDATA%\Programs\Lensing`，普通用户权限，不需要管理员。
- 「创建快捷方式」页可选：桌面快捷方式默认不勾选，开始菜单快捷方式默认勾选；卸载项写入标准应用列表。
- 从旧 NSIS 安装升级时，自动删除旧卸载项、旧开始菜单文件夹和旧 `uninstall.exe`；桌面快捷方式跟随本次勾选。TurboGet 的 ini/tasks 一次性迁移继续保留。
- 卸载时询问是否删除设置、任务和日志（静默卸载默认保留）；浏览器 native host 注册和程序文件始终清理。
- 静默安装参数改为 Inno 的 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=...`；CI 下载并静默安装 Inno Setup 7 后编译。
- 安装包约 51.2 MB（Inno lzma2/ultra64），比 NSIS 版略大。

### Verified

- 欢迎 / 目录 / 快捷方式 / 完成页逐页截图：默认路径可改，桌面未勾选、开始菜单已勾选。
- 旧 NSIS 版覆盖安装：旧卸载项被替换为 Inno 卸载项，设置、任务和 `resolvers` 目录保留；完成页「运行 Lensing」可启动。
- CLI 54/54，CI 通过。

## [1.1.35] - 2026-12-14

**设置/新建下载的「浏览…」换成文件夹图标，并去掉突然出现的焦点黑框。**

### Changed

- 默认保存目录右侧的「浏览…」文本按钮改为文件夹图标按钮（Segoe Fluent Icons `E838`，与主界面「打开所在文件夹」同款），尺寸 34×34，悬停有浅色底，提示「浏览文件夹…」；设置与新建下载两个窗口同步。
- 去掉 `ScrollViewer` / `ListBox` 的默认键盘焦点框（`FocusVisualStyle="{x:Null}"`）：设置、新建下载、解析结果、任务列表在点击空白、切换窗口或关闭目录选择框后，不会再突然出现一圈黑色边框。输入框自身的蓝色聚焦边框保留。

## [1.1.34] - 2026-12-14

**滚动条更像 Windows 11：平时很淡，滚动时浮现；滚轮滑行再放慢一点。**

### Changed

- 滚动条改为自动淡出：空闲约 1.1 s 后整体淡到 30% 不透明度，鼠标移到滚动条或内容滚动时 120 ms 内恢复到全亮，离开后再次淡出；四个滚动区域（任务列表、新建下载、设置、解析结果）共用。
- 鼠标只要进入滚动条 10 px 热区（不只按住滑块）就会把滑块从 4 px 展开到 6 px；用 `RelativeSource` 绑定祖先 `ScrollBar.IsMouseOver` 实现。
- 滚轮/翻页缓动时间常数 60→75 ms，一格滚轮滑行约 260 ms，比之前更接近 WinUI 的惯性感，同时保留 1 px 收敛与 1.2 s 强制落位。

### Verified

- 30 个任务、滚轮 6 格：滚动中滑块清晰可见，停手 1.9 s 后 PrintWindow 截图里滑块淡到接近背景；滚动距离与命中位置正常。
- 真机硬件渲染（Tier 2），CLI 54/54，CI 通过。

## [1.1.33] - 2026-12-14

**滚动跟手度对齐 Windows 设置：恢复硬件渲染，动画改成逐帧；滚动条更细。**

### Changed

- 恢复 WPF 硬件渲染（默认）。1.1.3 的软件渲染只是压缩单文件白屏的兜底；现在安装包本身是未压缩单文件，实测 Tier 2 硬件渲染下首启、最小化/恢复、托盘隐藏→第二实例唤出都正常。个别机器若遇白屏，可设环境变量 `LENSING_SOFTWARE_RENDER=1` 强制软件渲染。
- 滚轮/翻页平滑从 15 ms `DispatcherTimer` 改为 `CompositionTarget.Rendering` 逐帧驱动：按真实帧间隔缓动，并对同一个 `RenderingTime` 去重，避免滚动时触发上千次渲染回调；收敛阈值放宽到 1 px，最后一次输入 1.2 s 后强制落位，防止像素虚拟化量化导致动画空转。
- 边界压缩回弹也改成逐帧、真实 `dt` 的弹簧，不再依赖固定 16 ms 步长。
- 滚动条视觉宽度 8 px → 4 px（悬停/拖动 6 px），命中宽度 12 px → 10 px；默认颜色更浅、降低不透明度，轨道只在悬停时淡淡的出现。

### Verified

- 30 个任务、滚轮 8 格：动画共 127 帧，帧间隔均值 6.7 ms、最大 22.4 ms，仅 2 帧 >20 ms。首次逐帧实现未按 `RenderingTime` 去重时，同样操作产生了 120,314 次回调；去重并加收敛阈值后回到真实帧数。
- 最小化/恢复、关闭到托盘后第二实例唤出，PrintWindow 截图内容完整，无白屏。

## [1.1.32] - 2026-12-14

**所有识别到的网盘都走同一套登录：缺登录态就先弹窗，登一次长期记住。**

### Changed

- 内嵌登录窗口从夸克 / UC / 阿里云盘 / 115 扩展到全部十家已识别网盘：百度、123 云盘、迅雷、移动云盘、蓝奏云、天翼云盘缺少登录态时，新建下载也会在解析前弹出对应登录页。
- 百度网盘在点「完成登录」时会检查 `BDUSS`：没有真正登录时不会保存游客 Cookie，窗口保持并提示先登录。
- 登录态仍按网盘分开保存（DPAPI），任务、403 重解析与 `/api/resolve` 共用；取消登录会明确提示，可再次点开始重试。

## [1.1.31] - 2026-12-14

**网盘登录搬进应用内：识别到需要登录的网盘时直接弹窗，登一次就记住。**

### Added

- 夸克 / UC / 阿里云盘 / 115 网盘没有本机登录态时，新建下载会在开始解析前弹出内嵌登录窗口（WebView2），在窗口里正常登录后关闭即可；Cookie 用 DPAPI 加密写入 `Lensing.ini`，下次解析直接使用，不用再登。
- 内嵌登录使用程序自己的持久化 WebView2 配置目录（`%LOCALAPPDATA%\Lensing\WebView2`），登录状态跨任务保留；取消登录会明确提示，可再次点开始重试。
- 解析器接入 115 网盘：网页版 `share/snap` 递归列目录、`share/downurl` 换取直链；公开分享、提取码、登录态均已实测，GUI 勾选单个文件下载成功（499,723 字节，SHA-256 校验一致）。

### Changed

- 勾选文件后换直链失败时，错误信息会带上具体文件名（例如大文件在 115 提示“空间不足”），不再只显示一句笼统的“转存失败”。
- 115 解析结果提示会说明：下载前逐个换直链，大文件需要云盘留有足够空间；换直链成功的 NOTE 按实际网盘显示。

## [1.1.30] - 2026-12-14

**滚动条回弹改成 iOS 式软弹簧：压缩降回来，不再瞬间硬压。**

### Changed

- 去掉 1.1.29 的瞬间压到 84% 和快速回弹；撞到边界后先保持约 180ms 的轻柔压缩（目标 88%），再用阻尼比约 0.75、响应约 0.4s 的弹簧回弹，接近 iOS 音量 HUD 的手感。
- 连续滚轮停在边界只会延长这段轻柔压缩，不会每格重新硬跳，消除卡顿感。
- 静态时滑块仍保持原长；只有边界才有这段软压缩。

## [1.1.29] - 2026-12-14

**滚动条边界压缩更明显，回弹更有弹性。**

### Changed

- 撞到边界时滑块直接压到 84%（约 16%，之前 10%），再交给低阻尼弹簧回弹；实测会冲过原长约 3–4% 再落回，回弹感更明显。
- 压缩用边界为锚点（顶部向下、底部向上），释放时滑块略微变窄，保留一点“挤压”的体积感。

## [1.1.28] - 2026-12-14

**任务行支持中键移除、右键菜单。**

### Added

- 任务行中键单击：移除该任务（与 Delete 键一致，只移除任务记录，保留已下载文件；要连文件一起删仍走菜单「移除并删除文件」）。
- 任务行右键：选中该行并在鼠标位置打开同一个任务菜单（打开文件/目录、复制地址/SHA-256、重试/暂停/取消、移除）。

## [1.1.27] - 2026-12-14

**点击窗口上边框 / 标题栏后，搜索框也会退出聚焦。**

### Fixed

- 1.1.26 的清除逻辑只走 `PreviewMouseDown`（客户区）；点上边框、标题栏等非客户区不会触发，搜索框继续亮蓝边。窗口 `HwndSource` 钩子现在处理 `WM_NCLBUTTONDOWN` / `WM_NCLBUTTONDBLCLK` / `WM_NCRBUTTONDOWN`，同样清除搜索焦点。

## [1.1.26] - 2026-12-14

**点击窗口其他地方后，搜索框不再一直亮着聚焦边框。**

### Fixed

- WPF 在点击背景、任务行等非可聚焦区域时不会移动键盘焦点，搜索框会保持蓝色聚焦边框，看起来像“选中状态没退出”。窗口 `PreviewMouseDown` 现在检查焦点：焦点在搜索框且点击落在搜索卡片之外时 `Keyboard.ClearFocus()`；清空状态下占位文字也恢复显示。

## [1.1.25] - 2026-12-14

**滚轮滚到底就压缩，不必先把列表停稳或点滚动条。**

### Fixed

- 边界压缩在“滚轮滚到底后停手”时仍不触发：`ScrollSmoother` 最后一步吸附通常小于 0.5px，`ScrollBarFeel` 的 `ScrollChanged` 阈值和 0.5px 边界容差都把它过滤掉了；点过滚动条会把偏移精确设到 max，所以看起来“只有点过滚动条才有用”。
- `ScrollSmoother` 新增 `EdgeHit`：滚轮/轨道翻页的目标越过 0 或 max 时直接通知 `ScrollBarFeel`，不等偏移追上来；`ScrollChanged` 改为 2px 容差 + 任意正向移动（>0.01px）即判定到边。现在最后一下滚轮就会压缩。

### Changed

- 压缩幅度 12% → 10%，弹簧更接近临界、释放更慢，几乎不弹跳，观感更丝滑。

## [1.1.24] - 2026-12-14

**边界压缩不再依赖先点滚动条；滚轮更细腻。**

### Fixed

- 滚动条未选中时，鼠标在列表里滚轮撞到顶/底不触发压缩；`ScrollBarFeel` 现在先于 `ScrollSmoother` 注册滚轮处理，列表任意位置滚到边界都会压缩。

### Changed

- 压缩幅度 20% → 12%，弹簧阻尼更接近临界、衰减更慢，回弹更柔、弹跳更少。
- 滚轮步长 68 → 56（设置/新建下载 48）；`ScrollSmoother` 改为按真实时间做指数缓出（约 60ms 时间常数），帧率波动下依旧顺滑。

## [1.1.23] - 2026-12-14

**滚动条不再拉长：正常滚动保持原长，撞到顶/底才压缩。**

### Changed

- 去掉滚动过程中按速度拉长滑块的效果；主列表、设置、新建下载、解析选择器在正常滚动时滑块长度恒定。
- 到达顶部或底部时触发边界压缩：顶端以滑块上边为锚点向下压，底端以下边为锚点向上压（约 20% 高度、配合变宽），随后阻尼弹簧回弹；滚轮继续往边界滚、拖滑块撞到边缘都会触发。
- 压缩只改 `RenderTransform`，布局、拖动和点击区域不变。

## [1.1.22] - 2026-12-14

**设置和新建下载的滚动条也有回弹了。**

### Changed

- 设置、新建下载两个窗口的滚动区域接入 `ScrollBarFeel`：滚轮/拖动时滑块同样拉伸、变窄并回弹；滚轮步长统一为 56px、缓出。
- 解析结果选择器与任务列表保持 1.1.21 的像素级平滑滚动。

## [1.1.21] - 2026-12-14

**任务列表滚动更跟手，滚动条会“呼吸”。**

### Changed

- 任务列表改为像素级虚拟化滚动（`ScrollUnit=Pixel` + `VirtualizationMode=Recycling`），不再按整行跳；滚轮接入 `ScrollSmoother`（68px/格、约 200ms 缓出），拖动滑块与点轨道翻页也都是像素级。
- 新增 `ScrollBarFeel`：内容移动时滑块沿轨道拉伸、略微变窄（最多约 1.42 倍），停下用阻尼弹簧回弹并轻微挤压；只动 `RenderTransform`，不改变布局与点击区域。
- 解析结果文件选择器的滚动条也使用同一回弹效果。

## [1.1.20] - 2026-12-14

**修掉两处碍眼的 UI：图标按钮的提示文字变成方框、搜索框聚焦时的粗蓝线。**

### Fixed

- 任务行与工具栏的图标按钮使用 `Segoe Fluent Icons`，WPF 的 ToolTip 继承了图标字体，中文提示（更多操作 / 打开所在文件夹 / 设置）全变成 □。为 ToolTip 增加全局样式：固定界面字体、12px、白底浅边框圆角卡片。
- 搜索框使用主题默认 TextBox 模板，聚焦时会画一条粗的蓝色下划线，并与圆角外框错位。改为无边框文本宿主 + 外层圆角卡片；聚焦/悬停只改变 1px 边框颜色（浅蓝 / 浅灰），光标与选区使用主题色。

## [1.1.19] - 2026-12-13

**阿里云盘分享可以直接下载；登录态由扩展自动同步。**

### Added

- 扩展自动同步网盘登录态：在 alipan.com / 夸克 / UC / 123 等站点打开页面后，浮动条脚本把阿里云 `localStorage.token` 或当前站点 Cookie 交给本机 `/api/netdisk-login`，DPAPI 存入登录库；每家只需登录一次。
- 阿里云盘分享下载：阿里网页已不再直接给分享文件的下载直链，Lensing 现在在勾选文件后逐个转存到你的云盘、换出 CDN 直链再下载，任务完成自动删除转存副本；直链过期（403）时复用同一副本刷新，不会重复转存。阿里云 `access_token` 约 2 小时过期，解析器会自动用登录 JSON 里的 `refresh_token` 续期，不需要每次重新登录。
- 协议新增 FILE 第 8/9 字段：`pending`（待转存标记）与 `cleanup`（下载后要清理的副本）；新增解析器 `op=direct` / `op=cleanup` 内部操作。
- `/api/resolve` 返回的文件带 `pending` / `cleanup` 字段。

### Fixed

- 网盘解析器不再继承全局代理（此前 Clash 未启动时阿里云解析会直接“连接被拒绝”）；代理只传给外部提取器 / yt-dlp。
- 扩展浮动条在内容脚本过期时的提示改为「重新加载扩展并刷新本页」，不再误报“请先运行 lensing serve”。

## [1.1.18] - 2026-12-13

**浏览器扩展里点 Lensing 也能直接下 YouTube。**

### Added

- `/api/extract` 新增 `add=1`：解析后直接按文件批量建任务，返回 `ids`；任务标记 `ViaExtractor`，403 时会重新提取。
- 扩展浮动条：在 YouTube、youtu.be、X/Twitter、Instagram、TikTok、Vimeo、Facebook、Twitch 页面没有嗅探到普通媒体时，点 Lensing 会自动调用本机外部提取器并建任务，不再只提示“还没抓到媒体”。
- 扩展新增 `tg-extract` 消息（页面 URL → `/api/extract?add=1`），自动带当前站点 Cookie 并在失败时拉起桌面程序。

## [1.1.17] - 2026-12-13

**通用外部提取器：YouTube / X 等签名站点交给 yt-dlp。**

### Added

- 新建下载新增「外部提取器（YouTube / X 等签名站点）」勾选；YouTube、youtu.be、X/Twitter、Instagram、TikTok、Vimeo、Facebook、Twitch 页面链接会自动勾选。
- 设置 → 连接新增「外部提取器命令」，留空自动查找程序目录的 `extractors\ytdlp.py` / `extract.exe`。
- 内置 `extractors\ytdlp.py`：调用 `yt-dlp -J`，选最佳组合格式；没有时选最佳视频 + 最佳音频（优先 http(s) 直链、MP4/M4A），按协议输出 FILE 行，第 8 个字段携带音频直链。
- 存在音频轨时，引擎分别下载视频与音频并用 ffmpeg 合并为 MP4，进度按两条轨道显示。
- 本地 API 新增 `/api/extract`（只使用本机配置的提取器，请求方不能传命令），返回文件带 `audio` 字段；配置的代理会传给提取器与 yt-dlp。
- 外部提取器任务遇到 403 会重新提取一次。

### Fixed

- 解析器/提取器创建的任务现在按文件列表里的文件名落盘；此前 YouTube 任务会被存成 `videoplayback.mp4`。

## [1.1.16] - 2026-12-13

**修复任务「更多」菜单中文变成方块。**

### Fixed

- 任务行的「…」按钮使用 `Segoe Fluent Icons`，代码里弹出的 `ContextMenu` 继承了图标字体，导致「打开文件 / 复制地址」等中文菜单项全部渲染成 □；菜单现在显式使用界面字体（Segoe UI Variable Text / Microsoft YaHei UI），中文正常显示。

## [1.1.15] - 2026-12-13

**网盘登录一次，链接自动识别服务。**

### Added

- 设置 → 连接 → 管理网盘登录…：为夸克/UC/百度/阿里/115/123/迅雷/移动/蓝奏/天翼各存一份 Cookie，只存本机、DPAPI 加密；新建下载与 `/api/resolve` 按分享链接的域名自动取用（高级选项手填的 Cookie 优先）。
- `PanServices` 服务注册表：常见分享域名统一识别，新建下载自动勾选「网盘分享链接」；覆盖 `drive.quark.cn`、`fast.uc.cn`、123 的多个域名与蓝奏的众多备用域名。
- 解析器未接入的网盘会明确提示「X 的解析器还没接入」，不再被当成普通直链。

### Changed

- 私有解析器 `resolvers/resolve.py` 同步识别全部域名；当前真正可解析的仍是夸克/UC（列表匿名可读、下载直链需本人登录 Cookie）。
- 403 自动重解析时，如果任务没有记录分享页 Cookie，会从网盘登录库按域名取用。

## [1.1.14] - 2026-12-13

**网盘分享链接接入图形界面。**

### Added

- 新建下载：粘贴夸克/UC/百度/阿里/115/123pan/迅雷/天翼/蓝奏等分享链接时自动勾选「网盘分享链接」，并从链接的 `?pwd=` 参数自动填提取码。
- 解析流程：开始下载后在本机运行外部解析器（协议 v1；`resolvers\resolve.exe`、`resolvers\resolve.py` 自动发现，或在设置里指定命令），弹出文件列表可勾选/全选，按所选文件批量建任务；每个文件可用解析器给出的直链、Referer、Cookie 与 User-Agent。
- 任务持久化：解析来源、分享页 Cookie、提取码用 DPAPI 加密保存；下载中遇到 403 自动重跑解析器、按文件名换新直链并重试一次。
- 设置 → 连接：新增「网盘解析器命令」，留空时自动查找程序目录的 `resolvers`。
- 本地 API：新增 `/api/resolve`（只使用 ini/自动发现的解析器，请求方不能传命令），返回文件直链列表与每个文件的 Referer/Cookie/UA。

### Fixed

- 探测请求没有使用任务自己的 User-Agent（解析器为单个文件指定 UA 时，探测与下载行为不一致）。

## [1.1.13] - 2026-12-13

**搜索框光标不再压住占位文字。**

### Fixed

- 「搜索任务」提示与输入框共用一个位置，聚焦时黑色光标正好压在“搜”字上；现在聚焦即隐藏提示，失焦且内容为空时恢复。

## [1.1.12] - 2026-12-13

**设置与新建下载的滚动条统一并顺手。**

### Changed

- 滚动条样式提到 App 级：12 px 热区、8 px 圆角滑块（最小 30 px）、悬停显示浅色轨道并加深滑块；设置、新建下载与主窗口任务列表一致。
- 新增共享 `ScrollSmoother`：滚轮约 200 ms 缓出滑动，点击空白轨道平滑翻一屏，拖动滑块不变；设置与新建下载都接入。
- 新建下载的折叠缓存、滚动回卷等 1.1.11 行为保留。

## [1.1.11] - 2026-12-13

**收起高级选项更跟手。**

### Changed

- 收起时长 240→160 ms，更干脆。
- 展开/收起动画期间给高级选项内容加 `BitmapCache`，折叠时按缓存位图裁切，减少软件渲染下逐帧重绘；动画结束立即清除，静态文字仍为原生渲染。
- 滚动状态下的收起仍平滑回卷（120→0 约 200 ms），结尾 1 px 修正。

## [1.1.10] - 2026-12-13

**修复高级选项在滚动状态下收起的跳动。**

### Fixed

- 表单滚到底后再点「高级选项」收起时，布局高度瞬间减少会让 ScrollViewer 把滚动位置从 120 px 直接夹到 0，看起来“卡”一下。现在收起动画同时把滚动位置平滑滑回新的最大值（实测 120→0 约 200 ms，结尾仅 1 px 修正）。

## [1.1.9] - 2026-12-13

**新建下载的滚动改为平滑滚动。**

### Changed

- 滚轮每格不再瞬间跳 52 px，而是约 200 ms 的缓出滑动；高分辨率滚轮与触控板同样适用。
- 点击滚动条空白轨道可向上/向下翻一屏（同样平滑）；拖动滑块不变。
- 鼠标位于本身可滚动的输入框上时，仍优先滚动输入框。

## [1.1.8] - 2026-12-13

**高级选项弹性展开，滚动条重做。**

### Changed

- 「高级选项」展开改为弹性动画：内容 520 ms 关键帧从 -26 px 落到 0（中途 +9 px 过冲、-3 px 回弹），同时 380 ms 裁切展开；收起 240 ms 平滑裁切。
- 滚动条重做：12 px 热区、8 px 圆角滑块（最小 30 px）、悬停显示浅色轨道并加深滑块、拖动更深；未溢出时隐藏，右侧槽位固定，展开不横向跳动。
- 引用页 / Cookie / 镜像地址 / 覆盖开关与下载逻辑不变；本地 1 MiB 下载 SHA-256 一致。

## [1.1.7] - 2026-12-12

**新建下载对话框不再卡顿。**

### Fixed

- 「高级选项」原来用 WPF `Expander`，每次展开/收起要 100–500 ms（软件渲染下整窗重新布局），来回点会明显卡顿，快速连点还会看起来没反应。改成轻量的自绘 ToggleButton + 面板显隐，并在对话框打开后后台预热一次；实测预热后连续展开/收起 15–47 ms（冷启动首次展开约 0.2 s）。
- 展开时不再因滚动条出现而让表单横向跳动：右侧始终预留 10 px 细滚动条槽位，未溢出时自动隐藏。
- 引用页 / Cookie / 镜像地址 / 覆盖开关与下载逻辑不变。

## [1.1.6] - 2026-12-12

### Fixed

- 1.1.5 的空闲小绿点被 `Width=18` 加内边距裁成了半个圆；空闲宽度改为 24，圆点完整居中，悬停弹性展开不变。

## [1.1.5] - 2026-12-12

**API 状态改为悬停弹性展开。**

### Changed

- 空闲时真正只显示一个小绿点（无药丸底、无边框、无延迟 tooltip）；鼠标移入立即展开成 `API :8765`，使用 ElasticEase 做回弹；移出缩回绿点。
- API 关闭时隐藏；启动失败时红点 +「API 启动失败」直接展开（悬停看错误），不再等待 tooltip。
- 保留 1.1.4 的托盘恢复修复、未压缩单文件与软件渲染。

## [1.1.4] - 2026-12-12

**修复托盘恢复后的白屏。**

### Fixed

- 关闭到托盘后，从开始菜单固定项/再次双击图标恢复时窗口整块纯白：第二个实例直接调用 Win32 `ShowWindow` 显示已隐藏的 WPF 窗口，WPF 不知道窗口已被显示，内容不绘制。现在注册窗口消息 `Lensing.ShowWindow`，由运行中的实例自己执行 `Show()`/`Activate()`；实测隐藏 → 启动第二个实例 → 界面正常。
- 保留 1.1.3 的未压缩自包含单文件与 WPF 软件渲染。

## [1.1.3] - 2026-12-12

**修复首次启动/遮挡时的白屏。**

### Fixed

- 压缩单文件在首次启动冷加载时可能出现整窗纯白（窗口和 API 正常，界面不绘制）；发布改为**未压缩的自包含单文件**，首次启动与遮挡/恢复均正常。安装包经 LZMA 压后约 50 MB，便携 zip 约 71.7 MB。
- WPF 改为软件渲染，避免混合显卡下合成表面丢失；界面轻量，下载性能不受影响。
- 托盘恢复不再通过 `Topmost` 闪烁抢前台，避免短暂压住其他窗口。

## [1.1.2] - 2026-12-12

**标题栏 API 状态收敛。**

### Changed

- API 正常时标题栏只显示一个小绿点，悬停显示 `127.0.0.1:端口` 与「仅本机可用」；API 关闭时整块隐藏；只有启动失败才显示红点 +「API 启动失败」（悬停看错误原因）。

## [1.1.1] - 2026-12-12

**桌面端补丁：安装/卸载清理、native host 归属与 HLS byte-range。**

### Fixed

- 卸载器始终删除 `com.lensing.host.json` / `com.turboget.host.json` 及 Edge/Chrome 的 native messaging 注册键，不再留下指向已删程序的启动器；静默安装/卸载遇到运行中的实例时直接退出，不再弹出阻塞对话框。
- native host 注册优先使用 `%LOCALAPPDATA%\Programs\Lensing` 的已安装程序：便携版、开发副本或测试目录不再抢占浏览器自动拉起的目标。
- HLS 支持 `#EXT-X-BYTERANGE` 与 `#EXT-X-MAP` 的 `BYTERANGE`（byte-range fMP4），并对 Range 响应长度做校验，避免把整文件重复拼接。
- 设置里的限速标注为「每任务限速」，与实际按任务生效的行为一致。

### Verified

- 桌面 API 矩阵：Range 8 MiB、无 Range 回退、chunked、0 字节、Content-Disposition 改名、404、自动改名、`force` 覆盖、probe 404、非法 URL。
- 16 MiB 限速任务暂停 → 杀进程 → 重启 → 继续，哈希一致；HLS master/media、AES-128 与 byte-range；双源镜像（主源全 500）回退；HTTP 代理（假域名仅经代理可达）。

## [1.1.0] - 2026-12-12

**桌面端全面重写：C# / .NET 8 + WPF（Fluent），下载内核改为托管实现。** 界面、任务队列、本地 API 与浏览器扩展桥接都在新应用内完成，发布为自包含单文件，不需要另装 .NET。

### Added

- **全新桌面应用**（`app/Lensing.App`，输出 `lensing-gui.exe`）：WPF-UI Fluent 窗口、自绘标题栏、任务卡片列表、搜索与全部/进行中/已完成筛选、空状态、状态栏；简体中文界面，PerMonitorV2 DPI。
- **托管分段下载引擎**：HTTP(S) Range 并发、分片断点续传（`<输出>.lensing/` 状态 + 分片文件）、ETag/If-Range 校验、分片重试与退避、镜像回退、全局限速、SHA-256、Content-Disposition/RFC 5987 文件名、自动改名/覆盖。
- **HLS**：master/media 播放列表、AES-128、fMP4 初始化段、切片并发下载；音视频分离流配对下载并在有 ffmpeg 时合并为 MP4（没有 ffmpeg 时保留视频轨并把音频另存）。
- **本地 API**：`/api/ping`、`/api/probe`、`/api/download`、`/api/tasks`、`/api/tasks/<id>`、`.../pause|resume|cancel`；兼容浏览器扩展的 `header`/`cookie`/`mirror`/`audio`/`force` 参数；Host 与扩展 Origin 白名单、可选令牌、CORS 与预检。
- **任务管理**：同时任务数、暂停/继续/取消/重试、打开文件/文件夹、复制链接/SHA-256、移除与删除文件、完成通知；任务列表持久化到 `Lensing.tasks.json`（Cookie 用 DPAPI）。
- **桌面体验**：托盘图标与菜单、关闭到托盘、单实例激活、剪贴板链接监听、设置窗口（保存目录/连接数/并发/限速/代理/API 端口与令牌/行为开关）；窗口尺寸位置记忆。
- **数据迁移**：首次启动自动导入旧版 `Lensing.tasks` / `TurboGet.tasks` 任务；继续读取同一份 `Lensing.ini`，API 令牌与带账号代理保持 DPAPI 加密。
- **网盘分享链接解析插件**（原 Unreleased）：`lensing resolve <url>`、`--resolve`、`--resolve-only`、`--resolver`、`--password`；外部解析器协议 v1（JSON 输入，`OK`/`UNHANDLED`/`ERROR` + `FILE` 行）；新增 `docs/netdisk.md`、`resolvers/example.py` 与假解析器测试（54/54）。
- 开发版扩展 manifest 增加 `key`，扩展 ID 固定为 `nccabneokjklhpbchcnmfofhhngipjhp`，不再随目录路径变化；native host 白名单同步新增该 ID；商店包构建时自动剥离 `key`。

### Changed

- 桌面 GUI 由 C++/D2D 自绘迁移到 C#/WPF；`lensing-gui.exe` 改为 .NET 8 自包含单文件，安装包体积因此增加（约 65–75 MB）。
- 扩展版本随产品号更新到 1.1.0；本地 API 由新应用直接提供，native host 仍通过 `com.lensing.host` 启动/激活应用。
- 旧 C++ 命令行 `lensing.exe` 保留，作为脚本与高级入口；FTP/FTPS、DASH、站点抓取和 resolver 目前仍由 CLI 提供。

### Fixed

- 第二个实例退出时不再覆盖 `Lensing.ini`（单实例激活后直接退出，不落盘默认配置）。
- 修复分段任务在界面模板加载时对只读进度属性做双向绑定导致的崩溃。
- 下载目录默认值改用系统“下载”已知文件夹（本机为 `D:\Downloads`），不再写死 `%USERPROFILE%\Downloads`。
- 音视频合并的临时文件使用 `.mp4` 后缀，ffmpeg 不再因未知扩展名拒绝写出。

## [1.0.1] - 2026-12-11

**更名为 Lensing。** 功能与 1.0.0 相同，只改品牌和随之而来的文件名、注册键与文档；旧数据自动迁移。

### Changed

- 程序名、仓库名与界面称呼：`TurboGet` → `Lensing`；`turboget.exe` → `lensing.exe`，`turboget-gui.exe` → `lensing-gui.exe`。
- 安装目录 `%LOCALAPPDATA%\Programs\Lensing`；开始菜单、桌面快捷方式、卸载项与 VERSIONINFO 同步。
- 配置文件改为 `Lensing.ini` / `Lensing.tasks`：同目录旧 `TurboGet.ini` / `TurboGet.tasks` 首次启动自动改名；安装器也会从旧安装目录复制一份。
- 浏览器扩展 native host 改为 `com.lensing.host`；过渡期同时注册旧的 `com.turboget.host`，已安装的旧扩展仍能拉起新版。
- 更新检查改为读取 `Lensing-*-win64.zip` 资产；环境变量改用 `LENSING_UPDATE_API` / `LENSING_FFMPEG`，旧名仍兼容。
- GitHub 仓库、Release 资产、文档、截图与 CS101 报告/PPT 全部换用 Lensing 命名。`.tgstate` 断点后缀保留，旧续传文件仍可继续。

## [1.0.0] - 2026-12-11

**首个 Windows 稳定版（x64）。** 这一版不再加协议，专门收口 1.0 的四个硬门槛：数据不丢、凭据不裸奔、跨进程不抢名、装得上/卸得掉。

### Added

- **每用户安装包**：`TurboGet-1.0.0-setup.exe`（NSIS，安装到 `%LOCALAPPDATA%\Programs\TurboGet`，无需管理员），开始菜单/可选桌面快捷方式、标准卸载项、静默安装 `/S`；升级覆盖程序但保留 `TurboGet.ini` / `TurboGet.tasks`
- **DPAPI 凭据保护**：`TurboGet.ini` 的 API 令牌与含账号的代理地址改为 `dpapi:` 密文（当前 Windows 用户可解）；旧明文 ini 可直接读取，下次保存自动迁移
- **FTP 任务密码脱敏**：`TurboGet.tasks` 只写 `ftp://user@host/...`，完整 URL 存入 `urlsecret=dpapi:…`，重启后解密恢复；文件里不再出现明文密码
- **跨进程文件名预留**：`%TEMP%\TurboGet-locks` 锁文件 + `FILE_FLAG_DELETE_ON_CLOSE`，GUI 与独立 `serve` 同时下载同名文件会自动 ` (1)`/` (2)`，不再互相覆盖；崩溃后锁自动释放，孤儿锁 1 小时后清理
- **CLI `--auto-rename`**：命令行也支持同名自动编号（默认仍然拒绝覆盖）
- 可执行文件写入 `VERSIONINFO`（文件属性显示 1.0.0）

### Changed

- 任务列表、配置、`.tgstate` 头改为“临时文件 + `FlushFileBuffers` + 原子替换”；写到一半崩溃/断电不会留下半个任务文件或半个状态头
- 版本号从 `0.21.0-demo` 进入 `1.0.0`；扩展 manifest 同步 1.0.0
- README/STATUS/ROADMAP 更新 1.0 的边界：**1.0 = Windows 单机稳定版**；Core 服务化、SQLite 任务库、跨平台属于 1.x，不在 1.0 里假装完成

### Security

- API 令牌、代理凭据、FTP 密码不再以明文落盘（DPAPI 绑定当前用户；换用户/换机器需要重新输入）
- 安装包启动前检查 TurboGet 是否运行；卸载默认保留设置与任务，只有交互式确认才删除
- 诚实说明：安装包**尚未代码签名**，SmartScreen 仍可能提示“未知发布者”；签名证书未申请，不能把未签名包称为“已签名稳定版”

### Tests

- 新增跨进程同名下载用例（4 个进程同时写同一目录，得到 4 个不同文件且哈希一致），测试 52→53
- GUI E2E 验证：明文令牌/代理迁移为 `dpapi:` 后重启仍能通过 401 校验；FTP 任务文件中密码被脱敏且 `urlsecret` 可解密
- 静默安装/原地升级/静默卸载实测：升级保留 `TurboGet.ini`，卸载保留用户数据

## [0.21.0-demo] - 2026-12-11

**FTP/FTPS 与 SOCKS5。**

### Added

- FTP/FTPS：`ftp://` 与隐式 TLS 的 `ftps://`，凭据可写在 URL（`ftp://user:pass@host/path`）或 `--user user:pass`；被动模式（PASV/EPSV）、`SIZE` 探长、`REST` 断点续传、`--limit` 限速、进度/速度/ETA 与 SHA-256 校验都与普通任务一致
- FTP 复用 Windows 自带的 `curl.exe`（Schannel，无第三方依赖）：Windows 10/11 系统目录内；找不到时给出明确错误。FTP 本身是单流，`-t` 对 FTP 无效（仍是一个连接）
- SOCKS5：`--proxy socks5://[user:pass@]host:port`（`socks5h://` 同义）；内置 127.0.0.1 回环 CONNECT 桥，把 WinHTTP 的 HTTP 请求与 HTTPS CONNECT 隧道送进 SOCKS5；主机名交给代理解析，HTTPS 的 TLS 仍是端到端（桥看不到明文）
- FTP/FTPS 通过 curl 的 `--proxy` 同样走 SOCKS5/HTTP 代理；API 的 `serve` 与 GUI 设置里的代理会传给 FTP 任务
- GUI：新建下载/拖拽/批量粘贴/剪贴板监视接受 `ftp(s)://`；设置里的代理输入框支持 `socks5://`，输入提示与校验文案已更新（12 种语言）
- API 新增 `GET /api/tasks/<id>/resume`：取消/失败的任务可重新排队（FTP 半截文件会接着下）
- 新增 4 例测试：FTP 下载/续传/错误、API 取消 FTP 后保留半截并 REST 续传、SOCKS5 认证/匿名/错密码、SOCKS5 CONNECT 隧道（HTTPS 路径）；测试 48→52

### Fixed

- 暂停/取消 FTP 任务后继续时，原先沿用 HTTP 的“半截文件无 `.tgstate` 就强制重下”规则，会删掉可续传的半截文件；现在 FTP 任务保留文件并用 `REST` 接着下（GUI `StartTask` 与 API `ResumeTask` 同步修正）
- 新建下载对话框的地址校验从仅 http(s) 扩展为 http(s)/ftp(s)，错误提示同步更新

### Notes

- 隐式 FTPS（`ftps://`，通常端口 990）由 curl 直接处理；显式 `AUTH TLS`（在 21 端口升级）暂未暴露开关
- WinHTTP 对回环目标（127.0.0.1/localhost）会自动绕过代理，因此本机回环测试走的是直连；真实远端地址会正常经过 SOCKS5
- SOCKS5 桥只监听 127.0.0.1 的随机端口，进程退出即关闭；不读取系统 SOCKS 设置，需显式填写

## [0.20.0-demo] - 2026-12-11

**多源镜像分段下载与源调度。**

### Added

- 同一文件可配置多个镜像：CLI `--mirror <url>`（可重复）、API `mirror=`（可重复）、GUI 新建下载的「镜像（可选，逗号分隔）」输入框；镜像随任务持久化，重启续传仍生效
- 主地址先探测；镜像必须大小一致且支持 Range，否则跳过并说明原因（unknown size / no range support / size mismatch）
- 源调度：每个分段选择「在途请求最少」的源（同数轮转），失败源冷却 3 秒由其它源接手，重试会换源；`If-Range` 只发给主地址，避免镜像 ETag 不同被误判为资源已变
- 完成时输出 `Source stats: host ranges/bytes; ...`，命令行和 STDOUT 可直接用于报告/基准；GUI 任务完成后备注不额外写入
- 新增测试「multi-source mirror download」：双源分片、哈希一致、坏源（尺寸不符）跳过；测试 47→48

### Notes

- 镜像探测会带上任务的额外请求头（Referer/Cookie 等）；只添加你信任的镜像
- HLS/DASH 与单流回退不使用镜像；镜像只在多连接分段模式下生效

## [0.19.1-demo] - 2026-12-11

**并发队列与 API 边界排错。**

### Fixed

- 取消排队中的 API/扩展任务时状态仍是 `queued`：排队任务没有 worker 去消费取消标志，会继续占着队列槽位；现在 `CancelTask` 对 queued 任务立即置为 `cancelled`
- URL 中的 NUL（`%00`）会被 WinHTTP 截断成另一个地址；下载/探测接口现在直接返回 400

### Notes

- 本轮压测：max=1 时 3 个 API 任务的排队/取消/补位、GUI+API 混合队列、20 并发 ping、120 个请求头（400）、70 KB 请求头（431）、非法方法（405）、空请求体、NUL URL、30 任务批量与“清除已完成”
- 测试 47/47；CLI/扩展/后处理行为不变

## [0.19.0-demo] - 2026-12-11

**本地 API 安全加固。**

### Security

- 校验 `Host` 必须是 `127.0.0.1` / `localhost` / `[::1]`，拒绝重复 Host 与伪造域名（DNS rebinding）
- 带 `Origin` 的浏览器请求只接受扩展来源（`chrome-extension://`、`moz-extension://`）；网页的 `Origin` 或 `Referer` 一律 403，网页脚本无法借浏览器向本机 API 下单
- CORS 只对允许的扩展回显 `Access-Control-Allow-Origin`（不再 `*`），支持扩展的私网预检；401 也带 CORS，扩展能正确显示令牌错误
- 请求行 ≤16 KiB（414）、请求头总计 ≤64 KiB（431）、拒绝请求体（413）、只允许 GET/OPTIONS（405）
- `url` ≤8 KiB、`output` ≤255 字符且只取文件名并固定在下载目录内、`header` ≤32 条并过滤控制字符与 CRLF、`cookie` 过滤控制字符、`post` ≤16 条
- 新增 1 例安全回归（Host/Origin/Referer/重复 Host/扩展预检/方法/请求体/超长 URL/路径穿越/头注入），测试 46→47

### Fixed

- 模态弹窗打开期间，排队到达的第二次「新建下载」（例如快速双击）会叠出第二个对话框；主窗口在所有模态弹窗期间忽略排队命令

### Notes

- 扩展与商店 0.8.1 无需改动：请求从扩展页面发起，Origin 为 `chrome-extension://`，仍在允许范围
- 无 Origin/Referer 的本地工具（curl、脚本、测试）不受影响；公共/共享电脑上仍建议设置 API 令牌

## [0.18.2-demo] - 2026-12-11

**第二轮审计修复（无功能变更）。**

### Fixed

- 设置里调高「同时任务数」后，排队任务不会立刻开始，要等下一次任务事件；保存设置后现在立即泵队列
- 运行中的扩展/API 任务选中时「暂停」按钮是灰的（虽然取消逻辑本来支持）；现在 API 任务运行中也可用暂停
- 扩展/API 任务暂停后「继续」在单流（无 Range）服务器上失败并提示 `output file already exists`；恢复时同样检测无 `.tgstate` 的半截文件并从头上重下
- 新建下载、站点抓取、设置、任务详情四个弹窗按 Esc 没有反应；现在 Esc 等同取消（下拉框展开时 Esc 只收起下拉）
- 「新建下载」会把剪贴板里的任意文本（例如代码）填进地址栏；现在只在剪贴板确实是 http(s) 链接时预填
- 退出程序确认后只取消了 GUI 任务，正在跑的扩展/API 任务没有取消；现在一并取消
- 帮助菜单和托盘菜单的「检查更新」点了没反应（命令没有处理分支）；手动检查恢复，实测提示“当前已是最新版本”

### Notes

- 本轮继续覆盖：队列并发调整、API 任务暂停/继续/取消（哈希校验）、详情重试/自动刷新/复制地址、Esc、剪贴板监视、完成动作 `run:`、通配符批量、托盘最小化、零字节文件、抓取无匹配提示、手动更新检查
- 测试 46/46；CLI/扩展/后处理行为不变

## [0.18.1-demo] - 2026-12-11

**全盘审计修复（无功能变更）。**

### Fixed

- GUI 暂停后「继续」在无 Range（单流）服务器上会失败并提示 `output file already exists`；在自适应分片测速阶段暂停也会留下没有 `.tgstate` 的半截文件。现在没有断点状态的任务会从头重下该文件（覆盖半截），有 `.tgstate` 的分段任务仍正常续传
- 右键菜单「重新下载」的可用状态反了（下载中可用、完成后灰掉）；现在已完成/暂停/失败可点，运行/排队中置灰
- 运行中执行「重新下载」时，旧下载线程结束时可能覆盖新任务的状态与下载句柄（任务变「已暂停」、暂停按钮失效）；增加运行代号，旧线程结束后不再回写任务
- 窄窗口 + 长语言（德语 100% 实测）时工具栏「打开文件」被右侧「设置」压住；现在按按钮实际宽度计算最小窗口宽度，窗口不足时自动加宽

### Notes

- 本轮全盘审计覆盖：46 例自动化测试、真实 HTTPS/HTTP2 下载与更新检查、GUI 新建/暂停/继续/重新下载/任务详情/删除（含文件）/托盘/单实例/退出确认/语言切换/完成提示/重启持久化/站点抓取/内置 API（ping、probe、tasks）
- 下载引擎、CLI、扩展与后处理行为不变；测试 46/46

## [0.18.0-demo] - 2026-12-11

**站点抓取图形向导。**

### Added

- 「站点抓取」按钮与任务菜单：填写起始网址、保存目录、深度（0/1/2/3/5）、文件类型（accept）、大小上限、仅限同站，点「开始抓取」后作为普通任务进入列表
- 抓取任务显示阶段状态（扫描中… / 抓取中）、文件进度（已完成/已发现，如 3/12 文件）与聚合下载速度；支持暂停/继续、删除（可选只删该站点的镜像目录）、重新下载（`force` 覆盖）和任务详情（深度/类型/大小上限/摘要）
- 任务写入 `TurboGet.tasks`（`type=grab` + depth/accept/maxsize/anyhost）：重启后保留，暂停的任务可继续
- 引擎重构：`tg::RunGrab()` 支持观察者回调与取消（`std::atomic<bool>`，约 100 ms 内中止当前文件）；CLI `turboget grab` 的输出与退出码不变；新增 `ParseSizeText` / `ParseExtList` / `GrabDestinationRoot`
- 暂停取消单流下载后清理没有 `.tgstate` 的半截文件，避免续跑时被误判为“已存在”而跳过

### Notes

- GUI 抓取沿用全局默认连接数/限速/代理；最大页数 100、最大文件数 200 固定（CLI 可调）
- 12 种语言新增 19 条文案；对话框 640×396，德/俄在 100% 缩放下不截断
- 测试 46/46（grab CLI 两例随引擎重构回归通过）；GUI 实测：深度 1 + 类型 pdf + 上限 1M 只镜像两个 PDF，跳过 2 MB 文件与 PNG；慢站暂停→继续后文件哈希与源一致

## [0.17.0-demo] - 2026-12-11

**新建下载逐任务选择后处理。**

### Added

- 「新建下载」新增「下载后处理」勾选：提取音频 / 无损封装 / 转码 / 归档 / 扫描；初始状态由全局 `post=` 预填（保留 remux/transcode 的 mp4/mkv 选择），勾选结果只作用于本任务
- 每个任务的选择写入 `TurboGet.tasks` 的 `post=` 行：重启后续传仍按该任务的选择执行；显式全不勾选表示该任务不做后处理，不受全局默认影响；未携带该键的旧任务以及拖放/剪贴板任务继续沿用全局默认
- `src/postprocess` 新增 `FormatPostAction` / `JoinPostActions`，供配置与任务持久化复用

### Notes

- 对话框高度 320→390，勾选分两行（媒体动作 / 文件动作），德、俄长标签在 100% 缩放也不截断；12 种语言补齐 5 个勾选文案
- 下载引擎、CLI/API 后处理行为不变；测试 46/46

## [0.16.1-demo] - 2026-12-11

**修复关闭模态对话框时主窗口菜单栏/标题栏的闪烁。**

### Fixed

- 点击「新建下载」「设置」「任务详情」的关闭按钮（X / 取消 / 确定）时，主窗口菜单栏和标题栏会灰白闪一下：模态弹窗现在先把启用状态与前台交还主窗口，再销毁自身；消息循环退出时只在必要时恢复，避免重复激活与两次重绘
- 关闭后主窗口保持启用且处于前台（已用逐帧截屏对比旧版：原先关闭瞬间有近 2 万像素的菜单区异常帧，修复后无异常帧）

### Notes

- 仅 GUI 交互修复，下载/接口/后处理行为不变；测试 46/46

## [0.16.0-demo] - 2026-12-11

**下载后处理：ffmpeg 提取/remux/转码、zip 归档、Defender 扫描。**

### Added

- `--post <action>`（可重复）：`extract-audio`（提取音频为 m4a，copy 失败自动回落 AAC 192k）、`remux:mp4|mkv`（无损换封装）、`transcode:mp4|mkv`（H.264 CRF23 + AAC 192k）、`archive`（生成 `<文件>.zip`）、`scan`（Windows Defender 扫描）
- API 任务支持 `post=`（可重复）；`serve --post` 设为默认，GUI 的「下载后处理」字段同样作用于 GUI/API 任务
- 归档使用 Windows 自带 tar.exe（失败回退 PowerShell Compress-Archive）；扫描使用 Defender 的 MpCmdRun（找不到时给出 skipped 警告）
- 后处理结果写入任务备注/CLI 输出；已有产物默认跳过，`--force` 覆盖

### Fixed

- GUI 设置现在会持久化 `uiScale`（0.15.0 漏写保存，重启后缩放会回到“跟随系统”）

### Notes

- 后处理失败不会把下载标为失败，只作为 warning 记录
- 转码参数固定（H.264 CRF23/AAC 192k），暂不支持自定义 ffmpeg 参数；扫描仅 Windows Defender
- 测试 42→46（新增提取+归档、remux、转码、API archive 四例）

## [0.15.0-demo] - 2026-12-11

**紧凑工具栏与界面缩放。**

### Added

- 设置新增「界面缩放」：跟随系统 / 100% / 125% / 150%，保存在 `TurboGet.ini` 的 `uiScale=`，重启程序后生效（当前机器设为 125%）
- 新增「界面缩放」「界面缩放将在重启程序后生效。」多语言文案（12 种语言）

### Changed

- 主窗口工具栏改为横向紧凑按钮：图标+文字、36 单位高、主操作蓝底，替换原来的大号竖排按钮；分隔线与列表起始位置随之调整，整体不再显得“老龄化”
- 主窗口字体、行高、边距随所选缩放统一重排；高 DPI 下不再默认放大到 150%

### Notes

- 测试 42/42；扩展 0.15.0 仅版本对齐

## [0.14.2-demo] - 2026-12-11

**对话框字体与按钮样式统一。**

### Changed

- 新建下载 / 设置 / 任务详情对话框改用 17px 字体（150% 缩放下不再比主窗口大一圈）
- 对话框的确定/取消/粘贴/浏览/关闭/重试等按钮改为自绘扁平圆角：主操作蓝底白字、次要操作白底描边，带悬停/按下/焦点状态；保留 Enter/Esc 与禁用态
- 静态标签背景与对话框底色一致，去掉文字后面的灰色块

### Notes

- 测试 42/42；扩展 0.14.2 仅版本对齐

## [0.14.1-demo] - 2026-12-11

**去掉主窗口快捷输入条；新建下载对话框右侧留白修正。**

### Removed

- 主窗口顶部的快捷输入框（占位「粘贴下载链接…」+ 下载按钮）整条删除；新建下载、拖放、剪贴板监视、浏览器扩展/接管均不受影响

### Fixed

- 新建下载对话框右侧过紧：输入框与右侧「粘贴/浏览」按钮的间距改为 10 单位，按钮到窗口右边缘留 20 单位；长语言下按钮仍完整显示

### Notes

- 测试 42/42（功能逻辑未变，GUI 手工目检）
- 扩展 0.14.1 仅版本对齐

## [0.14.0-demo] - 2026-12-11

**多语言界面（12 种语言）与快速栏文案修正。**

### Added

- 设置新增「界面语言」：跟随系统 / 简体中文 / 繁體中文 / English / 日本語 / 한국어 / Deutsch / Français / Español / Português / Русский / Italiano / Polski。切换后主窗口、菜单、列表头、托盘与提示立即生效（已打开的对话框在下次打开时生效），选择保存在 `TurboGet.ini` 的 `lang=`
- `src/i18n` + `src/lang/*.tsv`：以中文源串为键查表，缺项回退英文再回退中文；`scripts/gen_i18n.py` 从 TSV 生成 `src/i18n.cpp`，新增语言只需补一份 148 行的翻译表
- 测试新增 i18n 表校验（行数、键完全一致、`%d/%ls/%s` 占位符一致）

### Changed

- 快速栏占位改为「粘贴下载链接…」：不再写「回车开始」（Enter 是地址栏的通用习惯，按钮也在旁边），按 Enter 或点「下载」都可以开始
- 工具条按钮、快速栏按钮与列表列宽改为按文字实测（DirectWrite）自适应：德语/俄语等长文本不再被省略号截断；设置与新建下载对话框加宽重排，长语言下不截断

### Notes

- 12 种语言为完整人工翻译；暂不含阿拉伯语/希伯来语等 RTL 语言（需要镜像布局，列入后续）
- 语言设置只影响桌面 GUI；CLI 输出保持原有中英文
- 测试 42/42

## [0.13.0-demo] - 2026-12-10

**第三档前两项：Site Grabber 整站抓取 + 自适应连接数。**

### Added

- Site Grabber：`turboget grab <url>`——广度优先抓取静态 HTML（`--depth`，默认 1），提取 `href/src` 链接；`--accept` / `--reject` 扩展名规则（默认归档/媒体/文档；`*` 表示全部）、`--min-size` / `--max-size` 探测后过滤、`--max-pages` / `--max-files` 上限、默认同站（`--any-host` 放开）。文件镜像到 `<dir>/<host>/<url path>`，已存在跳过（存在 `.tgstate` 时续传），单个文件复用完整下载引擎（连接数/重试/限速/Cookie/Referer）；结束汇总 saved / already existed / skipped / failed
- 自适应连接数：`--threads-min` / `--threads-max`（1–32）。从 min 起步，每隔约 3 s 探测「+1 连接」：吞吐提升 ≥12% 保留，否则回退并停止继续增长；错误突发或吞吐骤降时 −1；固定 `-t` 的行为完全不变

### Changed

- CLI 帮助增加 `grab` 子命令与自适应参数说明
- 测试 38→41（新增整站抓取 2 例、自适应 1 例）
- 扩展 0.13.0 仅版本对齐（无功能变化）

### Notes

- 本轮未做（明确留给后续）：下载后处理（ffmpeg 转码/remux/提取音频、杀毒扫描、自动归档）与 FTP/FTPS；见 ROADMAP
- 整站抓取只解析静态 HTML，不执行 JavaScript；默认只跟随同站链接，一次下载一个文件（每个文件自身多连接）

## [0.12.0-demo] - 2026-12-10

**协议补齐：HLS 分片并发 + 断点续传，DASH/mpd 下载（含音视频合并）。**

### Added

- HLS 分片并发：媒体分片按连接数（CLI `-t` / GUI / API `threads=`）多线程下载，逐段重试、共享限速；完成后按序拼接（`.tmp` + 改名），不再串行等待
- HLS 断点续传：已完成分片保存在 `<输出>.parts`（完成段才落盘 + 清单指纹）；中断/取消后重跑自动跳过已完成分片。分片数/总时长/初始化段变化时判定为新清单，自动重下
- DASH/mpd（静态）：`SegmentTemplate`（duration 推算、`SegmentTimeline`、`$Number%05d$`/`$Time$`/`$RepresentationID$`/`$Bandwidth$`）、`SegmentList`（含 `mediaRange`）、多级 `BaseURL` 继承；自动选最高带宽视频 + 音频表示，用同一分段引擎并发下载；有 ffmpeg 时自动合并为 MP4，无 ffmpeg 时保留视频并把音频存为 `<名称>.audio.m4a`（任务备注说明）
- 扩展嗅探新增 `.mpd`（`application/dash+xml`）：页面媒体列表/浮条可直接把 DASH 清单交给 TurboGet，音视频轨由下载器自行取回并合并

### Changed

- HLS/DASH 请求现在会带上 `--header` / `--cookie` 与限速设置（此前 HLS 请求忽略自定义头）
- HLS 取消/中断的提示从「重新开始」改为「进度已保留，重新运行即可续传」
- CLI 帮助新增媒体流说明、`/api/probe` 与退出码 6

### Fixed

- URL 解析保留末尾斜杠：DASH `BaseURL ./` 之前会把相对分片解析到上一级目录（真实 Akamai Big Buck Bunny MPD 实测修复）
- HLS/DASH 失败退出码不再为 0（媒体协议/分片错误统一为 6）

### Notes

- 测试 38/38（新增 HLS 并发峰值、HLS 中断续传、DASH duration/timeline/SegmentList 五例；真实 MPD 实测解析 + 分片下载）
- 仍不支持：直播 HLS、动态 MPD、DRM/ContentProtection、DASH SegmentBase/on-demand、多 Period；SOCKS5 需系统级 SOCKS→HTTP 工具兜底（内置桥列入 ROADMAP）
- 扩展版本 0.12.0 与程序对齐（`.mpd` 嗅探，无新权限）

## [0.11.2-demo] - 2026-12-10

**登录态下载修复：浏览器 Cookie 直达本机，接管失败不再丢下载。**

### Added

- 本地 API 新增 `/api/probe?url=...`：只探测可达性/大小/分片支持，不建任务；支持 `header=` 与 `cookie=`，返回 `{ok,status,size,range,error}`。测试服务器新增 `private.*`（匿名 404、带 `tg_session=ok` 才可见），覆盖 CLI `--cookie`、API 探测与下载
- 扩展权限新增 `cookies`：提交前读取目标站点的浏览器 Cookie（含页面脚本看不到的 HttpOnly 登录态），只发给本机 `127.0.0.1` 的 TurboGet

### Changed

- 扩展的所有提交路径（右键菜单、弹窗手输/页面链接批量、浮条、下载接管）统一自动附带 Cookie；页面链接批量同时带当前页 Referer，并经后台提交（桌面程序未运行时可自动拉起）
- 「接管浏览器下载」改为先探测再取消：用与浏览器相同的 Cookie 调 `/api/probe`，失败（如 GitHub 设置页匿名返回 404）就保留原浏览器下载并提示原因；下载已结束时也不重复接管

### Fixed

- 修复从浏览器提交 GitHub `settings/...` 等登录态链接时 `probe failed: HTTP 404` 失败：桌面端此前匿名访问，私有路由对未登录请求一律 404
- 失败提示更准确：401/403/404 的建议文案补充「登录后从浏览器扩展重新发送会自动带上 Cookie」

### Notes

- 扩展版本 0.11.2；此次新增 `cookies` 权限，开发者模式需在 `edge://extensions` 重新加载一次（商店版以后续发版自动更新）
- 测试 33/33（新增 2 例：私有文件 404/Cookie、API 探测 + Cookie 下载）

## [0.11.1-demo] - 2026-12-10

**界面修正与 D2D 健壮性补丁。**

### Changed

- 「已暂停」配色换新：土褐 → 暖橙（状态点/文字 #CA5010，进度胶囊 #E98542 + 深色百分比），与蓝/绿/红语义色更协调；顺带统一了状态点与胶囊两处原来不一致的琥珀色

### Fixed

- 任务持久化恢复：`cancelled` 状态的任务重启后不再被当成「已暂停」，正确恢复为「已取消」
- Direct2D 设备丢失（显示器重置 / 远程桌面重连）恢复：EndDraw 返回 `D2DERR_RECREATE_TARGET` 时丢弃并重建渲染目标，不再静默白屏
- DPI 切换时旧字体句柄改为「退役」延后释放，避免打开中的对话框引用已删除字体
- 最大化状态下收到 WM_DPICHANGED 不再强行改窗口矩形（保持最大化，仅更新字体与布局）

### Notes

- 扩展 0.11.1 仅版本对齐（无功能变化）
- 测试仍 31/31

## [0.11.0-demo] - 2026-12-10

**渲染升级：Direct2D + DirectWrite 自绘，PerMonitorV2 DPI（实验版）。**

### Added

- `src/d2d_util`：Direct2D/DirectWrite 渲染层（DCRenderTarget 绑定现有绘制 DC、缓存画刷与文本格式、ClearType 文本、圆角/胶囊/描边/圆点/竖线辅助），D2D 不可用时逐处回退 GDI
- 任务行、工具条按钮、快速地址栏卡片、主窗口背景、状态栏文字与右下完成提示卡全部改为 AA 绘制：文字更锐利、胶囊与圆角更平滑，30fps 进度插值保持
- 每显示器 DPI：manifest 改为 PerMonitorV2，新增 WM_DPICHANGED 处理（重建字体、更新按钮字体并重排布局）
- 扩展版本对齐 0.11.0（无功能变化）

### Notes

- DWM Mica/Acrylic 本轮评估后暂缓：客户区里 ListView/EDIT 等标准控件无法透出背景，强上会出现色块接缝；等列表改为全自绘（0.12+）再评估
- 列表仍为 owner-draw ListView（只重绘可见行），真正虚拟列表随全自绘列表一起做
- 测试仍 31/31；GUI 由人工截图核验（主界面/选中态/下载中行）

## [0.10.2-demo] - 2026-12-10

**平台表述全面统一为 Windows x64（win64）。**

### Changed

- README 顶部/环境/局限、GUI「关于」对话框、CLI `--help`、商店说明统一写明 Windows 10/11 x64（win64）
- Makefile 增加 64 位构建守卫：编译器目标不是 x86_64 时直接报错
- 版本号 0.10.2-demo；测试仍 31/31

## [0.10.1-demo] - 2026-12-10

**修复：桌面程序未运行时，网页浮条只报 “Failed to fetch”。**

### Added

- 扩展通过 native messaging 自动拉起桌面程序（IDM 式）：浮条点击、弹窗提交、浏览器下载接管遇到连接失败时，会请求 `com.turboget.host` 启动 `turboget-gui.exe`，等本地 API 就绪后重试一次；启动器 manifest（`com.turboget.host.json`）与 HKCU 注册项由 GUI 启动时自动写入（Edge 与 Chrome 都注册）
- 错误文案分型：API 令牌不匹配、启动器未注册、启动超时分别给出明确提示

### Fixed

- Edge/Chrome 启动 native host 只传扩展来源参数，不会带自定义 `--native-host`；GUI 现在把首参为 `chrome-extension://…` 的启动也识别为 host 模式（这正是之前“GUI 被拉起但扩展收不到回执”的根因）

### Changed

- 扩展 0.10.1：新增 `nativeMessaging` 权限（开发者模式需在扩展页重新加载一次）
- 测试仍 31/31（自动拉起属扩展/浏览器集成，人工实测）

## [0.10.0-demo] - 2026-12-10

**体验与协议补齐：网页浮条、页面链接批量、通配符、完成动作、HTTP/2/IPv6、站点登录。**

### Added

- 网页悬浮浮条：内容脚本跟随页面最大的 `<video>`，在角上浮出「TurboGet」按钮；点击后由后台挑选该标签页最佳嗅探流（m4s 音视频优先配对，带 Referer/UA/Origin/Cookie）交给本机下载，页面内即时提示任务号
- 页面链接批量：弹窗新增「页面链接」区，扫描当前页（含 iframe）全部 http(s) 链接，文件类链接默认勾选，一键批量提交（单次上限 50）
- 通配符批量：`img_[001-200].png` 展开为 200 个任务（零填充跟随起始数字宽度，上限 1000）；CLI、GUI 批量粘贴均支持；`--output` 与通配符互斥
- 完成动作（CLI `--on-complete shutdown|sleep|run:<cmd>`、GUI 设置「全部完成后」）：全部任务完成后关机（60 秒可 `shutdown /a` 取消）/睡眠/运行命令；命令会等待执行完毕
- HTTP/2：所有请求协商 HTTP/2（服务器支持时自动启用，探测行显示 `(HTTP/2)`）
- IPv6：`::1` 回环测试通过，WinHTTP 原生支持
- 站点登录：`--user user:pass` 在 401 挑战时按 `WWW-Authenticate` 选择 Basic/Digest/NTLM/Negotiate 并重放一次

### Changed

- 扩展 0.10.0：新增 `floating.js` 内容脚本（浮条）；弹窗新增「页面链接」区；版本号 0.10.0
- GUI 设置新增「全部完成后」下拉框 + 命令输入；窗口高度随内容调整
- 测试 27 → 31：新增通配符批量、Basic 认证、IPv6 回环、完成动作四个用例；HTTP/2 用真实站点人工验证

## [0.9.0-demo] - 2026-12-10

**可靠性收尾：安全续传、代理/Cookie、API 令牌；调度补限速、动态细分与基准报告。**

### Added

- 安全续传（ETag/If-Range）：`.tgstate` 记录 ETag / Last-Modified；续传前比对验证器，资源已变则拒绝并提示 `--force`；分片请求携带 `If-Range`，服务器返回 200（验证器不匹配）时立即报错，绝不把新旧内容拼进同一个文件
- 限速：CLI `--limit <KiB/s>`、GUI 设置「限速」、API `limit=`；serve 的 `--limit` 作为任务默认值；按精确排程共享令牌，多连接合计不超限；HLS 分段同样受限
- 代理：CLI / `serve` 的 `--proxy host:port`（可带 `http://` 前缀，留空沿用系统代理）、GUI 设置 `proxy=`；WinHTTP 会话级代理，对该会话所有请求生效
- Cookie：CLI `--cookie "a=b; c=d"`、API `cookie=`（等价于 `header=Cookie: ...` 的便捷写法）
- 本地 API 令牌：`serve --token <s>`、GUI 设置「API 令牌」；启用后所有 API 调用必须附 `token=<s>`，否则返回 401；扩展弹窗底部新增「令牌」输入框，自动附加到每个请求
- 动态细分：worker 领到宽区间且队列已空时，把剩余区间折半放回队列交给空闲连接；一个 chunk 可由多个子区间拼完（状态文件仍按整 chunk 记录，续传不受影响）
- `tests/bench_report.py`：连接数 × 分片 × 限速矩阵，输出 Markdown 报告（`docs/bench-report.md`）

### Changed

- 测试 22 → 27：新增「资源变更拒绝续传」「限速生效」「API 令牌」「动态细分」「HTTP 代理转发」五个用例
- 扩展 0.9.0：弹窗新增令牌输入；所有本地 API 请求自动附带 `token`
- GUI 设置新增 代理 / 限速 / API 令牌 三行（改动需重启程序生效）；quickstart、README、STATUS、ROADMAP 同步

## [0.8.1-demo] - 2026-12-10

**措辞清理：移除全部 IDM 品牌引用，功能不变。**

### Changed

- README、仓库描述、扩展 README、CHANGELOG、快速开始、STATUS、SUBMISSION、CLI `--help` 全部去掉 IDM 措辞
- 内部菜单枚举 `IDM_*` 重命名为 `CMD_*`，全仓库文本检索不再出现 IDM
- 版本号 0.8.1-demo；22/22 测试通过

## [0.8.0-demo] - 2026-12-10

**版本检测与一键更新（桌面端 + 扩展版本联动）。**

### Added

- 桌面端检查更新：读取 GitHub Releases，按语义版本比较；CLI `--check-update` / `--update`，GUI 启动静默检查 + 帮助/托盘「检查更新」
- 一键更新：下载 win64 zip → 校验 SHA256SUMS.txt → 解压 → PowerShell 原位替换 exe/扩展并重启；保留 `TurboGet.ini` 与任务列表
- 更新前检查安装目录可写；校验和缺失或目录不可写时拒绝自动更新并提示手动下载
- 扩展版本提示：弹窗显示扩展与桌面程序版本；不一致时顶部黄色提示（商店版自动更新 / 开发者模式重新加载）
- 扩展「检查更新」链接：查询 GitHub Release 并与扩展版本比较，给出发布页链接；商店版由浏览器自动更新
- 测试新增更新检查用例（22/22）

### Notes

- 一键更新需要能访问 GitHub API/Release；网络受限时会提示打开发布页手动更新
- 更新脚本会把 `browser-extension/` 一起替换；开发者模式需在 `edge://extensions` 重新加载，商店版自动更新
- 更新包 `TurboGet-0.8.0-demo-win64.zip`；商店上传包 `TurboGet-extension-0.8.0.zip`（如商店草稿已传旧包，请 Replace）

## [0.7.4-demo] - 2026-12-10

**文档与介绍措辞调整：突出通用下载器定位。**

### Changed

- README、扩展 manifest 描述、扩展 README 与弹窗提示不再把「下载 B 站视频」作为卖点，改为「网页媒体嗅探 / HLS/DASH / 分离音视频配对合并」
- 版本号 0.7.4-demo；功能不变

## [0.7.3-demo] - 2026-12-10

**高画质/4K 探测：主动向 playurl 要 qn=120。**

### Added

- 页面扫描后会读取 `__INITIAL_STATE__` 的 bvid/cid，在主世界用页面 cookie 请求
  `x/player/playurl?qn=120&fnval=4048&fourk=1&platform=pc&high_quality=1`，把返回的全部画质（最高 4K）加入媒体列表
- 页面播放器只请求 1080P/480P 时也能看到并下载账号有权限的最高画质；列表/配对显示 4K、2K、1080P 等
- 请求结果在页面内缓存，弹窗打开只探测一次；异步结果未及时返回时会在 1.2s/2.6s 读取缓存
- 4K 下载仍走 m4s 分段 + ffmpeg 合并，无需改下载核心

### Notes

- 4K/1080P60 是否可用由站点账号权限决定（通常需要大会员）；无权限时 playurl 只会返回账号可用的最高画质
- 4K 流可能带平台/UP 主水印（AI 内容还会带「AI 生成」标识），这是源视频内容，TurboGet 不修改画面

## [0.7.2-demo] - 2026-12-10

**扩展扫描改到页面主世界（MAIN world），兼容「B 站 1080P 解锁」类油猴脚本。**

### Fixed

- 页面扫描原先在扩展的隔离世界运行，读不到页面里的 `window.__playinfo__`（包括油猴脚本改写的 1080P 版本）；现在用 `world: "MAIN"` 注入，画质标签与配对选择基于页面真实返回的 playinfo
- 旧浏览器不支持 MAIN world 时自动回退到原隔离世界扫描

### Notes

- 油猴脚本「哔哩免登录看评论+1080p视频」（beefreely）的原理是拦截 `x/player/wbi/playurl`，把 `qn` 改为 80、加 `try_look=1` 并重签 WBI，然后改写 `__playinfo__`；本版能直接读到改写后的结果
- 实测匿名会话下该接口仍只返回 852×480（即使带 `try_look=1`）；1080P 需要登录 B 站。可用播放器实际分辨率确认：控制台执行 `document.querySelector('video').videoWidth`
- 扩展只读取页面主世界的数据，不修改页面、不注入请求

## [0.7.1-demo] - 2026-12-10

**修复抓到 B 站统计地址导致「2 字节视频」；扩展显示画质并优先高分辨率。**

### Fixed

- 扩展只按 URL 路径判断媒体（以前连查询串一起看）：B 站 `data.bilibili.com/log/web?...` 的查询串里嵌着 `.m4s` 地址，曾被误判为视频；该接口返回 2 字节 `ok`，导致合并失败后留下一个 2 字节 `.mp4` + 完整音频
- API 合并任务会拒绝异常的视频响应（<4KB 或 text/html/json），任务失败并给出中文原因，不再生成垃圾文件
- 合并任务下载完视频后再检查一次文件大小，杜绝 2 字节「视频」

### Added

- 扩展扫描 B 站 `window.__playinfo__`：直接拿到全部画质的 URL 与宽高，列表显示 1080P / 480P / 音频；配对时优先最高分辨率，不再只按大小猜
- 只抓到 480P 时，配对卡片会提示「登录 B 站并在播放器选 1080P 后重新播放」
- 测试新增「拒绝 2 字节假视频」用例（21/21）

## [0.7.0-demo] - 2026-12-10

**网页媒体嗅探 + B 站等 DASH 站点音视频合并下载（参考猫抓的抓取方式）。**

### Added

- 扩展新增 `webRequest` 嗅探：自动记录每个标签页的 m3u8 / mp4 / m4s / webm / flv 请求，连同 Referer、User-Agent、Origin、Cookie 一起保存（仅本机内存，仅发给本地 TurboGet）
- 扩展弹窗「页面媒体」改为实时列表（自动刷新），可清空；单条媒体可单独下载
- B 站等站点视频、音频分轨为两个 `.m4s` 时，自动配对并显示「视频 + 音频合并下载」
- 本地 API 新增 `audio=<url>`：先下视频、再下音频，调用 ffmpeg `-c copy` 合成一个 MP4；找不到 ffmpeg 时保留视频并把音频另存为 `<名称>.audio.m4s`，任务备注说明原因
- 合并任务的进度按「视频 + 音频」总字节数显示；合并阶段显示「正在合并音视频…」
- 测试新增合并成功与无 ffmpeg 回退两例（20/20，缺少 ffmpeg 时自动跳过）
- 主 README / STATUS / ROADMAP / 扩展 README 同步

### Changed

- 扩展 `manifest` 权限新增 `webRequest` 与 `*://*/*` 主机权限（嗅探需要）；更新后需在 `edge://extensions` 接受权限并重新加载
- 媒体检测脚本支持 iframe（`allFrames`），并把 `.m4s` 纳入页面扫描

### Notes

- 合并依赖本机 `ffmpeg`（PATH 或 `TURBOGET_FFMPEG`）；未安装也能下载，只是音视频分开保存
- 嗅探列表只覆盖当前标签页，导航后自动清空；`blob:`/MSE 的原始分片若加载过会以请求 URL 出现
- 直播、DRM/SAMPLE-AES、DASH MPD 仍不支持；YouTube 等需要专用解析的站点不在范围内

## [0.6.0-demo] - 2026-12-10

**视频抓取：HLS/m3u8 下载 + 页面媒体检测。**

### Added

- 核心支持 HLS（m3u8）：master/media 播放列表、相对地址、AES-128 解密（BCrypt）、fMP4（`EXT-X-MAP`）、`EXT-X-BYTERANGE`；输出 `.ts`（或 fMP4 的 `.mp4`）
- CLI / 本地 API / GUI 直接接受 m3u8 URL；扩展检测到的媒体也走同一下载链路
- 扩展弹窗新增「页面媒体」：扫描当前页已加载的 m3u8/mp4/webm 等资源与 `video/audio/source` 元素，一键交给 TurboGet
- 测试新增 HLS master playlist 与 AES-128 用例（18/18）

### Notes

- 直播流（无 `EXT-X-ENDLIST`）与 SAMPLE-AES/DRM 会明确拒绝；多音轨/独立音频流暂不合并
- HLS 暂不支持断点续传（重跑从头开始）
- 扩展新增 `scripting` 权限，需在 `edge://extensions` 重新加载
- 普通文件下载逻辑不变

## [0.5.4-demo] - 2026-12-10

**单实例，避免叠多个完成提示。**

### Fixed

- 重复启动 GUI 会叠出多个完成提示（多实例同时运行所致）：新增 `TurboGetGUI` 互斥体，第二个实例只激活已有窗口并退出，不再创建第二个任务列表/通知

## [0.5.3-demo] - 2026-12-09

**进度条丝滑化。**

### Changed

- 下载中界面以 33 ms 刷新（约 30 fps），空闲时回到 250 ms
- 进度胶囊使用缓动插值与亚像素宽度，不再每次跳动；速度与剩余时间同步平滑更新

## [0.5.2-demo] - 2026-12-09

**重试分类与失败提示。**

### Added

- 分片重试按错误类型处理：4xx（除 408/429）不再无意义重试，直接失败；429 优先按 `Retry-After` 等待；5xx/网络错误继续指数退避
- 任务详情增加「建议」：按 HTTP 状态码/错误给出中文处理建议（404 检查链接、403 加 Referer、429 降连接数等）
- 下载失败也会弹应用内轻提示（红色标题），与完成提示共用设置开关

### Changed

- 永久性客户端错误的最终报错不再带「重试 N 次」字样

## [0.5.1-demo] - 2026-12-09

**统一并发队列与窗口记忆。**

### Added

- GUI 与扩展/API 任务共享同一并发队列：受「同时任务数」限制（0 = 不限制），多出的任务显示「排队」，任务结束自动启动下一个
- 主窗口位置与大小记忆（`TurboGet.ini` 的 `winX/winY/winW/winH`），重启后恢复
- 任务详情对话框每 500 ms 自动刷新进度、速度、剩余时间与状态

### Changed

- API 服务器支持排队：GUI 内置 API 由 GUI 统一调度；独立 `serve` 模式按 `maxConcurrent` 自动排队
- 扩展弹窗也会显示「排队」状态

## [0.5.0-demo] - 2026-12-09

**GUI 细节与桌面下载器式任务管理。**

### Added

- 任务列表持久化到 `TurboGet.tasks`：重启后保留全部任务；未完成任务以「已暂停」恢复，可继续（`.tgstate` 分片断点）
- 新增「剩余」列：下载中显示预计剩余时间
- 任务详情对话框（右键或任务菜单）：URL、输出、大小/进度、速度/剩余、连接数/分片、耗时、SHA-256、错误信息；可直接继续/重试、打开文件、复制地址
- 任务菜单新增「全部开始」「全部暂停」「清除已完成」；列表支持 Ctrl/Shift 多选后批量删除/暂停/继续
- 快速地址栏与新建下载支持一次粘贴多个链接（空格/换行分隔）
- 扩展/API 任务现在也可暂停（取消）与继续（按原输出路径续传）

### Changed

- 下载输出路径在创建时即写入任务（`onOutput` 回调），运行中即可显示/打开/删除，退出后也可续传
- API 任务表记录原始连接数/分片/请求头，供继续任务复用

### Notes

- API 任务仍即时启动，不受「同时任务数」限制；统一并发队列在后续版本
- 重启后扩展历史任务以普通 GUI 任务形式保留；扩展弹窗只显示本次会话的 API 任务

## [0.4.8-demo] - 2026-12-09

**完成提示改为应用内轻提示，可在设置中关闭。**

### Added

- 下载完成后在屏幕右下角显示自绘提示卡片：应用图标、文件名，4 秒自动消失，点击关闭
- 设置新增「任务完成后弹出通知」开关，默认开启；GUI 自建任务与扩展/API 任务完成都会提示

### Changed

- 不再使用 Windows 系统通知：系统会缓存通知图标，旧版本可能一直显示旧图标；自绘提示始终使用当前应用图标

### Notes

- 本机配置当前关闭该提示（`notifyDone=0`）；默认配置为开启

## [0.4.7-demo] - 2026-12-09

**去掉下载完成的托盘弹窗。**

### Removed

- 任务完成后不再弹「下载完成」托盘通知：连续任务会反复打扰，而且系统会把这个通知图标缓存成旧版

### Notes

- 托盘图标、托盘菜单与任务列表不变；完成状态仍在列表中显示

## [0.4.6-demo] - 2026-12-09

**同时任务数可设为「不限制」；修复并发输出命名冲突。**

### Added

- 设置 → 同时下载任务数新增「不限制」（`TurboGet.ini` 中 `maxConcurrent=0`）：排队任务立即全部开始

### Fixed

- 多个任务并发解析输出文件名时可能抢到同一个名字（多个任务写同一文件）；现在名字在任务存活期内进程级预留，任务结束自动释放
- Makefile 增加头文件依赖（`-MMD -MP`）：改头文件后会重编所有相关对象，避免 ABI 不一致导致的堆损坏

### Notes

- 不限制时每个任务仍各开自己的连接（默认连接数可在设置里调低）；带宽/套接字压力大时建议设回 1–10
- 扩展/API 任务本来就即时启动，不受该设置限制

## [0.4.5-demo] - 2026-12-09

**GUI 直接显示扩展（本地 API）任务。**

### Added

- 主窗口列表合并扩展经 API 发起的下载：进度、速度、状态实时刷新；可选中删除（取消任务）、打开文件/目录、复制地址
- 取消的 API 任务在 GUI 与扩展弹窗中显示「已取消」，并保留真实总大小与已下载进度

### Changed

- GUI 内置 API 改为共享任务句柄（同进程读取任务快照），不再维护一份看不见的任务表

### Notes

- API 任务不受 GUI「同时任务数」限制；暂停/继续仍只对 GUI 自建任务可用（0.5 统一队列）
- 扩展本身仍为 0.4.4，无需更新扩展文件

## [0.4.4-demo] - 2026-12-09

**接管可见性修复：下载不再「看起来没反应」。**

### Added

- 扩展图标角标显示 TurboGet 活动任务数（运行/排队；30 秒刷新，全部结束自动消失）
- 接管通知带任务编号，并提示到工具栏角标看进度

### Fixed

- 同一链接重复点击不再叠加重复任务：检测到正在下载时取消新的浏览器下载，并提示已有任务编号

### Notes

- 仅扩展反馈与去重；下载引擎与本地 API 未变

## [0.4.3-demo] - 2026-12-09

**浏览器扩展与桌面 GUI 同步外观。**

### Changed

- 弹窗按 Win11 浅色风格重做：与 GUI 同一套配色（#F3F3F3 背景、白色圆角卡片、#0067C0 主色）、圆角输入框/下拉框、Fluent 风接管开关；任务进度胶囊与状态标签同步 GUI 语义色
- 扩展图标换用 0.4.1 最终版透明底淡金图标（16/32/48/128，由 `src/app.ico` 同源导出）

### Fixed

- 运行中任务在输出路径未知时，任务名回退显示 URL 文件名（此前显示为通用名 `download`）

### Notes

- 仅外观同步：右键菜单、下载接管、本地 API 协议与 0.4.2 完全相同

## [0.4.2-demo] - 2026-12-09

**Windows 11 风格 GUI 重做 + 快速地址栏。**

### Changed

- 主窗口按 Win11 视觉重做：#F3F3F3 背景 + 白色圆角卡片；DWM 圆角窗口；工具栏改为 Fluent 图标圆角按钮（悬停/按下态）
- 经典下载器布局：分组工具条 → 地址栏 → 任务列表 → 状态栏
- 列表重绘：52px 行高、浅蓝圆角选中、圆角进度胶囊与语义色、状态圆点；表头字号统一
- 状态栏改为细字自绘，去掉原生状态栏
- 嵌入 comctl32 v6 清单，对话框与表头一并现代化
- 列宽随窗口自适应，窄窗口不再出现横向滚动条
- 空闲不重绘列表/状态（CPU ≈0%），运行中约 2%；加 WS_CLIPCHILDREN + 主窗口双缓冲，避免缩放闪烁

### Added

- 快速地址栏：粘贴链接回车或点“下载”直接建任务（默认目录/连接数）
- 窗口采用 DWM 圆角（Windows 11）

### Notes

- 功能与 0.4.1 相同

## [0.4.1-demo] - 2026-12-09

### Changed

- 重新设计程序图标：透明底、淡金色四束光在箭头上方收拢并汇入下载箭头；白热细芯 + 暖金光晕、落点高光，无背景色块；16–256 px 多尺寸重新生成

### Notes

- 仅图标与外观变更，功能与 0.4.0-demo 相同

## [0.4.0-demo] - 2026-12-09

**桌面 GUI + 性能自适应**：原生 Win32 下载管理器，以及探针测速和分片自适应。

### Added

- 原生 Win32 桌面 GUI `turboget-gui.exe`（`src/gui.cpp`，约 1600 行）
  - 任务列表：文件名、大小、owner-draw 进度条、实时速度、状态、地址；双击打开文件
  - 新建下载：URL、保存目录、连接数、分片（自动/固定）、可选 Referer；剪贴板链接可自动弹出
  - 暂停/继续（保留 `.tgstate` 按原分片续传）、删除任务（右键可连文件一起删）、打开文件/目录
  - 设置：默认目录、连接数、同时任务数（1–10）、本地 API 开关与端口、剪贴板监视、关闭到托盘
  - 托盘图标与菜单；关闭窗口最小化到托盘
  - 内置本地 API（默认 8765，与 `serve` 相同端点），浏览器扩展可直接把任务交给 GUI
  - 配置持久化到 exe 同目录 `TurboGet.ini`；任务列表仅在内存中（重启不保留）
  - Makefile 一次构建 CLI 与 GUI；新增图标资源 `src/app.ico`、`src/turboget.rc`
- 探针采样测速（256 KiB，含握手耗时）与分片自适应：按实测速度在 256 KiB–4 MiB 间选片，并保证至少约 `2×线程数` 片
- 自动分片续传沿用状态文件的 chunk，避免重新测速改变布局；`-c 0` / API `chunk=0` 表示自动
- 测试新增 `adaptive chunk (auto probe)`（16/16）
- `ROADMAP.md`：0.4–1.0 长期优化路线、验收标准、工程规范
- `STATUS.md`：当前状态、环境坑、待办与交接入口
- `.github/workflows/build.yml`：GitHub Actions 用 MSYS2/MinGW 构建、跑 15 用例并打包

### Changed

- 版本号提升到 `0.4.0-demo`（VERSION 单点注入）；浏览器扩展 manifest 同步 0.4.0
- 浏览器扩展版本与打包 zip 名称随 VERSION 更新

### Fixed

- GUI 未初始化 WinHTTP 会话导致所有任务 `WinHttpConnect failed (win32 error 6)`
- GUI 设置对话框标题误显示为“新建下载”
- GUI 添加同名文件时改为自动追加 ` (1)`、` (2)`，避免直接失败
- GUI 失败任务的原因显示在状态栏（选中失败任务时）并写入 `gui.log`

## [0.3.1-demo] - 2026-12-09

### Fixed

- 浏览器接管在本地 serve 未启动时会先取消原下载，然后才报 “Failed to fetch”，导致下载丢失；现在先 ping 探活，离线时保留浏览器下载，交接失败时用 `chrome.downloads.download` 恢复（扩展 0.3.1）

### Added

- `start-server.bat`：一键启动本地 API（默认 8765，可选目录参数）
- GitHub Release 附带免安装 zip（exe + 扩展 + 启动脚本），解压即用

## [0.3-demo] - 2026-12-09

文件名与 HTTP 元数据解析。

### Added

- 文件名优先级：`Content-Disposition` 的 `filename*` > `filename` > 最终 URL > 原始 URL > `Content-Type` 推测的扩展名
- RFC 6266 / RFC 5987 解析：quoted-string、`filename*=charset'lang'percent`，UTF-8 与 Latin-1
- 原始 UTF-8 头字节被 WinHTTP 按 GBK/Latin-1 解码时的乱码回转修复
- 探针新增采集：重定向后的最终 URL、`Content-Disposition`、`Content-Type`（206/200/回退路径通用）
- serve 模式同名文件自动追加 ` (1)`、` (2)`；显式 `-o` 仍然优先
- 测试新增 `Content-Disposition UTF-8 name` 与 `Content-Disposition RFC 5987`（15/15 通过）

### Changed

- 输出文件名解析收进下载核心（`src/filename.cpp`），CLI 与 serve 共用；`DownloadResult` 返回解析后的路径

## [0.2-demo] - 2026-12-09

**浏览器接管（browser takeover）**：本地控制 API + Edge/Chrome 扩展。

### Added

- `turboget serve` 本地控制 API（只绑 127.0.0.1）：`/api/ping`、`/api/download`、`/api/tasks`、`/api/tasks/<id>`、`/api/tasks/<id>/cancel`
- 后台任务管理：每个任务独立 Downloader 线程，进度回调、取消、SHA-256、输出目录 `--dir`
- 自定义请求头：CLI `--header "K: V"`，API `header=K: V`（可重复）；探针与分片请求全链路透传（Referer/User-Agent 等）
- Edge/Chrome Manifest V3 扩展 `browser-extension/`：弹窗提交、右键菜单（链接/媒体/页面）、下载接管开关、任务进度与取消、端口与默认参数设置
- API 模式下同名文件自动追加 ` (1)`、` (2)`；中文/空格文件名同样解码
- 测试新增 `browser API: download + cancel` 用例（13/13 通过）

### Changed

- 版本号改为 `VERSION` 单点维护（Makefile 注入），程序横幅与 User-Agent 自动一致
- 取消改为共享原子标志：Ctrl+C 与 API 取消统一处理

### Known limitations

- 扩展需要开发者模式加载，未上架商店；只接管 http(s)，blob:/data: 不处理；暂不转发 Cookie

## [0.1-demo] - 2026-12-09

首个**演示版（demo）**，用于 CS101 课程大作业提交。核心链路完整可用，接口与行为仍可能调整。

### Added

- 多连接分段下载：默认 8 连接（1–32 可调），共享任务队列动态领片
- 可配置分片大小（默认 1 MiB，16 KiB–64 MiB）
- 断点续传：append-only 状态日志，行带终结符，强杀留下的半行会被忽略
- 分片级失败重试与指数退避（0.3 s 起，上限 4.8 s）
- SHA-256 完整性校验（自实现，FIPS 180-4），支持 `--expect-sha256` 强制比对
- 无 Range / chunked（未知长度）服务器自动回退单连接；0 字节文件直接创建
- HTTPS（WinHTTP + SChannel）与重定向；中文/空格 URL 文件名解码
- 实时进度条、瞬时/平滑速率与 ETA；重定向输出时改为周期行
- 版本号单一来源（`VERSION` 文件），程序横幅与 User-Agent 自动一致
- 测试：本地 Range/限速/故障注入/无 Range/chunked 服务器 + 12 个端到端用例
- 文档：README、架构与复杂度说明、基准数据、终端输出样例、三张真实截图

### Known limitations

- 仅 Windows（网络后端绑定 WinHTTP，调度核心与网络层已分离）
- 无 GUI、无浏览器接管、无代理规则读取（走 WinHTTP 系统代理）
- 分片大小固定；超大文件全量 SHA-256 耗时明显
- 少数站点对 Range/HTTP2 处理异常（如 Hetzner 测速站 12152），会给出明确错误

[0.3.1-demo]: https://github.com/Northern001/TurboGet/releases/tag/v0.3.1-demo
[0.3-demo]: https://github.com/Northern001/TurboGet/releases/tag/v0.3-demo
[0.2-demo]: https://github.com/Northern001/TurboGet/releases/tag/v0.2-demo
[0.1-demo]: https://github.com/Northern001/TurboGet/releases/tag/v0.1-demo

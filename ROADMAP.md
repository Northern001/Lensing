# Lensing 长期优化路线图（ROADMAP）

> 目标：把 Lensing 从「能用的课设下载器」打磨成「长期可维护、可验证、可分发」的工具。
> 版本策略：0.x 一律 `-demo`；小步提交、每版带测试与基准；1.0 才冻结 CLI/API。

## 原则

1. **可验证**：每个功能先写验收标准或测试，再做实现。
2. **基准驱动**：性能改动必须附前后对比（`tests/bench_report.py`）。
3. **兼容性优先**：CLI 参数与本地 API 尽量向后兼容；破坏性改动写进 CHANGELOG。
4. **小步发布**：每版一个主题，`VERSION` + `CHANGELOG` + tag + Release（含免安装包与校验和）。
5. **诚实边界**：Windows-only、未签名、扩展未上架等限制持续写在 README。

## 0.4 性能自适应 + 桌面 GUI（已完成，v0.4.0-demo）

主题：在真实限速服务器上更快、更稳，且可度量；把 GUI 从 0.6 提前，做成日常可用的下载器。

- [x] 探针测速：用 Range 请求采样 256 KiB（含握手耗时），估算单连接速度
- [x] 分片自适应：按速度在 256 KiB–4 MiB 间选片；慢链路用小片，快链路用大片；续传沿用旧分片
- [x] 桌面 GUI（原 0.6 提前）：原生 Win32 单窗口，任务列表 + owner-draw 进度条 + 速度/状态
- [x] GUI 功能：新建下载（目录/连接数/分片/Referer）、暂停/继续（续传）、删除、打开文件/目录
- [x] GUI 设置与体验：`Lensing.ini`、同时任务数、剪贴板监视、关闭到托盘、托盘菜单、失败原因状态栏
- [x] GUI 内置本地 API（8765），浏览器扩展可直接投递任务
- [x] Makefile 一次构建 CLI + GUI；GUI 图标资源与静态链接
- [x] 动态细分（0.9.0）：worker 领到宽区间且队列已空时，把剩余区间折半放回队列，chunk 可由多个子区间拼完
- [x] 连接数自适应（0.13.0）：`--threads-min/--threads-max`，按吞吐探测增减、错误回退；硬上限 32
- [x] 全局限速 `--limit <KiB/s>`（0.9.0）：共享排程令牌桶，所有 worker 合计不超限（HLS 同样受限）
- [x] `tests/bench_report.py`（0.9.0）：矩阵（连接数 × 分片 × 限速），输出 Markdown 表（docs/bench-report.md）
- [x] 验收：16/16 用例全过；16 MiB/2 MiB-per-conn 场景 8 连接 6.8x（≥5x）；GUI 手动验收通过

## 0.4.5 GUI 与 API 任务表合并（已完成，v0.4.5-demo）

- [x] 扩展经本地 API 发起的下载在 GUI 列表中可见：进度、速度、状态实时刷新
- [x] 选中后可删除（取消任务）、打开文件/目录、复制地址；取消保留真实总大小与已下载进度
- [x] 同进程共享任务句柄（快照只读），不改变扩展的本地 API 协议

## 0.4.6 并发任务改进（已完成，v0.4.6-demo）

- [x] 同时任务数可设为「不限制」（`maxConcurrent=0`）
- [x] 并发输出名进程级预留、任务结束释放，修复多任务抢同名文件
- [x] Makefile 头文件依赖（`-MMD -MP`），防止改头文件后的 ABI 不一致

## 0.4.7 通知收敛（已完成，v0.4.7-demo）

- [x] 去掉任务完成的托盘弹窗（连续任务反复打扰；通知图标还会被 Windows 缓存成旧版）

## 0.4.8 应用内完成提示（已完成，v0.4.8-demo）

- [x] 自绘右下角轻提示（应用图标、文件名，4 秒消失，点击关闭），避开系统通知图标缓存
- [x] 设置新增「任务完成后弹出通知」，默认开启；本机配置关闭
- [x] GUI 与扩展/API 任务完成都触发提示

## 0.5.0 GUI 任务管理补齐（已完成，v0.5.0-demo）

- [x] 任务列表持久化（`Lensing.tasks`，重启保留，未完成可续传）
- [x] 剩余时间列、任务详情对话框（继续/重试/打开/复制）
- [x] Ctrl/Shift 多选、全部开始/全部暂停/清除已完成
- [x] 快速地址栏与新建下载批量粘贴链接
- [x] 扩展/API 任务暂停与继续（原输出路径续传）；输出路径即时回调

## 0.5.1 队列与窗口细节（已完成，v0.5.1-demo）

- [x] GUI 与扩展/API 任务共享统一并发队列（受同时任务数限制，超出排队，结束自动补位）
- [x] 主窗口位置与大小记忆（`Lensing.ini` winX/winY/winW/winH）
- [x] 任务详情每 500 ms 自动刷新

## 0.5.2 重试与错误提示（已完成，v0.5.2-demo）

- [x] 分片重试分类：4xx（除 408/429）直接失败；429 尊重 Retry-After；5xx/网络错误指数退避
- [x] 任务详情给出中文失败建议；失败也有应用内轻提示（红色标题，可随设置关闭）

## 0.5.3 丝滑进度（已完成，v0.5.3-demo）

- [x] 下载中 33 ms 刷新（约 30 fps），空闲 250 ms
- [x] 进度胶囊缓动插值与亚像素宽度，不再逐帧跳动

## 0.5.4 单实例（已完成，v0.5.4-demo）

- [x] `LensingGUI` 互斥体：重复启动只激活已有窗口，避免多个完成提示叠加

## 0.5 可靠性与协议

主题：断点续传的语义正确性、错误分类、代理与安全；并收尾 GUI 与调度遗留项。

- [ ] 并发收尾：多任务输出名预留的跨进程版本（GUI + 独立 serve 同时运行时）
- [x] 动态细分（0.9.0）：区间折半工作窃取，缩短短板尾延迟
- [x] 连接数自适应（0.13.0）：`--threads-min/--threads-max`
- [x] 全局限速 `--limit <KiB/s>`（0.9.0）
- [x] `tests/bench_report.py`（0.9.0）：连接数 × 分片 × 限速矩阵，输出 Markdown 表

- [x] ETag / Last-Modified 记录进状态文件；续传发 `If-Range`，资源变化时拒绝续传并明确提示（0.9.0）
- [x] 重试分类：4xx 不重试（408/429 除外）；429 尊重 `Retry-After`；5xx/超时指数退避（0.5.2）
- [x] 代理：`--proxy host:port`（0.9.0，CLI/serve/GUI；环境变量不读取，回环地址 WinHTTP 自动绕过）
- [x] Cookie：`--cookie` 与 API `cookie=`（0.9.0）；扩展 `chrome.cookies` 转发未做
- [x] 本地 API 安全：启动 token（`--token`，扩展面板可配，0.9.0）；CORS 收紧到扩展来源仍待做（token 走查询参数以免预检）
- [ ] 安全测试：`output=../` 路径穿越、header 注入、超长 URL、任务 ID 越权
- [x] HTTP/2 与 IPv6 实测（0.10.0：请求协商 HTTP/2，探测行回显；`::1` 回环用例）
- [x] 验收：新增「下载中资源被替换」「限速」「token 拒绝」「动态细分」「代理转发」用例（0.9.0，27/27）

## 0.6.0 视频抓取（已完成，v0.6.0-demo）

- [x] HLS/m3u8：master/media 播放列表、相对地址、AES-128（BCrypt）、fMP4（EXT-X-MAP）、EXT-X-BYTERANGE
- [x] CLI / 本地 API / GUI 直接接受 m3u8 URL，输出 `.ts`/`.mp4`
- [x] 扩展「页面媒体」检测 m3u8/mp4/webm/flv，一键交给 Lensing
- [x] 测试新增 HLS master 与 AES-128 用例（18/18）

## 0.7.0 网页媒体嗅探（已完成，v0.7.0-demo）

参考「猫抓」的抓取方式，让扩展能发现 B 站等站点的实际媒体地址并完成音视频合并。

- [x] `webRequest` 按标签页记录 m3u8/mp4/m4s/webm/flv 请求，保留 Referer/User-Agent/Origin/Cookie（仅本机内存，只发往 127.0.0.1）
- [x] 弹窗实时媒体列表（自动刷新、清空、单条下载），页面扫描支持 iframe 与 `.m4s`
- [x] B 站视频/音频两个 `.m4s` 自动配对；API `audio=` 任务顺序下载后调用 ffmpeg `-c copy` 合并 MP4
- [x] 无 ffmpeg 时降级：保留视频、音频另存为 `<名称>.audio.m4s`，任务备注说明
- [x] 合并任务按视频+音频总字节显示进度；合并阶段有状态提示
- [x] 测试新增合并成功与无 ffmpeg 回退（20/20；缺 ffmpeg 自动跳过）
- [x] 0.7.1：修复统计 URL（查询串含 `.m4s`）被当视频；按路径判媒体；读 `__playinfo__` 显示画质并优先高分辨率；拒绝 2 字节/文本视频响应
- [x] 0.7.2：页面扫描改到 MAIN world，读取油猴脚本改写的 `__playinfo__`（1080P 解锁脚本兼容）
- [x] 0.7.3：B 站 4K/高画质探测（playurl `qn=120`，带页面 cookie，结果缓存）
- [x] 0.7.4：文档/介绍措辞通用化，突出通用网页媒体下载定位
- [x] 0.8.0：版本检测与一键更新（GitHub Release、SHA256、原位替换/重启）；扩展版本提示与商店自动更新说明
- [x] 0.8.1：全仓库去 IDM 品牌措辞（含 CLI help/内部枚举），功能不变
- [ ] 后续：HLS 分片并发/续传；DASH MPD 解析；嗅探列表跨标签页聚合与大小/时长排序

## 0.6 桌面与体验

主题：从 CLI 走向日常可用（GUI 主体已在 0.4 提前完成）。

- [x] GUI 技术选型：原生 Win32（单窗口、静态链接、零依赖），不做第二套 Web UI
- [x] 托盘、剪贴板监听、配置文件（INI）、关闭到托盘
- [x] 网页悬浮浮条与页面链接批量（0.10.0）
- [ ] 拖拽 URL 到窗口、开机自启
- [ ] 扩展：任务详情、失败重试、自动重连、i18n、下载目录设置（API 传 `dir`）
- [ ] 日志：`--verbose`、日志文件、错误码表（docs/errors.md）
- [ ] 验收：无 CLI 也能完成「粘贴 URL → 选择目录 → 下载 → 查看进度 → 打开文件」（已手动通过）

## 0.10 体验与协议（已完成，v0.10.0-demo）

- [x] 网页悬浮浮条（floating.js）：跟随最大 video，后台选最佳流（音视频配对+嗅探头）一键投递
- [x] 弹窗「页面链接」：扫描全页 http(s) 链接、文件类默认勾选、批量提交（≤50/次）
- [x] 通配符批量 `[001-200]`：CLI/GUI 批量粘贴；零填充、上限 1000、`--output` 互斥
- [x] 完成动作：CLI `--on-complete shutdown|sleep|run:<cmd>`、GUI「全部完成后」；命令等待执行完毕
- [x] HTTP/2 协商（WINHTTP_OPTION_ENABLE_HTTP_PROTOCOL）与 IPv6 回环实测
- [x] `--user user:pass`：401 时按 WWW-Authenticate 选择 Basic/Digest/NTLM/Negotiate 重放一次
- [x] 测试 31/31（新增通配符、认证、IPv6、完成动作）

## 0.11 渲染升级（已完成，v0.11.0-demo，实验）

- [x] Direct2D/DirectWrite 渲染层（DCRenderTarget 复用、画刷/文本格式缓存、ClearType、圆角/胶囊/描边/圆点）
- [x] 任务行、工具条按钮、快速地址卡、状态栏、完成提示卡全部 AA 自绘；D2D 不可用逐处回退 GDI
- [x] PerMonitorV2 DPI：manifest + WM_DPICHANGED（重建字体、按钮字体、重排）
- [ ] DWM Mica/Acrylic：需全自绘半透明客户区，标准 ListView/EDIT 无法透出，顺延到全自绘列表
- [ ] 全自绘虚拟列表（万级任务）：替换 owner-draw ListView + 自带表头/滚动条
- [ ] DirectComposition 动画（窗口内容过渡）

## 0.11.2 登录态下载修复（已完成，v0.11.2-demo）

- [x] 扩展 `cookies` 权限：全部提交路径自动附带目标站点 Cookie（含 HttpOnly），只发本机
- [x] `/api/probe`：只探测状态/大小/Range，不建任务；接管浏览器下载前先探测，失败保留原下载
- [x] 页面链接批量改走后台提交（Referer + Cookie + 自动拉起 GUI）
- [x] 测试 33/33（私有文件 404/Cookie、API 探测 + Cookie 下载）

## 0.12 协议补齐（已完成，v0.12.0-demo）

- [x] 共享分段引擎 `src/segdl`：分片并发（连接数）、逐段重试、`<输出>.parts` 完成段缓存 + 清单指纹续传、按序拼接
- [x] HLS 分片并发 + 断点续传；清单变化自动重下
- [x] DASH/mpd：SegmentTemplate（duration/SegmentTimeline、`$Number%05d$`/`$Time$`）、SegmentList、多级 BaseURL、最高带宽音视频轨；ffmpeg 合并，无 ffmpeg 时音频旁路
- [x] 扩展嗅探 `.mpd`；真实 Akamai Big Buck Bunny MPD 实测
- [ ] SOCKS5：WinHTTP 只认 HTTP 代理；计划内置本地 SOCKS5→HTTP CONNECT 桥（未做，暂用系统级工具兜底）
- [x] 测试 38/38（新增 HLS 并发/续传、DASH 三模板）

## 0.13 大件（已完成前两项，v0.13.0-demo）

- [x] Site Grabber `lensing grab`：静态 HTML 广度优先（`--depth`）、`--accept/--reject`、`--min-size/--max-size`、页/文件上限、同站默认（`--any-host`）、`<dir>/<host>/<path>` 镜像、跳过已存在（`.tgstate` 续传）、Cookie/Referer/限速
- [x] 自适应连接数：`--threads-min/--threads-max`（1–32），周期探测 +1 连接、吞吐提升 ≥12% 保留，无增益回退并冻结；错误突发/吞吐骤降 −1
- [x] 测试 41/41（新增整站抓取 2 例、自适应 1 例）
- [x] 下载后处理（0.16.0）：extract-audio / remux / transcode / archive / scan，CLI/API/GUI 统一接入
- [ ] FTP/FTPS（计划）：WinHTTP 不支持 FTP，需要独立协议栈（FTP + Schannel FTPS）
- [x] Site Grabber GUI 向导（0.18.0）：网址/目录/深度/类型/大小上限/仅同站，任务化进度与暂停继续

## 0.14 多语言界面（已完成，v0.14.0-demo）

- [x] `src/i18n` + `src/lang/*.tsv`：中文源串为键、英文回退、`scripts/gen_i18n.py` 生成
- [x] 12 种语言（简繁中文/英/日/韩/德/法/西/葡/俄/意/波）+ 跟随系统；设置中即时切换
- [x] 工具条、快速栏、列表列宽按 DirectWrite 实测文字自适应；设置/新建对话框加宽重排
- [x] 快速栏占位改为「粘贴下载链接…」（去掉「回车开始」冗余提示）
- [ ] RTL（阿拉伯语/希伯来语）镜像布局；CLI 本地化
- [x] 测试 42/42（新增 i18n 表校验）
- [x] 0.14.1：去掉主窗口快捷输入条；新建下载对话框右侧留白修正；截图重出
- [x] 0.14.2：对话框字体统一 17px；自绘扁平圆角按钮；标签底色修正
- [x] 0.15.0：工具栏横向紧凑按钮；界面缩放（100/125/150/跟随系统）
- [x] 0.16.0：下载后处理（ffmpeg 提取/remux/转码、zip、Defender 扫描）
- [x] 0.16.1：模态对话框关闭顺序——先交还 owner 再销毁，消除菜单栏/标题栏瞬态闪烁
- [x] 0.17.0：新建下载逐任务选择后处理（5 个勾选项，预填全局默认；选择随任务持久化）
- [x] 0.18.0：Site Grabber 图形向导（深度/类型/大小上限/仅同站；任务化进度、暂停继续、持久化）
- [x] 0.18.1：全盘审计修复（无 Range/测速阶段暂停后继续、重新下载启用条件与运行竞态、窄窗长语言工具栏重叠）
- [x] 0.18.2：第二轮审计修复（并发立即生效、API 任务暂停/继续、Esc 取消、非链接不预填、退出取消 API 任务、手动检查更新）
- [x] 0.19.0：本地 API 安全（Host 防 rebinding、Origin/Referer 仅扩展、CORS 收紧、请求/参数限额、头注入与路径穿越用例）
- [x] 0.19.1：排队 API 任务取消立即生效；拒绝 URL 中的 NUL；并发队列与畸形请求压测
- [x] 0.20.0：多源镜像分段下载（同大小校验、在途最少选源、失败冷却换源、源统计；CLI/API/GUI 接入并持久化）
- [x] 0.21.0：FTP/FTPS（系统 curl，PASV/SIZE/REST/限速，URL 或 `--user` 凭据）与 SOCKS5 回环 CONNECT 桥（无认证/RFC1929，HTTP absolute-URI + HTTPS CONNECT）；FTP 半截保留续传；API `/api/tasks/<id>/resume`；测试 52/52
- [x] 1.0.0：Windows 单机稳定版——NSIS 每用户安装包/卸载项、DPAPI 凭据、任务/配置/状态头原子写、跨进程文件名预留、`--auto-rename`；测试 53/53。安装包未签名，签名/Store 仍在 1.x

## 1.0.x 网盘分享链接（resolver 插件，进行中）

主题：核心只处理直链，网盘解析放在外部插件，保持 MIT 与可替换性。

- [x] 外部解析器协议 v1（JSON 输入；`OK`/`UNHANDLED`/`ERROR` + `FILE` 行）；CLI `resolve` 子命令与 `--resolve`/`--resolve-only`/`--resolver`/`--password`；测试 53→54
- [x] 文档 `docs/netdisk.md`、模板 `resolvers/example.py`（云析方法抽象与 AGPL 边界）
- [x] GUI 新建下载：Cookie/提取码输入；Cookie、分享来源与提取码随任务 DPAPI 加密持久化（1.1.14）
- [x] API `/api/resolve`（只使用 ini/自动发现的解析器，禁止请求方传命令；1.1.14）
- [x] 解析结果文件勾选与批量建任务；下载中 403 自动重解析一次（1.1.14）
- [x] 网盘登录库：十家网盘 Cookie 各存一次（DPAPI）、按分享链接域名自动取用（1.1.15）
- [x] 夸克 / UC（1.1.14）、123 云盘（真实分享下载验证）、阿里云盘（1.1.19，转存→直链→清理）、115 网盘（1.1.31，网页 snap/downurl，GUI 实测下载）
- [x] 应用内登录：全部十家已识别网盘缺登录态时弹出 WebView2 登录窗口，登录一次 DPAPI 记住（1.1.31 四家，1.1.32 十家；百度校验 BDUSS）
- [x] 百度网盘：新版分享页 `locals-data`/`yunData` + `/share/list` 根/子目录、提取码、失效检测、文件夹递归（匿名实测 1 个 / 4 个 / 31 个文件）；登录后先 `share/verify` 拿 `BDCLND`，`share/tplconfig` 取 `sign`/`timestamp`、内联脚本取 `jsToken`、`BDCLND` 得 `sekey`，`POST /api/sharedownload` 换 `d.pcs.baidu.com` 直链；带提取码的 31 文件分享实测 `Go编程基础-课堂讲义.pptx` 507,364 B 安装版下载完成；1.7 GB 大文件网页端限制会明确提示。
- [x] 迅雷云盘：`share` / `share/detail` 根/子目录、提取码、分页递归匿名实测通过（单文件 1 个、文件夹 13 个文件）；非压缩包匿名直链 Range 206；登录后 `share/restore`→`trace_file_ids`→`files/{id}?usage=CONSUME`，zip/7z/rar 改名出直链，清理转存副本，单文件 699.6 MB 与子目录 421 KB zip 均 Range 206；应用内登录保存 Cookie+Authorization（尚未发版）
- [x] 移动云盘：AES 匿名 `getOutLinkInfoV6` 根/子目录/分页/提取码实测（14 个文件、2 个文件、9188 提示）；登录 Cookie `authorization` + `mcloud-sign` 调 `dlFromOutLinkV3`，安装版登录库实测 70 B/191 B txt Range 206；应用内登录改移动版页并合并 mail.10086.cn/yun.139.com Cookie（尚未发版）
- [x] 蓝奏云：分享页 iframe + `ajaxfiles.php` / 带提取码 `ajaxfile.php` / 文件夹 `filemoreajax.php` 分页（50/页）；本地解 `acw_sc__v2` JS 挑战并取最终 CDN 直链；公开单文件、带提取码单文件、公开/带密码文件夹均实测，安装版 Lensing 实跑下载完成；公开分享免登录（GUI 不再强制登录，下次发版生效）
- [x] 天翼云盘：匿名 `getShareInfoByCodeV2` + `checkAccessCode` + `listShareDir` 递归/分页/提取码（公开单文件、公开文件夹 3 个、提取码分享 44 个文件）；登录 Cookie 调 `getFileDownloadUrl.action` → 302 → CDN；安装版 Lensing 实跑 241,211 B PDF 下载完成；天翼接口优先直连（绕过系统代理，会话绑定 IP）；登录库已写入 `tianyi`，登录页 URL 改为 `web/login.html`（下次发版生效）
- [x] 百度网盘直链登录复测完成（十家解析器列表 + 直链全部实测）；2026-12-15 登录 Cookie 入安装版登录库 `baidu`

## 1.1.38 十二语言与语言下拉框（已完成）

- [x] 语言列表扩展到 12 种：跟随系统 + 简体中文/繁體中文/English/日本語/한국어/Français/Deutsch/Español/Italiano/Polski/Português/Русский
- [x] 三枚胶囊改为自绘下拉框，展开一屏 13 行（跟随系统 + 12 语言），条目使用本名，选中勾 + 悬停
- [x] 跟随系统按 Windows 显示语言匹配（Hant → 繁體中文，未知回退 English），自动项显示实际结果
- [x] 11 套手写翻译（共 222 条/套），覆盖窗口/按钮/提示/任务状态/网盘名/解析器与引擎错误；占位符校验
- [x] 代理/解析器/提取器占位文字随语言翻译；登录标题改语序可调的格式串
- [x] 目检 7 种语言的主窗口/设置/新建下载；`lang=fr` 保存重启生效；CLI 54/54

## 1.1.37 开机自启与界面语言（已完成）

- [x] 设置 → 启动与语言：开机自启（HKCU Run，`"<exe>" --tray`，启动修复路径/关闭删除）
- [x] `--tray` 启动只驻留托盘；第二实例可唤起
- [x] 界面语言：跟随系统 / 简体中文 / English，保存 `lang`；切换提示并自动重启（新实例等待旧单实例锁）
- [x] 英文界面覆盖主窗口/新建下载/设置/解析结果/网盘登录/托盘/任务状态与常见错误；卸载清理 Run 值

## 1.1.36 Inno Setup 现代安装向导（已完成）

- [x] 安装程序换成 Inno Setup 7：品牌插画欢迎/完成页、可改路径、桌面/开始菜单快捷方式勾选、完成页运行
- [x] 覆盖升级清理旧 NSIS 卸载项/开始菜单文件夹/旧 uninstall.exe，保留设置、任务与 resolvers
- [x] 卸载询问是否删除设置/任务/日志（静默保留），始终清理 native host 注册
- [x] CI 下载并静默安装 Inno Setup 7；静默参数改为 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`

## 1.1.35 浏览图标与焦点框（已完成）

- [x] 设置/新建下载「浏览…」→ 文件夹图标按钮（E838），34×34，ToolTip「浏览文件夹…」
- [x] 设置/新建下载/解析结果 ScrollViewer 与任务/解析列表 `FocusVisualStyle=Null`，去掉突然的黑色焦点框

## 1.1.34 滚动条自动淡出（已完成）

- [x] 滚动条空闲 1.1 s 淡到 30% 不透明度，悬停/滚动 120 ms 恢复全亮，离开再淡出
- [x] 鼠标进入整条 10 px 热区即把滑块 4→6 px（祖先 ScrollBar.IsMouseOver 绑定）
- [x] 缓动时间常数 60→75 ms，一格滚轮约 260 ms

## 1.1.33 硬件渲染与逐帧滚动（已完成）

- [x] 默认恢复 WPF 硬件渲染（Tier 2）；`LENSING_SOFTWARE_RENDER=1` 保留软件渲染兜底
- [x] ScrollSmoother 改 `CompositionTarget.Rendering` 逐帧缓动，按 `RenderingTime` 去重、1 px 收敛、1.2 s 强制落位
- [x] ScrollBarFeel 弹簧改真实帧间隔
- [x] 滚动条 8→4 px（悬停 6 px）、命中 12→10 px、默认更浅

## 1.1.32 十家网盘内嵌登录（已完成）

- [x] `LoginServices` 由 `PanServices.All` 生成，任意识别到的网盘都先弹登录页
- [x] 百度「完成登录」校验 `BDUSS`，未登录不保存游客 Cookie

## 1.1.31 应用内登录与 115 解析（已完成）

- [x] WebView2 内嵌登录窗口（持久化配置目录 `%LOCALAPPDATA%\Lensing\WebView2`），Cookie 写入 DPAPI 登录库
- [x] 夸克/UC/阿里云盘/115 缺少登录态时自动弹窗；取消有明确提示，可重试
- [x] 115 解析（`share/snap` 递归、`share/downurl` 直链）接入 GUI；换直链失败提示带文件名

## 1.1.30 iOS 式软弹簧（已完成）

- [x] 去掉瞬间硬压；约 10% 轻柔压缩 + 180ms 保持 + ζ≈0.75 弹簧回弹

## 1.1.29 回弹增强（已完成）

- [x] 边界压缩 10%→16%；低阻尼弹簧回弹并过冲 3–4%

## 1.1.28 任务鼠标手势（已完成）

- [x] 任务行中键移除（保留文件）
- [x] 任务行右键就地打开任务菜单

## 1.1.27 非客户区焦点（已完成）

- [x] 上边框/标题栏等非客户区点击也清除搜索框焦点

## 1.1.26 搜索框聚焦（已完成）

- [x] 点击搜索卡片之外清除键盘焦点，聚焦边框/光标不再常亮

## 1.1.25 越界即压缩（已完成）

- [x] ScrollSmoother 目标越过边界时抛 EdgeHit，ScrollBarFeel 立即压缩
- [x] ScrollChanged 2px 容差 + 任意正向移动；压缩 10%、近临界阻尼

## 1.1.24 滚轮边界修复（已完成）

- [x] 滚轮在列表任意位置撞到边界都触发压缩（不再要求先点滚动条）
- [x] 压缩更柔（12%）、阻尼更接近临界；时间基准缓出、步长 56/48

## 1.1.23 边界压缩（已完成）

- [x] 正常滚动不改变滑块长度；撞到顶/底才压缩（以边界为锚点）+ 弹簧回弹

## 1.1.22 对话框滚动（已完成）

- [x] 设置 / 新建下载 ScrollViewer 接入 ScrollBarFeel（拉伸/回弹）与 56px 缓出滚轮

## 1.1.21 滚动体验（已完成）

- [x] 任务列表像素级虚拟化滚动（ScrollUnit=Pixel + Recycling），滚轮/拖滑块/翻页不再整行跳
- [x] ScrollSmoother 接入任务列表（68px/格、缓出）
- [x] ScrollBarFeel：滑块随滚动拉伸/变窄，停下阻尼弹簧回弹；文件选择器同步

## 1.1.20 UI 细节（已完成）

- [x] 全局 ToolTip 样式：固定界面字体，修复图标按钮提示中文变方框；白底浅边框圆角卡片
- [x] 搜索框：无边框文本宿主 + 圆角卡片，去掉主题聚焦粗蓝下划线；悬停/聚焦只改 1px 边框色

## 1.1.19 登录同步与阿里云盘（已完成）

- [x] 扩展浮动条在网盘站点自动同步登录态：阿里云 `localStorage.token`、其余站点 Cookie → `/api/netdisk-login` → DPAPI 登录库
- [x] 阿里云盘分享：勾选后逐个转存到用户云盘、换 CDN 直链；下载完成自动删除转存副本；403 复用同一副本刷新
- [x] 协议 `pending`/`cleanup` 字段与 `op=direct|cleanup`；`/api/resolve` 暴露这两个字段
- [x] 解析器不再继承全局代理（代理只给外部提取器 / yt-dlp）

## 1.1.15 网盘登录与识别（已完成）

- [x] `PanServices` 注册表：十家常见分享域名与变体统一识别，新建下载自动勾选
- [x] 设置 → 管理网盘登录：每家 Cookie 只存一次，DPAPI 加密；任务与 `/api/resolve` 自动取用
- [x] 解析器未接入的网盘明确提示，不再当普通直链
- [x] 私有 `resolvers/resolve.py` 同步识别全部域名（当前实现夸克/UC）

## 1.1（已完成：桌面端 C# / WPF 重写）

- [x] 新桌面应用 `app/Lensing.App`：.NET 8 + WPF-UI Fluent，自包含单文件发布（1.5.0 起升至 .NET 10 LTS）
- [x] 托管下载引擎：HTTP(S) Range 分段、`.lensing` 续传、ETag/If-Range、重试/镜像、限速、SHA-256、文件名解析/自动改名
- [x] HLS（master/media、AES-128、fMP4）与音视频配对 + ffmpeg 合并
- [x] 应用内置本地 API（ping/probe/download/tasks/pause/resume/cancel，token、Host/Origin 校验）
- [x] 任务队列、暂停/继续/取消/重试、托盘、关闭到托盘、单实例、剪贴板、通知、搜索筛选、设置窗口
- [x] 旧 `Lensing.tasks` 导入、DPAPI 凭据、原子 JSON/INI 写入；CLI 保留为高级入口

## 1.2 计划（统一与深化）

- [x] 用 C# 实现 CLI 前端（`app/Lensing.Cli` 复用 `Lensing.Core`）：FTP/FTPS、DASH、resolver、grab、后处理、serve、更新检查全部迁入；C++ `lensing.exe` 与 `src/` 于 1.4.0 退役
- [x] 1.5.0：桌面端 / 内核 / CLI 升级到 .NET 10 LTS（SDK 10.0.405、运行时 10.0.16，`global.json` 固定特性带，CI `10.0.x`）
- [x] 1.6.0：SQLite 状态库 `Lensing.db`（settings/tasks/meta，`user_version` 迁移，旧 ini/tasks 首次导入并备份）、结构化日志（`app.log` + `Lensing.log.jsonl` 轮转）、一键诊断包（设置窗口 / `lensing diag`，自动脱敏）
- [x] 1.6.1：可靠性补丁 1（评审「先修四个」）——断线重试保留进度、续传需强 ETag/Last-Modified + 镜像抽样内容校验、旧任务损坏/DB 损坏自愈、诊断包日志与 onComplete 脱敏
- [x] 1.7.0：可靠性版本——30 s 空闲超时、4xx 快速失败 / 429·503 Retry-After、serve 并发加锁、镜像匿名请求、扩展/API 任务持久化、动态细分恢复（+ 基准对比）、README ✅ 逐条核对
- [ ] `TransferService` 与命名管道 JSON-RPC；GUI/CLI 都变成客户端；每任务限速/优先级与速度曲线
- [x] SQLite 任务库（1.6.0：`Lensing.db`，settings/tasks/meta，旧 ini / `.tasks.json` / `.tasks` 导入迁移并保留备份）；DPAPI 凭据（1.0 已完成）；`.part` + 原子落地仍待办
- [ ] GUI 新建下载的 Cookie/提取码与 resolver（禁止请求方传命令）、解析结果批量建任务
  - 1.1.14 已完成 GUI 侧（提取码、文件勾选、403 重解析、`/api/resolve`）
- [ ] 安装包代码签名路径（SignPath/Certum）、SBOM、winget 清单
- [ ] 验收：GUI 与独立 serve 共享任务、崩溃注入可恢复、54 个 CLI E2E + 新 C# 单测全绿

## 1.x 跨平台

主题：网络层抽象，Linux/macOS 可用。

- [ ] `IHttpClient` 接口化；后端：WinHTTP（现有）/ libcurl 或 POSIX+OpenSSL
- [ ] CMake 构建；GitHub Actions matrix（windows/linux/macos）
- [ ] 跨平台文件预分配与并发写；路径与文件名规则
- [ ] 测试服务器与用例在 Linux 跑通；CI 三平台绿
- [ ] 验收：Linux 上 15+ 用例通过；性能与 Windows 差距 <10%

## 1.0（Windows 稳定版，已完成基础项）

- [x] 每用户安装包/卸载项；安装/升级保留设置与任务
- [x] 原子任务/配置/状态头写入；跨进程输出名预留；DPAPI 凭据
- [x] CLI/本地 API 的 1.0 行为冻结；53 个 E2E 作为回归门槛
- [ ] 代码签名（SignPath / Certum / EV，见 docs/signpath.md）与校验和流程固化（未完成，不计入 1.0.0）
- [ ] 分发：winget、可选 Microsoft Store；安装包签名
- [ ] 安全审计与 fuzz 结果公开；依赖与第三方声明
- [ ] 完整文档：安装、使用、API、故障排查、架构、基准方法（已有主体，持续补）
- [ ] 验收：干净 Windows 机器安装/卸载一次成功；CI 绿；**有签名的发布包**（1.0.0 未签名，因此只算“未签名稳定版”）

## 持续工程（每个版本都做）

- [ ] 单元测试：filename/CD/URL 解析、参数解析、状态文件、JSON 转义（C++ 侧）
- [ ] 测试服务器 fuzz（畸形 Range/头/重定向）
- [ ] Linux CI 开 ASan/UBSan；Windows 开 `/W4` 或 `-Wall -Wextra -Werror` 评估
- [ ] clang-tidy（至少 bugprone/performance 两类）
- [ ] 覆盖率目标：核心模块 ≥60%（先测量再定）
- [ ] Release 自动化：打 tag → CI 构建 → 签名（若有）→ zip → Release + 校验和
- [ ] Issue 模板 / CONTRIBUTING / ADR 目录（docs/adr/）
- [ ] 每版更新 STATUS.md 与 CHANGELOG（含 Unreleased）

## 指标（每版记录）

| 指标 | 目标 |
| :--- | :--- |
| 限速服务器 8 连接加速比 | ≥5x（16 MiB，2 MiB/s/连接） |
| 单连接吞吐 | ≥95% 线速 |
| 续传正确率 | 100%（含资源变化拒绝） |
| 崩溃/未捕获异常 | 0 |
| 测试用例数 | 只增不减（当前 15） |
| 发布包大小 | 记录趋势，避免异常膨胀 |

## 工作方式

- 分支：`feature/0.4-adaptive` 等；完成后合并 main、打 tag、发 Release。
- 提交信息：`<area>: <what>`（如 `downloader: adaptive chunk size`）。
- 每项完成定义：代码 + 测试 + 文档 + CHANGELOG 条目。
- 版本发布清单：VERSION → CHANGELOG → 测试/基准 → tag → CI 绿 → Release 资产/校验和 → STATUS 更新。

## 恢复上下文

新会话开场可以直接说：

> 继续 Lensing 长期优化。先读 `D:\Downloads\Qoderfile\Lensing\STATUS.md` 和 `ROADMAP.md`，
> 从 0.4 开始；构建 `make`，测试 `py tests/run_tests.py`。

然后按 STATUS 的「下一步」与 ROADMAP 的勾选项推进。

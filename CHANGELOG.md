# Changelog

本项目的所有重要变更都记录在这里。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循“0.x = demo/预览，1.0 = 稳定”的策略。

## [Unreleased]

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

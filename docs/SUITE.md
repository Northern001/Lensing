# TurboGet 长期产品线与架构方向

> 2026-12-11。本文是长期判断，不是发布记录。结论先行：**现在的 TurboGet 是一个功能广度不错的单机下载器 / 课程项目，还不是一个成熟产品，更不是一个可扩展的软件家族。** 继续按“想到一个功能就加一个”的方式做，边际收益会越来越低；下一步必须同时补工程底座和产品边界。
>
> **2026-12-11 更新：** v1.0.0 已落地本文列出的四项 1.0 门槛（原子任务/配置/状态头写、DPAPI 凭据、跨进程文件名预留、NSIS 每用户安装包），53 个 E2E 通过。Core 服务化、SQLite 任务库、代码签名与套件仍按第 6 节在 1.x 推进；1.0.0 是“未签名稳定版”。

## 1. 不粉饰的现状判断

### 1.1 架构：一个 4500 行的 GUI 承担了太多角色

- `src/gui.cpp` 4532 行，同时包含窗口与自绘、任务模型、调度触发、持久化、i18n、API 任务轮询、对话框、托盘、更新提示。任何新功能都要改这个文件，回归面越来越大。
- 核心引擎没有库边界：CLI（`main.cpp`）和 GUI 各自组装 `DownloadOptions`、各自处理输出名与队列；`serve` 又是第三套任务表。三套状态各自为政，靠 250ms 轮询拼接，不是共享事实源。
- 协议、后处理、抓取、媒体各自为模块，但没有统一的“任务/事件/能力”抽象；新增一种协议或后处理，要同时改 GUI、API、CLI 三处开关。

### 1.2 可靠性：状态是“文本日志”，不是数据库

- `TurboGet.tasks` 是 `ofstream(trunc)` 直接覆盖原文件：写到一半崩溃/断电 = 任务列表损坏，没有临时文件 + rename，没有 fsync。
- `.tgstate` 是 append-only 文本，靠“半行容忍”活下来；没有事务、没有校验和、没有 schema 版本迁移（只有 magic `v1`）。
- 输出文件直接写最终文件名，不是 `.part` + 原子改名；下载中用户能看到一个“完整名字的半成品”。没有预分配、没有磁盘空间检查。
- 跨进程文件名预留只在进程内（`g_reservedNames`）；GUI 和独立 `serve` 同时开时会抢同名文件。0.4.6 修的是单进程并发，不是跨进程。

### 1.3 网络与调度：协议广度有了，调度深度不够

- 每个分段是一次阻塞请求 + 线程；没有统一的连接池/请求队列/优先级。32 连接 × 多任务时线程数线性上涨，取消要等阻塞读返回。
- 没有每任务限速、优先级、分类队列、定时/带宽计划、失败自动换源策略的可配置化；只有全局限速和“同时任务数”。
- FTP 是单流，而且把工作交给系统 `curl.exe`；功能上能打勾，产品上只是“半个 FTP”（无多连接分段、无显式 AUTH TLS、无凭据管理）。
- SOCKS5 是回环桥，进程内生效；没有 PAC、没有代理认证 UI、没有每任务代理、没有代理连通性测试。
- 没有 HTTP/3、没有 WebDAV/SFTP/S3、没有 Metalink/torrent。这些不是课程必需，但决定“日常主力下载器”的天花板。

### 1.4 安全与分发：0.x demo 可以接受，长期产品不行

- 凭据明文：FTP 密码可能写在任务 URL 里（`TurboGet.tasks` 明文）、代理凭据在 `TurboGet.ini` 明文、API 令牌在 ini 明文；扩展把令牌放进 `chrome.storage.sync`（会同步到账号）。
- API 令牌走查询参数 `token=`；虽然本机回环，但会进 URL/日志/历史。SOCKS 桥监听回环但**无认证**，本机任意进程都可以借它出网。
- 扩展权限很宽：`<all_urls>` + `webRequest` + `cookies` + `nativeMessaging`。商店审核风险高，用户也会犹豫。
- 没有安装包、没有代码签名、没有 SBOM/依赖清单；更新包只校验同源 HTTPS 的 SHA256，没有签名校验。SmartScreen 会拦，企业环境不会用。
- 没有 `SECURITY.md`、威胁模型、漏洞响应流程；发布脚本用 `ssl._create_unverified_context()` 是内部工具可以接受，但不能成为产品更新链路的一部分。

### 1.5 质量体系：52 个 E2E 不等于可长期维护

- 只有端到端测试，没有单元测试：DASH/HLS 解析、URL/文件名、调度器、状态机、RPC、迁移逻辑都靠整机跑。
- GUI 自动化脚本在 `tests/_real`（gitignored），CI 只跑 CLI/API；GUI 回归靠人眼和一次性脚本。
- 没有 ASan/UBSan/静态分析/fuzz；没有覆盖率门槛；CI 只有 Windows/MinGW 一条线，没有 ARM64、没有 MSVC 构建。
- 没有崩溃转储、结构化日志、诊断包；“用户报 bug → 猜 → 远程复现”的成本很高。

### 1.6 产品与生态：单点应用，缺少“接口”和“第二产品”

- 扩展商店 0.8.1 审核中，仓库版本已到 0.21.0，版本叙事混乱；没有稳定发布节奏/支持策略。
- 没有插件/脚本/外部调用契约；所有能力都锁在 GUI 和 CLI 里，第三方无法安全扩展，也无法在这个仓库里长出第二个独立工具。
- 文档以发布日志为主，缺少架构文档、ADR、贡献指南、API schema。新人（包括未来的你）接续成本高。

## 2. 目标形态：一个引擎，多种壳

长期不做“一个越来越大的 GUI”，而是：

```text
                   +---------------------------+
                   |        TurboGet Core      |
                   |  调度 / 协议 / 存储 / 事件  |
                   |  named pipe + HTTP RPC v1 |
                   +-------------+-------------+
                                 |
     +--------------+------------+------------+--------------+
     |              |                         |              |
 Desktop        Agent (托盘/接管)          CLI            Server (Web/多用户)
 (GUI)          (浏览器/协议/右键)        (脚本)          (NAS/远程)
     |
     +-- 可选内置 Core，或连接本机/远程 Core

 独立单体（都可用 Core，也都能单独跑）：
 Grab（整站镜像）  Media（HLS/DASH/转码）  Sync（目录同步/定时）
```

原则：

1. **Core 是唯一事实源**：任务、队列、状态、事件、凭据、配置都在 Core；GUI/CLI/扩展/Server 都是客户端。
2. **每个单体都能独立使用**：`turboget` CLI 无 GUI 可跑；Desktop 可内嵌 Core；Grab/Media/Sync 有独立命令行和退出码；Server 可只部署在 NAS。
3. **关联靠契约，不靠共享代码**：RPC、URI scheme、插件 manifest、事件主题、OpenAPI/JSON Schema。
4. **不做大爆炸重写**：先抽服务层和存储，再迁移 UI；现有 52 个 E2E 是行为金标准。

## 3. 套件清单（仓库内的产品线）

| 产品 | 单体价值（单独用也强） | 与其它产品的关联 |
| :--- | :--- | :--- |
| **TurboGet Core**（`turbogetd` + `turboget` CLI） | 无头下载守护进程：队列、调度、限速、协议、断点、RPC；服务器/NAS/脚本直接可用 | 所有产品的引擎；命名管道 `\\.\pipe\TurboGet.Core.v1` + 回环 HTTP |
| **TurboGet Desktop** | 原生 Win32 GUI：任务管理、详情、托盘、深色模式、可访问性 | 默认内嵌 Core；也可连接本机/远程 Core |
| **TurboGet Agent** | 轻量托盘 + 浏览器 native host + `turboget://` 协议处理 + 右键“用 TurboGet 下载” | 把浏览器/系统事件投递给 Core；可拉起 Desktop |
| **TurboGet Grab** | 静态站点镜像：深度、规则、大小过滤、路径镜像、增量更新；独立 CLI/GUI 面板 | 每个文件仍走 Core；可被 Desktop 以“在 Grab 中打开”交接 |
| **TurboGet Media** | HLS/DASH 下载、音视频配对、ffmpeg 封装/转码队列；也能转本地文件 | 作为 Core 的媒体 resolver/postprocessor 插件；Desktop 可交接 URL |
| **TurboGet Sync** | 目录对同步/镜像：本地盘、WebDAV、SFTP；定时、冲突策略、删除保护 | 复用 Core 协议与调度；可独立后台服务 |
| **TurboGet Server** | 远程/多用户下载面板：令牌、配额、任务隔离、Web UI；NAS/seedbox | 暴露同一 RPC v1 的 HTTPS 网关；Desktop/Agent 可远程连接 |
| **Plugin SDK**（不是单独产品） | 协议/后处理/存储/解析器的版本化接口与 manifest | 所有产品共享；先内置，后外部 DLL |

不建议现在做的：DRM 绕过、直播流破解、捆绑 ffmpeg/广告、云端账号体系。先把“可靠、可安装、可扩展”做扎实。

## 4. 现在就要预留的关联点

### 4.1 任务模型（唯一事实源）

```text
Task {
  id, kind(download|grab|sync|media), state(queued|running|paused|verifying|done|error|cancelled),
  sources[], output, size, done, segments, priority, limit, proxy_ref, credential_ref,
  created_at, updated_at, error, metadata{}
}
```

状态机、事件、RPC、GUI 展示、API JSON 全部围绕这一个模型，不再有“GUI 任务 / API 任务 / serve 任务”三套。

### 4.2 RPC v1（先冻结，后加字段）

传输：

- 本机：命名管道 `\\.\pipe\TurboGet.Core.v1`（ACL 限当前用户），JSON-RPC 2.0。
- 浏览器/远程：回环 HTTP（现有端口），同一套 JSON 方法；认证用 `Authorization: Bearer <token>`，保留 `token=` 兼容一版。
- 事件：`events.subscribe {since}` 流式返回；断线重连按 `since` 补发。

方法（v1 最小集）：

```text
core.info                  -> {version, api:"v1", capabilities[], platform}
task.create                -> {id}
task.list / task.get
task.pause / task.resume / task.cancel / task.remove
task.retry / task.reveal
events.subscribe           -> stream
config.get / config.set
credentials.put / credentials.remove   (只写不读，值由 Core 用 DPAPI 加密)
plugin.list / plugin.enable / plugin.disable
```

验收：任何客户端（CLI、GUI、扩展、脚本）只靠 RPC 就能完成全部任务操作；GUI 不再直接持有 `Downloader`。

### 4.3 协议/插件接口

先做进程内 C++ 接口，稳定后再开放外部 DLL：

```cpp
struct ResourceInfo { uint64_t size; bool ranges; std::string etag, mtime, mime; };
class IProtocolHandler {
 public:
  virtual std::wstring scheme() const = 0;
  virtual bool Probe(const Request&, ResourceInfo&, std::string& err) = 0;
  virtual bool Fetch(const Request&, Sink&, CancelToken&, std::string& err) = 0;
  virtual bool SupportsSegments() const = 0;
};
```

插件 manifest（未来外部插件）：

```json
{
  "id": "media",
  "name": "TurboGet Media",
  "kind": "resolver|postprocessor|protocol|storage",
  "entry": "tgmedia.dll",
  "abi": 1,
  "capabilities": ["hls", "dash", "mux"],
  "permissions": ["fs.write", "process.spawn"]
}
```

规则：manifest 白名单 + 签名/哈希校验；插件崩溃不得拖垮 Core（独立进程或隔离线程 + 超时）。

### 4.4 存储与凭据

- `%LOCALAPPDATA%\TurboGet\core.db`（SQLite WAL）：`tasks / segments / sources / events / settings / plugins / migrations`。
- 凭据单独表，值用 Windows DPAPI（当前用户）加密；日志/导出永不包含明文。
- 一次性迁移：`.tasks` / `.tgstate` → SQLite，保留旧文件只读备份；失败可回滚。
- 下载输出：`<name>.part` + 完成校验后原子 rename；预留 `preallocate`、磁盘空间阈值。

### 4.5 系统与产品关联

- URI scheme：`turboget://add?url=...`、`turboget://grab?...`、`turboget://media?...`、`turboget://task/<id>`。
- 右键菜单：“用 TurboGet 下载”“用 TurboGet 抓取本站”。
- Agent 与 Core 的 handoff：Agent 只负责捕获，不复制下载逻辑；Desktop/Grab/Media 可互相“在 X 中打开”。
- 共享配置：代理 profile、限速计划、凭据、语言；不再每个程序一份 ini。
- 诊断：`turboget diag` 生成脱敏诊断包（版本、配置快照、最近事件、崩溃转储索引）。

## 5. 目标仓库结构（渐进迁移，不要求一次到位）

```text
core/            # libtgcore: 调度/协议/存储/RPC（无 GUI 依赖）
  net/           # WinHTTP/curl/SOCKS 适配
  store/         # SQLite、迁移、DPAPI
  rpc/           # named pipe + HTTP，JSON-RPC v1
apps/
  daemon/        # turbogetd
  cli/           # turboget（客户端/可内嵌）
  desktop/       # gui.cpp 拆分：shell / views / dialogs / controller
  agent/         # 托盘、native host、协议处理、右键
  grab/          # 独立 CLI/GUI 面板
  media/         # HLS/DASH/mux/transcode
  sync/          # 目录同步
  server/        # Web/多用户
extensions/      # browser-extension
plugins/         # 内置插件与示例
sdk/             # C++ 头、JSON Schema、OpenAPI、manifest 规范
docs/adr/        # 架构决策记录
```

迁移顺序：`core` 抽离 → CLI/GUI 改成 Core 客户端 → 再拆 apps。不要在 GUI 里继续长新功能。

## 6. 分阶段路线（按 ROI 排序）

### P0 本周：把方向落成契约（不改行为）

- 本文 + 4 份 ADR：Core 边界、SQLite 状态、RPC v1、插件 ABI。
- 冻结任务模型与 RPC 方法名；写 JSON Schema/OpenAPI 草案。
- 加 `SECURITY.md`、`CONTRIBUTING.md`、issue 模板、诊断命令设计。
- 验收：文档合并；现有 52 测试不变；无发布版本号变化（或仅 docs）。

### P1 1–2 周：Core 服务化（最高优先）

- 从 `gui.cpp`/`main.cpp`/`api_server.cpp` 抽出 `TransferService`：任务、队列、调度、状态、事件。
- SQLite 任务库 + 迁移；原子写；跨进程输出名预留；DPAPI 凭据。
- `turbogetd` 命名管道 RPC；`turboget` CLI 与 GUI 改为客户端（GUI 可内嵌 Core）。
- 每任务限速/优先级、分类队列；补单元测试（解析器/调度/状态机/迁移）与 GUI 冒烟。
- 验收：GUI + 独立 serve 同时下载不抢名；崩溃注入后任务库可恢复；52 E2E + 新单测全绿。

### P2 1–2 周：可安装、可信任

- 安装包（Inno Setup 或 WiX）+ 便携版；卸载保留/清理选项。
- 代码签名路径（SignPath/Certum 评估）、发布签名校验、SBOM、依赖清单。
- 扩展权限瘦身评估；令牌改 `Authorization`；SOCKS 桥加随机令牌/ACL；`storage.local` 存令牌。
- 深色模式、键盘/UIA 可访问性、崩溃转储与 `turboget diag`。
- 验收：干净虚拟机安装/卸载/升级；SmartScreen 有明确说明；安全清单逐项勾选。

### P3 2–4 周：协议纵深（按用户价值选，不贪多）

- WebDAV/SFTP（日常刚需，复用现有分段/续传模型）。
- 原生 FTP/FTPS 分段（REST 多区间）或 libcurl 集成，替掉“单流 curl 子进程”。
- HTTP/3、Metalink、torrent（libtorrent 插件）放到 P4/P5，确认有真实需求再做。
- 验收：每种新协议有独立服务器测试、断点续传、限速与错误分类。

### P4 持续：套件与生态

- 先出 **Sync**（目录同步）与 **Media** 独立入口，再出 **Server**。
- Plugin SDK v1 + 示例插件；RPC v1 冻结一版；OpenAPI/JSON Schema 发布。
- 文档站/ADR/贡献指南；稳定发布节奏（例如每两周一个 demo，季度一个稳定预览）。

## 7. 设计底线

- **安全默认**：API 默认要求令牌（可显式关闭）；凭据只进 DPAPI；日志脱敏；回环桥必须认证。
- **数据安全**：任务库事务化；输出原子落地；迁移可回滚；任何崩溃不产生“看似完整”的坏文件。
- **可测试**：核心逻辑无 UI 依赖；协议解析有单元测试；每次发布有性能与回归门槛。
- **可替换**：协议、存储、插件、UI 都是接口；不把 Win32 句柄泄漏到调度层。
- **不吹牛**：0.x 继续带 `-demo`；没有签名/安装包之前不说“稳定版”；不把“能跑通”当“产品完成”。

## 8. 对课程作业的直接建议

- 先用 0.22 把报告/演示更新到 0.21：架构演进（单机 → Core + 套件）、调度算法、基准、52 例测试、安全威胁模型。**报告是当前分数杠杆最高的一项，不要继续堆协议。**
- 报告里明确写“下一步是 Core 服务化 + 套件”，把本文作为设计附件；这比再多一个 FTP 变体更能体现工程判断。
- 代码侧只做 P0/P1 的第一步，不要在交作业前做大迁移；保持 52/52 绿。

## 9. 开放问题（需要产品决策）

1. Desktop 默认“内嵌 Core”还是“必须连守护进程”？建议内嵌为默认，守护进程可选。
2. 插件先做进程内接口还是直接独立进程？建议 v1 进程内 + 白名单，v2 再隔离。
3. torrent 是否在路线内？如果目标是“日常主力”，迟早要；如果是“课程 + 轻量工具”，可以永远不做。
4. 是否接受 Windows-only 长期？跨平台需要重写网络层，建议等 Core 稳定后再评估。

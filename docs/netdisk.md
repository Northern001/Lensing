# 网盘分享链接解析（resolver 插件）

Lensing 的核心是“拿到直链后多连接切片下载”。网盘分享链接（夸克 / UC / 迅雷 / 百度 / 139 / 123 / 115 / 蓝奏 / 阿里云盘等）需要先把分享页换成直链，这一步各家的接口、签名、风控都不一样，而且经常变。因此它被做成**外部解析器插件**：

- 核心保持 MIT，不把任何网盘的私有实现塞进主程序；
- 你可以在 Python 里研究、修改、替换解析逻辑，不用重编 Lensing；
- 云析（YunX）是 **AGPL-3.0**，可以读它的公开行为来学习，但**不要抄它的源码**进这个 MIT 项目；要么自己独立实现，要么把你的解析器作为单独程序放在 `resolvers/` 里由 Lensing 调用。

当前状态（2026-12-14，1.1.32）：CLI 有 `--resolve` / `--resolve-only` / `--resolver` / `--password` 和 `resolve` 子命令；桌面 GUI 已接入——粘贴分享链接会自动勾选「网盘分享链接」，解析后弹出文件勾选列表再批量建任务，提取码从 `?pwd=` 自动填；本地 API 有 `/api/resolve`（只使用本机配置的解析器）。下载中 403 会自动重解析一次。1.1.31 起内嵌登录窗口（WebView2）可用，1.1.32 起扩展到全部十家已识别网盘：只要缺少登录态就先弹对应登录页，登录一次即加密记住，下次直接解析。

## 用法

```bat
:: 只看解析结果
lensing resolve "https://pan.quark.cn/s/xxxx" ^
  --cookie "SESS=..." --password "abcd" ^
  --resolver "py D:\Downloads\Qoderfile\Lensing\resolvers\resolve.py"

:: 解析后直接多连接下载全部文件
lensing "https://pan.quark.cn/s/xxxx" --resolve ^
  --cookie "SESS=..." --password "abcd" ^
  --resolver "py D:\Downloads\Qoderfile\Lensing\resolvers\resolve.py" -t 16

:: 自动发现：把解析器放成 resolvers\resolve.exe，或 resolvers\resolve.py
::（有 py.exe/python.exe 时），就可以省略 --resolver
```

`--cookie` 会原样传给解析器；解析器也可以自己从环境变量 `LENSING_RESOLVER_COOKIES` 指向的私有 JSON 读取多站点 Cookie，避免把 Cookie 写进命令历史。

### 桌面 GUI（1.1.14+）

0. 十家已识别网盘（夸克/UC/百度/阿里/115/123/迅雷/移动/蓝奏/天翼）：粘贴链接点「开始下载」时，除蓝奏云（公开分享免登录）外，如果本机还没有登录态，会直接弹出对应登录页；在里面登录一次，窗口关掉就记住（DPAPI 加密，只存本机），以后不用再登。百度会检查 `BDUSS`，没真正登录时不会保存游客 Cookie。也可以在 主界面「网盘文件」窗口右上角「管理网盘登录…」里统一查看/粘贴 Cookie。
1. 把解析器放到程序目录的 `resolvers\resolve.py`（或 `resolve.exe`），也可以在 设置 → 连接 → 网盘解析器命令 里填 `py -3 D:\path\resolve.py`。
2. 新建下载里粘贴分享链接；识别到常见网盘域名会自动勾选「网盘分享链接」，并尝试从 `?pwd=` 填提取码。
3. 其他需要登录态的站点，在「高级选项 → Cookie」填浏览器里的 Cookie（只存本机，任务持久化时用 DPAPI 加密）。
4. 点「开始下载」，解析完成后在文件列表里勾选需要的文件，再「添加 N 个任务」。
5. 直链过期导致 403 时，GUI 会自动重跑解析器、按文件名匹配新直链并重试一次。

### 本地 API

```text
GET /api/resolve?url=<分享链接>&cookie=...&password=...
```

只使用 `Lensing.ini` 的 `resolver=`（或程序目录 `resolvers` 的自动发现），不接受请求方传命令。返回：

```json
{"ok":true,"note":"...","files":[{"url":"https://...","name":"a.mp4","size":123,"referer":"...","cookie":"...","userAgent":"..."}]}
```

不认识的链接返回 `{"ok":false,"unhandled":true}`；失败返回 `{"ok":false,"error":"..."}`。Host/Origin/token 校验与其它接口相同。

## 夸克 / UC（2026-12 实测）

- **文件列表可以匿名读取**：分享令牌和目录接口不需要登录（公开分享、提取码正确即可）。
- **下载直链需要你自己的登录态**：不带 Cookie 时服务端返回"游客只允许单张图片"一类的错误；Lensing 会直接提示去 新建下载 → 高级选项 → Cookie 填浏览器里的登录 Cookie。这是网盘自己的限制，不是 Lensing 能"绕过"的。
- 本机私有解析器 `resolvers/resolve.py`（`.gitignore` 里，不进公开仓库）实现了夸克/UC：识别 `pan.quark.cn`、`drive.quark.cn`、`drive.uc.cn`、`fast.uc.cn` 的 `/s/<id>` 链接，递归列文件夹（最多 500 个文件），带 Cookie 时批量换直链并返回每个文件的 Referer/Cookie/UA；直链任务是异步的会自动轮询。
- Cookie 三种给法：GUI 高级选项（推荐，随任务 DPAPI 保存）、CLI `--cookie`、`resolvers/cookies.json` 或 `LENSING_RESOLVER_COOKIES` 指向的 JSON（`{"pan.quark.cn": "...", "drive.uc.cn": "..."}`，也认 `"quark"`/`"uc"` 两个键）。
- Cookie 等同账号密码：不要提交仓库、不要贴聊天/截图；接口和签名会变，解析器坏了就更新 `resolve.py`。

当前解析器接入状态（2026-12-15）：**十家网盘（夸克 / UC / 123 云盘 / 阿里云盘 / 115 网盘 / 百度网盘 / 迅雷云盘 / 移动云盘 / 天翼云盘 / 蓝奏云）解析器均已接入并实测**。除蓝奏云公开分享完全不需要登录外，其余网盘的下载直链需要你自己的登录态（登录可在应用内完成并记住）。阿里云盘网页已经不再直接返回分享文件的下载直链：Lensing 会在你勾选文件后把它转存到你的云盘、换出 CDN 直链再下载，下载完成自动删除转存副本；阿里云 `access_token` 只有约 2 小时有效期，解析器会保留登录 JSON 里的 `refresh_token` 并自动换新（无需重新登录），只有刷新令牌本身过期/被撤销时才需要再登录 alipan.com。115 网盘用网页版 `share/snap` 递归列目录、`share/downurl` 换直链；小文件可直接下载，大文件可能要求账号云盘有足够空间。迅雷云盘分享用 `api-pan.xunlei.com/drive/v1/share` 递归列目录（本地生成短期验证码令牌）；分享内直接给直链的文件可匿名换直链，zip/rar/7z 等压缩包在应用内登录后自动转存、按需改名并向 `files/{id}` 取直链，下载完成清理转存副本。移动云盘分享用 AES 加密的匿名 `getOutLinkInfoV6` 递归列目录（`caLst` 文件夹 + `coLst` 文件/嵌套文件夹，支持提取码与分页）；直链 `dlFromOutLinkV3` 需要登录 Cookie 中的 `authorization`（或 `Os_SSo_Sid`+`RMKEY`）并带 `mcloud-sign`，应用内登录改用移动版登录页并合并 `mail.10086.cn` 与 `yun.139.com` 的 Cookie。天翼云盘分享用匿名 `getShareInfoByCodeV2.action` 读分享信息（需要提取码时先用 `checkAccessCode.action` 换 `shareId`），`listShareDir.action` 递归列目录（文件夹/文件、100 条/页）；直链用登录 Cookie 调 `getFileDownloadUrl.action`（`fileId`+`shareId`+`dt=1`）拿 `fileDownloadUrl`，再跟随 302 到 CDN。天翼云盘登录态绑定 IP，解析器对天翼接口优先直连（绕过系统代理），遇到 IP 校验失败再退回系统代理；应用内登录保存 `cloud.189.cn` 的 `COOKIE_LOGIN_USER` / `JSESSIONID` 等 Cookie。蓝奏云分享页（`/<id>`）可能先返回 `acw_sc__v2` JS 挑战，解析器在本地用置换 + XOR 算出 Cookie 后重试；单文件从页内 `/fn?...` iframe 取 `wp_sign`/`ajaxdata`，POST `ajaxfiles.php` 换 `dom`/`url`，再通过下载节点的 `acw_sc__v2` 挑战并跟随 302 取最终 CDN 直链；带提取码的单文件走 `apifile2.woozooo.com/ajaxfile.php`；文件夹（`/b...`）走 `filemoreajax.php` 分页（50 条/页，支持提取码），逐个文件按单文件流程换直链。蓝奏云不需要登录，应用里也不会弹蓝奏登录框（公开分享免登录）。百度网盘分享页（2026-12 版）从 `locals-data`/`yunData` 取 `shareid`/`share_uk`/`loginstate`/`file_list`，目录走 `/share/list`（根 `root=1`，子目录 `dir=<path>`）；带提取码的分享即使已登录也要先 `share/verify` 拿 `BDCLND`；直链用 `share/tplconfig` 取 `sign`/`timestamp`、页面内联脚本取 `jsToken`、`BDCLND` 得 `sekey`，`POST /api/sharedownload` 换 `d.pcs.baidu.com` 直链；百度对大文件/网页下载额度有限制（页面提示“下载内容超限，请使用百度网盘客户端下载”），遇到时解析器会如实提示。登录库/应用内登录/浏览器扩展同步登录态均只存本机 DPAPI。

## 插件协议 v1

Lensing 用 `CreateProcess` 启动解析器，并把一个 JSON 文件路径作为唯一参数：

```json
{
  "url": "https://pan.quark.cn/s/xxxx",
  "cookie": "SESS=...; ...",
  "password": "abcd",
  "userAgent": "Lensing/1.1.19"
}
```

解析器把结果写到 **stdout**（UTF-8，TAB 分隔，一行一条）：

```text
OK
FILE	<直链>	<文件名>	<字节数>	<Referer>	<Cookie>	<User-Agent>	<音频直链>	<pending>	<cleanup>
FILE	https://cdn.example.com/a.mp4	a.mp4	104857600	https://pan.quark.cn/	SESS=...	Lensing/1.1.19
NOTE	可选说明
```

- 只接受 `http(s)://` / `ftp(s)://` 直链；每行最多 10 个字段，字段里不能有 TAB/换行。
- 第 8 字段是可选音频直链（视频/音频分离的站点），引擎会分别下载后合并。
- 第 9 字段 `pending` 是“待换直链”标记（当前用于阿里云盘转存）；第 10 字段 `cleanup` 是下载完成后要清理的副本。带 `pending` 的文件由 App 在勾选后用 `op=direct` 请求解析器换出真实直链。
- 文件名可为空（按 URL 推导）；大小未知填 0。
- FILE 行里的 Referer/Cookie/User-Agent 会覆盖命令行传入的同名头（按文件生效）。
- 不认识这个链接：只打印 `UNHANDLED`。
- 识别但失败：打印 `ERROR<TAB>说明`。
- 一次最多 500 个文件；解析器默认 120 秒超时、输出上限 4 MiB。
- stderr 会被丢弃；需要日志就自己写文件。stdout 只放协议行。

`resolvers/example.py` 是带注释的模板；`tests/fake_resolver.py` 是测试用的假解析器，演示多文件、Cookie 覆盖、UNHANDLED/ERROR。

## 云析（YunX）的方法，抽象成五步

云析支持夸克/UC/迅雷/百度/139/123/115/蓝奏/阿里云盘，并做 Range 分片下载。它的大致流程（不是源码，只是公开行为层面的抽象）：

1. **识别链接**：按域名和路径正则判断是哪个网盘、分享 ID 是什么；有的链接带提取码。
2. **带上用户自己的登录态**：浏览器 Cookie 或扫码登录；这一步决定你能不能看到文件列表和高清原文件。
3. **拿文件清单**：调用该网盘的分享/文件列表接口，得到文件 id、名字、大小；文件夹要递归。
4. **换直链**：用文件 id 换取带签名的下载地址，通常还要求 Referer/UA/Cookie；直链会过期。
5. **交给下载引擎**：直链支持 Range 就多连接切片，否则单流；403/过期就重新解析。

你要做的，就是把第 1–4 步写进 `resolvers/resolve.py`，第 5 步 Lensing 已经现成。

几个现实问题：

- 各家接口和签名经常变，解析器是消耗品，坏了要改；
- 百度网盘对非官方客户端限速/风控很凶，**有账号被限制的风险**；
- 有的直链只允许单连接或短时间有效，切片会失败或下到一半 403，需要重新换链；
- 只下载你有权访问的文件；不要做提取码爆破、付费内容绕过、DRM 破解。

## 接下来还缺的（按优先级）

1. **文件夹层级**：协议 v1 只有文件名，没有目录字段；要保留网盘文件夹结构需要给协议加字段。
2. **扩展侧解析**：扩展目前只投递直链；可以在网页媒体旁边识别网盘分享页，转给 `/api/resolve`。
3. **百度网盘大文件**：网页端对非会员/大文件有下载大小或额度限制（提示“下载内容超限，请使用百度网盘客户端下载”），解析器会明确提示；这是百度本身的限制。

这些都可以在 resolver 协议不变的前提下逐步加。

## 安全与边界

- 解析器是你本机的任意程序，**只放你信任的脚本**；不要从不明来源下载 `resolve.exe`。
- Cookie 等同账号密码，不要提交到仓库、不要贴到聊天/截图；用环境变量或本地私有文件。
- 本项目不提供任何网盘接口的破解、提取码爆破或付费绕过；解析器只使用你自己的合法登录态。

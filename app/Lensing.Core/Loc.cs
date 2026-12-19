using System.Globalization;

namespace Lensing.App;

/// <summary>
/// The source UI is Chinese; lookups are by the exact Chinese string. English
/// lives in this file, the other languages are hand-written tables in
/// Localization/LocTables.*.cs (generated from scripts/loc_src). A language
/// change is applied on restart.
/// </summary>
public static class Loc
{
    public sealed record Choice(string Code, string Name);

    /// <summary>Menu order; the first entry is the source language.</summary>
    public static readonly IReadOnlyList<Choice> Choices = new[]
    {
        new Choice("zh", "简体中文"),
        new Choice("zh-TW", "繁體中文"),
        new Choice("en", "English"),
        new Choice("ko", "한국어"),
        new Choice("vi", "Tiếng Việt"),
        new Choice("th", "ไทย"),
        new Choice("id", "Bahasa Indonesia"),
        new Choice("hi", "हिन्दी"),
        new Choice("tr", "Türkçe"),
        new Choice("nl", "Nederlands"),
        new Choice("fr", "Français"),
        new Choice("de", "Deutsch"),
        new Choice("es", "Español"),
        new Choice("it", "Italiano"),
        new Choice("pl", "Polski"),
        new Choice("pt", "Português"),
        new Choice("ru", "Русский"),
        new Choice("lzh", "文言"),
        new Choice("lol", "猫语"),
    };

    public static string Language { get; private set; } = "zh";

    /// <summary>Autonym of the language the OS asks for, for the “system” row.</summary>
    public static string SystemChoiceName =>
        Choices.First(c => c.Code == DetectSystem()).Name;

    /// <summary>True for every language except the Chinese source strings.</summary>
    public static bool NeedsTranslation => Language != "zh";

    private static Dictionary<string, string>? _table;

    /// <summary>Resolve a configured value (including "auto") to the language code that will actually be used.</summary>
    public static string Effective(string? configured)
    {
        string value = (configured ?? "auto").Trim();
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
            value = DetectSystem();
        value = value.ToLowerInvariant() == "zh-tw" ? "zh-TW" : value.ToLowerInvariant();
        Choice? match = Choices.FirstOrDefault(c =>
            string.Equals(c.Code, value, StringComparison.OrdinalIgnoreCase));
        return match?.Code ?? "en";
    }

    public static void Initialize(string? configured)
    {
        Language = Effective(configured);
        _table = Language switch
        {
            "zh-TW" => LocTables.ZhTw,
            "en" => null, // En below is the table
            "ko" => LocTables.Ko,
            "vi" => LocTables.Vi,
            "th" => LocTables.Th,
            "id" => LocTables.Id,
            "hi" => LocTables.Hi,
            "tr" => LocTables.Tr,
            "nl" => LocTables.Nl,
            "fr" => LocTables.Fr,
            "de" => LocTables.De,
            "es" => LocTables.Es,
            "it" => LocTables.It,
            "pl" => LocTables.Pl,
            "pt" => LocTables.Pt,
            "ru" => LocTables.Ru,
            "lzh" => LocTables.Lzh,
            "lol" => LocTables.Lol,
            _ => null,
        };
        if (Language == "zh") _table = null;
    }

    private static string DetectSystem()
    {
        CultureInfo culture = CultureInfo.CurrentUICulture;
        string name = culture.Name;
        string two = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (two == "zh")
        {
            bool traditional = name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                name is "zh-TW" or "zh-HK" or "zh-MO" or "zh-CHT";
            return traditional ? "zh-TW" : "zh";
        }
        return Choices.Any(c => string.Equals(c.Code, two, StringComparison.OrdinalIgnoreCase))
            ? two
            : "en";
    }

    public static string T(string? zh)
    {
        if (string.IsNullOrEmpty(zh) || Language == "zh") return zh ?? "";
        if (_table != null && _table.TryGetValue(zh, out string? text)) return text;
        if (Language == "en") return En.TryGetValue(zh, out string? en) ? en : zh;
        // Every table is complete; this is only a safety net for a missing row.
        if (En.TryGetValue(zh, out string? fallback)) return fallback;
        return zh;
    }

    public static string F(string zhFormat, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, T(zhFormat), args);

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        // Window titles
        ["新建下载 · Lensing"] = "New Download · Lensing",
        ["Lensing 下载管理器"] = "Lensing Download Manager",
        ["网盘登录 · Lensing"] = "Netdisk Login · Lensing",
        ["登录网盘 · Lensing"] = "Netdisk Login · Lensing",
        ["解析结果 · Lensing"] = "Resolve Results · Lensing",
        ["设置 · Lensing"] = "Settings · Lensing",

        // Main window
        ["新建下载（Ctrl+N）"] = "New download (Ctrl+N)",
        ["新建下载"] = "New download",
        ["全部暂停"] = "Pause all",
        ["全部开始"] = "Resume all",
        ["搜索任务"] = "Search tasks",
        ["全部"] = "All",
        ["进行中"] = "Active",
        ["已完成"] = "Completed",
        ["设置"] = "Settings",
        ["扩展"] = "Extension",
        ["继续"] = "Resume",
        ["暂停"] = "Pause",
        ["打开所在文件夹"] = "Open containing folder",
        ["更多操作"] = "More actions",
        ["还没有下载任务"] = "No downloads yet",
        ["把链接粘贴到 Lensing，或让浏览器扩展自动接管下载"] =
            "Paste a link into Lensing, or let the browser extension take over downloads",
        ["0 个任务"] = "0 tasks",
        ["{0} 个任务 · {1} 个活动 · {2}"] = "{0} tasks · {1} active · {2}",
        ["  ·  C# / .NET 8 · 分段引擎"] = "  ·  C# / .NET 8 · Segmented engine",
        ["本机"] = "Local",
        ["排队"] = "Queued",
        ["下载中"] = "Downloading",
        ["已暂停"] = "Paused",
        ["失败"] = "Failed",
        ["已取消"] = "Cancelled",
        ["等待开始"] = "Waiting",
        ["下载完成"] = "Download complete",
        ["已添加到 Lensing"] = "Added to Lensing",
        ["API 启动失败"] = "API failed to start",
        ["端口可能被占用"] = "The port may be in use",
        ["\n在设置里换一个端口或关闭 API"] = "\nChange the port or disable the API in Settings",
        ["没有匹配的任务"] = "No matching tasks",
        ["换个关键词或筛选条件试试"] = "Try another keyword or filter",
        ["打开 Lensing"] = "Open Lensing",
        ["新建下载…"] = "New download…",
        ["退出"] = "Exit",
        ["打开文件"] = "Open file",
        ["打开下载目录"] = "Open download folder",
        ["复制下载地址"] = "Copy download URL",
        ["复制 SHA-256"] = "Copy SHA-256",
        ["重试 / 继续"] = "Retry / Resume",
        ["取消"] = "Cancel",
        ["移除任务"] = "Remove task",
        ["移除并删除文件"] = "Remove and delete file",
        ["Lensing 仍在运行"] = "Lensing is still running",
        ["窗口已隐藏到托盘，右键图标可以退出。"] =
            "The window was hidden to the tray; right-click the icon to exit.",
        ["界面语言已更改，重启 Lensing 后生效。是否立即重启？"] =
            "The interface language has changed and will apply after a restart. Restart now?",

        // Add window
        ["高级选项"] = "Advanced options",
        ["支持 HTTP/HTTPS、m3u8 与网盘分享链接；一行一个链接可批量添加。"] =
            "Supports HTTP/HTTPS, m3u8 and netdisk share links; one link per line.",
        ["下载链接"] = "Download links",
        ["网盘分享链接（先解析成直链）"] = "Netdisk share link (resolve to direct URL)",
        ["提取码（可选）"] = "Passcode (optional)",
        ["外部提取器（YouTube / X 等签名站点）"] =
            "External extractor (YouTube / X and other signed sites)",
        ["需要 yt-dlp"] = "yt-dlp required",
        ["保存到"] = "Save to",
        ["浏览文件夹…"] = "Browse folder…",
        ["文件名（可选）"] = "File name (optional)",
        ["留空则按服务器响应自动命名"] = "Leave empty to use the server-provided name",
        ["连接数"] = "Connections",
        ["引用页 Referer"] = "Referer",
        ["有些站点需要带上来源页"] = "Some sites require the source page",
        ["登录后才允许下载的页面"] = "For pages that require login",
        ["镜像地址（一行一个）"] = "Mirror URLs (one per line)",
        ["分流失效时自动尝试其他源"] = "Try other mirrors if a segment fails",
        ["覆盖同名文件（默认自动改名，不覆盖）"] =
            "Overwrite files with the same name (default: auto-rename, no overwrite)",
        ["所有内容只在本机使用。"] = "Everything stays on this device.",
        ["任务会立即加入队列"] = "The task is added to the queue immediately",
        ["开始下载"] = "Start download",
        ["解析中…"] = "Resolving…",
        ["选择保存目录"] = "Choose default save folder",
        ["先粘贴至少一个下载链接。"] = "Paste at least one download link.",
        ["第 {0} 个链接不是 http/https（1.1 的托管内核暂不支持 FTP）。"] =
            "Link {0} is not http/https (the 1.1 managed engine does not support FTP).",
        ["链接过长：第 {0} 个。"] = "Link too long: #{0}.",
        ["请选择保存目录。"] = "Choose a save folder.",
        ["保存目录不可用：{0}"] = "Save folder is not usable: {0}",
        ["连接数需要在 1 到 64 之间。"] = "Connections must be between 1 and 64.",
        ["镜像地址必须是 http/https：{0}"] = "Mirror URL must be http/https: {0}",
        ["外部提取器一次只处理一个链接。"] = "The external extractor handles one link at a time.",
        ["网盘解析一次只处理一个分享链接。"] = "Netdisk resolution handles one share link at a time.",
        ["下载需要先登录。已取消登录，再点开始下载可以重新登录。"] =
            "Download requires login. Login was cancelled; click Start again to sign in.",
        ["{0} 下载需要先登录。已取消登录，再点开始下载可以重新登录。"] =
            "{0} requires login. Login was cancelled; click Start again to sign in.",
        ["还没有配置外部提取器：安装 yt-dlp 后会自动使用程序目录的 extractors\\ytdlp.py，或在 设置 → 连接 里填写提取器命令。"] =
            "No external extractor configured: install yt-dlp (Lensing will use extractors\\ytdlp.py), or set the command in Settings → Connections.",
        ["还没有配置网盘解析器：把 resolve.py 放进程序目录的 resolvers 文件夹，或在 设置 → 连接 里填写解析器命令。"] =
            "No netdisk resolver configured: put resolve.py in the resolvers folder, or set the command in Settings → Connections.",
        ["解析失败："] = "Resolve failed: ",
        ["外部提取器不认识这个链接（yt-dlp 也不支持该站点）。"] =
            "The external extractor does not recognize this link (yt-dlp does not support this site either).",
        ["解析器不认识这个网盘链接，检查解析器是否支持该站点。"] =
            "The resolver does not recognize this netdisk link; check that it supports this site.",
        ["解析器没有返回文件。"] = "The resolver returned no files.",
        ["至少选择一个文件。"] = "Select at least one file.",
        ["解析器没有返回下载直链"] = "The resolver returned no direct URL",
        ["获取直链失败（{0}）：{1}"] = "Failed to get a direct URL ({0}): {1}",

        // Settings
        ["下载、连接与本机接口；修改后立即生效。"] =
            "Downloads, connections and the local API; changes apply immediately.",
        ["下载"] = "Downloads",
        ["默认保存目录"] = "Default save folder",
        ["每任务连接数（1–64）"] = "Connections per task (1–64)",
        ["同时下载任务数（1–8）"] = "Concurrent tasks (1–8)",
        ["每任务限速（KiB/s，0 表示不限速）"] = "Speed limit per task (KiB/s, 0 = unlimited)",
        ["连接"] = "Connections",
        ["代理（可选）"] = "Proxy (optional)",
        ["留空表示直连。带账号时写成 http://user:pass@host:port，密码会用 DPAPI 加密保存。"] =
            "Leave empty for direct. With credentials use http://user:pass@host:port; the password is encrypted with DPAPI.",
        ["网盘解析器命令（可选）"] = "Netdisk resolver command (optional)",
        ["解析器是你本机的程序，只放信任的脚本；分享链接与登录态只在本机使用。"] =
            "The resolver is a local program; only use scripts you trust. Share links and sessions stay on this device.",
        ["外部提取器命令（可选）"] = "External extractor command (optional)",
        ["用于 YouTube / X 等签名站点；包装器把 yt-dlp 的输出转成 Lensing 的 FILE 协议。"] =
            "For YouTube / X and other signed sites; the wrapper converts yt-dlp output to the Lensing FILE protocol.",
        ["管理网盘登录…"] = "Manage netdisk logins…",
        ["本地 API 与浏览器扩展"] = "Local API and browser extension",
        ["启动本地 API（127.0.0.1）"] = "Start local API (127.0.0.1)",
        ["端口"] = "Port",
        ["访问令牌（可留空）"] = "Access token (optional)",
        ["生成"] = "Generate",
        ["扩展与桌面程序必须使用相同的端口和令牌；令牌不会离开本机。"] =
            "The extension and desktop app must use the same port and token; the token never leaves this device.",
        ["行为"] = "Behavior",
        ["监听剪贴板，复制链接后自动新建任务"] =
            "Watch the clipboard and create tasks from copied links",
        ["关闭窗口时最小化到托盘"] = "Minimize to tray when closing the window",
        ["下载完成后显示通知"] = "Show a notification when downloads finish",
        ["设置保存在 Lensing.ini"] = "Settings are stored in Lensing.ini",
        ["保存"] = "Save",
        ["保存目录不能为空。"] = "The save folder cannot be empty.",
        ["每任务连接数需要在 1 到 64 之间。"] = "Connections per task must be between 1 and 64.",
        ["同时下载任务数需要在 1 到 8 之间。"] = "Concurrent tasks must be between 1 and 8.",
        ["限速需要是 0 或正整数（KiB/s）。"] = "The limit must be 0 or a positive integer (KiB/s).",
        ["API 端口需要在 1 到 65535 之间。"] = "The API port must be between 1 and 65535.",
        ["代理地址格式不正确。"] = "The proxy address is not valid.",

        // New: startup & language
        ["启动与语言"] = "Startup & language",
        ["开机自动启动（登录后最小化到托盘）"] = "Start with Windows (minimized to tray)",
        ["由当前 Windows 用户登录时启动；关闭后不会写入注册表。"] =
            "Starts when this Windows user signs in; turning it off removes the registry entry.",
        ["界面语言"] = "Interface language",
        ["跟随系统"] = "System default",
        ["简体中文"] = "Simplified Chinese",
        ["切换语言后需要重启 Lensing 生效。"] = "Restart Lensing to apply the new language.",

        // Resolve window
        ["选择要下载的文件"] = "Choose files to download",
        ["全选"] = "Select all",
        ["解析与登录信息只在本机使用"] = "Resolution and login data stay on this device",
        ["添加任务"] = "Add tasks",
        ["（未命名文件）"] = "(unnamed file)",
        ["大小未知"] = "Size unknown",
        ["共 {0} 个文件，来自本机解析器。"] = "{0} files from the local resolver.",
        [" · 共 {0} 个文件"] = "  ·  {0} files",
        ["已选 {0} / {1} 个"] = "{0} / {1} selected",
        ["添加 {0} 个任务"] = "Add {0} tasks",

        // Netdisk windows
        ["网盘登录"] = "Netdisk login",
        ["每家填一次 Cookie，解析时按分享链接自动取用；只存本机，用 DPAPI 加密。"] =
            "Enter a cookie once per service; the resolver picks it by share link. Stored locally with DPAPI.",
        ["Cookie 等同账号密码，不要发给别人"] = "Cookies are like passwords; never share them",
        ["在下面的网页里完成登录，然后点右下角「完成登录」。登录态会加密保存在本机，下次不用再登。"] =
            "Sign in on the page below, then click Finish login. The session is stored locally with DPAPI.",
        ["正在打开登录页…"] = "Opening the login page…",
        ["完成登录"] = "Finish login",
        ["请在这个页面里完成登录，然后点「完成登录」。"] =
            "Sign in on this page, then click Finish login.",
        ["WebView2 初始化失败："] = "WebView2 initialization failed: ",
        ["没有找到可用的 WebView2 运行时（Edge 通常自带）。\n请安装 Microsoft Edge WebView2 Runtime 后重试。\n\n"] =
            "No WebView2 runtime found (Edge usually includes it).\nInstall Microsoft Edge WebView2 Runtime and try again.\n\n",
        ["正在读取登录态…"] = "Reading the session…",
        ["还没有读到登录态：请先在页面里登录，再点一次「完成登录」。"] =
            "No session detected yet. Sign in on the page, then click Finish login again.",
        ["已保存登录态（{0} 字符）。"] = "Session saved ({0} characters).",
        ["读取登录态失败："] = "Failed to read the session: ",
        ["清除"] = "Clear",
        ["粘贴浏览器 Cookie（可留空）"] = "Paste browser cookie (optional)",
        [" 登录"] = " Login",

        // Netdisk service names
        ["夸克网盘"] = "Quark Drive",
        ["UC 网盘"] = "UC Drive",
        ["百度网盘"] = "Baidu Drive",
        ["阿里云盘"] = "Aliyun Drive",
        ["115 网盘"] = "115 Drive",
        ["123 云盘"] = "123 Drive",
        ["迅雷云盘"] = "Xunlei Drive",
        ["移动云盘"] = "China Mobile Drive",
        ["蓝奏云"] = "Lanzou Cloud",
        ["天翼云盘"] = "Tianyi Drive",
        ["__puus 等登录 Cookie"] = "Login cookie (e.g. __puus)",
        ["登录 Cookie"] = "Login cookie",
        ["BDUSS 等登录 Cookie"] = "Login cookie (e.g. BDUSS)",
        ["UID/CID/SEID/KID 等登录 Cookie"] = "Login cookie (e.g. UID/CID/SEID/KID)",
        ["登录 Cookie（多数公开分享不需要）"] = "Login cookie (not needed for most public shares)",

        // Task states and engine messages
        ["准备中"] = "Preparing",
        ["视频轨"] = "Video track",
        ["音频轨"] = "Audio track",
        ["合并音视频"] = "Merging audio and video",
        ["音视频合并失败（{0}）"] = "Audio/video merge failed ({0})",
        ["未找到 ffmpeg，音频未合并"] = "ffmpeg not found; audio was not merged",
        ["；音频已单独保存为 {0}"] = "; audio saved separately as {0}",
        ["直链已失效，正在重新解析…"] = "Direct URL expired, re-resolving…",
        ["直链已刷新，重新下载…"] = "Direct URL refreshed, restarting download…",
        ["已暂停（应用退出）"] = "Paused (app closed)",
        ["只支持 http/https 链接"] = "Only http/https links are supported",
        ["连接超时"] = "Connection timed out",
        ["只支持 http/https 链接（FTP 与 DASH 请使用 lensing.exe 命令行）"] =
            "Only http/https links here (use lensing.exe for FTP and DASH)",
        ["DASH（.mpd）暂由命令行 CLI 支持：lensing.exe <url>"] =
            "DASH (.mpd) is currently supported by the CLI: lensing.exe <url>",
        ["无法获取链接（{0}）"] = "Cannot fetch the link ({0})",
        ["无法确定保存文件名"] = "Cannot determine the output file name",
        ["服务器没有返回有效大小"] = "The server did not return a valid size",
        ["分段数据不完整：{0}"] = "Segment data incomplete: {0}",
        ["合并分段失败：{0}"] = "Failed to merge segments: {0}",
        ["服务器返回 416"] = "The server returned 416",
        ["服务器忽略了分段 Range 请求"] = "The server ignored the Range request",
        ["分段下载失败（{0}）"] = "Segment download failed ({0})",
        ["播放列表里没有可下载的切片"] = "The playlist has no downloadable segments",
        ["直播播放列表：已保存当前可见的 {0} 个切片"] =
            "Live playlist: saved {0} currently visible segments",
        ["空切片"] = "Empty segment",
        ["切片 Range 长度不符"] = "Segment Range length mismatch",
        ["AES-128 密钥长度不是 16 字节"] = "AES-128 key is not 16 bytes",
        ["切片下载失败：{0}"] = "Segment download failed: {0}",
        ["解析器没有输出"] = "The resolver produced no output",
        ["解析器返回错误"] = "The resolver returned an error",
        ["解析器协议错误："] = "Resolver protocol error: ",
        ["解析器返回文件过多（>500）"] = "The resolver returned too many files (>500)",
        ["FILE 行缺少 URL"] = "FILE line is missing a URL",
        ["解析器返回了不支持的 URL（GUI 仅支持 http/https）："] =
            "The resolver returned an unsupported URL (the GUI only supports http/https): ",
        ["解析器没有返回文件"] = "The resolver returned no files",
        ["未配置网盘解析器"] = "No netdisk resolver configured",
        ["解析器命令为空"] = "The resolver command is empty",
        ["无法写入解析器输入文件："] = "Cannot write the resolver input file: ",
        ["解析器启动失败"] = "The resolver failed to start",
        ["解析器启动失败："] = "The resolver failed to start: ",
        ["解析器输出过大（>4 MiB）"] = "The resolver output is too large (>4 MiB)",
        ["解析器超时（120 秒）"] = "The resolver timed out (120 s)",
        ["登录 {0}"] = "Sign in to {0}",
        ["http://127.0.0.1:7897 或 socks5://127.0.0.1:7890"] =
            "http://127.0.0.1:7897 or socks5://127.0.0.1:7890",
        ["py -3 D:\\resolvers\\resolve.py（留空则自动查找程序目录的 resolvers）"] =
            "py -3 D:\\resolvers\\resolve.py (leave empty to search the resolvers folder next to the app)",
        ["py -3 ...\\extractors\\ytdlp.py（留空自动查找）"] =
            "py -3 ...\\extractors\\ytdlp.py (leave empty to search automatically)",
        ["网盘文件"] = "Cloud files",
        ["网盘文件 · Lensing"] = "Cloud files · Lensing",
        ["上一级"] = "Up",
        ["刷新"] = "Refresh",
        ["下载所选"] = "Download selected",
        ["删除所选"] = "Delete selected",
        ["名称"] = "Name",
        ["大小"] = "Size",
        ["修改时间"] = "Modified",
        ["根目录"] = "Root",
        ["此文件夹为空"] = "This folder is empty",
        ["（未登录）"] = " (not signed in)",
        ["管理网盘登录"] = "Manage netdisk logins",
        ["删除"] = "Delete",
        ["删除网盘文件"] = "Delete cloud files",
        ["删除网盘文件 · Lensing"] = "Delete cloud files · Lensing",
        ["删除选中的 {0} 项？"] = "Delete {0} selected item(s)?",
        ["删除后会移入网盘回收站，可在对应网盘里找回。"] = "They will be moved to the cloud recycle bin and can be restored from the matching drive.",
        ["… 等共 {0} 项"] = "… and {0} items in total",
        ["网页登录"] = "Web sign-in",
        ["点「网页登录」在窗口里登录一次，或直接粘贴 Cookie；只存本机，用 DPAPI 加密。"] = "Click \"Web sign-in\" to sign in once in the window, or paste a Cookie; stored only on this device and encrypted with DPAPI.",
        ["在下面的网页里完成登录；识别到登录态会自动保存并关闭窗口。登录态只存本机，用 DPAPI 加密。"] = "Sign in on the page below; when your session is detected it is saved automatically and the window closes. The session is stored only on this device and encrypted with DPAPI.",
        ["回收站"] = "Recycle bin",
        ["恢复所选"] = "Restore selected",
        ["彻底删除"] = "Delete permanently",
        ["清空回收站"] = "Empty recycle bin",
        ["删除时间"] = "Deleted",
        ["回收站是空的"] = "The recycle bin is empty",
        ["清空回收站里的 {0} 项？"] = "Empty all {0} item(s) in the recycle bin?",
        ["清空后文件将被彻底删除，无法恢复。"] = "The files will be permanently deleted and cannot be recovered.",
        ["彻底删除文件"] = "Delete files permanently",
        ["彻底删除选中的 {0} 项？"] = "Permanently delete {0} selected item(s)?",
        ["彻底删除后无法恢复，文件将从网盘永久移除。"] = "They cannot be recovered once permanently deleted; the files will be removed from the cloud forever.",
        ["打开"] = "Open",
        ["需要百度安全验证"] = "Baidu security verification required",
        ["百度网盘彻底删除前需要安全验证"] = "Baidu Netdisk requires a security check before permanent deletion",
        ["这是百度网盘的限制，Lensing 无法代为验证；可以打开百度网盘网页版回收站手动彻底删除。"] = "This is a Baidu Netdisk restriction and Lensing cannot complete the check for you; you can open Baidu Netdisk on the web and delete the items permanently from its recycle bin.",
        ["打开百度网盘回收站"] = "Open Baidu Netdisk recycle bin",
        ["立即重启"] = "Restart now",
        ["稍后"] = "Later",
        ["关闭"] = "Close",
        ["正在读取…"] = "Reading…",
        ["登录网盘"] = "Netdisk login",
        // Data & diagnostics (1.6.0)
        ["数据与诊断"] = "Data & diagnostics",
        ["任务、设置与网盘登录态保存在程序目录的 Lensing.db（SQLite，WAL）；旧 Lensing.ini / Lensing.tasks.json 首次启动自动导入并原样保留。"] = "Tasks, settings and netdisk logins live in Lensing.db (SQLite, WAL) next to the app; legacy Lensing.ini / Lensing.tasks.json are imported on first start and kept untouched.",
        ["导出诊断包"] = "Export diagnostics",
        ["打包版本、脱敏设置、任务列表、数据库自检与最近日志；不含令牌、Cookie 与密码，分享前可自行检查。"] = "Packs version, redacted settings, task list, database check and recent logs; no tokens, cookies or passwords — review before sharing.",
        ["诊断包已导出：{0}"] = "Diagnostics bundle exported: {0}",
        ["可把它发给开发者排查问题；已自动隐藏令牌、Cookie、密码与链接查询参数。"] = "You can send it to the developer for troubleshooting; tokens, cookies, passwords and URL query strings are hidden automatically.",
        ["设置保存在 Lensing.db"] = "Settings are saved in Lensing.db",
        ["导出诊断包失败：{0}"] = "Failed to export diagnostics: {0}",
        // Auto-categorize (1.8.0)
        ["自动分类"] = "Auto-categorize",
        ["下载完成后按类型或来源站点自动归档到子文件夹"] = "Move finished downloads into subfolders by type or source site",
        ["分类规则（每行一条：文件夹: 规则1, 规则2…）"] = "Category rules (one per line: Folder: rule1, rule2…)",
        ["规则可写扩展名（如 mp4、zip）或站点域名（如 example.com、*.example.com，含子域名）；从上到下先匹配先用，未匹配的留在原目录。留空则使用内置规则：Video / Audio / Programs / Archives / Documents / Images。"] = "Rules are file extensions (e.g. mp4, zip) or site domains (e.g. example.com, *.example.com, subdomains included); the first match from top to bottom wins and unmatched files stay in the download folder. Leave empty for the built-in rules: Video / Audio / Programs / Archives / Documents / Images.",
        ["分类规则第 {0} 行格式不正确（应为 文件夹: 规则1, 规则2）。"] = "Category rule line {0} is malformed (expected Folder: rule1, rule2).",
        ["分类规则第 {0} 行的文件夹名不可用。"] = "The folder name on category rule line {0} is not usable.",
        // Media auto-finalize (1.8.0)
        ["下载完成后把媒体文件自动转为 MP4（HLS / DASH 等；需要 ffmpeg）"] = "Convert media files to MP4 automatically when a download finishes (HLS / DASH etc.; requires ffmpeg)",
        ["仅当系统能找到 ffmpeg 时生效（PATH 或程序目录）；无损换封装，失败时保留原文件并在任务备注中提示。"] = "Applies only when ffmpeg is available (PATH or the app folder); remuxes without re-encoding, and keeps the original file on failure with a note in the task message.",
        ["下载完成后把媒体文件转为 MP4（HLS / DASH 等，需要 ffmpeg）"] = "Convert media files to MP4 when the download finishes (HLS / DASH etc., requires ffmpeg)",
        // yt-dlp one-click setup (1.8.0)
        ["正在检测 yt-dlp…"] = "Checking yt-dlp…",
        ["已找到 yt-dlp {0}（{1}）"] = "yt-dlp {0} found ({1})",
        ["未找到 yt-dlp：点右侧按钮一键下载官方 yt-dlp.exe 到程序目录（不需要 Python）。"] = "yt-dlp not found: click the button to download the official yt-dlp.exe into the app folder (no Python needed).",
        ["安装 yt-dlp"] = "Install yt-dlp",
        ["更新 yt-dlp"] = "Update yt-dlp",
        ["正在下载 yt-dlp…"] = "Downloading yt-dlp…",
        ["yt-dlp 已就绪：{0}"] = "yt-dlp ready: {0}",
        ["安装失败：{0}"] = "Install failed: {0}",
        ["还没有可用的外部提取器：在 设置 → 连接 点「安装 yt-dlp」（或运行 py -m pip install -U yt-dlp），提取器命令留空即可。"] = "No external extractor available yet: click Install yt-dlp in Settings → Connections (or run py -m pip install -U yt-dlp) and leave the extractor command empty.",
        // Model hubs (1.8.0)
        ["模型仓库一次只处理一个链接。"] = "Only one model repository link can be handled at a time.",
        ["模型仓库没有文件。"] = "The model repository has no files.",
        // Scheduler (1.8.0)
        ["计划开始（可选）"] = "Schedule start (optional)",
        ["2026-12-20 09:00（留空立即开始）"] = "2026-12-20 09:00 (empty = start now)",
        ["重复间隔（分钟，0=不重复）"] = "Repeat every (minutes, 0 = once)",
        ["计划开始时间格式不正确（示例：2026-12-20 09:00）。"] = "Invalid schedule start time (example: 2026-12-20 09:00).",
        ["计划开始时间需要晚于当前时间。"] = "The scheduled start time must be in the future.",
        ["重复间隔格式不正确（分钟，0 表示不重复）。"] = "Invalid repeat interval (minutes, 0 = no repeat).",
    };
}

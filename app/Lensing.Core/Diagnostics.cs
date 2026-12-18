using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Lensing.App;

/// <summary>
/// 一键诊断包：把版本/运行环境、脱敏后的设置与任务、数据库自检结果和最近日志打成一个 zip，
/// 用户可自行解压查看或发给开发者排查。令牌、Cookie、密码、代理账号与 URL 查询参数永不进入 zip。
/// GUI 设置窗口「导出诊断包」和 CLI `lensing diag` 共用这里的实现。
/// </summary>
public static class Diagnostics
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private const string ExtensionId = "nccabneokjklhpbchcnmfofhhngipjhp";

    public static string DefaultExportPath()
    {
        string dir = Settings.DefaultDownloadDir();
        // 测试或脚本可用 LENSING_DIAG_DIR 指定导出目录，避免写到用户真实的下载目录。
        string? overrideDir = Environment.GetEnvironmentVariable("LENSING_DIAG_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir)) dir = overrideDir;
        try
        {
            if (!Directory.Exists(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        catch
        {
            dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        return Path.Combine(dir, "Lensing-diagnostics-" + CoreEnv.Version + "-" +
                               DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
    }

    /// <summary>导出诊断包，返回 zip 的完整路径。</summary>
    public static string Export(string? outputPath = null)
    {
        string path = string.IsNullOrWhiteSpace(outputPath)
            ? DefaultExportPath()
            : Path.GetFullPath(outputPath);
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        string info = JsonSerializer.Serialize(new
        {
            appVersion = CoreEnv.Version,
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            arch = RuntimeInformation.ProcessArchitecture.ToString(),
            exe = RedactPath(Environment.ProcessPath ?? ""),
            appDir = RedactPath(CoreEnv.AppDir),
            culture = CultureInfo.CurrentUICulture.Name,
            exportedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
            processId = Environment.ProcessId
        }, Pretty);

        string settingsJson = JsonSerializer.Serialize(SettingsView(CoreEnv.Config), Pretty);
        string tasksJson = JsonSerializer.Serialize(TasksView(), Pretty);
        string dbJson = JsonSerializer.Serialize(DbView(), Pretty);
        string envJson = JsonSerializer.Serialize(EnvView(), Pretty);

        string logDir = AppLog.Dir.Length > 0 ? AppLog.Dir : CoreEnv.AppDir;
        // 日志和 app.log 是自由文本，可能夹带 URL 查询串、路径与命令；导出前统一二次脱敏。
        string logJsonl = SanitizeJsonLines(ReadTail(Path.Combine(logDir, AppLog.JsonName), 256 * 1024));
        string appLog = SanitizeText(ReadTail(Path.Combine(logDir, AppLog.TextName), 256 * 1024));

        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            AddText(zip, "README.txt",
                "Lensing diagnostics bundle\r\n" +
                "===========================\r\n\r\n" +
                "Files:\r\n" +
                "  info.json     app version, .NET runtime, OS, redacted paths\r\n" +
                "  settings.json effective settings; tokens / proxy credentials / cookies are replaced by booleans or names\r\n" +
                "  tasks.json    saved tasks; URLs keep scheme/host/path only, query strings are redacted\r\n" +
                "  db.json       SQLite schema version, table counts, PRAGMA integrity_check\r\n" +
                "  env.json      ffmpeg / resolver / extractor / native-host / extension checks\r\n" +
                "  log.jsonl     recent structured log entries (ts, level, cat, msg, pid, ex)\r\n" +
                "  app.log       recent human-readable log lines\r\n\r\n" +
                "Secrets (API token, proxy password, cookies, task passwords, onComplete command) are never included.\r\n" +
                "Log excerpts are scrubbed before packing: URLs keep only scheme/host/path (query and fragment become <redacted>),\r\n" +
                "user profile paths become %USERPROFILE%, and configured secret values are replaced by <redacted>.\r\n" +
                "Paths under your user profile are shortened to %USERPROFILE%.\r\n" +
                "Review the files before posting them publicly.\r\n");
            AddText(zip, "info.json", info);
            AddText(zip, "settings.json", settingsJson);
            AddText(zip, "tasks.json", tasksJson);
            AddText(zip, "db.json", dbJson);
            AddText(zip, "env.json", envJson);
            AddText(zip, "log.jsonl", logJsonl);
            AddText(zip, "app.log", appLog);
        }
        return path;
    }

    private static void AddText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Utf8.GetBytes(text ?? "");
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string ReadTail(string path, int maxBytes)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long start = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[fs.Length - start];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = fs.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            if (start > 0)
            {
                // Drop the partial first line after seeking into the middle of the file.
                int nl = text.IndexOf('\n');
                if (nl >= 0) text = text.Substring(nl + 1);
            }
            return text;
        }
        catch
        {
            return "";
        }
    }

    // ----- redaction ------------------------------------------------------

    public static string RedactPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                return "%USERPROFILE%" + path.Substring(home.Length);
        }
        catch
        {
            // keep the original path if the profile cannot be resolved
        }
        return path;
    }

    /// <summary>保留 scheme://host[:port]/path，丢掉 userinfo、查询串与片段（常见令牌位置）。</summary>
    public static string RedactUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u))
            return url.Length > 80 ? url.Substring(0, 80) + "…" : url;
        string tail = u.AbsolutePath;
        if (u.Query.Length > 1) tail += "?<redacted>";
        if (u.Fragment.Length > 1) tail += "#<redacted>";
        return u.Scheme + "://" + u.Host + (u.IsDefaultPort ? "" : ":" + u.Port) + tail;
    }

    private static string ProxyView(string? proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy)) return "";
        string raw = proxy.Trim();
        string spec = raw.Contains("://", StringComparison.Ordinal) ? raw : "http://" + raw;
        if (!Uri.TryCreate(spec, UriKind.Absolute, out var u)) return "(set)";
        return u.Scheme + "://" + u.Host + (u.Port > 0 ? ":" + u.Port : "") + (raw.Contains('@') ? " (credentials hidden)" : "");
    }

    private static string OnCompleteMode(string? value)
    {
        string v = (value ?? "").Trim();
        if (v.Length == 0) return "";
        if (v.StartsWith("run:", StringComparison.OrdinalIgnoreCase)) return "run";
        if (v.Equals("shutdown", StringComparison.OrdinalIgnoreCase) ||
            v.Equals("sleep", StringComparison.OrdinalIgnoreCase)) return v.ToLowerInvariant();
        return "custom";
    }

    // ----- text sanitizing (logs, task messages) -------------------------

    private static readonly Regex UrlRx = new(@"(?i)\b(?:https?|ftps?)://[^\s""'<>\\]+", RegexOptions.Compiled);
    private static readonly Regex DpapiRx = new(@"dpapi:[A-Za-z0-9+/=]+", RegexOptions.Compiled);
    private static readonly Regex KeyValueSecretRx = new(
        @"(?i)\b(token|access_token|api[_-]?key|secret|password|passwd|pwd|auth|authorization|signature|sig|session|sessionid|set-cookie|cookie)\s*([=:])\s*[^\s&""'<>\\]+",
        RegexOptions.Compiled);

    /// <summary>配置里所有值得从日志中抹掉的字面值（最长优先，避免被短串先替换掉一半）。</summary>
    private static List<string> KnownSecrets(Settings s)
    {
        var secrets = new List<string>();
        void Add(string? v, int min = 4)
        {
            if (!string.IsNullOrEmpty(v) && v.Length >= min) secrets.Add(v);
        }
        Add(s.ApiToken);
        string proxy = (s.Proxy ?? "").Trim();
        if (proxy.Length > 0)
        {
            string spec = proxy.Contains("://", StringComparison.Ordinal) ? proxy : "http://" + proxy;
            if (Uri.TryCreate(spec, UriKind.Absolute, out var pu) && pu.UserInfo.Length > 0)
            {
                Add(pu.UserInfo, 3);
                var bits = pu.UserInfo.Split(':', 2);
                Add(Uri.UnescapeDataString(bits[0]), 3);
                if (bits.Length > 1) Add(Uri.UnescapeDataString(bits[1]), 3);
            }
        }
        foreach (string cookie in s.NetdiskCookies.Values)
        {
            Add(cookie);
            if (string.IsNullOrEmpty(cookie)) continue;
            foreach (string part in cookie.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                Add(part.Substring(eq + 1).Trim());
            }
        }
        string onComplete = (s.OnComplete ?? "").Trim();
        if (onComplete.StartsWith("run:", StringComparison.OrdinalIgnoreCase))
            Add(onComplete.Substring(4).Trim(), 3);
        return secrets.OrderByDescending(x => x.Length).ToList();
    }

    private static string SanitizeUrlMatch(string raw)
    {
        try
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out var u))
            {
                string tail = u.AbsolutePath;
                if (u.Query.Length > 1) tail += "?<redacted>";
                if (u.Fragment.Length > 1) tail += "#<redacted>";
                return u.Scheme + "://" + u.Host + (u.IsDefaultPort ? "" : ":" + u.Port) + tail;
            }
        }
        catch
        {
            // fall through to the conservative regex fallback
        }
        int cut = raw.IndexOfAny(new[] { '?', '#' });
        string head = cut >= 0 ? raw.Substring(0, cut) : raw;
        int scheme = head.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            int at = head.IndexOf('@', scheme + 3);
            int slash = head.IndexOf('/', scheme + 3);
            if (at > 0 && (slash < 0 || at < slash))
                head = head.Substring(0, scheme + 3) + head.Substring(at + 1);
        }
        return cut >= 0 ? head + (raw[cut] == '?' ? "?<redacted>" : "#<redacted>") : head;
    }

    /// <summary>把日志/消息里可能出现的秘密替换掉：已配置的密钥、用户目录、URL 查询串与 userinfo、DPAPI 密文。</summary>
    internal static string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        try
        {
            foreach (string secret in KnownSecrets(CoreEnv.Config))
                s = s.Replace(secret, "<redacted>", StringComparison.Ordinal);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0)
            {
                s = Regex.Replace(s, Regex.Escape(home), "%USERPROFILE%", RegexOptions.IgnoreCase);
                string fwd = home.Replace('\\', '/');
                if (fwd != home)
                    s = Regex.Replace(s, Regex.Escape(fwd), "%USERPROFILE%", RegexOptions.IgnoreCase);
            }
            s = UrlRx.Replace(s, m => SanitizeUrlMatch(m.Value));
            s = KeyValueSecretRx.Replace(s, "$1$2<redacted>");
            s = DpapiRx.Replace(s, "dpapi:<redacted>");
        }
        catch
        {
            // sanitizing must never break the export
        }
        return s;
    }

    /// <summary>JSON Lines 逐行脱敏：能解析的行只改字符串值（保持合法 JSON），解析不了的行按纯文本脱敏。</summary>
    internal static string SanitizeJsonLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;
            string clean;
            try
            {
                using var doc = JsonDocument.Parse(line);
                clean = SanitizeJsonElement(doc.RootElement);
            }
            catch
            {
                clean = SanitizeText(line);
            }
            sb.Append(clean).Append('\n');
        }
        return sb.ToString();
    }

    private static string SanitizeJsonElement(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                return "{" + string.Join(",", e.EnumerateObject().Select(p =>
                    JsonSerializer.Serialize(p.Name, Pretty) + ":" + SanitizeJsonElement(p.Value))) + "}";
            case JsonValueKind.Array:
                return "[" + string.Join(",", e.EnumerateArray().Select(SanitizeJsonElement)) + "]";
            case JsonValueKind.String:
                return JsonSerializer.Serialize(SanitizeText(e.GetString()), Pretty);
            default:
                return e.GetRawText();
        }
    }

    // ----- views ----------------------------------------------------------

    private static object SettingsView(Settings s) => new
    {
        dir = RedactPath(s.Dir),
        threads = s.Threads,
        maxConcurrent = s.MaxConcurrent,
        apiEnabled = s.ApiEnabled,
        port = s.Port,
        apiTokenSet = s.ApiToken.Length > 0,
        proxy = ProxyView(s.Proxy),
        limitKiB = s.LimitKiB,
        clipboardWatch = s.ClipboardWatch,
        closeToTray = s.CloseToTray,
        notifyDone = s.NotifyDone,
        autoStart = s.AutoStart,
        post = s.Post,
        onComplete = OnCompleteMode(s.OnComplete),
        lang = s.Lang,
        uiScale = s.UiScale,
        resolverSet = s.Resolver.Length > 0,
        extractorSet = s.Extractor.Length > 0,
        netdiskLogins = s.NetdiskCookies.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
        window = new { x = s.WinX, y = s.WinY, w = s.WinW, h = s.WinH }
    };

    private static object TasksView()
    {
        try
        {
            var rows = StateDb.LoadTaskRows();
            return new
            {
                count = rows.Count,
                tasks = rows.Select(r => new
                {
                    id = r.Id,
                    state = r.State,
                    name = SanitizeText(r.Name),
                    url = RedactUrl(r.Url),
                    output = RedactPath(r.OutputPath),
                    done = r.Done,
                    total = r.Total,
                    sha256 = r.Sha256,
                    seconds = r.Seconds,
                    message = SanitizeText(r.Message)
                }).ToArray()
            };
        }
        catch (Exception ex)
        {
            return new { error = ex.GetType().Name + ": " + ex.Message, count = 0, tasks = Array.Empty<object>() };
        }
    }

    private static object DbView()
    {
        try
        {
            StateDb.EnsureInitialized();
            return new
            {
                exists = File.Exists(StateDb.DbPath),
                path = RedactPath(StateDb.DbPath),
                bytes = StateDb.DbSizeBytes(),
                schemaVersion = StateDb.GetSchemaVersion(),
                journalMode = StateDb.JournalMode(),
                integrity = StateDb.IntegrityCheck(),
                tables = StateDb.TableCounts()
            };
        }
        catch (Exception ex)
        {
            return new
            {
                path = RedactPath(StateDb.DbPath),
                error = ex.GetType().Name + ": " + ex.Message
            };
        }
    }

    private static object EnvView()
    {
        string appDir = CoreEnv.AppDir;
        var cfg = CoreEnv.Config;
        return new
        {
            ffmpegFound = FindOnPath("ffmpeg.exe", new[] { "ffmpeg.exe" }),
            nativeHostRegistered = RegistryKeyExists(@"Software\Microsoft\Edge\NativeMessagingHosts\com.lensing.host") ||
                                   RegistryKeyExists(@"Software\Google\Chrome\NativeMessagingHosts\com.lensing.host"),
            edgeExternalExtRegistered = RegistryValueExists(@"Software\Microsoft\Edge\Extensions\" + ExtensionId, "path"),
            chromeExternalExtRegistered = RegistryValueExists(@"Software\Google\Chrome\Extensions\" + ExtensionId, "path"),
            extensionFilesPresent = File.Exists(Path.Combine(appDir, "extension", "Lensing.crx")),
            resolverConfigured = cfg.Resolver.Length > 0 || File.Exists(Path.Combine(appDir, "resolvers", "resolve.py")),
            extractorConfigured = cfg.Extractor.Length > 0 || File.Exists(Path.Combine(appDir, "extractors", "ytdlp.py"))
        };
    }

    private static bool FindOnPath(string name, string[] extra)
    {
        try
        {
            string? pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in pathVar.Split(Path.PathSeparator))
            {
                string dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    if (File.Exists(Path.Combine(dir, name))) return true;
                }
                catch
                {
                    // ignore malformed PATH entries
                }
            }
            foreach (string candidate in extra)
                if (File.Exists(Path.Combine(CoreEnv.AppDir, candidate))) return true;
        }
        catch
        {
            // informational only
        }
        return false;
    }

    private static bool RegistryKeyExists(string subKey)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(subKey); return k != null; }
        catch { return false; }
    }

    private static bool RegistryValueExists(string subKey, string valueName)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(subKey);
            return k?.GetValue(valueName) != null;
        }
        catch
        {
            return false;
        }
    }
}

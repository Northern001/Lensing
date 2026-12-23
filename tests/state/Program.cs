using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Lensing.App;

namespace Lensing.App;

internal static class Program
{
    private static int _passed;

    private static void Check(bool ok, string name, string detail = "")
    {
        if (!ok) throw new Exception("FAIL " + name + (detail.Length > 0 ? "  [" + detail + "]" : ""));
        _passed++;
        Console.WriteLine("PASS " + name + (detail.Length > 0 ? "  [" + detail + "]" : ""));
    }

    private static string NewDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "lensing-state-tests", tag + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void UseDir(string dir)
    {
        CoreEnv.AppDir = dir;
        AppLog.Init(dir);
        CoreEnv.Config = new Settings();
        AppLog.MaxBytes = 1_000_000;
    }

    private static int Main()
    {
        string root = NewDir("root");
        try
        {
            FreshDb();
            SettingsRoundTripAndSecret();
            ThreadLimit();
            AutoCategorize();
            MediaFinalize();
            IniMigration();
            TasksJsonMigration();
            LegacyTasksMigration();
            CorruptLegacyTasksMigration();
            CorruptDbRecovery();
            ApiTaskPersistence();
            CloudTaskRefreshPersistence();
            StructuredLogAndRotation();
            DiagnosticsRedaction();
            ConcurrentWriters();
            Console.WriteLine("all " + _passed + " state checks passed");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(Path.Combine(Path.GetTempPath(), "lensing-state-tests"), true); } catch { }
        }
    }

    private static void FreshDb()
    {
        string dir = NewDir("fresh");
        UseDir(dir);
        var s = Settings.Load();
        Check(File.Exists(StateDb.DbPath), "fresh dir creates Lensing.db");
        Check(StateDb.GetSchemaVersion() == StateDb.SchemaVersion, "schema version is 1");
        Check(StateDb.GetMeta(StateDb.SettingsMigratedKey) == "none", "settings import marked none without ini");
        Check(StateDb.GetMeta(StateDb.TasksMigratedKey) == null, "tasks marker waits for first Load");
        Check(StateDb.IntegrityCheck() == "ok", "integrity_check ok");
        Check(StateDb.JournalMode().Equals("wal", StringComparison.OrdinalIgnoreCase), "journal_mode is wal", StateDb.JournalMode());
        Check(s.Threads == 8 && s.Port == 8765, "defaults intact");
        Check(!s.AutoCategorize && s.CategoryRules == "", "auto-categorize is off by default");
        Check(!s.AutoFinalizeMedia, "auto MP4 finalize is off by default");
    }

    private static void SettingsRoundTripAndSecret()
    {
        string dir = NewDir("settings");
        UseDir(dir);
        var s = Settings.Load();
        s.Threads = 12;
        s.Port = 9001;
        s.ApiToken = "tok-secret-123";
        s.Proxy = "http://alice:pw@127.0.0.1:7890";
        s.Dir = Path.Combine(dir, "dl");
        s.Lang = "en";
        s.NetdiskCookies["baidu"] = "BDUSS=abc";
        s.Save();

        var raw = StateDb.LoadSettings();
        Check(raw["apiToken"].StartsWith("dpapi:"), "apiToken stored as DPAPI ciphertext");
        Check(!raw.Values.Any(v => v.Contains("tok-secret-123")), "plaintext token not in db");
        Check(!raw["proxy"].Contains("pw@"), "proxy credentials encrypted");

        // unknown keys written by other tools / future versions must survive a Save()
        StateDb.SaveSettings(new Dictionary<string, string> { ["customCliKey"] = "keep-me" });
        s.Threads = 13;
        s.Save();
        Check(StateDb.LoadSettings().TryGetValue("customCliKey", out var kept) && kept == "keep-me", "unknown settings key preserved");

        var back = Settings.Load();
        Check(back.Threads == 13 && back.Port == 9001 && back.Lang == "en", "roundtrip scalar settings");
        Check(back.ApiToken == "tok-secret-123", "token decrypts after reload");
        Check(back.NetdiskCookies.TryGetValue("baidu", out var ck) && ck == "BDUSS=abc", "netdisk cookie decrypts after reload");
        Check(back.Proxy == "http://alice:pw@127.0.0.1:7890", "proxy decrypts after reload");
        Check(Secret.CookieForHeader("{\"cookie\":\"a=b; c=d\",\"authorization\":\"Bearer tok\",\"refresh_token\":\"r\"}") == "a=b; c=d" &&
              Secret.CookieForHeader("sid=1; theme=dark") == "sid=1; theme=dark" &&
              Secret.CookieForHeader("{\"authorization\":\"Bearer tok\"}") == "",
            "resolver JSON credentials are reduced to the inner cookie for HTTP headers");
        Check(StateDb.TableCounts()["settings"] >= 15, "settings table populated", StateDb.TableCounts()["settings"].ToString());
    }

    private static void ThreadLimit()
    {
        string dir = NewDir("threads");
        UseDir(dir);
        var s = Settings.Load();
        s.Threads = 64;
        s.Save();
        Check(Settings.Load().Threads == 64, "threads=64 survives save/load");
        StateDb.SaveSettings(new Dictionary<string, string> { ["threads"] = "100" });
        var clamped = Settings.Load().Threads;
        Check(clamped == 64, "threads above 64 clamp to 64", clamped.ToString());

        string dir2 = NewDir("threadsini");
        UseDir(dir2);
        File.WriteAllText(Settings.IniPath, "threads=48\nport=9555\n", new UTF8Encoding(false));
        var ini = Settings.Load();
        Check(ini.Threads == 48 && ini.Port == 9555, "legacy ini threads=48 imported");
    }

    private static void AutoCategorize()
    {
        string dir = NewDir("categories");
        UseDir(dir);
        var s = Settings.Load();
        s.AutoCategorize = true;
        s.CategoryRules = "Clippy: bin";
        s.Save();
        var back = Settings.Load();
        Check(back.AutoCategorize && back.CategoryRules == "Clippy: bin", "auto-categorize settings survive save/load");
        string iniDir = NewDir("categories-ini");
        UseDir(iniDir);
        File.WriteAllText(Settings.IniPath, "autoCategorize=1\ncategoryRules=Video: mp4\\nAudio: mp3\n", new UTF8Encoding(false));
        var iniRules = Settings.Load();
        Check(iniRules.AutoCategorize && iniRules.CategoryRules == "Video: mp4\nAudio: mp3",
            "ini fallback keeps multiline category rules (escaped \\n)");

        // built-in rules by file type
        Check(Categories.Find("", "Movie.MP4", "https://host/x")?.Folder == "Video", "default rules: mp4 -> Video");
        Check(Categories.Find("", "archive.tar.gz", null)?.Folder == "Archives", "default rules: tar.gz -> Archives");
        Check(Categories.Find("", "song.flac", null)?.Folder == "Audio" &&
              Categories.Find("", "setup.exe", null)?.Folder == "Programs" &&
              Categories.Find("", "book.pdf", null)?.Folder == "Documents" &&
              Categories.Find("", "photo.JPG", null)?.Folder == "Images", "default rules: audio/programs/documents/images");
        Check(Categories.Find("", "data.bin", "https://example.com/data.bin") == null, "unmatched file stays in the download folder");

        // custom rules: site domains, subdomains, first match wins
        string custom = "资料: *.example.com, pdf\nProject: github.com\nVideo: mp4\n";
        Check(Categories.Find(custom, "a.bin", "https://raw.example.com/a.bin")?.Folder == "资料", "host wildcard rule matches subdomain");
        Check(Categories.Find(custom, "x.bin", "https://WWW.Github.COM/x.bin")?.Folder == "Project", "host rule ignores case and matches subdomains");
        Check(Categories.Find(custom, "clip.mp4", "https://raw.example.com/clip.mp4")?.Folder == "资料", "earlier line wins over later extension rule");
        Check(Categories.Find(custom, "clip.mp4", "https://vimeo.com/clip.mp4")?.Folder == "Video", "extension rule applies when no host rule matched");
        Check(Categories.Find(custom, "a.bin", "https://example.com.evil.org/a.bin") == null, "lookalike host does not match a domain rule");
        Check(Categories.Find(custom, "notes.pdf", "not a url")?.Folder == "资料", "extension can share a line with a host rule");

        int line; bool badFolder;
        Check(!Categories.TryValidateRules("Video: mp4\nno colon here", out line, out badFolder) && line == 2 && !badFolder,
            "rules validation reports malformed line");
        Check(!Categories.TryValidateRules("Video: mp4\n../evil: mp4", out line, out badFolder) && line == 2 && badFolder,
            "rules validation rejects path-like folder names");
        Check(!Categories.TryValidateRules("Video: mp4\nBad: foo/bar", out line, out badFolder) && line == 2,
            "rules validation rejects malformed rules");
        Check(Categories.TryValidateRules("# comment\nVideo: .mp4, 7z\nSite: *.ok.example.com\n", out line, out badFolder),
            "rules validation accepts extensions, hosts and comments");
        Check(!Categories.TryValidateRules("# only a comment\n", out line, out _) && line == 0,
            "comment-only rules report line 0 (treated as built-in defaults)");

        // moving files
        string root = Path.Combine(dir, "dl");
        Directory.CreateDirectory(root);
        string a = Path.Combine(root, "movie.mp4");
        File.WriteAllText(a, "new-content");
        var moved = Categories.Move(a, "https://vimeo.com/movie.mp4", "Video: mp4\n");
        string expected = Path.Combine(root, "Video", "movie.mp4");
        Check(moved.Moved && moved.Path == expected && File.Exists(expected) && !File.Exists(a) &&
              File.ReadAllText(expected) == "new-content" && moved.Note.Contains("Video"),
            "finished file moves into its category folder", moved.Path);

        var again = Categories.Move(expected, "https://vimeo.com/movie.mp4", "Video: mp4\n");
        Check(!again.Moved && again.Path == expected && File.Exists(expected), "file already inside the category folder is left alone");

        File.WriteAllText(Path.Combine(root, "Video", "movie.mp4"), "old-content");
        File.WriteAllText(a, "second-content");
        var collision = Categories.Move(a, "https://vimeo.com/movie.mp4", "Video: mp4\n");
        Check(collision.Moved && collision.Path == Path.Combine(root, "Video", "movie (1).mp4") &&
              File.ReadAllText(Path.Combine(root, "Video", "movie.mp4")) == "old-content" &&
              File.ReadAllText(collision.Path) == "second-content",
            "name collision keeps the existing file and renames the new one", collision.Path);

        string other = Path.Combine(root, "data.bin");
        File.WriteAllText(other, "x");
        var unmatched = Categories.Move(other, "https://site.org/data.bin", "Video: mp4\n");
        Check(!unmatched.Moved && unmatched.Path == other && File.Exists(other), "unmatched file is not moved");

        string b = Path.Combine(root, "file.bin");
        File.WriteAllText(b, "site");
        var hosted = Categories.Move(b, "https://cdn.example.com/file.bin", "Site: *.example.com\n");
        Check(hosted.Moved && hosted.Path == Path.Combine(root, "Site", "file.bin") && File.Exists(hosted.Path),
            "host rule moves downloads from that site");
    }

    private static void MediaFinalize()
    {
        string dir = NewDir("finalize");
        UseDir(dir);
        var s = Settings.Load();
        s.AutoFinalizeMedia = true;
        s.Save();
        Check(Settings.Load().AutoFinalizeMedia, "auto MP4 finalize setting survives save/load");
        _ = TaskStore.Load();
        TaskStore.Save(new List<TaskItem>
        {
            new() { Id = 1, Url = "https://example.com/a.ts", Name = "a.ts", State = TaskState.Done, Done = 1, Total = 1 },
            new() { Id = 2, Url = "https://example.com/b.m3u8", Name = "b.ts", State = TaskState.Done, Done = 1, Total = 1, FinalizeMedia = true, ExpectedSha256 = new string('a', 64) },
            new() { Id = 3, Url = "https://example.com/c.ts", Name = "c.ts", State = TaskState.Done, Done = 1, Total = 1, FinalizeMedia = false,
                StartAt = new DateTime(2027, 1, 2, 3, 4, 5), RepeatMinutes = 15 }
        });
        var back = TaskStore.Load();
        Check(back.Count == 3 && back[1].FinalizeMedia == true && back[2].FinalizeMedia == false,
            "per-task MP4 finalize true/false roundtrip");
        Check(back[0].FinalizeMedia == null, "task without explicit choice follows the global setting (null)");
        Check(back[1].ExpectedSha256 == new string('a', 64) && back[0].ExpectedSha256 == "",
            "expected SHA-256 survives the state store roundtrip");
        Check(back[2].StartAt == new DateTime(2027, 1, 2, 3, 4, 5) && back[2].RepeatMinutes == 15 && back[0].StartAt == null,
            "schedule start time and repeat minutes survive the state store roundtrip");
        var live = new TaskItem { State = TaskState.Running, Total = 1000 };
        var changed = new List<string>();
        live.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
        live.Done = 250;
        Check(live.PercentText == "25%" && changed.Contains(nameof(TaskItem.PercentText)) && changed.Contains(nameof(TaskItem.Percent)),
            "progress updates raise PercentText and Percent", live.PercentText + " " + string.Join(",", changed));
        changed.Clear();
        live.Total = 2000;
        live.Done = 260;
        Check(live.PercentText == "13%" && changed.Count(n => n == nameof(TaskItem.PercentText)) == 2,
            "total updates raise PercentText too", live.PercentText + " " + string.Join(",", changed));
        var near = new TaskItem { State = TaskState.Running, Total = 1000, Done = 996 };
        Check(near.PercentText == "99%", "running task at 99.6% stays below 100%", near.PercentText);
        near.Done = 1000;
        Check(near.PercentText == "99%", "running task with Done==Total still waits for Done state", near.PercentText);
        near.State = TaskState.Done;
        Check(near.PercentText == "100%", "only a finished task shows 100%", near.PercentText);
    }

    private static void IniMigration()
    {
        string dir = NewDir("ini");
        UseDir(dir);
        string iniPath = Settings.IniPath;
        string cookieJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["115"] = "UID=1; CID=2" });
        string ini =
            "dir=" + Path.Combine(dir, "out") + "\n" +
            "threads=6\n" +
            "port=9111\n" +
            "apiToken=" + Secret.Protect("legacy-tok") + "\n" +
            "netdiskCookies=" + Secret.Protect(cookieJson) + "\n" +
            "someFutureKey=abc\n";
        File.WriteAllText(iniPath, ini, new UTF8Encoding(false));
        byte[] iniBefore = File.ReadAllBytes(iniPath);

        var s = Settings.Load();
        Check(s.Threads == 6 && s.Port == 9111, "ini imported on first load");
        Check(s.ApiToken == "legacy-tok", "ini token decrypts");
        Check(s.NetdiskCookies.TryGetValue("115", out var ck) && ck == "UID=1; CID=2", "ini netdisk cookies imported");
        Check(StateDb.GetMeta(StateDb.SettingsMigratedKey) == "ini", "ini import marker set");
        Check(File.ReadAllBytes(iniPath).SequenceEqual(iniBefore), "legacy ini left untouched as backup");
        Check(StateDb.LoadSettings().TryGetValue("someFutureKey", out var fut) && fut == "abc", "unknown ini key imported");

        s.Threads = 9;
        s.Save();
        var back = Settings.Load();
        Check(back.Threads == 9 && back.Port == 9111, "saves go to db after migration");
        Check(File.ReadAllBytes(iniPath).SequenceEqual(iniBefore), "saves no longer rewrite the legacy ini");
    }

    private static void TasksJsonMigration()
    {
        string dir = NewDir("tasksjson");
        UseDir(dir);
        _ = Settings.Load(); // initialise db
        string legacyJson = JsonSerializer.Serialize(new[]
        {
            new Dictionary<string, object?>
            {
                ["Id"] = 3, ["Url"] = "https://example.com/a.bin?token=t", ["Name"] = "a.bin", ["Dir"] = dir,
                ["CookieSecret"] = Secret.Protect("sid=1"), ["Threads"] = 6, ["ChunkKiB"] = 1024,
                ["Mirrors"] = new[] { "https://mirror.example.com/a.bin" }, ["Posts"] = new[] { "archive" },
                ["State"] = (int)TaskState.Running, ["Done"] = 512.0, ["Total"] = 2048.0,
                ["OutputPath"] = Path.Combine(dir, "a.bin"), ["Message"] = "", ["Sha256"] = "", ["Seconds"] = 1.5
            },
            new Dictionary<string, object?>
            {
                ["Id"] = 4, ["Url"] = "https://example.com/b.iso", ["Name"] = "b.iso", ["Dir"] = dir,
                ["Threads"] = 8, ["State"] = (int)TaskState.Done, ["Done"] = 100.0, ["Total"] = 100.0,
                ["OutputPath"] = Path.Combine(dir, "b.iso"), ["Sha256"] = "abc123", ["Seconds"] = 2.0
            }
        }, new JsonSerializerOptions { WriteIndented = true });
        string jsonPath = TaskStore.PathFile;
        File.WriteAllText(jsonPath, legacyJson, new UTF8Encoding(false));

        var list = TaskStore.Load();
        Check(list.Count == 2, "tasks.json imported", list.Count.ToString());
        Check(list[0].Id == 3 && list[0].Name == "a.bin" && list[0].Cookie == "sid=1", "task fields restored with secret");
        Check(list[0].State == TaskState.Paused, "running task becomes paused (like before)");
        Check(list[0].Mirrors.Count == 1 && list[0].Posts.Contains("archive"), "mirrors/posts restored");
        Check(list[1].State == TaskState.Done && list[1].Sha256 == "abc123", "done task restored");
        Check(StateDb.TableCounts()["tasks"] == 2, "two rows in tasks table");
        Check(StateDb.GetMeta(StateDb.TasksMigratedKey) == "imported", "tasks import marker set");
        Check(File.Exists(jsonPath), "legacy tasks json kept as backup");
        Check(!File.Exists(jsonPath + ".tmp." + Environment.ProcessId), "no temp files left behind");

        var rawData = StateDb.LoadTaskRows()[0].Data;
        Check(!rawData.Contains("sid=1"), "task cookie stored encrypted in db");

        // clearing the list must NOT resurrect the legacy json
        TaskStore.Save(new List<TaskItem>());
        Check(TaskStore.Load().Count == 0, "saved empty list stays empty (no re-import)");
        Check(File.Exists(jsonPath), "legacy json still untouched after saves");
    }

    private static void LegacyTasksMigration()
    {
        string dir = NewDir("taskslegacy");
        UseDir(dir);
        _ = Settings.Load();
        string legacy = "[task]\nurl=https://example.com/old.bin\noutput=" + Path.Combine(dir, "old.bin") +
                        "\nstate=done\ndone=10\ntotal=10\nthreads=64\nchunk=512\n";
        File.WriteAllText(Path.Combine(dir, "Lensing.tasks"), legacy, new UTF8Encoding(false));
        var list = TaskStore.Load();
        Check(list.Count == 1 && list[0].Url == "https://example.com/old.bin", "legacy Lensing.tasks imported");
        Check(list[0].Name == "old.bin" && list[0].State == TaskState.Done && list[0].Threads == 64, "legacy fields mapped (threads=64)");
        Check(StateDb.LoadTaskRows().Count == 1, "legacy row in sqlite");
    }

    private static void CorruptLegacyTasksMigration()
    {
        string dir = NewDir("corruptlegacy");
        UseDir(dir);
        _ = Settings.Load();
        File.WriteAllText(TaskStore.PathFile, "{ this is not valid json !!", new UTF8Encoding(false));
        var first = TaskStore.Load();
        Check(first.Count == 0, "corrupt legacy tasks.json yields an empty list");
        Check(StateDb.GetMeta(StateDb.TasksMigratedKey) == "corrupt", "corruption still records the migration marker");
        Check(File.Exists(TaskStore.PathFile + ".bad"), "corrupt legacy file backed up as .bad");
        Check(File.Exists(TaskStore.PathFile), "corrupt legacy file kept untouched");
        TaskStore.Save(new List<TaskItem>
        {
            new() { Id = 5, Url = "https://example.com/new.bin", Name = "new.bin", State = TaskState.Done, Done = 1, Total = 1 }
        });
        var second = TaskStore.Load();
        Check(second.Count == 1 && second[0].Name == "new.bin",
            "tasks saved after corrupt migration are readable on restart", second.Count.ToString());
    }

    private static void CorruptDbRecovery()
    {
        string dir = NewDir("corruptdb");
        UseDir(dir);
        byte[] garbage = Encoding.ASCII.GetBytes("this is not a sqlite database at all, just garbage bytes");
        File.WriteAllBytes(StateDb.DbPath, garbage);
        File.WriteAllText(Settings.IniPath, "threads=7\nport=9555\n", new UTF8Encoding(false));
        var s = Settings.Load();
        Check(File.Exists(StateDb.DbPath) && new FileInfo(StateDb.DbPath).Length > 0, "corrupt db replaced by a fresh database");
        Check(File.Exists(StateDb.DbPath + ".bad"), "corrupt db backed up as Lensing.db.bad");
        Check(File.ReadAllBytes(StateDb.DbPath + ".bad").SequenceEqual(garbage), "backup holds the original corrupt bytes");
        Check(StateDb.GetSchemaVersion() == StateDb.SchemaVersion && StateDb.IntegrityCheck() == "ok", "rebuilt db is healthy");
        Check(s.Threads == 7 && s.Port == 9555, "settings re-imported from ini after db rebuild");
        Check(File.ReadAllText(Path.Combine(dir, AppLog.JsonName)).Contains("state db corrupt"), "corruption logged");
    }

    private static void ApiTaskPersistence()
    {
        string dir = NewDir("apitasks");
        UseDir(dir);
        _ = Settings.Load();
        _ = TaskStore.Load(); // writes the migration marker (none): the database is the source of truth from now on
        TaskStore.Save(new List<TaskItem>
        {
            new() { Id = 1, Url = "https://example.com/gui.bin", Name = "gui.bin", IsApi = false, State = TaskState.Done, Done = 1, Total = 1 },
            new() { Id = 2, Url = "https://example.com/ext.bin", Name = "ext.bin", IsApi = true, State = TaskState.Paused, Done = 5, Total = 9 }
        });
        var back = TaskStore.Load();
        Check(back.Count == 2, "api/extension tasks are persisted too", back.Count.ToString());
        Check(back[0].IsApi == false && back[1].IsApi == true && back[1].Name == "ext.bin",
            "IsApi flag and fields survive a restart");
    }

    private static void CloudTaskRefreshPersistence()
    {
        string dir = NewDir("cloudmeta");
        UseDir(dir);
        _ = Settings.Load();
        _ = TaskStore.Load();
        const string marker = "cloudfile|xunlei|fid-42|sub";
        TaskStore.Save(new List<TaskItem>
        {
            new()
            {
                Id = 1, Url = "https://cdn.example.com/direct.bin", Name = "direct.bin",
                ResolveUrl = "https://pan.xunlei.com/", ResolveCookie = "sess=REFRESH_COOKIE",
                Pending = marker, Cleanup = "xunlei|folder|777", State = TaskState.Paused
            }
        });
        var back = TaskStore.Load();
        Check(back.Count == 1 && back[0].Pending == marker,
            "cloudfile Pending marker survives TaskStore roundtrip");
        Check(back.Count == 1 && back[0].ResolveUrl == "https://pan.xunlei.com/" &&
              back[0].ResolveCookie == "sess=REFRESH_COOKIE" && back[0].Cleanup == "xunlei|folder|777",
            "ResolveUrl/ResolveCookie/Cleanup survive TaskStore roundtrip");
        Check(PanServices.Of("https://pan.xunlei.com/")?.Key == "xunlei" &&
              PanServices.Of("https://www.alipan.com/")?.Key == "aliyun" &&
              PanServices.Of("https://cloud.189.cn/")?.Key == "tianyi",
            "PanServices.Of maps cloud service home urls for xunlei/aliyun/tianyi");
        Check(PanServices.Of("https://pan.baidu.com/")?.Key == "baidu" &&
              PanServices.Of("https://115.com/")?.Key == "115" &&
              PanServices.Of("https://yun.139.com/")?.Key == "139",
            "PanServices.Of maps cloud service home urls for baidu/115/139");
    }

    private static void StructuredLogAndRotation()
    {
        string dir = NewDir("log");
        UseDir(dir);
        AppLog.MaxBytes = 250;
        for (int i = 0; i < 12; i++) AppLog.Info("test", "line-" + i);
        AppLog.Error("crash", "boom", new InvalidOperationException("bad state"));
        string jsonPath = Path.Combine(dir, AppLog.JsonName);
        string textPath = Path.Combine(dir, AppLog.TextName);
        Check(File.Exists(jsonPath) && File.Exists(textPath), "log files written");
        Check(File.Exists(jsonPath + ".1") && File.Exists(textPath + ".1"), "rotation keeps one .1 backup");
        var lines = File.ReadAllLines(jsonPath);
        Check(lines.Length > 0, "current jsonl has lines", lines.Length.ToString());
        using (var doc = JsonDocument.Parse(lines[^1]))
        {
            var r = doc.RootElement;
            Check(r.GetProperty("level").GetString() == "error", "last json line is the error");
            Check(r.GetProperty("cat").GetString() == "crash" && r.GetProperty("msg").GetString() == "boom", "cat/msg present");
            Check(r.TryGetProperty("ts", out _) && r.TryGetProperty("pid", out _), "ts/pid present");
            Check(r.GetProperty("ex").GetString()!.Contains("InvalidOperationException"), "exception stack captured");
        }
        string text = File.ReadAllText(textPath);
        Check(text.Contains("[error/crash] boom"), "text log has level/category tag");
        Check(text.Contains(":: InvalidOperationException: bad state"), "text log has exception summary");
    }

    private static void DiagnosticsRedaction()
    {
        string dir = NewDir("diag");
        UseDir(dir);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cfg = Settings.Load();
        cfg.ApiToken = "SUPER_SECRET_TOKEN";
        cfg.Proxy = "http://alice:pw123@127.0.0.1:7890";
        cfg.NetdiskCookies["baidu"] = "BDUSS=SECRETCOOKIE";
        cfg.OnComplete = "run:echo SUPER_SECRET_CMD --key LEAKEDCMD";
        cfg.Dir = Path.Combine(home, "Downloads");
        CoreEnv.Config = cfg;
        cfg.Save();
        AppLog.Info("test", "hello diag");
        AppLog.Info("net", "fetch https://cdn.example.com/file.bin?token=LOGURLTOKEN&sig=1 from " + home + "\\cache\\x.bin");
        AppLog.Error("crash", "failed at " + home + "\\tmp with dpapi:ABCDEF123==", new Exception("boom", new Exception("token=EXCTOKEN in log")));

        TaskStore.Save(new List<TaskItem>
        {
            new()
            {
                Id = 7, Url = "https://example.com/path/file.bin?token=SECRETQUERY&x=1",
                Name = "file.bin", Dir = cfg.Dir, Cookie = "session=SECRETCOOKIE2",
                Password = "SECRETPASS", Threads = 8, State = TaskState.Done,
                Done = 100, Total = 100, OutputPath = Path.Combine(cfg.Dir, "file.bin"),
                Sha256 = "deadbeef", Seconds = 3
            }
        });

        string zipPath = Path.Combine(dir, "diag.zip");
        string returned = Diagnostics.Export(zipPath);
        Check(returned == Path.GetFullPath(zipPath) && File.Exists(zipPath), "diagnostics zip exported");
        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => e.FullName).ToArray();
        foreach (string want in new[] { "README.txt", "info.json", "settings.json", "tasks.json", "db.json", "env.json", "log.jsonl", "app.log" })
            Check(names.Contains(want), "zip contains " + want);
        var content = new Dictionary<string, string>();
        foreach (var e in zip.Entries)
        {
            using var sr = new StreamReader(e.Open(), Encoding.UTF8);
            content[e.FullName] = sr.ReadToEnd();
        }
        string all = string.Join("\n", content.Values);
        foreach (string secret in new[] { "SUPER_SECRET_TOKEN", "pw123", "SECRETCOOKIE", "SECRETQUERY", "SECRETCOOKIE2", "SECRETPASS",
                                          "SUPER_SECRET_CMD", "LEAKEDCMD", "LOGURLTOKEN", "ABCDEF123==", "EXCTOKEN", "alice" })
            Check(!all.Contains(secret), "diagnostics hides " + secret);
        Check(content["settings.json"].Contains("\"onComplete\": \"run\""), "onComplete command replaced by its mode");
        var logEntries = content["log.jsonl"].Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonDocument.Parse(l)).ToList();
        Check(logEntries.Count >= 3, "sanitized log.jsonl stays valid JSON lines", logEntries.Count.ToString());
        Check(content["log.jsonl"].Contains("https://cdn.example.com/file.bin?<redacted>"), "url query redacted inside logs");
        Check(content["log.jsonl"].Contains("%USERPROFILE%"), "home path shortened inside logs");
        Check(content["app.log"].Contains("https://cdn.example.com/file.bin?<redacted>"), "text log urls redacted");
        if (home.Length > 0) Check(!all.Contains(home), "diagnostics hides user profile path");
        Check(content["tasks.json"].Contains("https://example.com/path/file.bin?<redacted>"), "task url query redacted");
        Check(content["tasks.json"].Contains("%USERPROFILE%"), "output path shortened to %USERPROFILE%");
        Check(content["settings.json"].Contains("\"apiTokenSet\": true"), "settings json marks token presence");
        Check(content["settings.json"].Contains("127.0.0.1:7890"), "proxy host kept without credentials");
        Check(content["db.json"].Contains("\"integrity\": \"ok\""), "db integrity reported");
        using (var doc = JsonDocument.Parse(content["env.json"]))
            Check(doc.RootElement.TryGetProperty("ffmpegFound", out _), "env.json has checks");
        using (var doc = JsonDocument.Parse(content["info.json"]))
            Check(doc.RootElement.GetProperty("appVersion").GetString() == CoreEnv.Version, "info.json has app version");
        Check(content["log.jsonl"].Contains("hello diag"), "recent structured log included");
        Check(content["app.log"].Contains("hello diag"), "recent text log included");
    }

    private static void ConcurrentWriters()
    {
        string dir = NewDir("concurrent");
        UseDir(dir);
        _ = Settings.Load();
        var errors = new List<string>();
        Parallel.For(0, 16, i =>
        {
            try
            {
                StateDb.SaveSettings(new Dictionary<string, string> { ["k" + i] = "v" + i });
                StateDb.SaveTaskRows(new[]
                {
                    new TaskRow { Id = i + 1, Pos = i, State = "Done", Name = "t" + i, Url = "https://e.com/" + i,
                        Data = "{}", OutputPath = "", Sha256 = "", Message = "" }
                });
            }
            catch (Exception ex)
            {
                lock (errors) errors.Add(ex.Message);
            }
        });
        Check(errors.Count == 0, "parallel settings/task writers do not fail", string.Join("; ", errors).Substring(0, Math.Min(120, string.Join("; ", errors).Length)));
        Check(StateDb.TableCounts()["settings"] >= 16, "all parallel settings keys stored");
    }
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Lensing.App;

public sealed class TaskRequest
{
    public string Url { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Name { get; set; } = "";
    public string Referer { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string ResolveUrl { get; set; } = "";
    public string ResolveCookie { get; set; } = "";
    public string Password { get; set; } = "";
    public string Pending { get; set; } = "";
    public string Cleanup { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public List<string> Headers { get; set; } = new();
    public List<string> Mirrors { get; set; } = new();
    public List<string> Posts { get; set; } = new();
    public string AudioUrl { get; set; } = "";
    public int Threads { get; set; }
    public int ChunkKiB { get; set; }
    public bool Force { get; set; }
    public bool IsApi { get; set; }
    public bool ViaExtractor { get; set; }
    public bool ExplicitName { get; set; }
    public bool? FinalizeMedia { get; set; }
    /// <summary>期望的 SHA-256（模型仓库文件用；空 = 不校验）。</summary>
    public string ExpectedSha256 { get; set; } = "";
    /// <summary>计划开始时间（本地时间；null = 立即/不定时）。</summary>
    public DateTime? StartAt { get; set; }
    /// <summary>完成后多少分钟再次自动开始（0 = 不重复）。</summary>
    public double RepeatMinutes { get; set; }
    public bool Start { get; set; } = true;
}

public sealed class DownloadManager
{
    private readonly DownloadEngine _engine = new();
    private readonly Dictionary<int, CancellationTokenSource> _running = new();
    private readonly HashSet<int> _pendingTempCleanup = new();
    private readonly object _gate = new();
    private readonly Timer _saveTimer;
    private readonly Timer _scheduleTimer;
    private readonly bool _persist;
    private bool _pumping;
    private bool _shuttingDown;
    private int _nextId = 1;

    public ObservableCollection<TaskItem> Tasks { get; } = new();

    public event Action? Changed;
    public event Action<TaskItem>? TaskCompleted;

    /// <param name="persist">false = 不读写任务库（命令行 serve 无界面模式用，避免动到桌面端的任务库）。</param>
    public DownloadManager(bool persist = true)
    {
        _persist = persist;
        // 与界面线程无关的 1 秒防抖：GUI 和命令行 serve 共用同一个管理器。
        _saveTimer = new Timer(_ =>
        {
            if (_persist && !_shuttingDown) SaveNow();
        }, null, Timeout.Infinite, Timeout.Infinite);
        // 计划任务：每秒检查一次到点的任务（没开定时任务时几乎没有开销）。
        _scheduleTimer = new Timer(_ => TickSchedule(), null, 1000, 1000);
    }

    public int RunningCount
    {
        get
        {
            int n = 0;
            foreach (var t in Tasks) if (t.State == TaskState.Running) n++;
            return n;
        }
    }

    public int ActiveCount
    {
        get
        {
            int n = 0;
            foreach (var t in Tasks) if (t.State is TaskState.Running or TaskState.Queued) n++;
            return n;
        }
    }

    public double TotalSpeed
    {
        get
        {
            double s = 0;
            foreach (var t in Tasks) if (t.State == TaskState.Running) s += t.Speed;
            return s;
        }
    }

    public void Load()
    {
        var loaded = TaskStore.Load();
        foreach (var task in loaded)
        {
            if (string.IsNullOrWhiteSpace(task.Name))
                task.Name = string.IsNullOrWhiteSpace(task.OutputPath)
                    ? Fmt.GuessName(task.Url)
                    : Path.GetFileName(task.OutputPath);
            Tasks.Add(task);
            if (task.Id >= _nextId) _nextId = task.Id + 1;
        }
        Changed?.Invoke();
    }

    public List<TaskItem> Snapshot()
    {
        return Ui(() => Tasks.ToList());
    }

    public TaskItem Add(TaskRequest request)
    {
        return Ui(() => AddOnUi(request));
    }

    private TaskItem AddOnUi(TaskRequest r)
    {
        var cfg = CoreEnv.Config;
        string name = DownloadEngine.CleanFileName(r.Name);
        if (name.Length == 0)
            name = DownloadEngine.CleanFileName(Fmt.GuessName(r.Url));
        if (name.Length == 0) name = "download";

        var task = new TaskItem
        {
            Id = _nextId++,
            Url = r.Url,
            Name = name,
            Dir = string.IsNullOrWhiteSpace(r.Dir) ? cfg.Dir : r.Dir,
            Referer = r.Referer,
            Cookie = r.Cookie,
            ResolveUrl = r.ResolveUrl,
            ResolveCookie = r.ResolveCookie,
            Password = r.Password,
            Pending = r.Pending,
            Cleanup = r.Cleanup,
            UserAgent = r.UserAgent,
            AudioUrl = r.AudioUrl,
            Force = r.Force,
            Threads = r.Threads > 0
                ? Math.Clamp(r.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads)
                : Math.Clamp(cfg.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads),
            ChunkKiB = Math.Max(0, r.ChunkKiB),
            Mirrors = new List<string>(r.Mirrors),
            Posts = new List<string>(r.Posts),
            IsApi = r.IsApi,
            ViaExtractor = r.ViaExtractor,
            ExplicitName = r.ExplicitName,
            FinalizeMedia = r.FinalizeMedia,
            ExpectedSha256 = (r.ExpectedSha256 ?? "").Trim().ToLowerInvariant(),
            StartAt = r.StartAt,
            RepeatMinutes = r.RepeatMinutes > 0 ? r.RepeatMinutes : 0,
            State = r.Start && !(r.StartAt.HasValue && r.StartAt.Value > DateTime.Now)
                ? TaskState.Queued : TaskState.Paused,
            Message = ""
        };
        if (task.StartAt.HasValue && task.State == TaskState.Paused && r.Start && task.StartAt.Value > DateTime.Now)
            task.Message = "计划：" + task.StartAt.Value.ToString("yyyy-MM-dd HH:mm:ss");
        task.Headers = new List<string>(r.Headers);
        Tasks.Add(task);
        SaveSoon();
        Changed?.Invoke();
        if (r.Start) Pump();
        return task;
    }

    public void Pause(TaskItem task)
    {
        Ui(() =>
        {
            if (task.State == TaskState.Queued)
            {
                task.State = TaskState.Paused;
                task.Message = "已暂停";
                SaveSoon();
                Changed?.Invoke();
                return;
            }
            if (task.State != TaskState.Running) return;
            task.PauseRequested = true;
            CancellationTokenSource? cts;
            lock (_gate) _running.TryGetValue(task.Id, out cts);
            try { cts?.Cancel(); } catch { }
        });
    }

    public void Resume(TaskItem task)
    {
        Ui(() =>
        {
            if (task.State is TaskState.Running or TaskState.Queued or TaskState.Done) return;
            task.PauseRequested = false;
            task.CancelRequested = false;
            task.StartAt = null;
            task.Message = "";
            task.State = TaskState.Queued;
            SaveSoon();
            Changed?.Invoke();
            Pump();
        });
    }

    public void Cancel(TaskItem task)
    {
        Ui(() =>
        {
            if (task.State is TaskState.Done or TaskState.Error or TaskState.Cancelled) return;
            task.CancelRequested = true;
            // 暂停的任务没有正在运行的下载去响应取消，也要在这里直接落定。
            if (task.State is TaskState.Queued or TaskState.Paused)
            {
                task.State = TaskState.Cancelled;
                task.Message = "已取消";
                task.StartAt = null;
                CleanupTemps(task);
                SaveSoon();
                Changed?.Invoke();
                return;
            }
            CancellationTokenSource? cts;
            lock (_gate) _running.TryGetValue(task.Id, out cts);
            try { cts?.Cancel(); } catch { }
        });
    }

    public void Retry(TaskItem task)
    {
        Ui(() =>
        {
            if (task.State is TaskState.Running or TaskState.Queued) return;
            task.PauseRequested = false;
            task.CancelRequested = false;
            task.StartAt = null;
            task.Message = "";
            task.Speed = 0;
            task.Eta = TimeSpan.Zero;
            task.State = TaskState.Queued;
            SaveSoon();
            Changed?.Invoke();
            Pump();
        });
    }

    public void PauseAll()
    {
        foreach (var task in Tasks.ToList())
        {
            if (task.State is TaskState.Running or TaskState.Queued) Pause(task);
        }
    }

    public void ResumeAll()
    {
        foreach (var task in Tasks.ToList())
        {
            if (task.State is TaskState.Paused or TaskState.Error or TaskState.Cancelled) Resume(task);
        }
    }

    public void Remove(TaskItem task, bool deleteFile)
    {
        Ui(() =>
        {
            lock (_gate)
            {
                if (_running.ContainsKey(task.Id))
                {
                    task.CancelRequested = true;
                    _pendingTempCleanup.Add(task.Id);
                    if (_running.TryGetValue(task.Id, out var cts))
                    {
                        try { cts.Cancel(); } catch { }
                    }
                }
            }
            CleanupTemps(task);
            if (deleteFile && !string.IsNullOrWhiteSpace(task.OutputPath))
            {
                try { File.Delete(task.OutputPath); } catch { }
            }
            if (!string.IsNullOrWhiteSpace(task.Cleanup))
            {
                // 任务被移除时顺手清理解析器在网盘里创建的临时转存副本（否则会一直占网盘空间）。
                try { ScheduleCleanup(task); } catch { }
            }
            Tasks.Remove(task);
            SaveSoon();
            Changed?.Invoke();
            Pump();
        });
    }

    public void ClearFinished()
    {
        Ui(() =>
        {
            foreach (var task in Tasks.ToList())
            {
                if (task.State is TaskState.Done or TaskState.Cancelled)
                {
                    // Done 任务完成时已调度过清理（若上次未成功、Cleanup 仍在会再试一次）；
                    // Cancelled 任务此前不会调度云盘副本清理，在这里补上，避免「清除已完成」后临时副本残留在网盘里。
                    if (!string.IsNullOrWhiteSpace(task.Cleanup))
                    {
                        try { ScheduleCleanup(task); } catch { }
                    }
                    Tasks.Remove(task);
                }
            }
            SaveSoon();
            Changed?.Invoke();
        });
    }

    private void ScheduleCleanup(TaskItem task)
    {
        string cleanup = task.Cleanup;
        if (string.IsNullOrWhiteSpace(cleanup)) return;
        string cookie = task.ResolveCookie;
        if (string.IsNullOrWhiteSpace(cookie))
        {
            var pan = PanServices.Of(task.ResolveUrl);
            if (pan != null && CoreEnv.Config.NetdiskCookies.TryGetValue(pan.Key, out var stored))
                cookie = stored;
        }
        if (string.IsNullOrWhiteSpace(cookie)) return;
        string command = Resolver.Command();
        _ = Task.Run(async () =>
        {
            bool ok = false;
            try
            {
                var done = await Resolver.RunCleanupAsync(command, cleanup, cookie);
                ok = done.Handled;
            }
            catch (Exception ex)
            {
                AppLog.Warn("resolver", "cleanup: " + ex.Message, ex);
            }
            if (!ok) return;
            Ui(() =>
            {
                if (task.Cleanup == cleanup)
                {
                    task.Cleanup = "";
                    SaveSoon();
                }
            });
        });
    }

    internal static bool IsAuthExpiredError(string? error) =>
        !string.IsNullOrEmpty(error) &&
        Regex.IsMatch(error, @"\bHTTP(?:/\d(?:\.\d+)?)?\s+(?:401|403)(?!\d)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private void CleanupTemps(TaskItem task)
    {
        if (string.IsNullOrWhiteSpace(task.OutputPath)) return;
        // 仅在取消/移除任务时调用（暂停不调此方法），HTTP/HLS/DASH/Pair 的续传缓存一并清掉。
        foreach (var suffix in new[] { ".lensing", ".lensing-hls", ".lensing-dash",
                                      ".video.mp4.lensing-dash", ".audio.m4a.lensing-dash", ".lensing-pair" })
        {
            try
            {
                string dir = task.OutputPath + suffix;
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch { }
        }
        foreach (var suffix in new[] { ".lensing-merge", ".video.mp4", ".audio.m4a",
                                      ".assembling", ".video.mp4.assembling", ".audio.m4a.assembling", ".source.ts", ".muxing.mp4" })
        {
            try
            {
                string file = task.OutputPath + suffix;
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }
    }

    private void Pump()
    {
        if (_shuttingDown) return;
        if (_pumping) return;
        _pumping = true;
        try
        {
            int max = Math.Max(1, CoreEnv.Config.MaxConcurrent);
            while (true)
            {
                int running = 0;
                TaskItem? next = null;
                foreach (var t in Tasks)
                {
                    if (t.State == TaskState.Running) running++;
                    else if (next == null && t.State == TaskState.Queued) next = t;
                }
                if (next == null || running >= max) break;
                _ = RunAsync(next);
            }
        }
        finally
        {
            _pumping = false;
        }
    }

    private async Task RunAsync(TaskItem task)
    {
        if (task.State != TaskState.Queued) return;
        var cts = new CancellationTokenSource();
        lock (_gate) _running[task.Id] = cts;

        task.StartedAt = DateTime.Now;
        task.PauseRequested = false;
        task.CancelRequested = false;
        task.State = TaskState.Running;
        task.Speed = 0;
        task.Eta = TimeSpan.Zero;
        task.Message = "";
        task.Fraction = 0;
        task.Seconds = 0;
        Changed?.Invoke();

        var cfg = CoreEnv.Config;
        var progress = new Progress<DownloadProgress>(p => Ui(() =>
        {
            // 无界面模式下 Progress<T> 回调在线程池上可能乱序到达：任务已落定（完成/暂停/失败）后的迟到进度直接丢弃，
            // 否则会把自动分类/转 MP4 之后同步好的 OutputPath 覆盖回旧路径。
            if (task.State != TaskState.Running) return;
            if (!string.IsNullOrWhiteSpace(p.OutputPath)) task.OutputPath = p.OutputPath;
            task.Done = p.Done;
            task.Total = p.Total;
            task.Speed = p.Speed;
            task.Eta = p.Eta;
            if (p.Fraction.HasValue) task.Fraction = p.Fraction.Value;
            if (!string.IsNullOrWhiteSpace(p.Note) && task.State == TaskState.Running)
                task.Message = p.Note;
        }));

        async Task<(ResolvedFile? Match, string Error)> ResolveFreshOnceAsync()
        {
            ResolvedFile? match = null;
            string resolveError = "";
            string resolveCookie = task.ResolveCookie;
            try
            {
                if (string.IsNullOrWhiteSpace(resolveCookie))
                {
                    var pan = PanServices.Of(task.ResolveUrl);
                    if (pan != null && CoreEnv.Config.NetdiskCookies.TryGetValue(pan.Key, out var stored))
                        resolveCookie = stored;
                }
                if (task.ViaExtractor)
                {
                    var fresh = await Task.Run(() => Extractor.RunAsync(task.ResolveUrl,
                        resolveCookie, task.Password, cts.Token, true));
                    if (!fresh.Handled || fresh.Files.Count == 0)
                        resolveError = fresh.Error.Length > 0 ? fresh.Error : "提取器没有返回文件";
                    match = MatchResolved(task, fresh);
                }
                else if (PanServices.TryParseCloudFilePending(task.Pending, out string cloudSvc, out string cloudId))
                {
                    var fresh = await Task.Run(() => Resolver.CloudDirectAsync(Resolver.Command(),
                        cloudSvc, cloudId, task.Name, task.Total > 0 ? (long)task.Total : 0,
                        resolveCookie, cts.Token));
                    if (!fresh.Handled || fresh.Files.Count == 0)
                        resolveError = fresh.Error.Length > 0 ? fresh.Error : "解析器没有返回下载直链";
                    if (fresh.Files.Count > 0)
                    {
                        var d = fresh.Files[0];
                        match = new ResolvedFile
                        {
                            Url = d.Url, Referer = d.Referer, Cookie = d.Cookie,
                            UserAgent = d.UserAgent, AudioUrl = d.AudioUrl
                        };
                    }
                }
                else if (!string.IsNullOrWhiteSpace(task.Pending))
                {
                    var fresh = await Task.Run(() => Resolver.RunDirectAsync(Resolver.Command(),
                        task.Pending, task.Cleanup, task.Name,
                        task.Total > 0 ? (long)task.Total : 0, resolveCookie, cts.Token));
                    if (fresh.Error.Length > 0) resolveError = fresh.Error;
                    if (fresh.Files.Count > 0)
                    {
                        var d = fresh.Files[0];
                        match = new ResolvedFile
                        {
                            Url = d.Url, Referer = d.Referer, Cookie = d.Cookie,
                            UserAgent = d.UserAgent, AudioUrl = d.AudioUrl,
                            Pending = task.Pending, Cleanup = d.Cleanup
                        };
                    }
                }
                else
                {
                    var fresh = await Task.Run(() => Resolver.RunAsync(task.ResolveUrl,
                        resolveCookie, task.Password, Resolver.Command(), cts.Token, true));
                    if (!fresh.Handled || fresh.Files.Count == 0)
                        resolveError = fresh.Error.Length > 0 ? fresh.Error : "解析器不认识该链接";
                    match = MatchResolved(task, fresh);
                }
            }
            catch (Exception ex)
            {
                resolveError = ex.Message;
                AppLog.Warn("resolver", "re-resolve: " + ex.Message, ex);
            }
            return (match, resolveError);
        }

        static string resolveCookieForCleanup(TaskItem t) => t.ResolveCookie ?? "";

        DownloadResult result;
        try
        {
            result = await RunEngineAsync(task, cfg, progress, cts.Token);
            const int maxLinkRefreshes = 2;
            string? failedRefreshReason = null;
            for (int refresh = 0; refresh < maxLinkRefreshes &&
                 !result.Ok && !result.Cancelled && !cts.IsCancellationRequested &&
                 IsAuthExpiredError(result.Error) &&
                 !string.IsNullOrWhiteSpace(task.ResolveUrl) &&
                 !string.Equals(task.ResolveUrl, task.Url, StringComparison.OrdinalIgnoreCase); refresh++)
            {
                if (refresh > 0)
                {
                    try { await Task.Delay(1000 * refresh, cts.Token); }
                    catch (OperationCanceledException)
                    {
                        result = new DownloadResult { Cancelled = true, ExitCode = 6, Error = "已取消" };
                        break;
                    }
                }
                task.Message = refresh == 0 ? "直链已失效，正在重新解析…" : "直链再次失效，第 " + (refresh + 1) + " 次刷新…";
                Changed?.Invoke();
                var (match, resolveError) = await ResolveFreshOnceAsync();
                if (match != null && !cts.IsCancellationRequested)
                {
                    failedRefreshReason = null;
                    string oldCleanup = task.Cleanup;
                    bool cleanupChanged = !string.IsNullOrWhiteSpace(oldCleanup) &&
                        !string.Equals(oldCleanup, match.Cleanup, StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(match.Cleanup);
                    Ui(() =>
                    {
                        task.Url = match.Url;
                        if (!string.IsNullOrWhiteSpace(match.Referer)) task.Referer = match.Referer;
                        if (!string.IsNullOrWhiteSpace(match.Cookie)) task.Cookie = match.Cookie;
                        if (!string.IsNullOrWhiteSpace(match.UserAgent)) task.UserAgent = match.UserAgent;
                        if (!string.IsNullOrWhiteSpace(match.AudioUrl)) task.AudioUrl = match.AudioUrl;
                        if (!string.IsNullOrWhiteSpace(match.Cleanup)) task.Cleanup = match.Cleanup;
                        task.Message = "直链已刷新，重新下载…";
                        Changed?.Invoke();
                    });
                    if (cleanupChanged)
                    {
                        string cleanupCmd = Resolver.Command();
                        string cleanupCookie = resolveCookieForCleanup(task);
                        _ = Task.Run(async () =>
                        {
                            try { await Resolver.RunCleanupAsync(cleanupCmd, oldCleanup, cleanupCookie); }
                            catch (Exception ex) { AppLog.Warn("resolver", "cleanup old copy: " + ex.Message, ex); }
                        });
                    }
                    result = await RunEngineAsync(task, cfg, progress, cts.Token);
                }
                else if (cts.IsCancellationRequested)
                {
                    result = new DownloadResult { Cancelled = true, ExitCode = 6, Error = "已取消" };
                    break;
                }
                else
                {
                    failedRefreshReason = string.IsNullOrWhiteSpace(resolveError) ? "解析器没有返回结果" : resolveError;
                }
            }
            if (!result.Ok && !result.Cancelled && !string.IsNullOrEmpty(failedRefreshReason))
            {
                string prefix = string.IsNullOrWhiteSpace(result.Error) ? "" : result.Error + "；";
                result.Error = prefix + "直链刷新失败：" + failedRefreshReason;
            }
        }
        finally
        {
            bool cleanupAfterExit;
            lock (_gate)
            {
                _running.Remove(task.Id);
                cleanupAfterExit = _pendingTempCleanup.Remove(task.Id);
            }
            if (cleanupAfterExit)
            {
                try { CleanupTemps(task); } catch { }
            }
            try { cts.Dispose(); } catch { }
        }

        // 自动分类：先归档成品，下载后处理（转码/归档/提取音轨）的产物也会落在同一分类目录。
        string catNote = "", catWarn = "";
        var doneCfg = CoreEnv.Config;
        if (result.Ok && doneCfg.AutoCategorize && !string.IsNullOrWhiteSpace(result.OutputPath))
        {
            string sourceUrl = string.IsNullOrWhiteSpace(task.ResolveUrl) ? task.Url : task.ResolveUrl;
            var moved = Categories.Move(result.OutputPath, sourceUrl, doneCfg.CategoryRules);
            if (moved.Moved)
            {
                result.OutputPath = moved.Path;
                catNote = moved.Note;
            }
            if (moved.Warning.Length > 0)
            {
                catWarn = moved.Warning;
                AppLog.Warn("categories", moved.Warning);
            }
        }

        // 后处理可能耗时（转码/归档），先在锁外跑完；随后一次性在 Ui/无界面锁内落定状态。
        string postMsg = "";
        if (result.Ok && task.Posts.Count > 0)
        {
            var steps = new List<PostProcess.Step>();
            foreach (var p in task.Posts)
                if (PostProcess.TryParse(p, out var step, out _)) steps.Add(step);
            if (steps.Count > 0)
            {
                try
                {
                    var (notes, warnings) = await Task.Run(() =>
                        PostProcess.Run(steps, result.OutputPath, task.Force));
                    postMsg = string.Join("; ", notes.Concat(warnings));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("post", ex.Message, ex);
                    postMsg = "post failed: " + ex.Message;
                }
            }
        }

        Ui(() =>
        {
            task.Speed = 0;
            task.Eta = TimeSpan.Zero;
            task.Seconds = result.Seconds;
            if (result.Ok)
            {
                task.OutputPath = result.OutputPath;
                task.Name = Path.GetFileName(result.OutputPath);
                task.Done = result.Size;
                task.Total = result.Size;
                task.Sha256 = result.Sha256;
                task.Fraction = 1;
                task.Message = string.Join("; ", new[] { result.Note, catNote, postMsg, catWarn }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                task.State = TaskState.Done;
                if (task.RepeatMinutes > 0)
                {
                    task.StartAt = DateTime.Now.AddMinutes(task.RepeatMinutes);
                    string next = "下次计划：" + task.StartAt.Value.ToString("yyyy-MM-dd HH:mm:ss");
                    task.Message = string.IsNullOrWhiteSpace(task.Message) ? next : task.Message + "; " + next;
                }
                TaskCompleted?.Invoke(task);
                ScheduleCleanup(task);
            }
            else if (result.Cancelled)
            {
                if (task.CancelRequested)
                {
                    task.State = TaskState.Cancelled;
                    task.Message = "已取消";
                    CleanupTemps(task);
                }
                else
                {
                    task.State = TaskState.Paused;
                    task.Message = task.PauseRequested ? "已暂停" : "已暂停（应用退出）";
                }
            }
            else
            {
                task.State = TaskState.Error;
                task.Message = result.Error;
            }

            SaveSoon();
            Changed?.Invoke();
            Pump();
        });
    }

    private async Task<DownloadResult> RunEngineAsync(TaskItem task, Settings cfg,
        IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        string outputPath = task.OutputPath;
        if (string.IsNullOrWhiteSpace(outputPath) &&
            (task.ViaExtractor || task.ExplicitName || !string.IsNullOrWhiteSpace(task.ResolveUrl)) &&
            !string.IsNullOrWhiteSpace(task.Name))
        {
            string dir = string.IsNullOrWhiteSpace(task.Dir) ? Settings.DefaultDownloadDir() : task.Dir;
            outputPath = Path.Combine(dir, DownloadEngine.CleanFileName(task.Name));
        }
        var options = new DownloadOptions
        {
            Url = task.Url,
            OutputPath = outputPath,
            ResumeOutput = !string.IsNullOrWhiteSpace(task.OutputPath),
            Dir = task.Dir,
            Threads = task.Threads,
            ChunkKiB = task.ChunkKiB,
            Retries = 5,
            LimitBytesPerSec = Math.Max(0, cfg.LimitKiB) * 1024,
            Proxy = cfg.Proxy,
            Force = task.Force,
            Headers = new List<string>(task.Headers),
            Cookie = Secret.CookieForHeader(task.Cookie),
            Referer = task.Referer,
            Mirrors = new List<string>(task.Mirrors),
            AudioUrl = task.AudioUrl,
            AutoFinalizeMedia = task.FinalizeMedia ?? cfg.AutoFinalizeMedia,
            UserAgent = string.IsNullOrWhiteSpace(task.UserAgent)
                ? DownloadOptions.DefaultUserAgent : task.UserAgent
        };
        try
        {
            var res = await Task.Run(() => _engine.DownloadAsync(options, progress, ct));
            if (res.Ok && !string.IsNullOrWhiteSpace(task.ExpectedSha256) &&
                !string.Equals(res.Sha256, task.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                string actual = res.Sha256;
                try { if (File.Exists(res.OutputPath)) File.Delete(res.OutputPath); } catch { }
                try
                {
                    foreach (string suffix in new[] { ".lensing", ".lensing-hls", ".lensing-dash", ".lensing-pair" })
                    {
                        string stateDir = res.OutputPath + suffix;
                        if (Directory.Exists(stateDir)) Directory.Delete(stateDir, true);
                    }
                }
                catch { }
                AppLog.Warn("engine", "sha256 mismatch: expected " + task.ExpectedSha256 + " got " + actual);
                return new DownloadResult
                {
                    Ok = false, ExitCode = 3, Seconds = res.Seconds,
                    Error = "SHA-256 校验失败（期望 " + task.ExpectedSha256.Trim().ToLowerInvariant() +
                            "，实际 " + actual + "）；已删除损坏文件，请重试"
                };
            }
            return res;
        }
        catch (OperationCanceledException)
        {
            return new DownloadResult { Cancelled = true, ExitCode = 6, Error = "已取消" };
        }
        catch (Exception ex)
        {
            AppLog.Error("engine", ex.Message, ex);
            return new DownloadResult { Ok = false, ExitCode = 1, Error = ex.Message };
        }
    }

    private static ResolvedFile? MatchResolved(TaskItem task, ResolveResult fresh)
    {
        if (!fresh.Handled || fresh.Files.Count == 0) return null;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(task.Name)) candidates.Add(task.Name);
        if (!string.IsNullOrWhiteSpace(task.OutputPath)) candidates.Add(Path.GetFileName(task.OutputPath));
        foreach (var candidate in candidates)
        {
            string key = MatchKey(candidate);
            if (key.Length == 0) continue;
            foreach (var file in fresh.Files)
            {
                if (MatchKey(file.FileName) == key) return file;
            }
        }
        return fresh.Files.Count == 1 ? fresh.Files[0] : null;
    }

    private static string MatchKey(string name)
    {
        string clean = DownloadEngine.CleanFileName(name ?? "");
        if (clean.Length == 0) return "";
        string stem = Path.GetFileNameWithoutExtension(clean);
        string ext = Path.GetExtension(clean);
        int open = stem.LastIndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && stem.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = stem.Substring(open + 2, stem.Length - open - 3);
            if (inner.Length > 0 && inner.All(char.IsDigit)) stem = stem.Substring(0, open);
        }
        return stem + ext;
    }

    /// <summary>
    /// 合并 1 秒内的多次变更只写一次盘：每次保存都要对所有任务做 DPAPI 加密并刷盘，
    /// 批量添加/全部暂停时逐条保存会卡住界面。退出时由 Shutdown 立即保存。
    /// </summary>
    private void TickSchedule()
    {
        if (_shuttingDown) return;
        Ui(() =>
        {
            if (_shuttingDown) return;
            var now = DateTime.Now;
            bool changed = false;
            foreach (var task in Tasks)
            {
                if (!task.StartAt.HasValue || task.StartAt.Value > now) continue;
                if (task.State is not (TaskState.Paused or TaskState.Done or TaskState.Error or TaskState.Cancelled)) continue;
                // 周期重同步：上次已完成的文件覆盖重下；暂停/失败后到点则继续。
                if (task.State == TaskState.Done && task.RepeatMinutes > 0) task.Force = true;
                task.StartAt = null;
                task.PauseRequested = false;
                task.CancelRequested = false;
                task.Message = "";
                task.Speed = 0;
                task.Eta = TimeSpan.Zero;
                task.State = TaskState.Queued;
                changed = true;
            }
            if (!changed) return;
            SaveSoon();
            Changed?.Invoke();
            Pump();
        });
    }

    private void SaveSoon()
    {
        if (!_persist || _shuttingDown) return;
        try { _saveTimer.Change(1000, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private readonly object _saveGate = new();

    public void SaveNow()
    {
        if (!_persist) return;
        lock (_saveGate)
        {
            try
            {
                TaskStore.Save(Tasks);
            }
            catch (Exception ex)
            {
                AppLog.Error("storage", "tasks save: " + ex.Message, ex);
            }
        }
    }

    public void Nudge() => Ui(Pump);

    public void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        try { _saveTimer.Dispose(); } catch { }
        try { _scheduleTimer.Dispose(); } catch { }
        SaveNow();
        lock (_gate)
        {
            foreach (var cts in _running.Values)
            {
                try { cts.Cancel(); } catch { }
            }
        }
    }

    // 界面线程上下文：WPF 主窗口构造时捕获（DispatcherSynchronizationContext）；
    // 命令行 serve 没有 UI 线程（为 null），所有任务操作/完成回调都在这把锁里串行执行
    // （API 每个请求一个线程并发 Add 时不会丢任务或撞 ID）。
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly SemaphoreSlim _headlessGate = new(1, 1);

    private void Ui(Action action)
    {
        if (_ui == null)
        {
            _headlessGate.Wait();
            try { action(); }
            finally { _headlessGate.Release(); }
            return;
        }
        if (SynchronizationContext.Current == _ui)
        {
            action();
            return;
        }
        try { _ui.Send(_ => action(), null); }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
    }

    private T Ui<T>(Func<T> func)
    {
        if (_ui == null)
        {
            _headlessGate.Wait();
            try { return func(); }
            finally { _headlessGate.Release(); }
        }
        if (SynchronizationContext.Current == _ui) return func();
        T result = default!;
        try { _ui.Send(_ => result = func(), null); }
        catch (InvalidOperationException) { }
        catch (TaskCanceledException) { }
        return result;
    }
}

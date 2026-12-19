using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;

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
    public bool Start { get; set; } = true;
}

public sealed class DownloadManager
{
    private readonly DownloadEngine _engine = new();
    private readonly Dictionary<int, CancellationTokenSource> _running = new();
    private readonly object _gate = new();
    private readonly Timer _saveTimer;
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
            Threads = r.Threads > 0 ? Math.Clamp(r.Threads, 1, 32) : Math.Clamp(cfg.Threads, 1, 32),
            ChunkKiB = Math.Max(0, r.ChunkKiB),
            Mirrors = new List<string>(r.Mirrors),
            Posts = new List<string>(r.Posts),
            IsApi = r.IsApi,
            ViaExtractor = r.ViaExtractor,
            ExplicitName = r.ExplicitName,
            State = r.Start ? TaskState.Queued : TaskState.Paused,
            Message = ""
        };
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
            if (task.State is TaskState.Running)
            {
                task.CancelRequested = true;
                CancellationTokenSource? cts;
                lock (_gate) _running.TryGetValue(task.Id, out cts);
                try { cts?.Cancel(); } catch { }
            }
            CleanupTemps(task);
            if (deleteFile && !string.IsNullOrWhiteSpace(task.OutputPath))
            {
                try { File.Delete(task.OutputPath); } catch { }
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
                if (task.State is TaskState.Done or TaskState.Cancelled) Tasks.Remove(task);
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
                    SaveNow();
                }
            });
        });
    }

    private void CleanupTemps(TaskItem task)
    {
        if (string.IsNullOrWhiteSpace(task.OutputPath)) return;
        foreach (var suffix in new[] { ".lensing", ".lensing-hls" })
        {
            try
            {
                string dir = task.OutputPath + suffix;
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch { }
        }
        try
        {
            string merge = task.OutputPath + ".lensing-merge";
            if (File.Exists(merge)) File.Delete(merge);
        }
        catch { }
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
            if (!string.IsNullOrWhiteSpace(p.OutputPath)) task.OutputPath = p.OutputPath;
            task.Done = p.Done;
            task.Total = p.Total;
            task.Speed = p.Speed;
            task.Eta = p.Eta;
            if (p.Fraction.HasValue) task.Fraction = p.Fraction.Value;
            if (!string.IsNullOrWhiteSpace(p.Note) && task.State == TaskState.Running)
                task.Message = p.Note;
        }));

        DownloadResult result;
        try
        {
            result = await RunEngineAsync(task, cfg, progress, cts.Token);
            if (!result.Ok && !result.Cancelled && !cts.IsCancellationRequested &&
                result.Error.Contains("403", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(task.ResolveUrl) &&
                !string.Equals(task.ResolveUrl, task.Url, StringComparison.OrdinalIgnoreCase))
            {
                task.Message = "直链已失效，正在重新解析…";
                Changed?.Invoke();
                ResolvedFile? match = null;
                try
                {
                    string resolveCookie = task.ResolveCookie;
                    if (string.IsNullOrWhiteSpace(resolveCookie))
                    {
                        var pan = PanServices.Of(task.ResolveUrl);
                        if (pan != null &&
                            CoreEnv.Config.NetdiskCookies.TryGetValue(pan.Key, out var stored))
                            resolveCookie = stored;
                    }
                    string command = task.ViaExtractor ? Extractor.Command() : Resolver.Command();
                    if (!task.ViaExtractor && !string.IsNullOrWhiteSpace(task.Pending))
                    {
                        // 阿里云盘的直链过期：同一份转存副本换新直链，不重复转存。
                        var fresh = await Task.Run(() => Resolver.RunDirectAsync(command,
                            task.Pending, task.Cleanup, task.Name, (long)task.Total,
                            resolveCookie, cts.Token));
                        if (fresh.Files.Count > 0)
                        {
                            var d = fresh.Files[0];
                            match = new ResolvedFile
                            {
                                Url = d.Url,
                                Referer = d.Referer,
                                Cookie = d.Cookie,
                                UserAgent = d.UserAgent,
                                Pending = task.Pending,
                                Cleanup = d.Cleanup
                            };
                        }
                    }
                    else
                    {
                        var fresh = await Task.Run(() => Resolver.RunAsync(task.ResolveUrl,
                            resolveCookie, task.Password, command, cts.Token, task.ViaExtractor));
                        match = MatchResolved(task, fresh);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("resolver", "re-resolve: " + ex.Message, ex);
                }
                if (match != null && !cts.IsCancellationRequested)
                {
                    Ui(() =>
                    {
                        task.Url = match.Url;
                        if (!string.IsNullOrWhiteSpace(match.Referer)) task.Referer = match.Referer;
                        if (!string.IsNullOrWhiteSpace(match.Cookie)) task.Cookie = match.Cookie;
                        if (!string.IsNullOrWhiteSpace(match.UserAgent)) task.UserAgent = match.UserAgent;
                        task.AudioUrl = match.AudioUrl;
                        if (!string.IsNullOrWhiteSpace(match.Cleanup)) task.Cleanup = match.Cleanup;
                        task.Message = "直链已刷新，重新下载…";
                        Changed?.Invoke();
                    });
                    result = await RunEngineAsync(task, cfg, progress, cts.Token);
                }
                else if (cts.IsCancellationRequested)
                {
                    // 重新解析期间用户点了暂停/取消，不应显示成下载失败。
                    result = new DownloadResult { Cancelled = true, ExitCode = 6, Error = "已取消" };
                }
            }
        }
        finally
        {
            lock (_gate) _running.Remove(task.Id);
            try { cts.Dispose(); } catch { }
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
                task.Message = string.Join("; ", new[] { result.Note, postMsg }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                task.State = TaskState.Done;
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
            Cookie = task.Cookie,
            Referer = task.Referer,
            Mirrors = new List<string>(task.Mirrors),
            AudioUrl = task.AudioUrl,
            UserAgent = string.IsNullOrWhiteSpace(task.UserAgent)
                ? DownloadOptions.DefaultUserAgent : task.UserAgent
        };
        try
        {
            return await Task.Run(() => _engine.DownloadAsync(options, progress, ct));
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

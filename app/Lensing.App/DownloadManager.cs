using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Lensing.App;

public sealed class TaskRequest
{
    public string Url { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Name { get; set; } = "";
    public string Referer { get; set; } = "";
    public string Cookie { get; set; } = "";
    public List<string> Headers { get; set; } = new();
    public List<string> Mirrors { get; set; } = new();
    public string AudioUrl { get; set; } = "";
    public int Threads { get; set; }
    public int ChunkKiB { get; set; }
    public bool Force { get; set; }
    public bool IsApi { get; set; }
    public bool Start { get; set; } = true;
}

public sealed class DownloadManager
{
    private readonly DownloadEngine _engine = new();
    private readonly Dictionary<int, CancellationTokenSource> _running = new();
    private readonly object _gate = new();
    private readonly DispatcherTimer _saveTimer;
    private bool _pumping;
    private bool _shuttingDown;
    private int _nextId = 1;

    public ObservableCollection<TaskItem> Tasks { get; } = new();

    public event Action? Changed;
    public event Action<TaskItem>? TaskCompleted;

    public DownloadManager()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };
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
        var cfg = App.Config;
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
            AudioUrl = r.AudioUrl,
            Force = r.Force,
            Threads = r.Threads > 0 ? Math.Clamp(r.Threads, 1, 32) : Math.Clamp(cfg.Threads, 1, 32),
            ChunkKiB = Math.Max(0, r.ChunkKiB),
            Mirrors = new List<string>(r.Mirrors),
            IsApi = r.IsApi,
            State = r.Start ? TaskState.Queued : TaskState.Paused,
            Message = ""
        };
        task.Headers = new List<string>(r.Headers);
        Tasks.Add(task);
        SaveNow();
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
                SaveNow();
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
            SaveNow();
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
            if (task.State == TaskState.Queued)
            {
                task.State = TaskState.Cancelled;
                task.Message = "已取消";
                CleanupTemps(task);
                SaveNow();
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
            SaveNow();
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
            SaveNow();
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
            SaveNow();
            Changed?.Invoke();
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
            int max = Math.Max(1, App.Config.MaxConcurrent);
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
        Changed?.Invoke();

        var cfg = App.Config;
        var progress = new Progress<DownloadProgress>(p =>
        {
            if (!string.IsNullOrWhiteSpace(p.OutputPath)) task.OutputPath = p.OutputPath;
            task.Done = p.Done;
            task.Total = p.Total;
            task.Speed = p.Speed;
            task.Eta = p.Eta;
            if (p.Fraction.HasValue) task.Fraction = p.Fraction.Value;
            if (!string.IsNullOrWhiteSpace(p.Note) && task.State == TaskState.Running)
                task.Message = p.Note;
        });

        var options = new DownloadOptions
        {
            Url = task.Url,
            OutputPath = task.OutputPath,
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
            AudioUrl = task.AudioUrl
        };

        DownloadResult result;
        try
        {
            result = await Task.Run(() => _engine.DownloadAsync(options, progress, cts.Token));
        }
        catch (OperationCanceledException)
        {
            result = new DownloadResult { Cancelled = true, ExitCode = 6, Error = "已取消" };
        }
        catch (Exception ex)
        {
            result = new DownloadResult { Ok = false, ExitCode = 1, Error = ex.Message };
        }
        finally
        {
            lock (_gate) _running.Remove(task.Id);
            try { cts.Dispose(); } catch { }
        }

        task.Speed = 0;
        task.Eta = TimeSpan.Zero;

        if (result.Ok)
        {
            task.State = TaskState.Done;
            task.OutputPath = result.OutputPath;
            task.Name = Path.GetFileName(result.OutputPath);
            task.Done = result.Size;
            task.Total = result.Size;
            task.Sha256 = result.Sha256;
            task.Fraction = 1;
            task.Message = result.Note;
            TaskCompleted?.Invoke(task);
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

        SaveNow();
        Changed?.Invoke();
        Pump();
    }

    private void SaveSoon()
    {
        if (_shuttingDown) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        try
        {
            TaskStore.Save(Tasks);
        }
        catch
        {
            // persistence is best-effort
        }
    }

    public void Nudge() => Ui(Pump);

    public void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _saveTimer.Stop();
        SaveNow();
        lock (_gate)
        {
            foreach (var cts in _running.Values)
            {
                try { cts.Cancel(); } catch { }
            }
        }
    }

    private static void Ui(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        try { dispatcher.Invoke(action); }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) { }
    }

    private static T Ui<T>(Func<T> func)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) return func();
        try { return dispatcher.Invoke(func); }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) { }
        return default!;
    }
}

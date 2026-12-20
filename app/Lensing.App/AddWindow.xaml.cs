using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;

namespace Lensing.App;

public partial class AddWindow : Window
{
    private List<TaskRequest> _requests = new();
    private double _advHeight;
    private int _advAnimGen;
    private System.Windows.Media.RectangleGeometry? _advClipGeometry;
    private readonly ScrollSmoother _smoother;
    private readonly ScrollBarFeel _feel;
    private CancellationTokenSource? _resolveCts;
    private bool _resolveTouched;
    private bool _autoSettingResolve;
    private bool _extractorTouched;
    private bool _autoSettingExtractor;
    private DateTime? _schedStartAt;
    private double _schedRepeat;

    // 已识别的网盘在缺少登录态时先弹内嵌登录窗口，登录一次即加密记住；蓝奏云公开分享不需要登录。
    private static readonly HashSet<string> LoginServices = new(
        PanServices.All.Select(service => service.Key)
            .Where(key => !string.Equals(key, "lanzou", StringComparison.OrdinalIgnoreCase)),
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ExtractorHosts =
    {
        "youtube.com", "youtu.be", "x.com", "twitter.com", "instagram.com",
        "tiktok.com", "vimeo.com", "facebook.com", "twitch.tv"
    };

    public AddWindow()
    {
        InitializeComponent();
        _smoother = new ScrollSmoother(Scroll, 48);
        _feel = new ScrollBarFeel(Scroll);
        DirBox.Text = App.Config.Dir;
        ThreadsBox.Text = Math.Clamp(App.Config.Threads, DownloadLimits.MinThreads, DownloadLimits.MaxThreads).ToString();
        FinalizeCheck.IsChecked = App.Config.AutoFinalizeMedia;
        Closed += (_, _) =>
        {
            try { _resolveCts?.Cancel(); } catch { }
        };
        Loaded += (_, _) =>
        {
            UrlBox.Focus();
            Dispatcher.BeginInvoke(new Action(WarmAdvanced),
                System.Windows.Threading.DispatcherPriority.Background);
        };
    }

    private void AdvToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (AdvToggle.IsChecked == true) ExpandAdvanced();
        else CollapseAdvanced();
    }

    private void WarmAdvanced()
    {
        if (AdvToggle.IsChecked == true || !IsLoaded) return;
        EnsureAdvHeight();
        AdvClip.Height = 0;
        AdvClip.Clip = null;
        AdvPanel.Visibility = Visibility.Collapsed;
        UpdateLayout();
    }

    private void EnsureAdvHeight()
    {
        if (_advHeight > 0) return;
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = double.NaN;
        UpdateLayout();
        _advHeight = AdvClip.ActualHeight;
        AdvClip.Height = 0;
        AdvClip.Clip = null;
        _advClipGeometry = null;
        UpdateLayout();
    }

    private void ExpandAdvanced()
    {
        EnsureAdvHeight();
        int gen = ++_advAnimGen;
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = _advHeight;
        AdvClip.UpdateLayout();
        double width = Math.Max(1, AdvClip.ActualWidth);
        double from = _advClipGeometry?.Rect.Height ?? 0;
        var geometry = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, from));
        AdvClip.Clip = geometry;
        _advClipGeometry = geometry;
        AdvPanel.CacheMode = new System.Windows.Media.BitmapCache();
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        AdvSlide.Y = 0;
        var slide = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(520)
        };
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(-26, KeyTime.FromPercent(0)));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(9, KeyTime.FromPercent(0.55),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(-3, KeyTime.FromPercent(0.76),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        slide.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
        var animation = new RectAnimation(
            new Rect(0, 0, width, from),
            new Rect(0, 0, width, _advHeight),
            TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            if (gen != _advAnimGen || AdvToggle.IsChecked != true) return;
            AdvClip.Clip = null;
            _advClipGeometry = null;
            AdvPanel.CacheMode = null;
        };
        geometry.BeginAnimation(System.Windows.Media.RectangleGeometry.RectProperty, animation);
    }

    private void CollapseAdvanced()
    {
        int gen = ++_advAnimGen;
        AdvSlide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        AdvSlide.Y = 0;
        double newMax = Math.Max(0, Scroll.ScrollableHeight - _advHeight);
        if (Scroll.VerticalOffset > newMax + 1) _smoother.ScrollTo(newMax);
        AdvPanel.Visibility = Visibility.Visible;
        AdvClip.BeginAnimation(HeightProperty, null);
        AdvClip.Height = _advHeight;
        AdvClip.UpdateLayout();
        double width = Math.Max(1, AdvClip.ActualWidth);
        double from = _advClipGeometry?.Rect.Height ?? _advHeight;
        var geometry = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, width, from));
        AdvClip.Clip = geometry;
        _advClipGeometry = geometry;
        AdvPanel.CacheMode = new System.Windows.Media.BitmapCache();
        var animation = new RectAnimation(
            new Rect(0, 0, width, from),
            new Rect(0, 0, width, 0),
            TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_, _) =>
        {
            if (gen != _advAnimGen) return;
            AdvClip.Height = 0;
            AdvPanel.Visibility = Visibility.Collapsed;
            AdvClip.Clip = null;
            _advClipGeometry = null;
            AdvPanel.CacheMode = null;
            AdvClip.BeginAnimation(HeightProperty, null);
        };
        geometry.BeginAnimation(System.Windows.Media.RectangleGeometry.RectProperty, animation);
    }

    public List<TaskRequest> ToRequests() => _requests;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog();
        dialog.Description = Loc.T("选择保存目录");
        dialog.SelectedPath = DirBox.Text;
        dialog.ShowNewFolderButton = true;
        if (dialog.ShowDialog() == Forms.DialogResult.OK)
            DirBox.Text = dialog.SelectedPath;
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var urls = ParseUrls();
        bool pan = urls.Count > 0 && LooksLikeShare(urls[0]);
        if (!_resolveTouched && pan != (ResolveCheck.IsChecked == true))
        {
            _autoSettingResolve = true;
            ResolveCheck.IsChecked = pan;
            _autoSettingResolve = false;
            PasswordBox.IsEnabled = pan;
        }
        if (pan && PasswordBox.Text.Trim().Length == 0) TryFillPassword(urls[0]);

        bool extractor = urls.Count > 0 && LooksLikeExtractor(urls[0]);
        if (!_extractorTouched && extractor != (ExtractorCheck.IsChecked == true))
        {
            _autoSettingExtractor = true;
            ExtractorCheck.IsChecked = extractor;
            _autoSettingExtractor = false;
        }
    }

    private void ResolveCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_autoSettingResolve) _resolveTouched = true;
        PasswordBox.IsEnabled = ResolveCheck.IsChecked == true;
        if (ResolveCheck.IsChecked == true && ExtractorCheck.IsChecked == true)
        {
            _autoSettingExtractor = true;
            ExtractorCheck.IsChecked = false;
            _autoSettingExtractor = false;
        }
    }

    private void ExtractorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_autoSettingExtractor) _extractorTouched = true;
        if (ExtractorCheck.IsChecked == true && ResolveCheck.IsChecked == true)
        {
            _autoSettingResolve = true;
            ResolveCheck.IsChecked = false;
            _autoSettingResolve = false;
            PasswordBox.IsEnabled = false;
        }
    }

    private static bool LooksLikeExtractor(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host.ToLowerInvariant();
        foreach (var suffix in ExtractorHosts)
        {
            if (host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool LooksLikeShare(string url) => PanServices.Of(url) != null;

    private void TryFillPassword(string url)
    {
        try
        {
            string query = new Uri(url).Query.TrimStart('?');
            foreach (var part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (!Uri.UnescapeDataString(part.Substring(0, eq))
                        .Equals("pwd", StringComparison.OrdinalIgnoreCase))
                    continue;
                string value = Uri.UnescapeDataString(part.Substring(eq + 1)).Trim();
                if (value.Length > 0 && !value.Contains('\n') && !value.Contains('\r'))
                    PasswordBox.Text = value;
                return;
            }
        }
        catch
        {
            // a malformed query simply means no auto-fill
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var urls = ParseUrls();
        if (urls.Count == 0)
        {
            ShowError("先粘贴至少一个下载链接。");
            UrlBox.Focus();
            return;
        }
        for (int i = 0; i < urls.Count; i++)
        {
            string url = urls[i];
            if (!DownloadEngine.IsHttp(url))
            {
                ShowError(Loc.F("第 {0} 个链接不是 http/https（1.1 的托管内核暂不支持 FTP）。", i + 1));
                return;
            }
            if (url.Length > 8192)
            {
                ShowError(Loc.F("链接过长：第 {0} 个。", i + 1));
                return;
            }
        }

        string dir = DirBox.Text.Trim();
        if (dir.Length == 0)
        {
            ShowError("请选择保存目录。");
            return;
        }
        try
        {
            dir = Path.GetFullPath(dir);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("保存目录不可用：{0}", ex.Message));
            return;
        }

        if (!int.TryParse(ThreadsBox.Text.Trim(), out int threads) || threads < DownloadLimits.MinThreads || threads > DownloadLimits.MaxThreads)
        {
            ShowError("连接数需要在 1 到 64 之间。");
            return;
        }

        _schedStartAt = null;
        _schedRepeat = 0;
        string startText = StartAtBox.Text.Trim();
        if (startText.Length > 0)
        {
            string[] formats = { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd HH:mm" };
            if (!DateTime.TryParseExact(startText, formats, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal, out var startAt) &&
                !DateTime.TryParse(startText, out startAt))
            {
                ShowError("计划开始时间格式不正确（示例：2026-12-20 09:00）。");
                return;
            }
            if (startAt <= DateTime.Now)
            {
                ShowError("计划开始时间需要晚于当前时间。");
                return;
            }
            _schedStartAt = startAt;
        }
        string repeatText = RepeatBox.Text.Trim();
        if (repeatText.Length > 0 && repeatText != "0")
        {
            if (!double.TryParse(repeatText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double repeatMinutes) ||
                repeatMinutes <= 0 || repeatMinutes > 60 * 24 * 365)
            {
                ShowError("重复间隔格式不正确（分钟，0 表示不重复）。");
                return;
            }
            _schedRepeat = repeatMinutes;
        }

        string referer = Sanitize(RefererBox.Text);
        string cookie = Sanitize(CookieBox.Text);
        var mirrors = new List<string>();
        foreach (var raw in MirrorBox.Text.Split('\n'))
        {
            string mirror = raw.Trim();
            if (mirror.Length == 0) continue;
            if (!DownloadEngine.IsHttp(mirror))
            {
                ShowError(Loc.F("镜像地址必须是 http/https：{0}", mirror));
                return;
            }
            if (!mirrors.Contains(mirror)) mirrors.Add(mirror);
        }

        string name = DownloadEngine.CleanFileName(NameBox.Text.Trim());
        if (urls.Any(u => ModelRepo.TryParse(u, out _, out _, out _, out _)))
        {
            if (urls.Count != 1)
            {
                ShowError("模型仓库一次只处理一个链接。");
                return;
            }
            await StartModelRepoAsync(urls[0], dir, threads, mirrors);
            return;
        }
        if (ExtractorCheck.IsChecked == true)
        {
            await StartResolveAsync(urls, dir, threads, name, referer, cookie, mirrors, true);
            return;
        }
        if (ResolveCheck.IsChecked == true)
        {
            await StartResolveAsync(urls, dir, threads, name, referer, cookie, mirrors, false);
            return;
        }
        _requests = BuildRequests(urls, dir, threads, name, referer, cookie, mirrors);
        DialogResult = true;
    }

    private List<TaskRequest> BuildRequests(List<string> urls, string dir, int threads, string name,
        string referer, string cookie, List<string> mirrors)
    {
        var list = new List<TaskRequest>();
        foreach (var url in urls)
        {
            list.Add(new TaskRequest
            {
                Url = url,
                Dir = dir,
                Name = urls.Count == 1 ? name : "",
                ExplicitName = urls.Count == 1 && name.Length > 0,
                Referer = referer,
                Cookie = cookie,
                Threads = threads,
                Mirrors = mirrors,
                Force = ForceCheck.IsChecked == true,
                FinalizeMedia = FinalizeCheck.IsChecked == true,
                StartAt = _schedStartAt,
                RepeatMinutes = _schedRepeat,
                Start = true
            });
        }
        return list;
    }

    private async Task StartModelRepoAsync(string url, string dir, int threads, List<string> extraMirrors)
    {
        SetBusy(true);
        ModelListing listing;
        try
        {
            _resolveCts = new CancellationTokenSource();
            listing = await ModelRepo.ListAsync(url, _resolveCts.Token);
        }
        catch (Exception ex)
        {
            listing = new ModelListing(false, ex.Message, "", "", Array.Empty<string>(), new List<ModelFile>());
        }
        finally
        {
            try { _resolveCts?.Dispose(); } catch { }
            _resolveCts = null;
            if (IsLoaded) SetBusy(false);
        }
        if (!IsLoaded) return;
        if (!listing.Ok)
        {
            ShowError(Loc.T("解析失败：") + listing.Error);
            return;
        }
        if (listing.Files.Count == 0)
        {
            ShowError("模型仓库没有文件。");
            return;
        }
        var map = new Dictionary<string, ModelFile>(StringComparer.Ordinal);
        var result = new ResolveResult { Handled = true, Note = listing.Note };
        foreach (var f in listing.Files)
        {
            map[f.PrimaryUrl] = f;
            result.Files.Add(new ResolvedFile { Url = f.PrimaryUrl, FileName = f.Path, Size = f.Size });
        }
        var picker = new ResolveWindow(result.Files, result.Note) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var chosen = picker.SelectedFiles;
        if (chosen.Count == 0)
        {
            ShowError("至少选择一个文件。");
            return;
        }
        _requests = new List<TaskRequest>();
        foreach (var file in chosen)
        {
            if (!map.TryGetValue(file.Url, out var mf)) continue;
            var parts = mf.Path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            string subDir = parts.Length > 1
                ? Path.Combine(new[] { dir }.Concat(parts.Take(parts.Length - 1).Select(DownloadEngine.CleanFileName)).ToArray())
                : dir;
            var taskMirrors = mf.MirrorUrl.Length > 0 ? new List<string> { mf.MirrorUrl } : new List<string>();
            foreach (var extra in extraMirrors)
                if (!taskMirrors.Contains(extra)) taskMirrors.Add(extra);
            _requests.Add(new TaskRequest
            {
                Url = mf.PrimaryUrl,
                Dir = subDir,
                Name = DownloadEngine.CleanFileName(parts[^1]),
                ExplicitName = true,
                Threads = threads,
                Mirrors = taskMirrors,
                ExpectedSha256 = mf.Sha256,
                Force = ForceCheck.IsChecked == true,
                FinalizeMedia = false,
                StartAt = _schedStartAt,
                RepeatMinutes = _schedRepeat,
                Start = true
            });
        }
        if (_requests.Count == 0)
        {
            ShowError("至少选择一个文件。");
            return;
        }
        DialogResult = true;
    }

    private async Task StartResolveAsync(List<string> urls, string dir, int threads, string name,
        string referer, string cookie, List<string> mirrors, bool viaExtractor)
    {
        if (urls.Count != 1)
        {
            ShowError(viaExtractor
                ? "外部提取器一次只处理一个链接。"
                : "网盘解析一次只处理一个分享链接。");
            return;
        }
        string share = urls[0];
        string password = Sanitize(PasswordBox.Text);
        string serviceCookie = cookie;
        var pan = PanServices.Of(share);
        if (pan != null && serviceCookie.Length == 0 &&
            App.Config.NetdiskCookies.TryGetValue(pan.Key, out var stored) &&
            !string.IsNullOrWhiteSpace(stored))
        {
            serviceCookie = PanServices.SanitizeCookie(stored);
        }
        if (!viaExtractor && pan != null && serviceCookie.Length == 0 &&
            LoginServices.Contains(pan.Key))
        {
            var login = new NetdiskLoginWindow(pan.Key, pan.Name) { Owner = this };
            if (login.ShowDialog() == true &&
                App.Config.NetdiskCookies.TryGetValue(pan.Key, out var saved) &&
                !string.IsNullOrWhiteSpace(saved))
            {
                serviceCookie = PanServices.SanitizeCookie(saved);
            }
            else
            {
                ShowError(Loc.F("{0} 下载需要先登录。已取消登录，再点开始下载可以重新登录。", Loc.T(pan.Name)));
                return;
            }
        }
        string command = Resolver.Command();
        bool extractorReady = viaExtractor ? Extractor.IsAvailable : command.Length > 0;
        if (!extractorReady)
        {
            ShowError(viaExtractor
                ? "还没有可用的外部提取器：在 设置 → 连接 点「安装 yt-dlp」（或运行 py -m pip install -U yt-dlp），提取器命令留空即可。"
                : "还没有配置网盘解析器：把 resolve.py 放进程序目录的 resolvers 文件夹，" +
                  "或在 设置 → 连接 里填写解析器命令。");
            return;
        }

        SetBusy(true);
        ResolveResult result;
        try
        {
            _resolveCts = new CancellationTokenSource();
            result = viaExtractor
                ? await Extractor.RunAsync(share, serviceCookie, password, _resolveCts.Token, true)
                : await Resolver.RunAsync(share, serviceCookie, password, command, _resolveCts.Token, false);
        }
        catch (Exception ex)
        {
            result = new ResolveResult { Error = ex.Message };
        }
        finally
        {
            try { _resolveCts?.Dispose(); } catch { }
            _resolveCts = null;
            if (IsLoaded) SetBusy(false);
        }
        if (!IsLoaded) return;

        if (!result.Handled)
        {
            if (result.Error.Length > 0)
            {
                ShowError(Loc.T("解析失败：") + result.Error);
                return;
            }
            if (viaExtractor)
            {
                ShowError("外部提取器不认识这个链接（yt-dlp 也不支持该站点）。");
                return;
            }
            if (LooksLikeShare(share))
            {
                ShowError("解析器不认识这个网盘链接，检查解析器是否支持该站点。");
                return;
            }
            // A normal direct link that the resolver does not handle: just download it.
            _requests = BuildRequests(urls, dir, threads, name, referer, cookie, mirrors);
            DialogResult = true;
            return;
        }
        if (result.Files.Count == 0)
        {
            ShowError(string.IsNullOrEmpty(result.Error)
                ? Loc.T("解析器没有返回文件。") : Loc.T("解析失败：") + result.Error);
            return;
        }

        var picker = new ResolveWindow(result.Files, result.Note) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var chosen = picker.SelectedFiles;
        if (chosen.Count == 0)
        {
            ShowError("至少选择一个文件。");
            return;
        }

        // 部分网盘（阿里云盘、115）分享不直接给下载地址：勾选后逐个换成直链。
        if (chosen.Any(f => f.Pending.Length > 0))
        {
            SetBusy(true);
            using var directCts = new CancellationTokenSource();
            _resolveCts = directCts;
            try
            {
                foreach (var file in chosen.Where(f => f.Pending.Length > 0))
                {
                    var direct = await Resolver.RunDirectAsync(command, file.Pending, "",
                        file.FileName, file.Size, serviceCookie, directCts.Token);
                    if (!IsLoaded || directCts.IsCancellationRequested) return;
                    if (!direct.Handled || direct.Files.Count == 0)
                    {
                        string detail = string.IsNullOrWhiteSpace(direct.Error)
                            ? "解析器没有返回下载直链" : direct.Error;
                        ShowError(Loc.F("获取直链失败（{0}）：{1}", file.FileName, detail));
                        return;
                    }
                    var resolved = direct.Files[0];
                    file.Url = resolved.Url;
                    if (!string.IsNullOrWhiteSpace(resolved.Referer)) file.Referer = resolved.Referer;
                    file.Cleanup = resolved.Cleanup;
                    file.Cookie = resolved.Cookie;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (IsLoaded) ShowError(Loc.T("解析失败：") + ex.Message);
                return;
            }
            finally
            {
                if (ReferenceEquals(_resolveCts, directCts)) _resolveCts = null;
                if (IsLoaded) SetBusy(false);
            }
        }
        // 换直链期间窗口可能已被关闭：关掉的窗口不能再设 DialogResult。
        if (!IsLoaded) return;

        _requests = new List<TaskRequest>();
        foreach (var file in chosen)
        {
            _requests.Add(new TaskRequest
            {
                Url = file.Url,
                Dir = dir,
                Name = DownloadEngine.CleanFileName(file.FileName),
                Referer = string.IsNullOrWhiteSpace(file.Referer) ? referer : file.Referer.Trim(),
                Cookie = Secret.CookieForHeader(string.IsNullOrWhiteSpace(file.Cookie) ? serviceCookie : file.Cookie.Trim()),
                UserAgent = file.UserAgent.Trim(),
                AudioUrl = file.AudioUrl.Trim(),
                Threads = threads,
                Mirrors = mirrors,
                Force = ForceCheck.IsChecked == true,
                FinalizeMedia = FinalizeCheck.IsChecked == true,
                StartAt = _schedStartAt,
                RepeatMinutes = _schedRepeat,
                Start = true,
                ViaExtractor = viaExtractor,
                ResolveUrl = share,
                ResolveCookie = serviceCookie,
                Password = password,
                Pending = file.Pending,
                Cleanup = file.Cleanup
            });
        }
        DialogResult = true;
    }

    private void SetBusy(bool busy)
    {
        StartButton.IsEnabled = !busy;
        StartButton.Content = Loc.T(busy ? "解析中…" : "开始下载");
        ResolveCheck.IsEnabled = !busy;
        ExtractorCheck.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy && ResolveCheck.IsChecked == true;
    }

    private List<string> ParseUrls()
    {
        var list = new List<string>();
        foreach (var raw in UrlBox.Text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!list.Contains(line)) list.Add(line);
        }
        return list;
    }

    private static string Sanitize(string text) =>
        string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\r", "").Replace("\n", "").Trim();

    private void ShowError(string message)
    {
        ErrorText.Text = Loc.T(message);
        ErrorText.Visibility = Visibility.Visible;
    }
}

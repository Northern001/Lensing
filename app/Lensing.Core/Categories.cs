using System.IO;

namespace Lensing.App;

/// <summary>
/// 下载完成后的自动分类：按扩展名或来源站点把成品移入下载目录下的子文件夹。
/// 规则是用户可编辑的多行文本，每行一条「文件夹: 规则1, 规则2 …」：
///   - 不含点号和星号的规则按扩展名匹配（mp4、zip、7z；行首加点 .mp4 也接受）；
///   - 含点号或星号的规则按站点域名匹配（example.com、*.example.com，含子域名）；
/// 从上到下、行内从左到右先匹配先用；未匹配的留在原目录；文件夹只能是单层相对目录名。
/// </summary>
public static class Categories
{
    public const string DefaultRules =
        "Video: mp4 mkv avi mov wmv flv webm m4v ts m2ts mpg mpeg 3gp\n" +
        "Audio: mp3 flac wav aac m4a ogg opus wma\n" +
        "Programs: exe msi msix appx apk bat cmd ps1\n" +
        "Archives: zip rar 7z tar gz bz2 xz iso\n" +
        "Documents: pdf doc docx xls xlsx ppt pptx txt md epub mobi csv\n" +
        "Images: jpg jpeg png gif bmp webp svg ico tif tiff\n";

    public sealed record Match(string Folder, string Rule, bool ByHost);
    public sealed record MoveResult(string Path, string Note, string Warning, bool Moved);

    private static readonly char[] Separators = { ',', '，', ';', '；', ' ', '\t' };

    public static string EffectiveRules(string? rules) =>
        string.IsNullOrWhiteSpace(rules) ? DefaultRules : rules;

    /// <summary>校验整段规则：空行/注释跳过；返回第一处错误的行号（1 起）与错误类型。</summary>
    public static bool TryValidateRules(string? rules, out int badLine, out bool badFolder)
    {
        badLine = 0;
        badFolder = false;
        bool any = false;
        var lines = (rules ?? "").Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) ||
                line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!TryParseLine(line, out _, out _, out badFolder))
            {
                badLine = i + 1;
                return false;
            }
            any = true;
        }
        if (!any) { badLine = 0; return false; }
        return true;
    }

    /// <summary>按规则为文件名/来源地址找到分类文件夹；匹配不到返回 null。</summary>
    public static Match? Find(string? rules, string fileName, string? url)
    {
        string host = HostOf(url);
        foreach (var raw in EffectiveRules(rules).Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) ||
                line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!TryParseLine(line, out string folder, out var list, out _)) continue;
            foreach (var token in list)
            {
                if (!TryNormalizeRule(token, out string rule, out bool byHost)) continue;
                if (byHost)
                {
                    if (host.Length > 0 &&
                        (host.Equals(rule, StringComparison.OrdinalIgnoreCase) ||
                         host.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase)))
                        return new Match(folder, rule, true);
                }
                else if (fileName.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase))
                {
                    return new Match(folder, rule, false);
                }
            }
        }
        return null;
    }

    /// <summary>把已完成的文件移入匹配的分类子文件夹；重名时自动改名（不覆盖已有文件）。失败时保持原路径并给出 Warning。</summary>
    public static MoveResult Move(string outputPath, string? url, string? rules)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || !File.Exists(outputPath))
            return new MoveResult(outputPath, "", "", false);
        string full = Path.GetFullPath(outputPath);
        string dir = Path.GetDirectoryName(full) ?? "";
        string name = Path.GetFileName(full);
        var match = Find(rules, name, url);
        if (match == null) return new MoveResult(outputPath, "", "", false);
        string parentName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.Equals(parentName, match.Folder, StringComparison.OrdinalIgnoreCase))
            return new MoveResult(outputPath, "", "", false);
        try
        {
            string targetDir = Path.Combine(dir, match.Folder);
            Directory.CreateDirectory(targetDir);
            string target = UniqueTarget(targetDir, name);
            File.Move(full, target);
            return new MoveResult(target, "Categorized: " + match.Folder + "\\" + Path.GetFileName(target), "", true);
        }
        catch (Exception ex)
        {
            return new MoveResult(outputPath, "", "categorize failed: " + ex.Message, false);
        }
    }

    public static bool IsValidFolder(string? folder)
    {
        string f = (folder ?? "").Trim();
        if (f.Length == 0 || f.Length > 64 || f != folder) return false;
        if (f == "." || f == ".." || f.EndsWith(".", StringComparison.Ordinal)) return false;
        foreach (char c in f)
        {
            if (c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0) return false;
        }
        string stem = f;
        int dot = stem.IndexOf('.');
        if (dot >= 0) stem = stem.Substring(0, dot);
        switch (stem.ToUpperInvariant())
        {
            case "CON": case "PRN": case "AUX": case "NUL":
            case "COM1": case "COM2": case "COM3": case "COM4": case "COM5":
            case "COM6": case "COM7": case "COM8": case "COM9":
            case "LPT1": case "LPT2": case "LPT3": case "LPT4": case "LPT5":
            case "LPT6": case "LPT7": case "LPT8": case "LPT9":
                return false;
        }
        return true;
    }

    private static string HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return "";
        return (uri.Host ?? "").TrimEnd('.').ToLowerInvariant();
    }

    private static bool TryParseLine(string line, out string folder, out List<string> tokens, out bool badFolder)
    {
        folder = "";
        tokens = new List<string>();
        badFolder = false;
        int colon = line.IndexOfAny(new[] { ':', '：' });
        if (colon <= 0) return false;
        folder = line.Substring(0, colon).Trim();
        if (!IsValidFolder(folder)) { badFolder = true; folder = ""; return false; }
        foreach (var raw in line.Substring(colon + 1).Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryNormalizeRule(raw, out _, out _)) return false;
            tokens.Add(raw);
        }
        return tokens.Count > 0;
    }

    private static bool TryNormalizeRule(string token, out string rule, out bool byHost)
    {
        rule = "";
        byHost = false;
        string t = (token ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return false;
        if (t.StartsWith(".", StringComparison.Ordinal))
        {
            string ext = t.TrimStart('.');
            return ext.Length > 0 && TryNormalizeRule(ext, out rule, out byHost) && !byHost;
        }
        bool wildcard = t.StartsWith("*.", StringComparison.Ordinal);
        if (wildcard) t = t.Substring(2);
        if (t.Contains('.') || wildcard)
        {
            // 域名：example.com / *.example.com（匹配自身与子域名）
            if (t.Length == 0 || t.Length > 253) return false;
            if (t.StartsWith(".", StringComparison.Ordinal) || t.EndsWith(".", StringComparison.Ordinal) ||
                t.Contains("..", StringComparison.Ordinal)) return false;
            bool hasDot = false;
            foreach (char c in t)
            {
                if (c == '.') { hasDot = true; continue; }
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
            }
            if (!hasDot && !wildcard) return false;
            rule = t;
            byHost = true;
            return true;
        }
        if (t.Length > 16) return false;
        foreach (char c in t)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '+' || c == '-')) return false;
        }
        rule = t;
        return true;
    }

    private static string UniqueTarget(string dir, string name)
    {
        string target = Path.Combine(dir, name);
        if (!File.Exists(target) && !Directory.Exists(target)) return target;
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int i = 1; i < 10000; i++)
        {
            target = Path.Combine(dir, stem + " (" + i + ")" + ext);
            if (!File.Exists(target) && !Directory.Exists(target)) return target;
        }
        return Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + name);
    }
}

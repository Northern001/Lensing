namespace Lensing.App;

public sealed record PanService(string Key, string Name, string[] Hosts, string LoginHint);

/// <summary>
/// Share-link services Lensing knows about. The actual resolution still lives
/// in the external resolver plugin; this registry is only used to recognize
/// links, auto-check the netdisk box and pick the saved per-service Cookie.
/// </summary>
public static class PanServices
{
    public static readonly PanService[] All =
    {
        new("quark", "夸克网盘", new[] { "pan.quark.cn", "drive.quark.cn" },
            "__puus 等登录 Cookie"),
        new("uc", "UC 网盘", new[] { "drive.uc.cn", "fast.uc.cn" },
            "登录 Cookie"),
        new("baidu", "百度网盘", new[] { "pan.baidu.com", "yun.baidu.com" },
            "BDUSS 等登录 Cookie"),
        new("aliyun", "阿里云盘", new[] { "alipan.com", "aliyundrive.com" },
            "登录 Cookie"),
        new("115", "115 网盘", new[] { "115.com", "115cdn.com" },
            "UID/CID/SEID/KID 等登录 Cookie"),
        new("123pan", "123 云盘", new[]
        {
            "123pan.com", "123pan.cn", "123684.com", "123865.com", "123912.com"
        }, "登录 Cookie"),
        new("xunlei", "迅雷云盘", new[] { "pan.xunlei.com" },
            "登录 Cookie"),
        new("139", "移动云盘", new[] { "yun.139.com", "caiyun.139.com" },
            "登录 Cookie"),
        new("lanzou", "蓝奏云", new[]
        {
            "lanzou.com", "ilanzou.com", "lanzoui.com", "lanzoux.com",
            "lanzouw.com", "lanzoub.com", "lanzoue.com", "lanzouf.com",
            "lanzoug.com", "lanzouh.com", "lanzouj.com", "lanzouk.com",
            "lanzoul.com", "lanzoum.com", "lanzoup.com", "lanzouq.com",
            "lanzout.com", "lanzouu.com", "lanzouv.com", "lanzouy.com",
            "lanzn.com"
        }, "登录 Cookie（多数公开分享不需要）"),
        new("tianyi", "天翼云盘", new[] { "cloud.189.cn" },
            "登录 Cookie"),
    };

    /// <summary>清洗粘贴进来的 Cookie / 令牌文本：去掉换行和 "Cookie:" 前缀。</summary>
    public static string SanitizeCookie(string value)
    {
        string text = (value ?? "").Replace("\r", "").Replace("\n", "").Trim();
        if (text.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(7).Trim();
        return text;
    }

    public static PanService? Of(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        string host = uri.Host.ToLowerInvariant();
        foreach (var service in All)
        {
            foreach (var suffix in service.Hosts)
            {
                if (host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal))
                    return service;
            }
        }
        if (host.Contains("lanzou", StringComparison.Ordinal))
            return All.First(s => s.Key == "lanzou");
        return null;
    }
}

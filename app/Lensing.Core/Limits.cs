namespace Lensing.App;

/// <summary>连接数等全局边界的单一来源（CLI、本地 API、桌面端与测试共用）。</summary>
public static class DownloadLimits
{
    public const int MinThreads = 1;
    public const int MaxThreads = 64;
    public const int DefaultThreads = 8;
}

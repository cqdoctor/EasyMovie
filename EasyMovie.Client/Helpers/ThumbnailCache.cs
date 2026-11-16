using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Serilog;

namespace EasyMovie.Client.Helpers;

/// <summary>
/// 进度条缩略图（拖动预览条）的磁盘缓存。
///
/// 旧实现把抽帧 PNG 直接写到 <c>%TEMP%\EasyMovieThumbs\{movieId}</c> 且**从不清理**，
/// 每看一部片留 12~48 张、长期累积。这里改为落到应用自己的缓存目录并做有界淘汰：
/// <list type="bullet">
///   <item>每次生成写入独立会话目录 <c>...\thumbnails\{movieId}\{guid}</c>，互不覆盖；</item>
///   <item>首次使用时做一次清理：删除 <c>%TEMP%\EasyMovieThumbs</c> 的历史残留（按年龄），
///         以及缓存里超过 7 天或超出 200 部影片上限的旧目录；</item>
///   <item>清理**只删修改时间早于 2 小时**的目录，正在抽帧/正在被预览读取的会话不会被误删；</item>
///   <item>同一影片最多保留 3 个会话目录（每次打开影片会新增一个），超出的按时间淘汰。</item>
/// </list>
/// 选「缓存目录 + 上限淘汰」而不是「用完即删」的原因：播放器把文件路径交给界面，
/// 预览图是按需用 <c>BitmapImage</c> 异步加载的，删除时机难以与所有读取点对齐；
/// 保留在受控目录里既能复用（同一部片重看不用重新抽帧），又不会无限增长。
/// </summary>
public static class ThumbnailCache
{
    private const string LegacyTempFolderName = "EasyMovieThumbs";
    private const int MaxMovieDirs = 200;
    private const int MaxSessionsPerMovie = 3;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    /// <summary>比这更「新」的目录一律不动：正在抽帧或正在被界面读取。</summary>
    private static readonly TimeSpan InFlightGrace = TimeSpan.FromHours(2);

    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EasyMovie", "thumbnails");

    private static int _cleanupStarted;

    /// <summary>为某部影片的一次播放创建独立的缩略图会话目录。</summary>
    public static string CreateSessionDir(int movieId)
    {
        EnsureCleanup();

        var movieDir = Path.Combine(Root, movieId.ToString(CultureInfo.InvariantCulture));
        var dir = Path.Combine(movieDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>删除一个会话目录（失败忽略）。路径必须位于缓存根目录内。</summary>
    public static void DeleteSessionDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            if (!IsUnderRoot(dir)) return;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) { Log.Warning(ex, "清理缩略图会话目录失败(已忽略): {Dir}", dir); }
    }

    /// <summary>
    /// 启动后首次使用时的清理（只做一次）。失败整体忽略——缓存清理绝不能影响播放。
    /// </summary>
    public static void EnsureCleanup()
    {
        if (Interlocked.Exchange(ref _cleanupStarted, 1) != 0) return;
        try
        {
            // 1) 旧位置 %TEMP%\EasyMovieThumbs：历史残留，按年龄清
            CleanupLegacyTemp();
            // 2) 新缓存：先按年龄清会话，再限制每部影片的会话数，最后限制影片目录总数
            CleanupCache();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "缩略图缓存清理失败(已忽略)");
        }
    }

    private static void CleanupLegacyTemp()
    {
        var legacy = Path.Combine(Path.GetTempPath(), LegacyTempFolderName);
        if (!Directory.Exists(legacy)) return;

        foreach (var dir in Directory.GetDirectories(legacy))
            TryDeleteIfOld(dir, MaxAge);

        try
        {
            // 子目录都清掉了就顺手删掉空壳目录（失败说明还有内容/仍被占用，忽略）
            if (!Directory.EnumerateFileSystemEntries(legacy).Any())
                Directory.Delete(legacy);
        }
        catch (Exception ex) { Log.Debug(ex, "删除旧缩略图根目录失败(已忽略)"); }
    }

    private static void CleanupCache()
    {
        if (!Directory.Exists(Root)) return;

        var movieDirs = Directory.GetDirectories(Root)
            .Select(d => new DirectoryInfo(d))
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .ToList();

        for (var i = 0; i < movieDirs.Count; i++)
        {
            var movieDir = movieDirs[i];
            var overLimit = i >= MaxMovieDirs;

            var sessions = movieDir.GetDirectories()
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .ToList();

            for (var s = 0; s < sessions.Count; s++)
            {
                var session = sessions[s];
                var expired = DateTime.UtcNow - session.LastWriteTimeUtc > MaxAge;
                var overSessionLimit = s >= MaxSessionsPerMovie;
                if (expired || overSessionLimit || overLimit)
                    TryDeleteIfOld(session.FullName, InFlightGrace);
            }

            if (overLimit) TryDeleteIfOld(movieDir.FullName, InFlightGrace);
        }
    }

    private static void TryDeleteIfOld(string dir, TimeSpan minAge)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists) return;
            // 新目录（可能在抽帧/被预览读取）一律跳过，这是并发安全的唯一前提
            if (DateTime.UtcNow - info.LastWriteTimeUtc < minAge) return;
            info.Delete(recursive: true);
        }
        catch (Exception ex) { Log.Debug(ex, "删除缩略图目录失败(已忽略): {Dir}", dir); }
    }

    private static bool IsUnderRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(Root);
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

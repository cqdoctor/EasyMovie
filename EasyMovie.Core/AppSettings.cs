using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Serilog;

namespace EasyMovie.Core;

/// <summary>
/// 应用设置持久化管理
/// </summary>
public static class AppSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EasyMovie", "settings.json");

    // 旧版路径（用于自动迁移）
    private static readonly string OldSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "settings.json");

    private static SettingsData _current = new();

    /// <summary>
    /// 明暗主题。三套皮肤（玻璃柔光 / Bento 强调 / 暖白极简）固定为浅色，
    /// 因此这里恒返回浅色：历史配置里的深色/随系统在读取时归一到浅色并回写，
    /// 界面上也不再提供明暗入口。
    /// </summary>
    public static AppThemeMode Theme
    {
        get => AppThemeMode.Light;
        set
        {
            if (_current.Theme == AppThemeMode.Light) return;
            _current.Theme = AppThemeMode.Light;
            Save();
        }
    }

    /// <summary>当前是否为深色主题。皮肤固定浅色后恒为 false（保留给既有调用点）。</summary>
    public static bool IsDarkTheme => false;

    /// <summary>默认皮肤标识（A 玻璃柔光）。</summary>
    public const string DefaultSkinName = "Glass";

    /// <summary>把历史 SkinName 归一化为当前三套皮肤之一。
    /// 旧版 6 个"皮肤"（含把明暗当皮肤的 Dark/Light）按观感最接近的原则映射：
    /// 紫 / 蓝海 → Glass（柔和紫蓝柔光最接近）；森林 / 日落 → Warm（鼠尾草绿 / 陶土最接近暖白）；
    /// 其余（Dark / Light / 空值 / 未知值）→ 默认 Glass。</summary>
    public static string NormalizeSkinName(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "glass" or "a" => "Glass",
        "bento" or "b" => "Bento",
        "warm" or "c" => "Warm",
        "purple" or "ocean" => "Glass",
        "forest" or "sunset" => "Warm",
        _ => DefaultSkinName
    };

    public static string SkinName
    {
        get => NormalizeSkinName(_current.SkinName);
        set { _current.SkinName = NormalizeSkinName(value); Save(); }
    }

    public static string? TmdbApiKey
    {
        get => _current.TmdbApiKey;
        set { _current.TmdbApiKey = value; Save(); }
    }

    public static string? HttpProxy
    {
        get => _current.HttpProxy;
        set { _current.HttpProxy = value; Save(); }
    }

    public static string? DoubanCookie
    {
        get => _current.DoubanCookie;
        set { _current.DoubanCookie = value; Save(); }
    }

    public static string? OmdbApiKey
    {
        get => _current.OmdbApiKey;
        set { _current.OmdbApiKey = value; Save(); }
    }

    /// <summary>界面语言 (zh-CN / en-US)</summary>
    public static string Language
    {
        get => _current.Language;
        set { _current.Language = value; Save(); }
    }

    public static int BackupIntervalDays
    {
        get => _current.BackupIntervalDays;
        set { _current.BackupIntervalDays = value; Save(); }
    }

    public static int MaxBackupCount
    {
        get => _current.MaxBackupCount;
        set { _current.MaxBackupCount = value; Save(); }
    }

    // ── 播放器偏好 ──
    // 此前 VideoPlayerHost 用 static 内存字段（_lastVolume/_lastRateIndex/_lastAspectMode），
    // 只在同一进程内跨片沿用，**重启即归默认**（80 / 1.0x / 原始比例）。这里落盘到 settings.json。

    /// <summary>上次音量（0-100）。</summary>
    public static int PlayerVolume
    {
        get => _current.PlayerVolume;
        // 越界值直接丢弃：配置文件被手改时不该让播放器拿到 -1 或 999
        set { if (value is >= 0 and <= 100) { _current.PlayerVolume = value; Save(); } }
    }

    /// <summary>上次倍速档位索引（对应 VideoPlayerHost 的 _rates 数组，当前 7 档）。</summary>
    public static int PlayerRateIndex
    {
        get => _current.PlayerRateIndex;
        // 上界按 0-6 钳制：_rates 数组是 7 档，配置被手改成更大值会在索引时越界
        set { if (value is >= 0 and <= 6) { _current.PlayerRateIndex = value; Save(); } }
    }

    /// <summary>上次画面比例模式：fit / fill / 169 / 43。</summary>
    public static string PlayerAspectMode
    {
        get => _current.PlayerAspectMode;
        set
        {
            // 只接受已知模式，避免配置文件里的脏值让 ApplyAspectMode 落到未定义分支
            if (value is "fit" or "fill" or "169" or "43")
            {
                _current.PlayerAspectMode = value;
                Save();
            }
        }
    }

    public static string AiProvider
    {
        get => _current.AiProvider;
        set { _current.AiProvider = value; Save(); }
    }

    public static string? AiApiKey
    {
        get => _current.AiApiKey;
        set { _current.AiApiKey = value; Save(); }
    }

    public static string AiApiEndpoint
    {
        get => _current.AiApiEndpoint;
        set { _current.AiApiEndpoint = value; Save(); }
    }

    public static string AiModel
    {
        get => _current.AiModel;
        set { _current.AiModel = value; Save(); }
    }

    public static bool FolderMonitorEnabled
    {
        get => _current.FolderMonitorEnabled;
        set { _current.FolderMonitorEnabled = value; Save(); }
    }

    /// <summary>是否启用“定时同步在线信息”（按豆瓣/TMDB 外部 ID 刷新元数据）</summary>
    public static bool MetadataAutoSyncEnabled
    {
        get => _current.MetadataAutoSyncEnabled;
        set { _current.MetadataAutoSyncEnabled = value; Save(); }
    }

    /// <summary>定时同步间隔（小时），默认 24</summary>
    public static int MetadataAutoSyncIntervalHours
    {
        get => _current.MetadataAutoSyncIntervalHours;
        set { _current.MetadataAutoSyncIntervalHours = value; Save(); }
    }

    /// <summary>上映提醒：把"想看"清单与豆瓣正在热映/即将上映匹配，命中时在首页提示</summary>
    public static bool ReleaseReminderEnabled
    {
        get => _current.ReleaseReminderEnabled;
        set { _current.ReleaseReminderEnabled = value; Save(); }
    }

    /// <summary>上映提醒范围：true 同时提醒"正在热映"，false 仅提醒"即将上映"</summary>
    public static bool ReleaseReminderIncludeNowPlaying
    {
        get => _current.ReleaseReminderIncludeNowPlaying;
        set { _current.ReleaseReminderIncludeNowPlaying = value; Save(); }
    }

    public static List<string> MonitoredFolders
    {
        get => _current.MonitoredFolders;
        set { _current.MonitoredFolders = value; Save(); }
    }

    private static readonly object _deletedLock = new();

    /// <summary>已删除的电影文件路径（防止重新导入）</summary>
    public static HashSet<string> DeletedFilePaths
    {
        get => _current.DeletedFilePaths;
        set { _current.DeletedFilePaths = value; Save(); }
    }

    /// <summary>记录已删除的文件路径，防止重新导入（线程安全：后台导入线程与 FolderWatcher 监控线程可能并发读写）</summary>
    public static void MarkFileDeleted(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        lock (_deletedLock)
        {
            if (_current.DeletedFilePaths.Add(filePath))
                Save();
        }
    }

    /// <summary>线程安全地判断文件是否已被删除（防止重复导入）</summary>
    public static bool IsFileDeleted(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return false;
        lock (_deletedLock)
            return _current.DeletedFilePaths.Contains(filePath);
    }

    /// <summary>从黑名单移除（用户手动导入时调用）。线程安全并落盘——旧实现直接 Remove 不落盘，移除后下次扫描仍会被当黑名单。</summary>
    public static void UnmarkFileDeleted(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        lock (_deletedLock)
        {
            if (_current.DeletedFilePaths.Remove(filePath))
                Save();
        }
    }

    /// <summary>返回当前黑名单的快照，枚举安全（避免遍历时被后台线程修改抛 InvalidOperationException）</summary>
    public static List<string> GetDeletedFilePathsSnapshot()
    {
        lock (_deletedLock)
            return _current.DeletedFilePaths.ToList();
    }

    /// <summary>手动保存设置（用于直接修改集合后）</summary>
    public static void SaveSettings() => Save();

    static AppSettings() => Load();

    private static void Load()
    {
        // 自动从旧版迁移设置
        MigrateFromOldVersion();
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                _current = JsonSerializer.Deserialize<SettingsData>(json) ?? new();
                // 旧版把 Dark / Light 写进 SkinName；只读时归一化会让设置页每次显示默认皮肤，
                // 但配置文件里仍是旧值。这里一次性回写，完成真实迁移（皮肤与固定浅色一并归一）。
                var normalized = NormalizeSkinName(_current.SkinName);
                var needsSave = normalized != _current.SkinName || _current.Theme != AppThemeMode.Light;
                _current.SkinName = normalized;
                _current.Theme = AppThemeMode.Light;
                if (needsSave)
                    Save();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "加载设置失败，已回退到默认值");
            _current = new();
        }
    }

    private static void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_current));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "保存设置失败");
        }
    }

    /// <summary>从旧版 MovieManager 自动迁移设置文件</summary>
    private static void MigrateFromOldVersion()
    {
        try
        {
            if (File.Exists(SettingsPath)) return;
            if (!File.Exists(OldSettingsPath)) return;
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.Copy(OldSettingsPath, SettingsPath, overwrite: false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "迁移旧版设置失败");
        }
    }

    private class SettingsData
    {
        public AppThemeMode Theme { get; set; } = AppThemeMode.Light;
        public string SkinName { get; set; } = DefaultSkinName;
        public string? TmdbApiKey { get; set; }
        public string? HttpProxy { get; set; }
        public string? DoubanCookie { get; set; }
        public string? OmdbApiKey { get; set; }
        public string Language { get; set; } = "zh-CN";
        public int BackupIntervalDays { get; set; } = 7;
        public int MaxBackupCount { get; set; } = 10;

        // 播放器偏好（后加字段，缺省值即旧行为：80 / 1.0x / fit）
        public int PlayerVolume { get; set; } = 80;
        public int PlayerRateIndex { get; set; } = 2;
        public string PlayerAspectMode { get; set; } = "fit";
        public string AiProvider { get; set; } = "";
        public string? AiApiKey { get; set; }
        public string AiApiEndpoint { get; set; } = "https://api.openai.com/v1";
        public string AiModel { get; set; } = "gpt-4o-mini";
        public bool FolderMonitorEnabled { get; set; } = false;
        public bool MetadataAutoSyncEnabled { get; set; } = false;
        public int MetadataAutoSyncIntervalHours { get; set; } = 24;
        public bool ReleaseReminderEnabled { get; set; } = true;
        public bool ReleaseReminderIncludeNowPlaying { get; set; } = true;
        public List<string> MonitoredFolders { get; set; } = new();
        public HashSet<string> DeletedFilePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>主题模式</summary>
public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2
}

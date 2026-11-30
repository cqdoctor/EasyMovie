using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public static AppThemeMode Theme
    {
        get => _current.Theme;
        set { _current.Theme = value; Save(); }
    }

    /// <summary>只改内存里的主题、不落盘。诊断开关（--ui-shot）临时切主题用，避免污染用户的 settings.json。</summary>
    public static void SetThemeInMemory(AppThemeMode mode) => _current.Theme = mode;

    /// <summary>自定义主色（#RRGGBB）。null / 空串表示使用当前皮肤预设主色。</summary>
    public static string? CustomPrimaryHex
    {
        get => _current.CustomPrimaryHex;
        set
        {
            var normalized = NormalizeHex(value);
            if (normalized == _current.CustomPrimaryHex) return;
            _current.CustomPrimaryHex = normalized;
            Save();
        }
    }

    /// <summary>只改内存里的自定义主色，不落盘（诊断开关用）。</summary>
    public static void SetCustomPrimaryInMemory(string? hex) => _current.CustomPrimaryHex = NormalizeHex(hex);

    /// <summary>进入影片详情/播放时，是否用该片海报主色临时驱动界面主题。</summary>
    public static bool PosterAccentEnabled
    {
        get => _current.PosterAccentEnabled;
        set
        {
            if (_current.PosterAccentEnabled == value) return;
            _current.PosterAccentEnabled = value;
            Save();
        }
    }

    public static void SetPosterAccentEnabledInMemory(bool enabled) => _current.PosterAccentEnabled = enabled;

    /// <summary>把输入规整为 #RRGGBB；非法输入返回 null。拒绝命名色/3 位缩写，避免半截 HEX 被当合法色。</summary>
    public static string? NormalizeHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length != 7) return null;
        for (var i = 1; i < s.Length; i++)
            if (!Uri.IsHexDigit(s[i])) return null;
        return s.ToUpperInvariant();
    }

    /// <summary>当前是否为深色主题（考虑系统主题）</summary>
    public static bool IsDarkTheme => _current.Theme switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => _systemThemeDetector()
    };

    /// <summary>
    /// 系统主题（Theme=System 时）的深色判定委托。
    /// 默认按夜间时间回退；Windows 客户端应在启动时通过 <see cref="SetSystemThemeDetector"/> 注入读取系统注册表的实现，
    /// 从而实现"跟随 Windows 深浅色"。
    /// </summary>
    private static Func<bool> _systemThemeDetector = IsNightTime;

    /// <summary>注入系统主题检测器（Windows 客户端注入真实系统主题读取；传 null 忽略）。</summary>
    public static void SetSystemThemeDetector(Func<bool> detector)
    {
        if (detector != null) _systemThemeDetector = detector;
    }

    /// <summary>根据时间判断是否为夜间（18:00-06:00 为夜间，使用深色主题）。作为系统主题检测的默认回退。</summary>
    public static bool IsNightTime()
    {
        var hour = DateTime.Now.Hour;
        return hour >= 18 || hour < 6;
    }

    public static string SkinName
    {
        get => _current.SkinName;
        set { _current.SkinName = value; Save(); }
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

    // ── 主题 JSON 导入导出（P3）──
    // 只走外观字段：绝不把 API Key / Cookie / 代理写进可分享文件。
    private static readonly JsonSerializerOptions ThemeJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>导出当前外观设置的快照。</summary>
    public static ThemeProfile ExportTheme() => new()
    {
        Version = ThemeProfile.CurrentVersion,
        Theme = _current.Theme,
        SkinName = _current.SkinName,
        CustomPrimaryHex = _current.CustomPrimaryHex,
        PosterAccentEnabled = _current.PosterAccentEnabled
    };

    public static string SerializeTheme(ThemeProfile profile) => JsonSerializer.Serialize(profile, ThemeJsonOptions);

    /// <summary>
    /// 反序列化并校验主题文件。返回 false 时 profile 为 null、error 给出可读原因。
    /// 校验失败必须是整份拒绝，绝不能"应用一半"把用户当前外观改花。
    /// </summary>
    public static bool TryDeserializeTheme(string json, out ThemeProfile? profile, out string error, IEnumerable<string>? knownSkins = null)
    {
        profile = null;
        error = "";
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "主题文件为空";
            return false;
        }
        try
        {
            profile = JsonSerializer.Deserialize<ThemeProfile>(json, ThemeJsonOptions);
            if (profile == null)
            {
                error = "主题文件内容无效";
                return false;
            }
            if (ValidateThemeProfile(profile, knownSkins, out error)) return true;
            // 校验失败必须连 out 参数一起清空：调用方万一忽略返回值，也不能拿到未校验的脏对象。
            profile = null;
            return false;
        }
        catch (JsonException ex)
        {
            profile = null;
            error = "主题文件不是合法 JSON：" + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 校验并应用主题文件。knownSkins 为当前客户端皮肤目录中的名字集合（null 时不校验皮肤名，供纯 Core 测试用）。
    /// 校验通过才写内存并落盘；非法值一律整份拒绝。
    /// persist=false 只改内存，供诊断/守卫还原现场用，不碰用户的 settings.json。
    /// </summary>
    public static bool TryApplyTheme(ThemeProfile profile, IEnumerable<string>? knownSkins, out string error, bool persist = true)
    {
        if (!ValidateThemeProfile(profile, knownSkins, out error)) return false;

        _current.Theme = profile.Theme;
        _current.SkinName = profile.SkinName.Trim();
        _current.CustomPrimaryHex = NormalizeHex(profile.CustomPrimaryHex);
        _current.PosterAccentEnabled = profile.PosterAccentEnabled;
        if (persist) Save();
        return true;
    }

    private static bool ValidateThemeProfile(ThemeProfile profile, IEnumerable<string>? knownSkins, out string error)
    {
        error = "";
        if (profile.Version != ThemeProfile.CurrentVersion)
        {
            error = $"不支持的主题版本 {profile.Version}（当前支持 {ThemeProfile.CurrentVersion}）";
            return false;
        }
        if (!Enum.IsDefined(profile.Theme))
        {
            error = "主题模式不合法";
            return false;
        }
        if (string.IsNullOrWhiteSpace(profile.SkinName))
        {
            error = "皮肤名为空";
            return false;
        }
        if (knownSkins != null &&
            !knownSkins.Contains(profile.SkinName.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            error = $"主题引用了不存在的皮肤「{profile.SkinName}」";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(profile.CustomPrimaryHex) &&
            NormalizeHex(profile.CustomPrimaryHex) == null)
        {
            error = $"自定义主色 HEX 不合法：{profile.CustomPrimaryHex}";
            return false;
        }
        return true;
    }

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
        public AppThemeMode Theme { get; set; } = AppThemeMode.System;
        public string SkinName { get; set; } = "";
        public string? CustomPrimaryHex { get; set; }
        public bool PosterAccentEnabled { get; set; } = true;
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

/// <summary>
/// 可分享的主题配置。只包含外观字段——API Key、Cookie、代理、路径等敏感/环境相关设置一律不进这个文件。
/// </summary>
public sealed class ThemeProfile
{
    public const int CurrentVersion = 1;

    /// <summary>格式版本，以后加字段时用来拒绝/迁移旧文件。</summary>
    public int Version { get; set; } = CurrentVersion;

    public AppThemeMode Theme { get; set; } = AppThemeMode.System;

    public string SkinName { get; set; } = "";

    /// <summary>#RRGGBB；null = 用皮肤预设。</summary>
    public string? CustomPrimaryHex { get; set; }

    public bool PosterAccentEnabled { get; set; } = true;
}

/// <summary>主题模式</summary>
public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2
}

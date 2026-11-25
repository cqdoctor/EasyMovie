using System;
using System.Collections.Generic;
using System.Windows;

namespace EasyMovie.Client;

/// <summary>
/// 多语言管理器，负责加载和切换语言资源字典
/// </summary>
public static class LanguageManager
{
    private const string LanguageDictPrefix = "Strings/Strings.";

    /// <summary>已记录过解析失败的键，避免每次取词都重复写日志（同一进程内一个键只报一次）。</summary>
    private static readonly HashSet<string> _failedKeys = new(StringComparer.Ordinal);

    /// <summary>当前语言</summary>
    public static string CurrentLanguage => AppSettings.Language;

    /// <summary>初始化语言，在 App.Startup 中调用</summary>
    public static void Initialize()
    {
        ApplyLanguage(AppSettings.Language);
    }

    /// <summary>切换语言</summary>
    public static void SetLanguage(string lang)
    {
        if (lang == AppSettings.Language) return;
        AppSettings.Language = lang;
        ApplyLanguage(lang);
    }

    /// <summary>应用语言资源字典</summary>
    private static void ApplyLanguage(string lang)
    {
        var app = Application.Current;
        if (app == null) return;

        // 移除旧的语言字典
        for (int i = app.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var dict = app.Resources.MergedDictionaries[i];
            if (dict.Source != null && dict.Source.OriginalString.Contains("Strings/Strings."))
            {
                app.Resources.MergedDictionaries.RemoveAt(i);
            }
        }

        // 加载新的语言字典
        var newDict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/{LanguageDictPrefix}{lang}.xaml", UriKind.Absolute)
        };
        app.Resources.MergedDictionaries.Add(newDict);

        ValidateDictionary(newDict, lang);
    }

    /// <summary>
    /// 启动期把语言字典的每个条目都实例化一次，并记录无法创建的条目。
    ///
    /// 为什么必须做（2026-11-25 崩溃固化）：
    /// 资源字典是**延迟**加载的——某个键第一次被取用时才解析它的 XAML 节点来创建对象。
    /// 如果该节点本身不合法（典型：<c>&lt;sys:String&gt; &lt;/sys:String&gt;</c> 这种纯空白内容，
    /// XAML 会把它折叠成 null），失败点是**任意一次取词调用**，栈会落在
    /// <c>System.DefaultBinder.BindToMethod</c> 的 NullReferenceException 里，与调用方毫无关系，
    /// 排查成本极高（实测在 WatchCalendarView 首次取词时炸，看起来像日历页的 bug）。
    /// 这里改为启动即遍历：坏条目在日志里点名，同时把全部条目预热，后续取词不再触发 XAML 解析。
    /// </summary>
    private static void ValidateDictionary(ResourceDictionary dict, string lang)
    {
        int total = 0, bad = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<string> keys;
        try
        {
            keys = new List<string>(dict.Keys.Count);
            foreach (var k in dict.Keys)
                if (k is string s) keys.Add(s);
        }
        catch (Exception ex)
        {
            App.LogStartup($"[语言] 字典 {lang} 枚举失败: {Describe(ex)}");
            return;
        }

        foreach (var key in keys)
        {
            total++;
            try
            {
                _ = dict[key];
            }
            catch (Exception ex)
            {
                bad++;
                App.LogStartup($"[语言] 资源条目无法创建 key={key} lang={lang}: {Describe(ex)}");
            }
        }

        App.LogStartup($"[语言] 校验完成 lang={lang} 条目={total} 失败={bad} 耗时={sw.ElapsedMilliseconds}ms");
        if (bad > 0)
            Serilog.Log.Warning("语言资源 {Lang} 有 {Bad} 个条目无法创建，见 startup.log", lang, bad);
    }

    private static string Describe(Exception ex)
        => ex is System.Reflection.TargetInvocationException && ex.InnerException != null
            ? $"{ex.GetType().Name}(inner {ex.InnerException.GetType().Name}: {ex.InnerException.Message})"
            : $"{ex.GetType().Name}: {ex.Message}";

    /// <summary>获取当前语言的字符串资源</summary>
    public static string GetString(string key)
    {
        try
        {
            if (Application.Current.TryFindResource(key) is string value)
                return value;
            return key;
        }
        catch (Exception ex)
        {
            // 取词失败不能拖垮界面：一个坏条目只应表现为"这个词显示成键名"，不是崩溃。
            // 真正的修法在语言文件里（见 ValidateDictionary 注释），这里只保证不炸。
            if (_failedKeys.Add(key))
                App.LogStartup($"[语言] 取词失败 key={key}: {Describe(ex)}");
            return key;
        }
    }
}

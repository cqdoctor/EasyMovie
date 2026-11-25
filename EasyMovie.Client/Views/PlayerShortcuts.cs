using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using Serilog;

namespace EasyMovie.Client.Views;

/// <summary>
/// 播放器快捷键：内置默认绑定，可持久化到 AppData/EasyMovie/shortcuts.json 并由用户重绑。
/// 结构性快捷键（Esc 退出/全屏、F 全屏、←→ 快退快进）固定不变，不在此表内。
/// </summary>
public static class PlayerShortcuts
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EasyMovie", "shortcuts.json");

    public enum PlayerAction
    {
        TogglePlay, Snapshot, CycleRate, SubtitleDelayMinus, SubtitleDelayPlus,
        VolumeUp, VolumeDown, Mute, StepFrame, Info, Picture, AbA, AbB, AbClear, AspectCycle
    }

    private static readonly Dictionary<PlayerAction, Key> Defaults = new()
    {
        [PlayerAction.TogglePlay] = Key.Space,
        [PlayerAction.Snapshot] = Key.S,
        [PlayerAction.CycleRate] = Key.C,
        [PlayerAction.SubtitleDelayMinus] = Key.OemComma,
        [PlayerAction.SubtitleDelayPlus] = Key.OemPeriod,
        [PlayerAction.VolumeUp] = Key.Up,
        [PlayerAction.VolumeDown] = Key.Down,
        [PlayerAction.Mute] = Key.M,
        [PlayerAction.StepFrame] = Key.E,
        [PlayerAction.Info] = Key.I,
        [PlayerAction.Picture] = Key.P,
        [PlayerAction.AbA] = Key.B,
        [PlayerAction.AbB] = Key.N,
        [PlayerAction.AbClear] = Key.R,
        [PlayerAction.AspectCycle] = Key.A,
    };

    public static Dictionary<PlayerAction, Key> Current { get; private set; } = new(Defaults);

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<PlayerAction, Key>>(json);
                if (loaded != null)
                {
                    Current = new Dictionary<PlayerAction, Key>(Defaults);
                    foreach (var kv in loaded) Current[kv.Key] = kv.Value;
                }
            }
        }
        catch (Exception ex)
        {
            // 读不出来就全量回退默认键位，用户会以为"我改的快捷键丢了"，必须留痕
            Log.Warning(ex, "读取快捷键配置失败，回退默认键位: {Path}", FilePath);
        }
    }

    public static void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (dir != null) Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            // 存不下 = 改完的键位下次启动就丢，属用户可见的数据丢失
            Log.Warning(ex, "保存快捷键配置失败: {Path}", FilePath);
        }
    }

    public static Dictionary<Key, PlayerAction> BuildKeyMap()
    {
        var m = new Dictionary<Key, PlayerAction>();
        foreach (var kv in Current) m[kv.Value] = kv.Key;
        return m;
    }

    public static string ActionLabel(PlayerAction a) => a switch
    {
        PlayerAction.TogglePlay => LanguageManager.GetString("Act_TogglePlay"),
        PlayerAction.Snapshot => LanguageManager.GetString("Act_Snapshot"),
        PlayerAction.CycleRate => LanguageManager.GetString("Act_CycleRate"),
        PlayerAction.SubtitleDelayMinus => LanguageManager.GetString("Act_SubDelayMinus"),
        PlayerAction.SubtitleDelayPlus => LanguageManager.GetString("Act_SubDelayPlus"),
        PlayerAction.VolumeUp => LanguageManager.GetString("Act_VolumeUp"),
        PlayerAction.VolumeDown => LanguageManager.GetString("Act_VolumeDown"),
        PlayerAction.Mute => LanguageManager.GetString("Act_Mute"),
        PlayerAction.StepFrame => LanguageManager.GetString("Act_StepFrame"),
        PlayerAction.Info => LanguageManager.GetString("Player_CodecInfo"),
        PlayerAction.Picture => LanguageManager.GetString("Player_Enhance"),
        PlayerAction.AbA => LanguageManager.GetString("Player_SetA"),
        PlayerAction.AbB => LanguageManager.GetString("Player_SetB"),
        PlayerAction.AbClear => LanguageManager.GetString("Player_ClearAb"),
        PlayerAction.AspectCycle => LanguageManager.GetString("Act_AspectCycle"),
        _ => a.ToString()
    };

    public static string KeyLabel(Key k) => k switch
    {
        Key.Space => LanguageManager.GetString("Key_Space"),
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Left => "←",
        Key.Right => "→",
        Key.Escape => "Esc",
        _ => k.ToString()
    };
}

using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using EasyMovie.Core.Models;
using EasyMovie.Core.Services;
using EasyMovie.Data;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

using Serilog;

namespace EasyMovie.Client.Views;

public partial class VideoPlayerHost : UserControl
{
    // LibVLC 原生核心由 LibVlcProvider 统一持有（引用计数），本实例只持有一份「租约」：
    // 播放开始时取得、播放结束/卸载时释放。核心本身在最后一个使用者释放后才销毁，
    // 因此多个 VideoPlayerHost 实例、以及播放中切换解码器都不会互相踩踏或泄漏。
    private LibVlcProvider.LibVlcLease? _vlcLease;
    private MediaPlayer? _mediaPlayer;
    private Movie? _movie;
    private bool _isSeeking;
    private bool _isPlaying;
    // 单次播放会话的完成幂等闸门：TimeChanged 的 90% 判定与 EndReached 先后到达时只落库一次。
    private readonly WatchCompletionTracker _completionTracker = new();
    private bool _isFullscreen;
    // 播放区现在是 RootGrid 的直接子元素（不再嵌在有 Padding 的 ContentBorder 里），因此无需负 Margin 抵消
    private Thickness _normalMargin = new(0);
    private WindowState _previousWindowState = WindowState.Normal;
    private double _previousLeft, _previousTop, _previousWidth, _previousHeight;
    private CancellationTokenSource? _hideCts;
    private readonly DispatcherTimer _cursorTimer;
    private PlayerOverlayWindow? _overlay;

    // 直接读系统光标坐标（GetCursorPos），绕过 WPF 的 Mouse.GetPosition 在 HwndHost 上方不更新的坑：
    // 鼠标位于视频子窗口上方时，WPF 收不到鼠标消息，GetPosition 会“冻结”，导致轮询检测不到移动、
    // 控制栏不再弹出。GetCursorPos 始终反映真实光标位置。
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left, top, right, bottom;
        public int Width => right - left;
        public int Height => bottom - top;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private const int GWL_STYLE = -16;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_MINIMIZEBOX = 0x00020000;

    private POINT _lastOsCursor;
    private int _previousStyle;
    private RECT _previousRect;
    private System.Windows.Media.Brush? _previousBackground;

    // 可重绑的快捷键映射（Key -> Action），由 PlayerShortcuts 持久化
    private Dictionary<Key, PlayerShortcuts.PlayerAction> _keyMap = new();

    public event EventHandler? Closed;

    public VideoPlayerHost()
    {
        InitializeComponent();

        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _cursorTimer.Tick += CursorTimer_Tick;

        // ⚠️ 关键：LibVLC 核心（Core.Initialize + new LibVLC）加载原生 VLC + 数百个插件模块，
        // 实测首次约数十秒。此处【绝不能】在构造期同步初始化，否则 MainWindow.InitializeComponent
        // 构造 VideoPlayerHost 时会把这段重活卡在 UI 线程，导致启动闪屏长时间不消失。
        // 改为懒加载：仅在用户真正打开影片（StartPlayback）时才初始化（见 EnsureLibVLC）。
        // 载入用户快捷键（仅首次构造时）
        PlayerShortcuts.Load();
        _keyMap = PlayerShortcuts.BuildKeyMap();
    }

    #region 覆盖窗口（独立透明顶级窗口，承载控件 + 画面点击）

    private void EnsureOverlay()
    {
        if (_overlay != null) return;
        var owner = Window.GetWindow(this);
        _overlay = new PlayerOverlayWindow(this)
        {
            Owner = owner,
            WindowState = WindowState.Normal
        };
        _overlay.Show();
        SyncOverlay();
    }

    /// <summary>把透明覆盖窗口精确贴合到视频显示区。处理 DPI 缩放并防御布局未就绪导致的 0 尺寸。</summary>
    private void SyncOverlay()
    {
        if (_overlay == null) return;
        if (ActualWidth <= 1 || ActualHeight <= 1)
        {
            Dispatcher.BeginInvoke(SyncOverlay, DispatcherPriority.Render);
            return;
        }

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget == null) return;

        var toDip = source.CompositionTarget.TransformFromDevice;

        // 全屏：直接按显示器矩形贴合，不依赖 WPF 布局尺寸。
        // 之前依赖 ActualWidth/Height，进入全屏瞬间布局尚未刷新（读到的还是内容区的旧尺寸），
        // 覆盖窗口就比屏幕矮一截 → 底部控制栏悬在屏幕中间而不是最底部。
        if (_isFullscreen && Window.GetWindow(this) is Window fw)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fw).Handle;
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi))
            {
                _overlay.Left = mi.rcMonitor.left * toDip.M11;
                _overlay.Top = mi.rcMonitor.top * toDip.M22;
                _overlay.Width = mi.rcMonitor.Width * toDip.M11;
                _overlay.Height = mi.rcMonitor.Height * toDip.M22;
                return;
            }
        }

        // PointToScreen 返回物理像素；Window.Left/Top/Width/Height 是 DIP，需转换。
        var topLeft = PointToScreen(new Point(0, 0));
        _overlay.Left = topLeft.X * toDip.M11;
        _overlay.Top = topLeft.Y * toDip.M22;
        _overlay.Width = ActualWidth;
        _overlay.Height = ActualHeight;
    }

    #endregion

    private void CursorTimer_Tick(object? sender, EventArgs e)
    {
        if (!GetCursorPos(out POINT p)) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var topLeft = PointToScreen(new Point(0, 0));
        var x = (p.X / dpi.DpiScaleX) - topLeft.X;
        var y = (p.Y / dpi.DpiScaleY) - topLeft.Y;

        var over = x >= 0 && y >= 0 && x <= ActualWidth && y <= ActualHeight;
        var moved = p.X != _lastOsCursor.X || p.Y != _lastOsCursor.Y;
        _lastOsCursor = p;

        if (over && moved)
        {
            ShowControls();
        }
    }

    // 宽高比模式：fit=原始比例(不变形，有信箱，默认)、fill=铺满(等比裁剪，不变形、无信箱)、169=16:9、43=4:3
    private string _aspectMode = "fit";

    // 倍速档位（与 CycleRate 配合循环）
    private static readonly double[] _rates = { 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0 };
    private int _rateIndex = 2; // 默认 1.0x
    private long _subtitleDelay; // 字幕延迟，单位微秒
    private long _audioDelay;    // 音画同步延迟，单位微秒

    // 跨电影记忆的播放偏好。
    // 以前这三个是纯 static 内存字段，只在同一进程内沿用，**重启即归默认**；
    // 现在以 AppSettings（settings.json）为准，static 仅作同进程缓存。
    // 写入点：SetVolume / SetRateIndex / CycleAspectMode。
    private static readonly string[] _videoExts = { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm", ".vob" };

    // 三者默认值与 AppSettings 内的字段缺省值保持一致（80 / 1.0x / fit）
    private static int _lastVolume = ReadPref(80, v => AppSettings.PlayerVolume = v, () => AppSettings.PlayerVolume);
    private static int _lastRateIndex = ReadPref(2, v => AppSettings.PlayerRateIndex = v, () => AppSettings.PlayerRateIndex);
    private static string _lastAspectMode = ReadPref("fit", v => AppSettings.PlayerAspectMode = v, () => AppSettings.PlayerAspectMode);

    /// <summary>
    /// 读播放偏好：取持久化设置，非法/缺失时回退到默认并补写回设置。
    /// 首次升级后配置缺字段时也能自动落一份合法默认，不会每次读空。
    /// </summary>
    private static T ReadPref<T>(T fallback, Action<T> persist, Func<T> read) where T : notnull
    {
        try
        {
            var v = read();
            if (v is not null) return v;
        }
        catch
        {
            // 配置文件损坏 / 字段类型不符：降级到默认，不让播放器起不来
        }
        try { persist(fallback); } catch { }
        return fallback;
    }

    /// <summary>读取视频原始尺寸（播放后才有效）。</summary>
    private bool TryGetVideoSize(out int w, out int h)
    {
        w = h = 0;
        if (_mediaPlayer == null) return false;
        uint px = 0, py = 0;
        try
        {
            if (_mediaPlayer.Size(0, ref px, ref py) && px > 0 && py > 0)
            {
                w = (int)px; h = (int)py;
                return true;
            }
        }
        // 媒体尚未解析完成时 Size() 会抛，属预期中间态；调用方按 false 走默认宽高比
        catch { }
        return false;
    }

    /// <summary>循环切换宽高比模式，返回当前模式的中文名（供覆盖窗提示）。</summary>
    public string CycleAspectMode()
    {
        _aspectMode = _aspectMode switch
        {
            "fit" => "fill",
            "fill" => "169",
            "169" => "43",
            _ => "fit"
        };
        _lastAspectMode = _aspectMode;
        // 落盘：让下次启动沿用同一画面比例（AppSettings 内部只接受 fit/fill/169/43）
        AppSettings.PlayerAspectMode = _aspectMode;
        ApplyAspectMode();
        _overlay?.SetAspectDisplay(AspectModeShortLabel(_aspectMode));
        return AspectModeLabel(_aspectMode);
    }

    public static string AspectModeLabel(string mode) => mode switch
    {
        "fill" => LanguageManager.GetString("Player_AspectFill"),
        "169" => "16:9",
        "43" => "4:3",
        _ => LanguageManager.GetString("Player_AspectOriginalFull")
    };

    /// <summary>控制栏按钮上常驻显示的短标签（让用户随时看到当前处于哪个比例）。</summary>
    public static string AspectModeShortLabel(string mode) => mode switch
    {
        "fill" => LanguageManager.GetString("Player_AspectFill"),
        "169" => "16:9",
        "43" => "4:3",
        _ => LanguageManager.GetString("Player_AspectOriginal")
    };

    /// <summary>自测用：进入/退出全屏（供 --selftest 自动化截图验证）。</summary>
    public void EnterFullscreenForTest() => ToggleFullscreen();

    /// <summary>把 VideoView 调整为目标宽高比并居中（targetAspect=null 时填满整个播放区）。
    /// 返回 VideoView 的实际宽高。信箱区域落在 VideoView 之外的 VideoPlayerHost 黑底上（显示黑色），
    /// 从而绕开 VideoView 内部 static 窗口信箱露白的问题。</summary>
    private (double w, double h) LayoutVideoView(double? targetAspect)
    {
        if (targetAspect == null)
        {
            // 填满播放区
            VideoView.Width = double.NaN;
            VideoView.Height = double.NaN;
            VideoView.HorizontalAlignment = HorizontalAlignment.Stretch;
            VideoView.VerticalAlignment = VerticalAlignment.Stretch;
            return (ActualWidth, ActualHeight);
        }
        double aspect = targetAspect.Value;
        double hostAspect = ActualWidth / ActualHeight;
        double w, h;
        if (hostAspect > aspect) { h = ActualHeight; w = h * aspect; }
        else { w = ActualWidth; h = w / aspect; }
        VideoView.Width = w;
        VideoView.Height = h;
        VideoView.HorizontalAlignment = HorizontalAlignment.Center;
        VideoView.VerticalAlignment = VerticalAlignment.Center;
        return (w, h);
    }

    private void ApplyAspectMode()
    {
        if (_mediaPlayer == null || ActualWidth <= 1 || ActualHeight <= 1) return;

        if (_aspectMode == "fit")
        {
            // 原始比例：VideoView 缩到视频比例并居中，VLC BestFit 填满它 → 完整画面、不变形，
            // 信箱在 VideoView 外的黑底上（黑色）。
            double? videoAspect = TryGetVideoSize(out int vw, out int vh) ? vw / (double)vh : null;
            LayoutVideoView(videoAspect);
            _mediaPlayer.Scale = 0;
            _mediaPlayer.AspectRatio = null;
            return;
        }

        // fill / 16:9 / 4:3：把 VideoView 布局到目标比例，再等比裁剪视频填满它 → 无信箱。
        double? target = _aspectMode switch
        {
            "169" => 16.0 / 9,
            "43" => 4.0 / 3,
            _ => (double?)null // fill：填满播放区
        };
        var (viewW, viewH) = LayoutVideoView(target);
        if (TryGetVideoSize(out int vw2, out int vh2) && vw2 > 0 && vh2 > 0)
        {
            _mediaPlayer.AspectRatio = null;
            _mediaPlayer.Scale = (float)Math.Max(viewW / vw2, viewH / vh2);
        }
    }

    private void ShowControls()
    {
        _overlay?.ShowControls();

        _hideCts?.Cancel();
        _hideCts = new CancellationTokenSource();
        var token = _hideCts.Token;
        Task.Delay(3000, token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                Dispatcher.BeginInvoke(() => HideControls());
        }, token);
    }

    private void HideControls()
    {
        if (!_isPlaying) return;
        _overlay?.HideControls();
    }

    public void LoadMovie(Movie movie)
    {
        _movie = movie;
        EnsureOverlay();
        _overlay?.SetTitle(movie.Title);
        StartPlayback();
    }

    private void Host_Loaded(object sender, RoutedEventArgs e)
    {
        // 保存正常模式下的 Margin（ContentBorder.Padding=24 时 -24 抵消）。
        _normalMargin = Margin;

            // 跟随宿主尺寸/位置变化，保持覆盖窗口贴合；尺寸变化时重新布局 VideoView（所有比例模式都依赖播放区尺寸）
            this.SizeChanged += (s, ev) => { SyncOverlay(); ApplyAspectMode(); };
        if (Window.GetWindow(this) is Window w)
        {
            w.LocationChanged += (s, ev) => SyncOverlay();
            // 全屏/窗口缩放会改变主窗口尺寸，布局稳定后需重新贴合覆盖窗口
            // （否则全屏瞬间读到的还是旧尺寸，覆盖窗口偏上 → 返回栏溢出屏幕）
            w.SizeChanged += (s, ev) => SyncOverlay();
        }

        if (_movie != null && _mediaPlayer == null)
            StartPlayback();
    }

    /// <summary>
    /// 懒加载 LibVLC 核心（Core.Initialize + new LibVLC）。仅在用户真正打开影片时调用，
    /// 避免启动期同步构造 VideoPlayerHost 时把"加载 VLC 原生模块"这数十秒重活卡在 UI 线程、
    /// 拖垮启动闪屏。幂等：已有租约则直接返回同一核心。
    /// </summary>
    private LibVLC? EnsureLibVLC()
    {
        if (_vlcLease != null) return _vlcLease.LibVlc;
        try
        {
            _vlcLease = LibVlcProvider.Acquire();
            return _vlcLease.LibVlc;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "LibVLC 懒加载初始化失败");
            return null;
        }
    }

    private void StartPlayback()
    {
        if (_movie == null) return;

        // 新播放会话：允许本会话再次记录一次完成（上一会话的闸门在这里失效）。
        _completionTracker.Reset();

        Focus();
        EnsureOverlay();
        // 先释放上一次播放（含其租约），再按当前解码配置取核心：
        // 若刚在播放中切换过解码器，旧核心已退场，这里拿到的是按新模式新建的核心；
        // 旧核心的 MediaPlayer 已在上一步销毁，其租约释放后原生实例由引用计数回收。
        CleanupInner();
        var lib = EnsureLibVLC();
        if (lib == null) return;
        ClearThumbnails();
        GenerateThumbnails();

        try
        {
            _mediaPlayer = new MediaPlayer(lib);
            VideoView.MediaPlayer = _mediaPlayer;
            // 应用跨电影记忆的偏好
            _aspectMode = _lastAspectMode;
            _rateIndex = _lastRateIndex;
            // 播放器刚建出、音频输出未就绪时设音量会抛，属预期；下方 overlay 仍会显示目标音量
            try { _mediaPlayer.Volume = _lastVolume; } catch { }
            _overlay?.SetVolumeDisplay(_lastVolume);
            _overlay?.SetAspectDisplay(AspectModeShortLabel(_aspectMode));
            var media = new Media(lib, new Uri(_movie.FilePath!));
            ApplyExternalSubtitle(media);

            // 续播：用 :start-time 跳到记录处附近最近关键帧（稳定、不会像精确 seek 那样产生花屏）。
            // 不再在 Playing 事件里做精确 _mediaPlayer.Time 补 seek——那会重新触发解码花屏。
            if (_movie.PlaybackPosition > 0)
                media.AddOption($":start-time={(_movie.PlaybackPosition / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}");

            _mediaPlayer.Playing += (s, args) =>
            {
                // Playing 事件在 VLC 回调线程触发，仅更新状态/图标（BeginInvoke 回 UI 线程），
                // 绝不在该线程同步调用 Pause/Play，否则 VLC 内部死锁。
                _isPlaying = true;
                Dispatcher.BeginInvoke(() =>
                {
                    ApplyAspectMode();
                    ApplyRate();
                    _overlay?.SetPlaying(true);
                    // 视频原始尺寸在播放瞬间可能未就绪，延迟校正一次，确保布局/裁剪按真实比例生效
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    timer.Tick += (s2, e2) => { ApplyAspectMode(); timer.Stop(); };
                    timer.Start();
                });
            };
            _mediaPlayer.Paused += (s, args) =>
            {
                _isPlaying = false;
                Dispatcher.BeginInvoke(() => _overlay?.SetPlaying(false));
            };
            _mediaPlayer.Stopped += (s, args) =>
            {
                _isPlaying = false;
                Dispatcher.BeginInvoke(() => _overlay?.SetPlaying(false));
            };
            _mediaPlayer.EndReached += (s, args) =>
            {
                _isPlaying = false;
                // EndReached 一律视为完成（时长未知时的唯一可信信号）。
                ReportWatchCompletion(endReached: true);
                Dispatcher.BeginInvoke(() =>
                {
                    _overlay?.SetPlaying(false);
                    SavePosition(0);
                    PlayNext();
                });
            };
            _mediaPlayer.TimeChanged += (s, args) =>
            {
                // 只做纯逻辑判定；达到阈值才异步落库一次，不随每个回调写库。
                ReportWatchCompletion();
                if (!_isSeeking)
                    Dispatcher.BeginInvoke(UpdateSeekBar);
            };

            _cursorTimer.Start();

            if (_movie.PlaybackPosition > 0)
            {
                // 有续播进度：只准备媒体、不自动播放，弹出续播面板等用户决策。
                _mediaPlayer.Media = media;
                var ts = TimeSpan.FromMilliseconds(_movie.PlaybackPosition);
                _overlay?.ShowResume(ts);
            }
            else
            {
                _mediaPlayer.Play(media);
                ShowControls();
            }
        }
        catch (Exception ex)
        {
            AppMessageBox.ShowError(string.Format(LanguageManager.GetString("Player_PlayFailed"), ex.Message));
            Close();
        }
    }

    #region 宿主对外接口（供覆盖窗口调用）

    public void RequestTogglePlay() => TogglePlayPause();
    public void RequestFullscreen() => ToggleFullscreen();
    public void RequestBack() => SavePositionAndClose();
    public void RequestStop() => SavePositionAndClose();

    public void SetVolume(int v)
    {
        if (_mediaPlayer == null) return;
        _mediaPlayer.Volume = v;
        _lastVolume = v;
        // 落盘：音量是最常调的一项，重启后沿用免得每次重设（SetVolume 内部已做 0-100 越界丢弃）
        AppSettings.PlayerVolume = v;
        _overlay?.SetVolumeDisplay(v);
    }

    public void AdjustVolume(int delta)
    {
        if (_mediaPlayer == null) return;
        var v = Math.Clamp(_mediaPlayer.Volume + delta, 0, 200);
        SetVolume(v);
    }

    public void BeginSeek() => _isSeeking = true;
    public void EndSeek() => _isSeeking = false;

    public void SeekTo(long ms, bool fast = false)
    {
        if (_mediaPlayer == null) return;
        // LibVLC 3.x 的 set_time 是同步阻塞的：若直接在主线程调用，拖动松手后
        // UI 会被冻结直到 seek 完成（画面"过好久"才跳过去）。改为后台线程执行，
        // 主线程不阻塞；拖动过程传入 fast=true 仅定位最近关键帧，进一步提速。
        var mp = _mediaPlayer;
        _ = Task.Run(() =>
        {
            try
            {
                // LibVLCSharp 3.x 未暴露 fast-seek 标志，统一在后台线程执行同步 set_time，
                // 避免阻塞 UI 线程（拖动松手后无需再冻结等待 seek 完成）。
                mp.Time = ms;
            }
            catch (Exception ex)
            {
                LogDebug($"后台 seek 失败: {ex.Message}");
            }
        });
    }

    public long GetLength() => _mediaPlayer?.Length ?? 0;
    public long GetCurrentTime() => _mediaPlayer?.Time ?? 0;

    public void ResumeContinue()
    {
        _overlay?.HideResume();
        _mediaPlayer?.Play();
        ShowControls();
    }

    public void ResumeFromStart()
    {
        if (_movie == null || _mediaPlayer == null || _vlcLease == null) return;
        _overlay?.HideResume();
        _movie.PlaybackPosition = 0;
        SavePositionToDb(0);
        // 从头播：用不含 :start-time 的新媒体，避免仍跳到旧进度
        var fresh = new Media(_vlcLease.LibVlc, new Uri(_movie.FilePath!));
        ApplyExternalSubtitle(fresh);
        _mediaPlayer.Media = fresh;
            _mediaPlayer.Play();
            ShowControls();
        }

        // ===== P0 播放增强：对外接口（供覆盖窗口调用） =====
        public void RequestCycleRate() => CycleRate();
        public void RequestRatePanel() => ShowRatePanel();
        public void RequestSnapshot() => TakeSnapshot();
        public void RequestSubtitlePanel() => ShowSubtitlePanel();
        public void RequestAudioPanel() => ShowAudioPanel();

        // ===== P2 进阶：对外接口（供覆盖窗口调用） =====
        public void RequestStepFrame() => StepFrame();
        public void RequestSetAbA() => SetAbPointA();
        public void RequestSetAbB() => SetAbPointB();
        public void RequestClearAb() => ClearAb();
        public void RequestToggleMini() => ToggleMiniMode();
        public void RequestPicturePanel() => ShowPicturePanel();
        public void RequestInfoPanel() => ShowInfoPanel();
        public void RequestShortcutsPanel() => _overlay?.ShowShortcuts(GetShortcuts());

        /// <summary>切换解码模式：写入设置并让当前 LibVLC 核心「退场」，下次播放按新模式重建。
        /// 这里绝不直接 Dispose 核心：正在播放的 MediaPlayer（可能来自本实例或其它 VideoPlayerHost）
        /// 仍引用它，销毁会让播放崩溃。旧核心由 LibVlcProvider 的引用计数在最后一个使用者释放后回收，
        /// 因此播放中切换既不中断当前播放，也不会再泄漏一份原生 VLC 核心。</summary>
        public void RequestSetDecoder(DecoderSettings.Mode mode)
        {
            DecoderSettings.Set(mode);
            LibVlcProvider.InvalidateCurrent();
        }

        /// <summary>供覆盖窗口转发键盘事件（覆盖窗口获得焦点时也能响应快捷键）。</summary>
    public void HandleKey(Key key)
    {
        // 结构性快捷键固定不变
        if (key == Key.Escape)
        {
            if (_isFullscreen) ToggleFullscreen();
            else if (_isMini) ToggleMiniMode();
            else SavePositionAndClose();
            return;
        }
        if (key == Key.F) { ToggleFullscreen(); return; }

        // 固定快退/快进（方向键不纳入可重绑范围）
        if (key == Key.Left && _mediaPlayer != null)
        {
            _mediaPlayer.Time = Math.Max(0, _mediaPlayer.Time - 5000);
            return;
        }
        if (key == Key.Right && _mediaPlayer != null)
        {
            _mediaPlayer.Time = Math.Min(_mediaPlayer.Length, _mediaPlayer.Time + 5000);
            return;
        }

        if (_keyMap.TryGetValue(key, out var action))
            ExecuteAction(action);
    }

    private void ExecuteAction(PlayerShortcuts.PlayerAction action)
    {
        switch (action)
        {
            case PlayerShortcuts.PlayerAction.TogglePlay: RequestTogglePlay(); break;
            case PlayerShortcuts.PlayerAction.Snapshot: TakeSnapshot(); break;
            case PlayerShortcuts.PlayerAction.CycleRate: CycleRate(); break;
            case PlayerShortcuts.PlayerAction.SubtitleDelayMinus: AdjustSubtitleDelay(-500); break;
            case PlayerShortcuts.PlayerAction.SubtitleDelayPlus: AdjustSubtitleDelay(500); break;
            case PlayerShortcuts.PlayerAction.VolumeUp: SetVolume((int)Math.Min(200, _overlayVolume() + 5)); break;
            case PlayerShortcuts.PlayerAction.VolumeDown: SetVolume((int)Math.Max(0, _overlayVolume() - 5)); break;
            case PlayerShortcuts.PlayerAction.Mute: SetVolume(_overlayVolume() > 0 ? 0 : 80); break;
            case PlayerShortcuts.PlayerAction.StepFrame: StepFrame(); break;
            case PlayerShortcuts.PlayerAction.Info: ShowInfoPanel(); break;
            case PlayerShortcuts.PlayerAction.Picture: ShowPicturePanel(); break;
            case PlayerShortcuts.PlayerAction.AbA: SetAbPointA(); break;
            case PlayerShortcuts.PlayerAction.AbB: SetAbPointB(); break;
            case PlayerShortcuts.PlayerAction.AbClear: ClearAb(); break;
            case PlayerShortcuts.PlayerAction.AspectCycle: CycleAspectMode(); break;
        }
    }

    public Dictionary<PlayerShortcuts.PlayerAction, Key> GetShortcuts() => new(PlayerShortcuts.Current);

    public void SetShortcut(PlayerShortcuts.PlayerAction action, Key key)
    {
        PlayerShortcuts.Current[action] = key;
        PlayerShortcuts.Save();
        _keyMap = PlayerShortcuts.BuildKeyMap();
    }

    private int _overlayVolume() => (int)(_mediaPlayer?.Volume ?? 80);

    #endregion

    private void Host_Unloaded(object sender, RoutedEventArgs e)
    {
        Cleanup();
    }

    public void Cleanup()
    {
        _cursorTimer.Stop();
        SavePosition();
        CleanupInner();
        if (_overlay != null)
        {
            _overlay.Close();
            _overlay = null;
        }
    }

    private void CleanupInner()
    {
        VideoView.MediaPlayer = null;
        _mediaPlayer?.Stop();
        _mediaPlayer?.Dispose();
        _mediaPlayer = null;
        // 释放本实例的租约。若核心已因「播放中切换解码器」退场，这可能是最后一个使用者，
        // 原生实例在此刻销毁；否则核心保留给后续播放复用（不算泄漏）。
        _vlcLease?.Dispose();
        _vlcLease = null;
    }

    public void Close()
    {
        Cleanup();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSeekBar()
    {
        if (_mediaPlayer == null || _isSeeking || _mediaPlayer.Length <= 0) return;
        _overlay?.SetTime(_mediaPlayer.Time, _mediaPlayer.Length);
    }

    private DateTime _lastToggleUtc;
    private void TogglePlayPause()
    {
        if (_mediaPlayer == null) return;
        // 防抖：避免暂停/播放切换的竞态（VLC 的 Pause/Play 是异步处理，
        // 极快连点会让 IsPlaying 状态短暂失真，导致“点了播放却仍暂停”）。
        var now = DateTime.UtcNow;
        if ((now - _lastToggleUtc).TotalMilliseconds < 250) return;
        _lastToggleUtc = now;

        // 用本地维护的 _isPlaying 作为切换依据，而不是 _mediaPlayer.IsPlaying：
        // 后者在 Pause() 调用后的一段时间内仍可能返回 true，造成二次 Pause。
        if (_isPlaying)
        {
            _mediaPlayer.Pause();
            _isPlaying = false;
            _overlay?.SetPlaying(false);
        }
        else
        {
            _mediaPlayer.Play();
            _isPlaying = true;
            _overlay?.SetPlaying(true);
        }
    }

    private void LogDebug(string msg)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "debug.log"),
                $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
        catch { /* 故意留空：日志器自身的兜底，写不进去只能放弃（再记就会递归） */ }
    }

    /// <summary>播放区铺满整个 RootGrid（全屏/迷你模式用）。</summary>
    private void ApplyFullPlacement()
    {
        SetValue(Grid.ColumnProperty, 0);
        SetValue(Grid.ColumnSpanProperty, 2);
        SetValue(Grid.RowProperty, 0);
        SetValue(Grid.RowSpanProperty, 3);
    }

    /// <summary>播放区回到内容行 Row1/Col1（不跨状态栏行，避免视频 HWND 覆盖状态栏）。</summary>
    private void RestoreNormalPlacement()
    {
        SetValue(Grid.ColumnProperty, 1);
        SetValue(Grid.ColumnSpanProperty, 1);
        SetValue(Grid.RowProperty, 1);
        SetValue(Grid.RowSpanProperty, 1);
    }

    private void ToggleFullscreen()
    {
        try
        {
            var window = Window.GetWindow(this) as MainWindow;
        if (window == null) { LogDebug("ToggleFullscreen: window is null"); return; }
        // 过渡期间先隐藏视频 HWND 表面：窗口被 SetWindowPos 瞬间拉满而 VideoView 尺寸滞后，
        // 中间几帧视频会按旧/中间尺寸拉伸渲染（画面乱）。隐藏后底层 Host 为纯黑，
        // 等布局稳定、HWND 已是正确尺寸后再恢复显示，画面直接干净呈现。
        VideoView.Visibility = Visibility.Hidden;
        // 迷你模式下先恢复普通窗口，再进入全屏，避免两套几何状态冲突
        if (_isMini) ToggleMiniMode();

        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        LogDebug($"ToggleFullscreen enter, _isFullscreen={_isFullscreen}, hwnd=0x{hwnd:X}, window L={window.Left},T={window.Top},W={window.Width},H={window.Height},State={window.WindowState}");

        if (_isFullscreen)
        {
            window.TitleBarBorder.Visibility = Visibility.Visible;
            window.NavBorder.Visibility = Visibility.Visible;
            window.StatusBar.Visibility = Visibility.Visible;
            window.RootGrid.RowDefinitions[0].Height = new GridLength(32);
            window.RootGrid.RowDefinitions[2].Height = GridLength.Auto;

            var cb = window.ContentBorder;
            cb.SetValue(Grid.ColumnProperty, 1);
            cb.SetValue(Grid.ColumnSpanProperty, 1);
            cb.SetValue(Grid.RowProperty, 1);
            cb.SetValue(Grid.RowSpanProperty, 2);
            cb.CornerRadius = new CornerRadius(12, 0, 0, 0);
            cb.Padding = new Thickness(24);

            // 播放区退回内容行（Row1/Col1，不跨状态栏行）：
            // 视频是 HWND 子窗口，会盖住与之重叠的所有 WPF 元素，只能靠布局把它挡在状态栏之外。
            RestoreNormalPlacement();
            Margin = _normalMargin;
            if (_overlay != null) _overlay.Topmost = false;

            // 还原 Win32 样式与窗口几何
            SetWindowLong(hwnd, GWL_STYLE, _previousStyle);
            SetWindowPos(hwnd, HWND_TOP,
                _previousRect.left, _previousRect.top,
                _previousRect.Width, _previousRect.Height,
                SWP_SHOWWINDOW | SWP_FRAMECHANGED);

            // 还原主窗口背景（退出全屏恢复原色）
            if (_previousBackground != null)
                window.Background = _previousBackground;

            // 还原 WPF 属性
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            window.WindowState = WindowState.Normal;
            window.Left = _previousLeft;
            window.Top = _previousTop;
            window.Width = _previousWidth;
            window.Height = _previousHeight;
            window.WindowState = _previousWindowState;
            _overlay?.SetFullscreenIcon(false);
        }
        else
        {
            // 保存退出全屏前的窗口几何与 Win32 样式
            _previousWindowState = window.WindowState;
            _previousLeft = window.Left;
            _previousTop = window.Top;
            _previousWidth = window.Width;
            _previousHeight = window.Height;
            _previousStyle = GetWindowLong(hwnd, GWL_STYLE);
            GetWindowRect(hwnd, out _previousRect);

            window.TitleBarBorder.Visibility = Visibility.Collapsed;
            window.NavBorder.Visibility = Visibility.Collapsed;
            window.StatusBar.Visibility = Visibility.Collapsed;
            window.RootGrid.RowDefinitions[0].Height = new GridLength(0);
            window.RootGrid.RowDefinitions[2].Height = new GridLength(0);

            var cb = window.ContentBorder;
            cb.SetValue(Grid.ColumnProperty, 0);
            cb.SetValue(Grid.ColumnSpanProperty, 2);
            cb.SetValue(Grid.RowProperty, 0);
            cb.SetValue(Grid.RowSpanProperty, 3);
            cb.CornerRadius = new CornerRadius(0);
            cb.Padding = new Thickness(0);

            // 播放区铺满整个网格（标题行/状态栏行已折叠为 0，导航列宽度仍在，必须跨列）
            ApplyFullPlacement();
            Margin = new Thickness(0);
            // 全屏窗口覆盖了任务栏区域，覆盖窗口需置顶，否则底部控制栏会被任务栏压住
            if (_overlay != null) _overlay.Topmost = true;

            // 全屏黑底遮蔽：视频 HWND 顶部若留空隙，会露出主窗口浅色背景 → 上面的“白块”。
            // 全屏时把主窗口背景设为纯黑，即使有空隙也显示黑色而非白色。
            _previousBackground = window.Background;
            window.Background = System.Windows.Media.Brushes.Black;

            // 把窗口样式改成 WS_POPUP（去掉标题栏/边框/系统菜单），
            // Windows 才不会把窗口限制在工作区；再用 SetWindowPos 铺满整个显示器（含任务栏）。
            var style = _previousStyle;
            var newStyle = style & ~WS_CAPTION & ~WS_THICKFRAME & ~WS_SYSMENU & ~WS_MAXIMIZEBOX & ~WS_MINIMIZEBOX | WS_POPUP;
            SetWindowLong(hwnd, GWL_STYLE, newStyle);

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref mi))
            {
                LogDebug($"Fullscreen monitor rect: L={mi.rcMonitor.left},T={mi.rcMonitor.top},W={mi.rcMonitor.Width},H={mi.rcMonitor.Height}");
                window.WindowStyle = WindowStyle.None;
                window.ResizeMode = ResizeMode.NoResize;
                window.WindowState = WindowState.Normal;
                var ok = SetWindowPos(hwnd, HWND_TOP,
                    mi.rcMonitor.left, mi.rcMonitor.top,
                    mi.rcMonitor.Width, mi.rcMonitor.Height,
                    SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                // 强制窗口到前台：后台启动的全屏窗口可能被其他应用抢焦点
                SetForegroundWindow(hwnd);
                try { window.Activate(); } catch (Exception aex) { LogDebug($"Activate failed: {aex.Message}"); }
                LogDebug($"SetWindowPos result={ok}, after L={window.Left},T={window.Top},W={window.Width},H={window.Height},State={window.WindowState}");
            }
            else
            {
                LogDebug($"Fullscreen fallback: monitor=0x{monitor:X}, GetMonitorInfo failed");
                window.WindowStyle = WindowStyle.None;
                window.WindowState = WindowState.Maximized;
            }
            _overlay?.SetFullscreenIcon(true);
        }
        _isFullscreen = !_isFullscreen;

        // 全屏布局刷新有延迟：连续几帧在 ApplicationIdle 优先级同步覆盖窗口，
        // 确保读到的是全屏后的真实尺寸/位置（返回栏贴顶、不溢出屏幕）。
        // 最后一帧再恢复视频表面，此时 VideoView 的 HWND 已是正确尺寸，避免拉伸/错位。
        for (int i = 0; i < 3; i++)
        {
            var idx = i;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SyncOverlay();
                if (idx == 2) VideoView.Visibility = Visibility.Visible;
            }), DispatcherPriority.ApplicationIdle);
        }
        }
        catch (Exception ex)
        {
            VideoView.Visibility = Visibility.Visible;
            LogDebug($"ToggleFullscreen EXCEPTION: {ex}");
        }
    }

    private void Host_KeyDown(object sender, KeyEventArgs e)
    {
        HandleKey(e.Key);
        e.Handled = true;
    }

    private void SavePositionAndClose()
    {
        SavePosition();
        // 全屏/迷你状态下点返回：先恢复主窗口正常状态（标题栏/边框/最大化最小化按钮），
        // 否则关闭播放器后主界面仍是无边框全屏，看不到右上角按钮、无法操作。
        if (_isFullscreen) ToggleFullscreen();
        else if (_isMini) ToggleMiniMode();
        Close();
    }

    private void SavePosition(long? position = null)
    {
        if (_mediaPlayer == null || _movie == null) return;
        var pos = position ?? _mediaPlayer.Time;

        if (_mediaPlayer.Length > 0 && pos > _mediaPlayer.Length - 3000)
            pos = 0;

        _movie.PlaybackPosition = pos;
        SavePositionToDb(pos);
    }

    private void SavePositionToDb(long position)
    {
        if (_movie == null) return;

        // 🚨 守卫（2026-11-25 实测确认，勿删）：Id <= 0 表示这部影片**不在库里**——
        //    典型来源是「自动连播下一部」落到非库文件、`--selftest` 直接播放某个路径，
        //    这类 Movie 只是内存对象，从未入库。
        //    此时 new Movie { Id = 0 } + Attach 会被 EF 判定为 **Added**（自增主键仍是默认值），
        //    于是 SaveChanges 不是"更新未命中"，而是**INSERT 出一条空白影片行**：
        //    Title='' / FilePath=NULL / Year=0 / PosterData=NULL，只有 PlaybackPosition 有值。
        //    该脏行随后按默认排序（CreatedAt 倒序）排在电影列表最前面，表现为"前几项是空白的"。
        //    实证：2026-11-13 17:06 一次播放会话产生了 Id=309、310 两条；
        //    用临时探针在真实 SQLite 上复刻该写法，得到 state=Added、行数 +1、字段与脏行完全一致。
        if (_movie.Id <= 0) return;

        try
        {
            using var ctx = DbHelper.CreateContext();
            // 单列更新（项目既定模式）：Attach 一个只带 Id 的桩实体，标脏 PlaybackPosition 一列。
            // 原先用 ctx.Movies.Find(id) 会把**整行含 PosterData BLOB（~86KB/部）**物化进内存再写回——
            // 而本方法在 UI 线程上执行（退出播放/播完时），同步 SaveChanges 还要抢进程级写锁（MovieDbContext._writeLock）。
            // 避免 BLOB 读放大 = 缩短 UI 线程阻塞在写锁上的时间，也契合项目"不物化海报 BLOB"的性能契约。
            var stub = new Movie { Id = _movie.Id };
            ctx.Attach(stub);
            ctx.Entry(stub).Property(x => x.PlaybackPosition).CurrentValue = position;
            ctx.Entry(stub).Property(x => x.PlaybackPosition).IsModified = true;
            ctx.SaveChanges();
        }
        catch (Exception ex) { Log.Error(ex, "VideoPlayerHost 保存播放进度失败(已忽略)"); }
    }

    /// <summary>
    /// 观看完成判定入口：只做纯逻辑判断与一次性抢占，**不在 VLC 回调线程写库**。
    /// 未达 90% 且未 EndReached 时不会改动 WatchStatus / WatchLog（播放 ≠ 看完）。
    /// </summary>
    private void ReportWatchCompletion(bool endReached = false)
    {
        var movie = _movie;
        var player = _mediaPlayer;
        if (movie == null || movie.Id <= 0 || player == null) return;

        long position;
        long duration;
        try
        {
            position = player.Time;
            duration = player.Length;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "读取播放进度失败，跳过本次完成判定");
            return;
        }

        if (!WatchCompletionPolicy.IsCompleted(position, duration, endReached)) return;
        // 同一播放会话只允许一个调用者落库；90% 与 EndReached 先后到达也不会重复写日志。
        if (!_completionTracker.TryMarkCompleted()) return;

        _ = RecordWatchCompletionAsync(movie.Id);
    }

    /// <summary>
    /// 完成落库：状态与当日 WatchLog 都收口到 <see cref="WatchCompletionService"/>，
    /// UI 层不再直接持有或写入 WatchLogs。失败则放开闸门，允许后续回调重试。
    /// </summary>
    private async Task RecordWatchCompletionAsync(int movieId)
    {
        try
        {
            using var ctx = DbHelper.CreateContext();
            await new WatchCompletionService(ctx)
                .CompleteAsync(movieId, DateTime.Today)
                .ConfigureAwait(false);
            Log.Information("观看完成已记录: MovieId={MovieId}", movieId);
        }
        catch (Exception ex)
        {
            _completionTracker.Reset();
            Log.Error(ex, "记录观看完成失败(已忽略): MovieId={MovieId}", movieId);
        }
    }

    #region P0 播放增强：字幕/音轨/倍速/截图

    /// <summary>把同名外挂字幕作为附加字幕轨挂到媒体上（select=true 使其自动启用）。</summary>
    private void ApplyExternalSubtitle(Media media)
    {
        if (_movie?.FilePath == null) return;
        var sub = FindExternalSubtitle(_movie.FilePath);
        if (sub == null) return;
        try { media.AddOption($":sub-file={sub}"); }
        catch { /* 字幕加载失败不阻断播放 */ }
    }

    private string? FindExternalSubtitle(string moviePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(moviePath);
            var name = Path.GetFileNameWithoutExtension(moviePath);
            if (dir == null || name == null) return null;
            var exts = new[] { ".srt", ".ass", ".ssa", ".sub", ".vtt", ".smi", ".scc" };
            foreach (var ext in exts)
            {
                var exact = Path.Combine(dir, name + ext);
                if (File.Exists(exact)) return exact;
            }
            // 名称.zh.srt 等变体
            foreach (var ext in exts)
            {
                var hit = Directory.EnumerateFiles(dir, name + "*" + ext).FirstOrDefault();
                if (hit != null) return hit;
            }
        }
        catch (Exception ex)
        {
            // 外挂字幕扫不到只影响字幕，不阻断播放；但失败原因（目录不可访问/权限）用户无从得知，留痕
            Log.Warning(ex, "扫描外挂字幕失败: {Path}", moviePath);
        }
        return null;
    }

    public void CycleRate()
    {
        _rateIndex = (_rateIndex + 1) % _rates.Length;
        ApplyRate();
    }

    private void ApplyRate()
    {
        if (_mediaPlayer == null) return;
        // 钳制档位下标：配置可能被手改成越界值（如 rateIndex=10），直接索引 _rates 会抛
        _rateIndex = Math.Clamp(_rateIndex, 0, _rates.Length - 1);
        var r = _rates[_rateIndex];
        _mediaPlayer.SetRate((float)r);
        _lastRateIndex = _rateIndex;
        // 落盘：下次启动沿用同一倍速档
        AppSettings.PlayerRateIndex = _rateIndex;
        _overlay?.SetRateDisplay(r);
    }

    /// <summary>弹出倍速选项面板（在覆盖窗口中渲染全部档位供选择，替代原先“点一下循环切一个”）。</summary>
    public void ShowRatePanel()
    {
        if (_mediaPlayer == null) return;
        _overlay?.ShowRateOptions(_rates, _rateIndex, SetRateIndex);
    }

    public void SetRateIndex(int index)
    {
        if (index < 0 || index >= _rates.Length) return;
        _rateIndex = index;
        ApplyRate();
    }

    public void TakeSnapshot()
    {
        if (_mediaPlayer == null || _movie == null) return;
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EasyMovie", "Snapshots");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var safe = string.Concat((_movie.Title ?? "snapshot").Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"{safe}_{stamp}.png");
            _mediaPlayer.TakeSnapshot(0, path, 0, 0);
            _overlay?.ShowToast(string.Format(LanguageManager.GetString("Player_SnapshotSaved"), path));
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast(string.Format(LanguageManager.GetString("Player_SnapshotFailed"), ex.Message));
        }
    }

    public void ShowSubtitlePanel()
    {
        if (_mediaPlayer == null) return;
        var tracks = GetSubtitleTracks();
        _overlay?.ShowSubtitleTracks(tracks, _mediaPlayer.Spu, _subtitleDelay);
        // 轨道可能尚未枚举完成（尤其刚打开或暂停态下 Description 常返回空），稍后重试一次
        if (tracks.Length == 0) RetryShowPanel(() => ShowSubtitlePanel());
    }

    public void ShowAudioPanel()
    {
        if (_mediaPlayer == null) return;
        var tracks = GetAudioTracks();
        _overlay?.ShowAudioTracks(tracks, _mediaPlayer.AudioTrack);
        if (tracks.Length == 0) RetryShowPanel(() => ShowAudioPanel());
    }

    /// <summary>从 Media.Tracks 枚举轨道（解析后即固定，不受播放/暂停状态影响，比 AudioTrackDescription/SpuDescription 可靠）。
    /// 若 Media.Tracks 暂不可用，回退到 MediaPlayer 的描述属性。</summary>
    private (int Id, string Name)[] GetAudioTracks()
    {
        if (_mediaPlayer?.Media is { } media && media.Tracks is { } ts)
        {
            var list = ts.Where(t => t.TrackType == TrackType.Audio)
                .Select(t => (t.Id, LabelOf(t))).ToArray();
            if (list.Length > 0) return list;
        }
        return _mediaPlayer!.AudioTrackDescription
            .Select(t => (t.Id, t.Name ?? string.Format(LanguageManager.GetString("Player_TrackFallback"), t.Id))).ToArray();
    }

    private (int Id, string Name)[] GetSubtitleTracks()
    {
        if (_mediaPlayer?.Media is { } media && media.Tracks is { } ts)
        {
            var list = ts.Where(t => t.TrackType == TrackType.Text)
                .Select(t => (t.Id, LabelOf(t))).ToArray();
            if (list.Length > 0) return list;
        }
        return _mediaPlayer!.SpuDescription
            .Select(t => (t.Id, t.Name ?? string.Format(LanguageManager.GetString("Player_TrackFallback"), t.Id))).ToArray();
    }

    private static string LabelOf(LibVLCSharp.Shared.MediaTrack t)
        => t.Description ?? t.Language ?? string.Format(LanguageManager.GetString("Player_TrackFallback"), t.Id);

    private int _panelRetry;
    private void RetryShowPanel(Action reShow)
    {
        if (_panelRetry++ >= 2) { _panelRetry = 0; return; }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (s, e) => { timer.Stop(); _panelRetry = 0; reShow(); };
        timer.Start();
    }

    public void SetSubtitleTrack(int id) => _mediaPlayer?.SetSpu(id);

    public void AdjustSubtitleDelay(int deltaMs)
    {
        if (_mediaPlayer == null) return;
        _subtitleDelay += deltaMs * 1000L; // SetSpuDelay 单位为微秒
        _mediaPlayer.SetSpuDelay(_subtitleDelay);
        var desc = _mediaPlayer.SpuDescription;
        var tracks = desc.Select(t => (t.Id, t.Name ?? string.Format(LanguageManager.GetString("Player_TrackFallback"), t.Id))).ToArray();
        _overlay?.ShowSubtitleTracks(tracks, _mediaPlayer.Spu, _subtitleDelay);
    }

    public void AdjustAudioDelay(int deltaMs)
    {
        if (_mediaPlayer == null) return;
        _audioDelay += deltaMs * 1000L; // SetAudioDelay 单位为微秒
        // 高频快捷键路径，失败只表现为音画不同步未修正，不记日志避免刷屏
        try { _mediaPlayer.SetAudioDelay(_audioDelay); } catch { }
        _overlay?.SetAudioDelayDisplay(_audioDelay);
    }

    public void SetAudioTrack(int id) => _mediaPlayer?.SetAudioTrack(id);

    #endregion

    #region P1 体验增强：手势/记忆/连播

    /// <summary>当前影片播放结束后，自动续播同目录按文件名排序的下一部视频。</summary>
    private void PlayNext()
    {
        if (_movie?.FilePath == null) return;
        try
        {
            var dir = Path.GetDirectoryName(_movie.FilePath);
            if (dir == null) return;
            var list = Directory.EnumerateFiles(dir)
                .Where(f => _videoExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var idx = list.FindIndex(f => f.Equals(_movie.FilePath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 || idx + 1 >= list.Count) return;
            var next = list[idx + 1];
            Movie? nextMovie = null;
            try { using var ctx = DbHelper.CreateContext(); nextMovie = ctx.Movies.FirstOrDefault(m => m.FilePath == next); }
            // 查不到库记录就退化为临时 Movie（仍能播，只是没有进度/元数据），属可接受的降级
            catch { }
            _movie = nextMovie ?? new Movie { FilePath = next, Title = Path.GetFileNameWithoutExtension(next) };
            _overlay?.SetTitle(_movie.Title ?? Path.GetFileNameWithoutExtension(next));
            StartPlayback();
        }
        catch (Exception ex)
        {
            // 连播失败表现为"播完就停住，什么都不发生"，用户完全无从判断，必须留痕
            Log.Warning(ex, "自动连播下一部失败: {Path}", _movie?.FilePath);
        }
    }

    #endregion

    #region P2 进阶：画面增强/编码信息/逐帧/AB重复/迷你模式

    // 画面增强（VLC adjust 滤镜）：亮度/对比/饱和/色相/伽马，默认值即关闭状态
    private float _brightness = 1f, _contrast = 1f, _saturation = 1f, _gamma = 1f;
    private int _hue;
    private bool _adjustEnabled;

    // AB 重复
    private long _abA = -1, _abB = -1;
    private bool _abHooked;
    private readonly DispatcherTimer _abTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    // 迷你模式
    private bool _isMini;
    private System.Windows.Media.Brush? _miniPrevBackground;

    private void EnableAdjust()
    {
        if (_mediaPlayer == null || _adjustEnabled) return;
        _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 1);
        _adjustEnabled = true;
    }

    public void SetBrightness(double v) { EnableAdjust(); _brightness = (float)v; _mediaPlayer?.SetAdjustFloat(VideoAdjustOption.Brightness, _brightness); }
    public void SetContrast(double v) { EnableAdjust(); _contrast = (float)v; _mediaPlayer?.SetAdjustFloat(VideoAdjustOption.Contrast, _contrast); }
    public void SetSaturation(double v) { EnableAdjust(); _saturation = (float)v; _mediaPlayer?.SetAdjustFloat(VideoAdjustOption.Saturation, _saturation); }
    public void SetGamma(double v) { EnableAdjust(); _gamma = (float)v; _mediaPlayer?.SetAdjustFloat(VideoAdjustOption.Gamma, _gamma); }
    public void SetHue(int v) { EnableAdjust(); _hue = v; _mediaPlayer?.SetAdjustInt(VideoAdjustOption.Hue, _hue); }

    public (float Brightness, float Contrast, float Saturation, float Gamma, int Hue, bool Enabled) GetPictureAdjust()
        => (_brightness, _contrast, _saturation, _gamma, _hue, _adjustEnabled);

    public void ResetPictureAdjust()
    {
        _brightness = _contrast = _saturation = _gamma = 1f; _hue = 0;
        if (_mediaPlayer != null)
        {
            _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Brightness, 1f);
            _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Contrast, 1f);
            _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Saturation, 1f);
            _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Gamma, 1f);
            _mediaPlayer.SetAdjustInt(VideoAdjustOption.Hue, 0);
            _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 0);
        }
        _adjustEnabled = false;
    }

    public void StepFrame()
    {
        if (_mediaPlayer == null) return;
        if (_mediaPlayer.IsPlaying)
        {
            _mediaPlayer.Pause();
            _isPlaying = false;
            _overlay?.SetPlaying(false);
        }
        // 逐帧在未缓冲到该帧时会抛，属高频交互中的预期抖动，不记日志
        try { _mediaPlayer.NextFrame(); } catch { }
    }

    public void SetAbPointA()
    {
        if (_mediaPlayer == null) return;
        _abA = _mediaPlayer.Time;
        _overlay?.ShowToast(string.Format(LanguageManager.GetString("Player_AbPointA"), FormatTimeSafe(_abA)));
        TryStartAbLoop();
    }

    public void SetAbPointB()
    {
        if (_mediaPlayer == null) return;
        _abB = _mediaPlayer.Time;
        _overlay?.ShowToast(string.Format(LanguageManager.GetString("Player_AbPointB"), FormatTimeSafe(_abB)));
        TryStartAbLoop();
    }

    public void ClearAb()
    {
        _abA = _abB = -1;
        _abTimer.Stop();
        _overlay?.ShowToast(LanguageManager.GetString("Player_AbCleared"));
    }

    private void TryStartAbLoop()
    {
        if (_abA < 0 || _abB < 0 || _abA >= _abB) return;
        if (!_abHooked) { _abTimer.Tick += (s, e) => AbTick(); _abHooked = true; }
        _abTimer.Start();
    }

    private void AbTick()
    {
        if (_mediaPlayer == null || _abA < 0 || _abB < 0) return;
        if (_mediaPlayer.Time >= _abB) _mediaPlayer.Time = _abA;
    }

    #region 进度条缩略图预览条 + AB 循环辅助

    // 进度条缩略图：影片加载后用【独立 MediaPlayer】后台抽取若干张关键帧缩略图，
    // 拖动进度条时按当前位置显示最近的一张，提供“预览条”体验，且不干扰主播放器。
    private readonly List<(long time, string path)> _thumbnails = new();
    private readonly object _thumbLock = new();
    private long _genMovieId = -1;   // 当前正在生成缩略图的影片 Id（用于切换影片时打断旧任务）

    public void GenerateThumbnails()
    {
        if (_movie?.FilePath == null) return;
        var movieId = _movie.Id;
        if (_genMovieId == movieId) return;   // 已在同一影片上生成，避免重复
        _genMovieId = movieId;
        var expected = movieId;
        var filePath = _movie.FilePath;
        _ = Task.Run(() =>
        {
            // 抽帧任务独立持有一份核心租约：即便主播放器中途切换解码或关闭，
            // 该任务仍能安全用完自己的核心，结束后归还——不会出现「释放后访问」。
            LibVlcProvider.LibVlcLease lease;
            try { lease = LibVlcProvider.Acquire(); }
            catch (Exception ex)
            {
                // 核心建不出来只影响缩略图条，属可接受降级
                Log.Warning(ex, "生成缩略图失败：LibVLC 核心不可用");
                return;
            }
            var lib = lease.LibVlc;
            // 独立的后台 MediaPlayer 若不做任何视频输出绑定，LibVLC 在 Windows 上会弹出原生视频窗口
            // （正是用户反馈的“点击播放弹出一个大窗口”）。给它一个不可见的 1x1 宿主窗口句柄承载
            // 输出即可——窗口不可见，但 vout 照常解码，TakeSnapshot 仍能取到真实帧。
            // 同时强制软件解码，避免与主播放器争抢 GPU 硬件解码会话。
            IntPtr hostHwnd = IntPtr.Zero;
            Window? host = null;
            try
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    host = new Window
                    {
                        Width = 1,
                        Height = 1,
                        WindowStyle = WindowStyle.None,
                        ShowInTaskbar = false,
                        Visibility = Visibility.Hidden,
                        Background = System.Windows.Media.Brushes.Black
                    };
                    hostHwnd = new WindowInteropHelper(host).EnsureHandle();
                });
            }
            // 离屏窗口建不出就退回无窗口抽帧，仍可能出图，属预期降级
            catch { hostHwnd = IntPtr.Zero; host = null; }

            try
            {
                // 落到应用缓存目录（%LOCALAPPDATA%\EasyMovie\thumbnails），由 ThumbnailCache 做有界淘汰；
                // 不再写 %TEMP% 且永不清理。每次生成用独立会话目录，互不覆盖。
                var thumbDir = EasyMovie.Client.Helpers.ThumbnailCache.CreateSessionDir(movieId);
                Directory.CreateDirectory(thumbDir);
                using var media = new Media(lib, filePath, FromType.FromPath);
                media.AddOption(":avcodec-hw=none");   // 后台抽帧用软解，不抢主播放器硬件解码
                using var gen = new MediaPlayer(media);
                if (hostHwnd != IntPtr.Zero) { try { gen.Hwnd = hostHwnd; } catch { } }  // 绑定窗口失败仍可抽帧
                gen.Play();
                Thread.Sleep(500);                 // 等时长/首帧就绪
                var len = gen.Length;              // 毫秒
                if (len <= 0) { Thread.Sleep(500); len = gen.Length; }
                if (len <= 0) return;
                int count = Math.Clamp((int)(len / 30000), 12, 48);   // 约每 30s 一张，12~48 张
                for (int i = 0; i < count; i++)
                {
                    if (_genMovieId != expected) return;   // 切换影片，打断旧任务
                    var t = (long)(len * (i + 0.5) / count);
                    // 以下两处在逐帧循环内（最多 48 次/部），单帧失败只丢一张缩略图，记日志得不偿失
                    try { gen.Time = t; } catch { }
                    Thread.Sleep(160);                    // 等该位置帧渲染
                    var path = Path.Combine(thumbDir, $"t{i}.png");
                    try { gen.TakeSnapshot(0, path, 160, 0); } catch { }
                    int wait = 0;
                    while (!File.Exists(path) && wait < 600) { Thread.Sleep(20); wait += 20; }
                    lock (_thumbLock) _thumbnails.Add((t, path));
                }
                try { gen.Stop(); } catch { }   // 停止失败仅影响资源回收，帧已抽完
            }
            catch (Exception ex)
            {
                // 抽帧整体失败 = 进度条缩略图条全空，是最容易被当成"功能没做"的静默失败，必须留痕
                Log.Warning(ex, "生成缩略图失败: {Path}", filePath);
            }
            finally
            {
                if (host != null)
                {
                    // 关闭离屏窗口失败 = 残留一个 1×1 隐藏窗口，不影响功能
                    try { Application.Current?.Dispatcher.Invoke(() => host.Close()); } catch { }
                }
                lease.Dispose();   // 归还核心租约（任务结束即释放，不依赖主播放器生命周期）
            }
        });
    }

    public string? GetThumbnailForTime(long time)
    {
        lock (_thumbLock)
        {
            if (_thumbnails.Count == 0) return null;
            var best = _thumbnails[0];
            var bestDiff = Math.Abs(best.time - time);
            foreach (var th in _thumbnails)
            {
                var d = Math.Abs(th.time - time);
                if (d < bestDiff) { bestDiff = d; best = th; }
            }
            return best.path;
        }
    }

    public void ClearThumbnails()
    {
        lock (_thumbLock) _thumbnails.Clear();
        _genMovieId = -1;   // 打断可能仍在跑的旧生成任务
    }

    public void CycleAbPoint()
    {
        if (_abA < 0) SetAbPointA();
        else if (_abB < 0) SetAbPointB();
        else ClearAb();
    }

    public (long a, long b) GetAbState() => (_abA, _abB);

    #endregion

    public void ToggleMiniMode()
    {
        var window = Window.GetWindow(this) as MainWindow;
        if (window == null || _isFullscreen) return;

        if (!_isMini)
        {
            _previousWindowState = window.WindowState;
            _previousLeft = window.Left; _previousTop = window.Top;
            _previousWidth = window.Width; _previousHeight = window.Height;
            _miniPrevBackground = window.Background;

            window.TitleBarBorder.Visibility = Visibility.Collapsed;
            window.NavBorder.Visibility = Visibility.Collapsed;
            window.StatusBar.Visibility = Visibility.Collapsed;
            window.RootGrid.RowDefinitions[0].Height = new GridLength(0);
            window.RootGrid.RowDefinitions[2].Height = new GridLength(0);

            var cb = window.ContentBorder;
            cb.SetValue(Grid.ColumnProperty, 0); cb.SetValue(Grid.ColumnSpanProperty, 2);
            cb.SetValue(Grid.RowProperty, 0); cb.SetValue(Grid.RowSpanProperty, 3);
            cb.CornerRadius = new CornerRadius(0); cb.Padding = new Thickness(0);

            ApplyFullPlacement();
            Margin = new Thickness(0);
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.WindowState = WindowState.Normal;
            window.Width = 360; window.Height = 240;
            window.Background = System.Windows.Media.Brushes.Black;
            _overlay?.SetMiniIcon(true);
        }
        else
        {
            window.TitleBarBorder.Visibility = Visibility.Visible;
            window.NavBorder.Visibility = Visibility.Visible;
            window.StatusBar.Visibility = Visibility.Visible;
            window.RootGrid.RowDefinitions[0].Height = new GridLength(32);
            window.RootGrid.RowDefinitions[2].Height = GridLength.Auto;

            var cb = window.ContentBorder;
            cb.SetValue(Grid.ColumnProperty, 1); cb.SetValue(Grid.ColumnSpanProperty, 1);
            cb.SetValue(Grid.RowProperty, 1); cb.SetValue(Grid.RowSpanProperty, 2);
            cb.CornerRadius = new CornerRadius(12, 0, 0, 0); cb.Padding = new Thickness(24);

            RestoreNormalPlacement();
            Margin = _normalMargin;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            window.WindowState = _previousWindowState;
            window.Left = _previousLeft; window.Top = _previousTop;
            window.Width = _previousWidth; window.Height = _previousHeight;
            if (_miniPrevBackground != null) window.Background = _miniPrevBackground;
            _overlay?.SetMiniIcon(false);
        }

        _isMini = !_isMini;
        for (int i = 0; i < 3; i++)
            Dispatcher.BeginInvoke(new Action(SyncOverlay), DispatcherPriority.ApplicationIdle);
    }

    public void ShowPicturePanel() => _overlay?.ShowPictureAdjust(GetPictureAdjust());
    public void ShowInfoPanel() => _overlay?.ShowMediaInfo(GetMediaInfo());

    public List<(string Label, string Value)> GetMediaInfo()
    {
        var list = new List<(string, string)>();
        if (_mediaPlayer?.Media is Media m)
        {
            try
            {
                var tracks = m.Tracks;
                foreach (var t in tracks ?? System.Array.Empty<MediaTrack>())
                {
                    if (t.TrackType == TrackType.Video)
                    {
                        var v = t.Data.Video;
                        var codec = m.CodecDescription(TrackType.Video, t.Codec);
                        double fps = v.FrameRateDen > 0 ? (double)v.FrameRateNum / v.FrameRateDen : 0;
                        list.Add((LanguageManager.GetString("Media_Video"), $"{codec} · {v.Width}×{v.Height}" + (fps > 0 ? $" · {fps:0.##} fps" : "")));
                        if (t.Bitrate > 0) list.Add((LanguageManager.GetString("Media_VideoBitrate"), $"{t.Bitrate / 1000.0:0.#} kbps"));
                    }
                    else if (t.TrackType == TrackType.Audio)
                    {
                        var a = t.Data.Audio;
                        var codec = m.CodecDescription(TrackType.Audio, t.Codec);
                        list.Add((LanguageManager.GetString("Media_Audio"), $"{codec} · {a.Channels}ch · {a.Rate / 1000.0:0.#} kHz"));
                    }
                    else if (t.TrackType == TrackType.Text)
                    {
                        list.Add((LanguageManager.GetString("Media_SubtitleTrack"), t.Language ?? LanguageManager.GetString("Media_UnknownLanguage")));
                    }
                }
            }
            catch (Exception ex)
            {
                // 解析失败会回退成"解析中，请稍后再试"，用户会以为只是没准备好，留痕好区分
                Log.Warning(ex, "读取媒体信息失败");
            }
        }
        if (list.Count == 0) list.Add((LanguageManager.GetString("Media_Hint"), LanguageManager.GetString("Media_Parsing")));
        return list;
    }

    private static string FormatTimeSafe(long ms)
        => TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss");

    #endregion
}

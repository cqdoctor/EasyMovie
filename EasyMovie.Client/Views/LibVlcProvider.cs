using System;
using System.Threading;
using LibVLCSharp.Shared;
using Serilog;

namespace EasyMovie.Client.Views;

/// <summary>
/// 进程级 LibVLC 原生核心的共享 + 引用计数生命周期。
///
/// 背景：一份 LibVLC 核心（<c>Core.Initialize()</c> + <c>new LibVLC(...)</c>）会加载原生 VLC 及数百个
/// 插件模块，持有真实原生内存与句柄。此前 <see cref="VideoPlayerHost"/> 用 <c>static</c> 字段缓存它，
/// 切换解码器时直接置空却不 Dispose，于是每切一次就泄漏一份原生核心。
///
/// 现在的规则是「谁使用、谁持租约，最后一个使用者释放时才销毁」：
/// <list type="bullet">
///   <item><see cref="Acquire"/>：取当前核心（没有则按当前解码配置新建），引用计数 +1；</item>
///   <item><see cref="LibVlcLease.Dispose"/>：计数 -1；若该核心已「退场」且计数归零，立刻销毁原生实例；</item>
///   <item><see cref="InvalidateCurrent"/>：解码模式变更时只让当前核心退场，绝不动正在播放的实例；</item>
///   <item><see cref="ReleaseIdle"/>：退出应用时回收没有使用者的空闲核心。</item>
/// </list>
/// 因此「播放中切换解码器」既不会中断当前播放，也不会再泄漏。
/// </summary>
internal static class LibVlcProvider
{
    private static readonly object Gate = new();
    private static LibVlcCore? _current;
    private static bool _nativeInitialized;

    /// <summary>取一份当前核心的使用权。调用方必须 Dispose 返回的租约。</summary>
    public static LibVlcLease Acquire()
    {
        lock (Gate)
        {
            if (_current is { IsRetired: false } existing)
            {
                existing.AddRef();
                return new LibVlcLease(existing);
            }

            if (!_nativeInitialized)
            {
                LibVLCSharp.Shared.Core.Initialize();
                _nativeInitialized = true;
            }

            // 解码模式由 DecoderSettings 决定（默认 Hardware=d3d11va + direct3d11 输出，
            // 既流畅又避开了 DXVA2 的白块/马赛克；遇个别 GPU 异常可切到 Software 纯软解）。
            var created = new LibVlcCore(new LibVLC(DecoderSettings.ToLibVlcOptions()));
            _current = created;
            created.AddRef();
            Log.Information("LibVLC 核心已创建 (refs={Refs})", created.RefCount);
            return new LibVlcLease(created);
        }
    }

    /// <summary>
    /// 解码模式变更：当前核心退场，下次 <see cref="Acquire"/> 会按新配置重建。
    /// **不立即 Dispose**——正在播放的 MediaPlayer 仍引用旧核心，销毁会让其崩溃；
    /// 旧核心由引用计数在最后一个使用者释放后销毁。
    /// </summary>
    public static void InvalidateCurrent()
    {
        LibVlcCore? idle = null;
        lock (Gate)
        {
            var core = _current;
            if (core == null) return;
            _current = null;
            core.Retire();
            if (core.RefCount == 0) idle = core;
        }
        idle?.DisposeNow("解码模式变更且无使用者");
        Log.Information(idle != null
            ? "LibVLC 核心已退场并立即释放"
            : "LibVLC 核心已退场（等待最后一个使用者释放）");
    }

    /// <summary>应用退出：回收当前没有使用者的核心。仍被占用的核心随进程退出由系统回收。</summary>
    public static void ReleaseIdle()
    {
        LibVlcCore? idle = null;
        lock (Gate)
        {
            if (_current != null && _current.RefCount == 0)
            {
                idle = _current;
                _current = null;
                idle.Retire();
            }
        }
        idle?.DisposeNow("应用退出且无使用者");
    }

    /// <summary>一份核心的使用租约。可重复 Dispose（幂等）。</summary>
    internal sealed class LibVlcLease : IDisposable
    {
        private LibVlcCore? _core;

        internal LibVlcLease(LibVlcCore core) => _core = core;

        public LibVLC LibVlc => _core?.LibVlc
            ?? throw new ObjectDisposedException(nameof(LibVlcLease));

        public void Dispose()
        {
            var core = Interlocked.Exchange(ref _core, null);
            core?.Release();
        }
    }

    /// <summary>引用计数核心：退场且计数归零时才真正 Dispose 原生实例。</summary>
    internal sealed class LibVlcCore
    {
        private readonly object _gate = new();
        private int _refs;
        private bool _retired;
        private bool _disposed;

        public LibVlcCore(LibVLC lib) => LibVlc = lib;

        public LibVLC LibVlc { get; }

        public bool IsRetired
        {
            get { lock (_gate) return _retired; }
        }

        public int RefCount
        {
            get { lock (_gate) return _refs; }
        }

        public void AddRef()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(LibVlcCore));
                _refs++;
            }
        }

        public void Retire()
        {
            lock (_gate) _retired = true;
        }

        public void Release()
        {
            var dispose = false;
            lock (_gate)
            {
                if (_refs > 0) _refs--;
                if (_refs == 0 && _retired && !_disposed)
                {
                    _disposed = true;
                    dispose = true;
                }
            }
            if (dispose)
            {
                try
                {
                    LibVlc.Dispose();
                    Log.Information("LibVLC 核心已释放 (refs=0)");
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "LibVLC 核心释放失败");
                }
            }
        }

        /// <summary>仅供「确认无使用者」的路径直接销毁（调用方需保证 refs == 0）。</summary>
        public void DisposeNow(string reason)
        {
            lock (_gate)
            {
                if (_disposed || _refs > 0) return;
                _disposed = true;
            }
            try
            {
                LibVlc.Dispose();
                Log.Information("LibVLC 核心已释放 ({Reason})", reason);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "LibVLC 核心释放失败");
            }
        }
    }
}

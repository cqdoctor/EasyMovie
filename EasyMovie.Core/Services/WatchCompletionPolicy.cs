namespace EasyMovie.Core.Services;

/// <summary>
/// 观看完成判定（纯逻辑，无 WPF / 数据库依赖）。
///
/// 语义边界：**播放行为 ≠ 看完行为**。只有播放位置达到时长阈值，或播放器明确给出
/// EndReached，才允许把影片标记为已看并写观影记录；否则不动 WatchStatus / WatchLog。
/// 旧实现（点击播放即标已看）会把「打开两秒就退出」也污染成观看数据，
/// 进而影响日历、热力图、统计与推荐输入。
/// </summary>
public static class WatchCompletionPolicy
{
    /// <summary>默认完成阈值：播放位置达到总时长的 90%。第一批固定常量，不引入设置项。</summary>
    public const double CompletionThreshold = 0.90;

    /// <summary>
    /// 判断本次播放回调是否构成「完成」。
    /// </summary>
    /// <param name="positionMs">当前播放位置（毫秒）。</param>
    /// <param name="durationMs">媒体总时长（毫秒）；0 或负数表示未知。</param>
    /// <param name="endReached">播放器是否已触发 EndReached。</param>
    /// <remarks>
    /// - EndReached 一律视为完成；
    /// - 时长未知（含 0）时只信 EndReached，避免把「刚打开」误判成已完成；
    /// - 用整数交叉相乘比较，避免 0.9 的浮点误差让 90% 临界值判不准。
    /// </remarks>
    public static bool IsCompleted(long positionMs, long durationMs, bool endReached = false)
    {
        if (endReached) return true;
        if (positionMs <= 0 || durationMs <= 0) return false;
        return positionMs * 10L >= durationMs * 9L;
    }
}

/// <summary>
/// 单次播放会话的完成幂等闸门。
///
/// 为什么需要它：LibVLC 的 TimeChanged 会以远高于「完成一次」的频率回调，
/// EndReached 也可能与阈值判定先后到达。用 CAS 保证同一播放会话最多触发一次落库，
/// 避免重复写 WatchLog。一次播放结束后由播放器调用 <see cref="Reset"/> 开启新会话。
/// 线程安全：VLC 回调线程与 UI 线程可能同时到达。
/// </summary>
public sealed class WatchCompletionTracker
{
    private int _completed;

    /// <summary>本次会话是否已经记录过完成。</summary>
    public bool HasCompleted => Volatile.Read(ref _completed) != 0;

    /// <summary>尝试抢占「本次会话的完成记录权」；返回 true 表示当前调用者负责落库。</summary>
    public bool TryMarkCompleted() => Interlocked.CompareExchange(ref _completed, 1, 0) == 0;

    /// <summary>重置为未完成（开始新的播放会话）。</summary>
    public void Reset() => Volatile.Write(ref _completed, 0);
}

using System.Threading.Tasks;
using FluentAssertions;
using EasyMovie.Core.Services;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

/// <summary>
/// 观看完成判定契约：89% 不写、90% 写、EndReached 写、时长未知只信 EndReached、
/// 同一次播放会话最多写一次。这些用例锁死「播放行为 ≠ 看完行为」的核心语义。
/// </summary>
public class WatchCompletionPolicyTests
{
    private const long TenMinutes = 10 * 60 * 1000;

    [Fact]
    public void BelowThreshold_ShouldNotComplete()
    {
        // 89%
        WatchCompletionPolicy.IsCompleted((long)(TenMinutes * 0.89), TenMinutes).Should().BeFalse();
    }

    [Theory]
    [InlineData(0.90)]
    [InlineData(0.95)]
    [InlineData(1.0)]
    public void AtOrAboveThreshold_ShouldComplete(double ratio)
    {
        WatchCompletionPolicy.IsCompleted((long)(TenMinutes * ratio), TenMinutes).Should().BeTrue();
    }

    [Fact]
    public void EndReached_ShouldComplete_EvenBeforeThreshold()
    {
        WatchCompletionPolicy.IsCompleted(1000, TenMinutes, endReached: true).Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5000, 0)]
    [InlineData(0, TenMinutes)]
    [InlineData(-1, TenMinutes)]
    [InlineData(5000, -1)]
    public void UnknownDurationOrNonPositivePosition_ShouldNotComplete_UnlessEndReached(long position, long duration)
    {
        WatchCompletionPolicy.IsCompleted(position, duration).Should().BeFalse();
        WatchCompletionPolicy.IsCompleted(position, duration, endReached: true).Should().BeTrue();
    }

    [Fact]
    public void ExactNinetyPercent_WithOddDuration_ShouldUseIntegerComparison()
    {
        // 1001ms 的 90% = 900.9ms；整数比较要求位置 >= 901ms 才算完成。
        WatchCompletionPolicy.IsCompleted(900, 1001).Should().BeFalse();
        WatchCompletionPolicy.IsCompleted(901, 1001).Should().BeTrue();
    }

    [Fact]
    public void Tracker_ShouldOnlyAllowOneCompletionPerSession()
    {
        var tracker = new WatchCompletionTracker();
        tracker.HasCompleted.Should().BeFalse();

        tracker.TryMarkCompleted().Should().BeTrue();
        tracker.HasCompleted.Should().BeTrue();
        tracker.TryMarkCompleted().Should().BeFalse(); // 幂等：90% 与 EndReached 先后到达也只记一次
        tracker.TryMarkCompleted().Should().BeFalse();
    }

    [Fact]
    public void Tracker_Reset_ShouldAllowNextSession()
    {
        var tracker = new WatchCompletionTracker();
        tracker.TryMarkCompleted().Should().BeTrue();

        tracker.Reset();

        tracker.HasCompleted.Should().BeFalse();
        tracker.TryMarkCompleted().Should().BeTrue();
    }

    [Fact]
    public async Task Tracker_ConcurrentCompletionAttempts_ShouldOnlyWinOnce()
    {
        var tracker = new WatchCompletionTracker();
        var wins = 0;

        var tasks = Enumerable.Range(0, 64).Select(_ => Task.Run(() =>
        {
            if (tracker.TryMarkCompleted()) Interlocked.Increment(ref wins);
        }));

        await Task.WhenAll(tasks);
        wins.Should().Be(1);
    }
}

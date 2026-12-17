using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using EasyMovie.Core.Enums;
using EasyMovie.Core.Models;
using EasyMovie.Data;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

/// <summary>
/// 观看完成落库契约（真实 SQLite，不用 InMemory）：
/// - 完成时把状态改成已看、写 WatchDate，并只新增一条当日 WatchLog；
/// - 重复完成幂等；隔日再完成才新增；
/// - 只写目标列，海报/简介等不被清空；
/// - Id 不存在或 &lt;= 0 时不得插入脏行/无主日志。
/// </summary>
public class WatchCompletionServiceTests
{
    private static readonly byte[] Poster = System.Text.Encoding.UTF8.GetBytes("FAKE-POSTER-BYTES");

    private sealed class TempDb : IDisposable
    {
        public string Path { get; }
        public DbContextOptions<MovieDbContext> Options { get; }

        public TempDb()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"easymovie_watch_{Guid.NewGuid():N}.db");
            Options = new DbContextOptionsBuilder<MovieDbContext>()
                .UseSqlite($"Data Source={Path}")
                .Options;
            using var ctx = new MovieDbContext(Options);
            ctx.Database.EnsureCreated();
        }

        public MovieDbContext CreateContext() => new(Options);

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (File.Exists(Path)) File.Delete(Path); } catch { /* 临时库删不掉不影响结论 */ }
        }
    }

    private static int SeedMovie(DbContextOptions<MovieDbContext> options)
    {
        using var ctx = new MovieDbContext(options);
        var movie = new Movie
        {
            Title = "观看可信测试片",
            Year = 2026,
            Synopsis = "不该被清空的简介",
            Notes = "不该被清空的笔记",
            PosterData = Poster,
            WatchStatus = WatchStatus.NotWatched
        };
        ctx.Movies.Add(movie);
        ctx.SaveChanges();
        return movie.Id;
    }

    [Fact]
    public async Task CompleteAsync_ShouldMarkWatched_AndCreateSingleLog()
    {
        using var db = new TempDb();
        var id = SeedMovie(db.Options);
        var day = new DateTime(2026, 12, 14, 21, 30, 0);

        using (var ctx = db.CreateContext())
        {
            var created = await new WatchCompletionService(ctx).CompleteAsync(id, day);
            created.Should().BeTrue();
        }

        using (var verify = db.CreateContext())
        {
            var movie = verify.Movies.AsNoTracking().Single(m => m.Id == id);
            movie.WatchStatus.Should().Be(WatchStatus.Watched);
            movie.WatchDate.Should().Be(day.Date);
            // 窄列写入：其它列原样保留
            movie.PosterData.Should().NotBeNull().And.Equal(Poster);
            movie.Synopsis.Should().Be("不该被清空的简介");
            movie.Notes.Should().Be("不该被清空的笔记");

            var logs = verify.WatchLogs.Where(w => w.MovieId == id).ToList();
            logs.Should().HaveCount(1);
            logs[0].WatchDate.Should().Be(day);
        }
    }

    [Fact]
    public async Task CompleteAsync_SameDayTwice_ShouldStayOneLog()
    {
        using var db = new TempDb();
        var id = SeedMovie(db.Options);
        var day = new DateTime(2026, 12, 14);

        bool first, second;
        using (var ctx = db.CreateContext())
        {
            var service = new WatchCompletionService(ctx);
            first = await service.CompleteAsync(id, day);
            second = await service.CompleteAsync(id, day);
        }

        first.Should().BeTrue();
        second.Should().BeFalse(); // 幂等：同一次播放的 90% 与 EndReached 先后到达不重复写

        using var verify = db.CreateContext();
        verify.WatchLogs.Count(w => w.MovieId == id).Should().Be(1);
    }

    [Fact]
    public async Task CompleteAsync_DifferentDay_ShouldCreateAnotherLog()
    {
        using var db = new TempDb();
        var id = SeedMovie(db.Options);

        using (var ctx = db.CreateContext())
        {
            var service = new WatchCompletionService(ctx);
            (await service.CompleteAsync(id, new DateTime(2026, 12, 13))).Should().BeTrue();
            (await service.CompleteAsync(id, new DateTime(2026, 12, 14))).Should().BeTrue();
        }

        using var verify = db.CreateContext();
        verify.WatchLogs.Count(w => w.MovieId == id).Should().Be(2);
    }

    [Fact]
    public async Task CompleteAsync_OnTrackedEntity_ShouldNotThrowIdentityConflict()
    {
        using var db = new TempDb();
        var id = SeedMovie(db.Options);

        using (var ctx = db.CreateContext())
        {
            // 先把整实体读进跟踪器，再调用完成服务：桩实体路径会与已跟踪实例冲突，
            // 服务必须改跟踪实例而不是 Attach 新桩。
            var tracked = ctx.Movies.Single(m => m.Id == id);
            tracked.PosterData.Should().NotBeNull();

            var created = await new WatchCompletionService(ctx).CompleteAsync(id, DateTime.Today);
            created.Should().BeTrue();
        }

        using var verify = db.CreateContext();
        verify.Movies.AsNoTracking().Single(m => m.Id == id).WatchStatus.Should().Be(WatchStatus.Watched);
        verify.WatchLogs.Count(w => w.MovieId == id).Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(9999)]
    public async Task CompleteAsync_OnMissingMovie_ShouldDoNothing(int badId)
    {
        using var db = new TempDb();
        var realId = SeedMovie(db.Options);

        using (var ctx = db.CreateContext())
        {
            (await new WatchCompletionService(ctx).CompleteAsync(badId, DateTime.Today)).Should().BeFalse();
        }

        using var verify = db.CreateContext();
        (await verify.Movies.CountAsync()).Should().Be(1);          // 不插入空白脏行
        verify.Movies.Single().Id.Should().Be(realId);
        (await verify.WatchLogs.CountAsync()).Should().Be(0);       // 不插入无主日志
    }
}

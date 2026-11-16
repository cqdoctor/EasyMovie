using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EasyMovie.Core.Models;
using EasyMovie.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

public class MovieBatchUpdaterTests
{
    private static MovieDbContext CreateContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<MovieDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new MovieDbContext(options);
    }

    private static List<Movie> Seed(string dbName, int count)
    {
        using var ctx = CreateContext(dbName);
        var movies = Enumerable.Range(1, count).Select(i => new Movie
        {
            Title = $"影片{i}",
            Year = 2000,
            Director = null,
            Language = null,
            CategoryId = null
        }).ToList();
        ctx.Movies.AddRange(movies);
        ctx.SaveChanges();
        return movies;
    }

    [Fact]
    public async Task SaveFetchedAsync_ShouldUpdateAllRows_InBatches_AndClearTracker()
    {
        var db = nameof(SaveFetchedAsync_ShouldUpdateAllRows_InBatches_AndClearTracker);
        var seeded = Seed(db, 120);

        var updates = seeded.Select(m => new Movie
        {
            Id = m.Id,
            Director = "导演" + m.Id,
            Cast = "演员",
            Country = "中国",
            Language = "中文",
            Synopsis = "简介",
            PosterUrl = "http://example.com/p.jpg",
            Runtime = 100,
            Year = 2020,
            DoubanId = "d" + m.Id,
            TmdbId = "t" + m.Id,
            CategoryId = 7
        }).ToList();

        var checkpoints = new List<(int done, int total)>();
        int saved;
        using (var ctx = CreateContext(db))
        {
            saved = await MovieBatchUpdater.SaveFetchedAsync(
                ctx, updates, batchSize: 50,
                onBatchSaved: (done, total) => checkpoints.Add((done, total)));

            // 每批提交后都已清空跟踪，不会因为「越攒越多」而把实体常驻内存
            ctx.ChangeTracker.Entries().Count().Should().Be(0);
        }

        saved.Should().Be(120);
        checkpoints.Should().Equal((50, 120), (100, 120), (120, 120));

        using var verify = CreateContext(db);
        var rows = verify.Movies.AsNoTracking().OrderBy(m => m.Id).ToList();
        rows.Should().HaveCount(120);
        rows.Should().OnlyContain(m => m.CategoryId == 7 && m.Year == 2020 && m.Language == "中文");
        rows[0].Director.Should().Be("导演" + rows[0].Id);
    }

    [Fact]
    public async Task SaveFetchedAsync_ShouldSkipMissingIds_WithoutFailingBatch()
    {
        var db = nameof(SaveFetchedAsync_ShouldSkipMissingIds_WithoutFailingBatch);
        var seeded = Seed(db, 10);

        // 删掉其中 2 部，模拟抓取期间被其它窗口删除
        using (var del = CreateContext(db))
        {
            del.Movies.RemoveRange(del.Movies.Where(m => m.Id == seeded[0].Id || m.Id == seeded[1].Id));
            del.SaveChanges();
        }

        var updates = seeded.Select(m => new Movie { Id = m.Id, Language = "英语" }).ToList();

        int saved;
        using (var ctx = CreateContext(db))
            saved = await MovieBatchUpdater.SaveFetchedAsync(ctx, updates, batchSize: 5);

        // 语义与旧实现 FindAsync == null 一致：缺失的跳过，不抛异常
        saved.Should().Be(8);
        using var verify = CreateContext(db);
        verify.Movies.AsNoTracking().Count(m => m.Language == "英语").Should().Be(8);
    }

    [Fact]
    public async Task SaveFetchedAsync_EmptyInput_ReturnsZero_AndDoesNothing()
    {
        var db = nameof(SaveFetchedAsync_EmptyInput_ReturnsZero_AndDoesNothing);
        using var ctx = CreateContext(db);

        var saved = await MovieBatchUpdater.SaveFetchedAsync(ctx, Array.Empty<Movie>());

        saved.Should().Be(0);
    }

    [Fact]
    public async Task SaveFetchedAsync_ShouldOverwriteWithEmptyValues_LikeOldBehaviour()
    {
        var db = nameof(SaveFetchedAsync_ShouldOverwriteWithEmptyValues_LikeOldBehaviour);
        using (var seed = CreateContext(db))
        {
            seed.Movies.Add(new Movie { Title = "旧数据", Director = "旧导演", Country = "法国", CategoryId = 9 });
            seed.SaveChanges();
        }

        int id;
        using (var ctx = CreateContext(db)) id = ctx.Movies.Single().Id;

        // 旧实现会把清洗后的空值/空分类一并写回；这里必须保持同样的覆盖语义
        using (var ctx = CreateContext(db))
            await MovieBatchUpdater.SaveFetchedAsync(ctx,
                new List<Movie> { new() { Id = id, Director = "", Country = null, CategoryId = null } });

        using var verify = CreateContext(db);
        var row = verify.Movies.AsNoTracking().Single();
        row.Director.Should().Be("");
        row.Country.Should().BeNull();
        row.CategoryId.Should().BeNull();
    }

    /// <summary>
    /// 回归护栏：批量取数改为不加载 PosterData 后，内存里 PosterData=null 只表示「本次没下到新海报」。
    /// 若把它当普通列无条件标脏，会把库里已有海报整列清空——这条用例锁死「null 不覆盖、非空才写」。
    /// </summary>
    [Fact]
    public async Task SaveFetchedAsync_ShouldNotWipeExistingPoster_WhenUpdateHasNoPosterData()
    {
        var db = nameof(SaveFetchedAsync_ShouldNotWipeExistingPoster_WhenUpdateHasNoPosterData);
        var oldPoster = new byte[] { 9, 9, 9 };

        using (var seed = CreateContext(db))
        {
            seed.Movies.Add(new Movie { Title = "有海报", Director = "旧导演", PosterData = oldPoster });
            seed.Movies.Add(new Movie { Title = "无海报", Director = "旧导演" });
            seed.SaveChanges();
        }

        List<Movie> updates;
        using (var read = CreateContext(db))
            updates = read.Movies.AsNoTracking().OrderBy(m => m.Id)
                .Select(m => new Movie { Id = m.Id })
                .ToList();

        using (var ctx = CreateContext(db))
            await MovieBatchUpdater.SaveFetchedAsync(ctx, updates);

        using var verify = CreateContext(db);
        var withPoster = verify.Movies.AsNoTracking().Single(m => m.Title == "有海报");
        withPoster.PosterData.Should().NotBeNull("本次没下载新海报时不能把原图清空");
        withPoster.PosterData.Should().Equal(oldPoster);
        withPoster.Director.Should().BeNull("其它列仍按旧语义覆盖为空");

        // 非空海报必须照常写入
        using (var ctx = CreateContext(db))
            await MovieBatchUpdater.SaveFetchedAsync(ctx,
                new List<Movie> { new() { Id = withPoster.Id, PosterData = new byte[] { 1, 2 } } });

        using var verify2 = CreateContext(db);
        verify2.Movies.AsNoTracking().Single(m => m.Id == withPoster.Id)
            .PosterData.Should().Equal(new byte[] { 1, 2 });
    }
}

using System.Diagnostics;
using EasyMovie.Core.Models;
using EasyMovie.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

/// <summary>
/// M2 关系图窄查询行为锁定测试。
///
/// 背景：关系图原先用 <c>Movies.Include(MovieTags).ThenInclude(Tag)</c> 读取整行实体，
/// 300 部电影的通版海报（BLOB）会被整体物化。M2 拆成「构图字段投影 + (MovieId, TagName) 链接」
/// 两条窄查询，这里把四条契约钉死：
///   1. 结果与旧 Include 查询逐字段等价（过滤条件、标签集合都不许悄悄变）；
///   2. 不跟踪实体、SQL 里不出现 PosterData 列；
///   3. 空库、无标签两类边界返回正确形状；
///   4. 300 部 × 8 标签的规模下耗时随行数近似线性（不出现非线性暴涨）。
///
/// 这些断言描述的是查询的**真实行为**，改语义时请显式修改本测试并说明理由。
/// </summary>
public class MovieRelationQueryTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (var f in _tempFiles.SelectMany(p => new[] { p, p + "-wal", p + "-shm" }))
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* 清理失败不影响测试结果 */ }
        }
    }

    private string NewTempDb()
    {
        var dir = Path.Combine(Path.GetTempPath(), "EasyMovieRelationQuery");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"rel_{Guid.NewGuid():N}.db");
        _tempFiles.Add(path);
        return path;
    }

    private static MovieDbContext CreateContext(string path)
        => new(new DbContextOptionsBuilder<MovieDbContext>().UseSqlite($"Data Source={path}").Options);

    /// <summary>四种典型行：全字段、仅标签、仅年份、完全空行（应被过滤掉）。</summary>
    private static void SeedEdgeCases(string path)
    {
        using var ctx = CreateContext(path);
        ctx.Database.EnsureCreated();

        var action = new Tag { Name = "动作" };
        var sciFi = new Tag { Name = "科幻" };
        ctx.Tags.AddRange(action, sciFi);

        ctx.Movies.AddRange(
            new Movie
            {
                Title = "全字段", Year = 2010, Director = "导演A", Cast = "演员A, 演员B", Country = "中国",
                PosterData = new byte[256 * 1024],
                MovieTags =
                {
                    new MovieTag { Tag = action },
                    new MovieTag { Tag = sciFi }
                }
            },
            new Movie
            {
                Title = "仅标签", Year = 0,
                MovieTags = { new MovieTag { Tag = action } }
            },
            new Movie { Title = "仅年份", Year = 2024 },
            new Movie { Title = "空行" });

        ctx.SaveChanges();
    }

    [Fact]
    public async Task LoadAsync_与旧Include查询逐字段等价()
    {
        var path = NewTempDb();
        SeedEdgeCases(path);

        List<Movie> legacy;
        List<MovieRelationItem> actual;
        using (var ctx = CreateContext(path))
        {
            legacy = await ctx.Movies
                .AsNoTracking()
                .Include(m => m.MovieTags).ThenInclude(mt => mt.Tag)
                .Where(m => !string.IsNullOrEmpty(m.Director) || !string.IsNullOrEmpty(m.Cast)
                    || !string.IsNullOrEmpty(m.Country) || m.MovieTags.Any() || m.Year > 0)
                .ToListAsync();

            actual = await new MovieRelationQueryService(ctx).LoadAsync();
        }

        actual.Select(m => m.Id).Should().BeEquivalentTo(legacy.Select(m => m.Id));
        actual.Select(m => m.Title).Should().BeEquivalentTo(new[] { "全字段", "仅标签", "仅年份" });

        foreach (var item in actual)
        {
            var old = legacy.Single(m => m.Id == item.Id);
            item.Title.Should().Be(old.Title);
            item.Year.Should().Be(old.Year);
            item.Director.Should().Be(old.Director);
            item.Cast.Should().Be(old.Cast);
            item.Country.Should().Be(old.Country);
            item.TagNames.Should().BeEquivalentTo(old.MovieTags.Select(mt => mt.Tag.Name));
        }

        actual.Single(m => m.Title == "仅年份").TagNames.Should().BeEmpty();
        actual.Single(m => m.Title == "仅标签").TagNames.Should().BeEquivalentTo(new[] { "动作" });
    }

    [Fact]
    public async Task LoadAsync_不跟踪实体且SQL不含海报列()
    {
        var path = NewTempDb();
        SeedEdgeCases(path);

        var sql = new List<string>();
        var options = new DbContextOptionsBuilder<MovieDbContext>()
            .UseSqlite($"Data Source={path}")
            .LogTo(m => { if (m.Contains("Executed DbCommand")) sql.Add(m); })
            .Options;

        using var ctx = new MovieDbContext(options);
        var items = await new MovieRelationQueryService(ctx).LoadAsync();

        items.Should().HaveCount(3);
        ctx.ChangeTracker.Entries().Should().BeEmpty("关系图是只读查询，不得把实体挂进长生命周期 DbContext");
        sql.Should().NotBeEmpty();
        sql.Should().NotContain(m => m.Contains("PosterData"), "窄投影只取构图字段，海报 BLOB 不进入关系图查询");
        typeof(MovieRelationItem).GetProperty("PosterData").Should().BeNull("轻量 DTO 不得携带海报字节");
    }

    [Fact]
    public async Task LoadAsync_空库返回空列表()
    {
        var path = NewTempDb();
        using (var ctx = CreateContext(path)) ctx.Database.EnsureCreated();

        using var readCtx = CreateContext(path);
        var items = await new MovieRelationQueryService(readCtx).LoadAsync();

        items.Should().BeEmpty();
        readCtx.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task LoadAsync_规模与标签数增长_耗时近似线性()
    {
        var path150 = NewTempDb();
        var path300 = NewTempDb();
        var path300x16 = NewTempDb();
        SeedScale(path150, 150, 8);
        SeedScale(path300, 300, 8);
        SeedScale(path300x16, 300, 16);

        var ms150 = await MeasureBestOfAsync(path150);
        var ms300 = await MeasureBestOfAsync(path300);
        var ms300x16 = await MeasureBestOfAsync(path300x16);

        using (var ctx = CreateContext(path300))
        {
            var items = await new MovieRelationQueryService(ctx).LoadAsync();
            items.Should().HaveCount(300);
            items.Should().OnlyContain(m => m.TagNames.Count == 8);
        }

        using (var ctx = CreateContext(path300x16))
        {
            var items = await new MovieRelationQueryService(ctx).LoadAsync();
            items.Should().HaveCount(300);
            items.Should().OnlyContain(m => m.TagNames.Count == 16);
        }

        // 双倍数据量 / 双倍标签数：允许 6 倍耗时或 300ms 的绝对余量，超过即视为非线性暴涨。
        ms300.Should().BeLessThan(Math.Max(ms150 * 6, 300),
            $"电影数翻倍应近似线性增长（150 部 {ms150}ms，300 部 {ms300}ms）");
        ms300x16.Should().BeLessThan(Math.Max(ms300 * 6, 300),
            $"每部标签数翻倍应近似线性增长（8 标签 {ms300}ms，16 标签 {ms300x16}ms）");
    }

    private static async Task<long> MeasureBestOfAsync(string path)
    {
        var best = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            using var ctx = CreateContext(path);
            var service = new MovieRelationQueryService(ctx);
            await service.LoadAsync(); // 预热：首查包含连接/语句缓存成本，不计入

            var sw = Stopwatch.StartNew();
            var items = await service.LoadAsync();
            sw.Stop();

            items.Should().NotBeEmpty();
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }
        return best;
    }

    private static void SeedScale(string path, int movieCount, int tagCount)
    {
        using var ctx = CreateContext(path);
        ctx.Database.EnsureCreated();

        var tags = Enumerable.Range(0, tagCount).Select(i => new Tag { Name = $"类型{i}" }).ToList();
        ctx.Tags.AddRange(tags);

        var poster = new byte[64 * 1024];
        new Random(11).NextBytes(poster);

        var movies = Enumerable.Range(0, movieCount).Select(i => new Movie
        {
            Title = $"影片{i}",
            Year = 1980 + i % 40,
            Director = $"导演{i % 50}",
            Cast = $"演员{i % 80}, 演员{(i + 1) % 80}",
            Country = i % 2 == 0 ? "中国" : "美国",
            PosterData = poster,
            MovieTags = tags.Select(t => new MovieTag { Tag = t }).ToList()
        }).ToList();

        ctx.Movies.AddRange(movies);
        ctx.SaveChanges();
    }
}

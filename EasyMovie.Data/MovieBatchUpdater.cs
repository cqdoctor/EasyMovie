using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EasyMovie.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EasyMovie.Data;

/// <summary>
/// 批量"获取信息"结果的落库。
///
/// 旧实现（在 <c>MovieListView</c> 内联）：逐部 <c>FindAsync</c> 把整实体（含 PosterData 大 BLOB）
/// 再读一遍，1000 部就是 1000 次查询 + 一份长事务，既慢又长时间独占 SQLite 写锁。
///
/// 这里改为：按 Id 批量确认存在 → 只标记需要更新的列（UPDATE 不读回实体）→ 每 <see cref="DefaultBatchSize"/>
/// 部提交一次事务 → 立刻 <c>ChangeTracker.Clear()</c>。写成多行、锁持有时间与跟踪内存都被压到有界。
/// </summary>
public static class MovieBatchUpdater
{
    /// <summary>每批提交的条数。50 部 × 十余列 ≈ 一条毫秒级事务，远低于 UI 可感知阈值。</summary>
    public const int DefaultBatchSize = 50;

    /// <summary>
    /// 批量抓取会回写的列（与旧实现逐一对应，含把值写成空/0 的情形）。
    /// PosterData 例外：批量取数走轻量查询不会加载旧海报，null 只代表「本次没下到新海报」，
    /// 若也标脏就会把库里已有海报整列清空。单独按「非空才写」处理，见下方。
    /// </summary>
    private static readonly string[] UpdatedColumns =
    {
        nameof(Movie.Director),
        nameof(Movie.Cast),
        nameof(Movie.Country),
        nameof(Movie.Language),
        nameof(Movie.Synopsis),
        nameof(Movie.PosterUrl),
        nameof(Movie.Runtime),
        nameof(Movie.Year),
        nameof(Movie.DoubanId),
        nameof(Movie.TmdbId),
        nameof(Movie.CategoryId)
    };

    /// <summary>
    /// 分批写入。返回实际写入的行数（已删除的 Id 会被跳过，与旧实现 <c>FindAsync == null</c> 语义一致）。
    /// </summary>
    /// <param name="context">专用短生命周期上下文（不要传 View 长期持有的实例）。</param>
    /// <param name="updates">已合并好新值的影片（只需 Id + 待写列）。</param>
    /// <param name="batchSize">每批条数。</param>
    /// <param name="onBatchSaved">每批提交后回调 (已处理数, 总数)，供 UI 更新进度。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task<int> SaveFetchedAsync(
        MovieDbContext context,
        IReadOnlyList<Movie> updates,
        int batchSize = DefaultBatchSize,
        Action<int, int>? onBatchSaved = null,
        CancellationToken cancellationToken = default)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));
        if (updates == null || updates.Count == 0) return 0;
        if (batchSize <= 0) batchSize = DefaultBatchSize;

        var saved = 0;
        for (var offset = 0; offset < updates.Count; offset += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = new List<Movie>(Math.Min(batchSize, updates.Count - offset));
            for (var i = offset; i < offset + batchSize && i < updates.Count; i++)
                batch.Add(updates[i]);

            // 一次窄查询确认这批 Id 是否仍在库中（替代逐部 FindAsync；只取 Id，不读 PosterData）
            var ids = batch.Select(m => m.Id).ToList();
            var existingIds = (await context.Movies.AsNoTracking()
                    .Where(m => ids.Contains(m.Id))
                    .Select(m => m.Id)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            foreach (var movie in batch)
            {
                if (!existingIds.Contains(movie.Id)) continue;

                var stub = new Movie
                {
                    Id = movie.Id,
                    Director = movie.Director,
                    Cast = movie.Cast,
                    Country = movie.Country,
                    Language = movie.Language,
                    Synopsis = movie.Synopsis,
                    PosterUrl = movie.PosterUrl,
                    Runtime = movie.Runtime,
                    Year = movie.Year,
                    DoubanId = movie.DoubanId,
                    TmdbId = movie.TmdbId,
                    CategoryId = movie.CategoryId
                };

                context.Attach(stub);
                var entry = context.Entry(stub);
                foreach (var column in UpdatedColumns)
                    entry.Property(column).IsModified = true;

                // 只有确实下载到新海报时才写 PosterData；null = 保留库里原图（与旧实现读旧值再写回等价）
                if (movie.PosterData is { Length: > 0 })
                {
                    stub.PosterData = movie.PosterData;
                    entry.Property(nameof(Movie.PosterData)).IsModified = true;
                }

                saved++;
            }

            // 一批一个事务：写锁只在这一行代码附近持有
            await context.SaveChangesAsync(cancellationToken);

            // 及时放掉桩实体的跟踪引用，避免长批量把内存越拖越大
            context.ChangeTracker.Clear();

            onBatchSaved?.Invoke(Math.Min(offset + batchSize, updates.Count), updates.Count);
        }

        return saved;
    }
}

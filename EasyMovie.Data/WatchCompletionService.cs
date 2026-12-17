using EasyMovie.Core.Enums;
using EasyMovie.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EasyMovie.Data;

/// <summary>
/// 观看完成落库：把「播放到阈值 / EndReached」收口成一次已看状态 + 当日一条观影记录。
///
/// 与旧实现（MovieListView 点击播放即写已看 + WatchLog）的区别：
/// - 只有播放器完成判定通过后才调用本服务；
/// - 状态用「桩实体 + 单列标脏」写入，绝不整实体 Update，避免把海报 BLOB 回写一遍；
/// - 同一影片同一天只建一条 WatchLog，重复调用幂等；
/// - 完成日志的创建只在这里发生，UI 不再直接碰 WatchLogs。
/// </summary>
public sealed class WatchCompletionService
{
    private readonly MovieDbContext _context;

    public WatchCompletionService(MovieDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// 记录一次观看完成。
    /// </summary>
    /// <param name="movieId">影片 Id；&lt;= 0 视为不在库内，直接忽略（防止写出空白脏行）。</param>
    /// <param name="watchedAt">观看时间（按日期去重）。</param>
    /// <returns>true = 本次新建了 WatchLog；false = 影片不存在或当日已有记录（状态仍会保持已看）。</returns>
    public async Task<bool> CompleteAsync(int movieId, DateTime watchedAt, CancellationToken ct = default)
    {
        if (movieId <= 0) return false;

        // 显式确认影片存在：Id 不存在时既不该改状态，也不该插入无主 WatchLog。
        var exists = await _context.Movies.AsNoTracking().AnyAsync(m => m.Id == movieId, ct);
        if (!exists) return false;

        var day = watchedAt.Date;

        // 窄列写入：只标脏 WatchStatus / WatchDate / UpdatedAt。
        // 若同 Id 已被当前 context 跟踪（长生命周期 context 场景），直接改跟踪实例，
        // 否则 Attach 一个只带 Id 的桩实体；两种路径都不会物化/回写 PosterData。
        var tracked = _context.ChangeTracker.Entries<Movie>().FirstOrDefault(e => e.Entity.Id == movieId);
        Movie entity;
        if (tracked != null)
        {
            entity = tracked.Entity;
        }
        else
        {
            entity = new Movie { Id = movieId };
            _context.Attach(entity);
        }

        entity.WatchStatus = WatchStatus.Watched;
        entity.WatchDate = day;
        entity.UpdatedAt = DateTime.UtcNow;

        var entry = _context.Entry(entity);
        entry.Property(m => m.WatchStatus).IsModified = true;
        entry.Property(m => m.WatchDate).IsModified = true;
        entry.Property(m => m.UpdatedAt).IsModified = true;

        var nextDay = day.AddDays(1);
        var alreadyLogged = await _context.WatchLogs
            .AnyAsync(w => w.MovieId == movieId && w.WatchDate >= day && w.WatchDate < nextDay, ct);

        var created = false;
        if (!alreadyLogged)
        {
            _context.WatchLogs.Add(new WatchLog
            {
                MovieId = movieId,
                WatchDate = watchedAt,
                CreatedAt = DateTime.UtcNow
            });
            created = true;
        }

        await _context.SaveChangesAsync(ct);

        // 写完立即清空跟踪，避免长生命周期 context 常驻整部影片（含海报）。
        _context.ChangeTracker.Clear();
        return created;
    }
}

using EasyMovie.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace EasyMovie.Data;

/// <summary>
/// 关系图读取服务：用两条窄查询替代 <c>Movies.Include(MovieTags).ThenInclude(Tag)</c>。
///
/// 为什么必须拆成两条：
///   旧查询会把整行 Movie（含 PosterData BLOB）连同标签集合一起物化；根实体只有一行，
///   Include 不会让 BLOB 重复物化，但 300 部电影的通版海报仍会被整体读进内存。
///   这里第一条只投影构图字段，第二条只取 <c>(MovieId, TagName)</c> 两列的标签链接，
///   从查询形状上保证「无海报 BLOB 物化」，标签数量增长只增加第二张小表的行数。
///
/// 两条查询都显式 <c>AsNoTracking()</c>：只读界面不应把实体挂进长生命周期的 DbContext。
/// 由于不含任何集合 Include，也就不存在多集合笛卡尔积，无需 AsSplitQuery。
/// 过滤谓词与原关系图查询逐字段一致（导演/演员/国家/标签/年份）。
/// </summary>
public sealed class MovieRelationQueryService
{
    private readonly MovieDbContext _context;

    public MovieRelationQueryService(MovieDbContext context)
    {
        _context = context;
    }

    public async Task<List<MovieRelationItem>> LoadAsync(CancellationToken cancellationToken = default)
    {
        var movies = await _context.Movies
            .AsNoTracking()
            .Where(m => !string.IsNullOrEmpty(m.Director) || !string.IsNullOrEmpty(m.Cast)
                || !string.IsNullOrEmpty(m.Country) || m.MovieTags.Any() || m.Year > 0)
            .Select(m => new MovieRelationItem
            {
                Id = m.Id,
                Title = m.Title,
                Year = m.Year,
                Director = m.Director,
                Cast = m.Cast,
                Country = m.Country
            })
            .ToListAsync(cancellationToken);

        if (movies.Count == 0) return movies;

        var movieIds = movies.Select(m => m.Id).ToList();
        var links = await _context.MovieTags
            .AsNoTracking()
            .Where(mt => movieIds.Contains(mt.MovieId))
            .Select(mt => new { mt.MovieId, TagName = mt.Tag!.Name })
            .ToListAsync(cancellationToken);

        var tagsByMovie = links
            .GroupBy(l => l.MovieId)
            .ToDictionary(g => g.Key, g => g.Select(l => l.TagName).ToList());

        foreach (var movie in movies)
        {
            if (tagsByMovie.TryGetValue(movie.Id, out var names) && names.Count > 0)
                movie.TagNames = names;
        }

        return movies;
    }
}

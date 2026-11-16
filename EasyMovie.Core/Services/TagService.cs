using EasyMovie.Core.Interfaces;
using EasyMovie.Core.Models;

namespace EasyMovie.Core.Services;

/// <summary>
/// 标签业务服务
/// </summary>
public class TagService : ITagService
{
    private readonly ITagRepository _tagRepo;

    /// <summary>
    /// 标签「查-建」的进程内串行化闸门。
    ///
    /// 「先 GetAllAsync 查、再 AddAsync 建」本身不是原子的：并发导入时多个请求可能同时查不到，
    /// 随后各插一条同名标签。加一把进程级单锁即可彻底消除这种竞态；
    /// 建标签本身是低频动作（每部片最多几个），串行化的代价可以忽略。
    ///
    /// 与数据库唯一索引的关系：<c>TagConfiguration</c> 已声明 <c>IX_Tags_Name</c> 唯一索引
    /// （真实库实测存在），所以真正的重复通常会被插入时的约束挡住——但那样会抛
    /// DbUpdateException，把并发导入搞成失败。串行化把"撞唯一约束"变成"直接复用已有标签"，
    /// 对历史库/外部拷贝（可能没有该索引）也一并兜底。
    ///
    /// 局限：只能保证**同一进程内**不重复。多开客户端并发建同名标签仍可能撞到唯一约束
    /// （若库有索引）或各插一条（若库缺索引）；后者需要数据库迁移 + 历史重复清洗，另行批准。
    /// </summary>
    private static readonly SemaphoreSlim NameGate = new(1, 1);

    public TagService(ITagRepository tagRepo)
    {
        _tagRepo = tagRepo;
    }

    public async Task<Tag?> GetByIdAsync(int id)
    {
        return await _tagRepo.GetByIdAsync(id);
    }

    public async Task<List<Tag>> GetAllAsync()
    {
        return await _tagRepo.GetAllAsync();
    }

    public async Task<Tag> AddAsync(Tag tag)
    {
        if (string.IsNullOrWhiteSpace(tag.Name))
            throw new ArgumentException("标签名称不能为空");

        return await _tagRepo.AddAsync(tag);
    }

    public async Task<Tag> UpdateAsync(Tag tag)
    {
        if (string.IsNullOrWhiteSpace(tag.Name))
            throw new ArgumentException("标签名称不能为空");

        if (!await _tagRepo.ExistsAsync(tag.Id))
            throw new InvalidOperationException($"标签 ID {tag.Id} 不存在");

        return await _tagRepo.UpdateAsync(tag);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        return await _tagRepo.DeleteAsync(id);
    }

    public async Task<List<Tag>> GetTagsForMovieAsync(int movieId)
    {
        return await _tagRepo.GetTagsForMovieAsync(movieId);
    }

    public async Task<int> GetMovieCountAsync(int tagId)
    {
        if (!await _tagRepo.ExistsAsync(tagId))
            throw new InvalidOperationException($"标签 ID {tagId} 不存在");

        return await _tagRepo.GetMovieCountAsync(tagId);
    }

    public async Task<Tag> GetOrCreateByNameAsync(string name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ArgumentException("标签名称不能为空");

        // 豆瓣 genres 里偶有空白/超长噪声值；纯数字也不是有效类型名，直接拒绝以免污染标签表。
        if (trimmed.Length > 50 || int.TryParse(trimmed, out _))
            throw new ArgumentException($"无效的标签名称: {name}");

        // 串行化「查-建」：整个判断+插入必须在同一把锁内，否则并发时仍会各插一条同名标签
        await NameGate.WaitAsync();
        try
        {
            var all = await _tagRepo.GetAllAsync();
            var existing = all.FirstOrDefault(t => t.Name == trimmed);
            if (existing != null) return existing;

            return await _tagRepo.AddAsync(new Tag { Name = trimmed });
        }
        finally
        {
            NameGate.Release();
        }
    }
}

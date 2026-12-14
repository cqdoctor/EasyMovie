namespace EasyMovie.Core.Models;

/// <summary>
/// 关系图专用轻量投影：只含构图需要的标量字段与标签名，**不含 PosterData**。
/// 关系图按 300 部 × 8 标签的规模设计，海报 BLOB 绝不进入这条查询；
/// 海报由界面按 <see cref="Id"/> 从 PosterCache 读取，缺失时回退占位图。
/// </summary>
public sealed class MovieRelationItem
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public int Year { get; set; }

    public string? Director { get; set; }

    public string? Cast { get; set; }

    public string? Country { get; set; }

    /// <summary>类型/标签名（来自 MovieTags → Tag），按 MovieId 回填；顺序不保证。</summary>
    public List<string> TagNames { get; set; } = new();
}

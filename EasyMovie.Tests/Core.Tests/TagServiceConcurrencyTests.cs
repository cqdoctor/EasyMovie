using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EasyMovie.Core.Interfaces;
using EasyMovie.Core.Models;
using EasyMovie.Core.Services;
using FluentAssertions;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

/// <summary>
/// TagService.GetOrCreateByNameAsync 的进程内串行化：
/// Tag.Name 没有唯一索引，并发「先查后建」会插入同名重复标签。
/// </summary>
public class TagServiceConcurrencyTests
{
    private sealed class FakeTagRepository : ITagRepository
    {
        private readonly object _gate = new();
        private readonly List<Tag> _tags = new();
        private int _nextId;
        public int AddCount { get; private set; }

        public Task<List<Tag>> GetAllAsync()
        {
            lock (_gate) return Task.FromResult(_tags.ToList());
        }

        public Task<Tag> AddAsync(Tag tag)
        {
            lock (_gate)
            {
                tag.Id = ++_nextId;
                _tags.Add(tag);
                AddCount++;
                return Task.FromResult(tag);
            }
        }

        public Task<Tag?> GetByIdAsync(int id) => Task.FromResult<Tag?>(null);
        public Task<List<Tag>> GetByIdsAsync(List<int> ids) => Task.FromResult(new List<Tag>());
        public Task<Tag> UpdateAsync(Tag tag) => Task.FromResult(tag);
        public Task<bool> DeleteAsync(int id) => Task.FromResult(false);
        public Task<bool> ExistsAsync(int id) => Task.FromResult(false);
        public Task<List<Tag>> GetTagsForMovieAsync(int movieId) => Task.FromResult(new List<Tag>());
        public Task AddMovieTagsAsync(int movieId, List<int> tagIds) => Task.CompletedTask;
        public Task RemoveMovieTagsAsync(int movieId, List<int> tagIds) => Task.CompletedTask;
        public Task<int> GetMovieCountAsync(int tagId) => Task.FromResult(0);
    }

    [Fact]
    public async Task GetOrCreateByNameAsync_ConcurrentCalls_CreateOnlyOneTag()
    {
        var repo = new FakeTagRepository();
        var service = new TagService(repo);

        // 30 个并发请求同时要同一个标签（模拟多部影片同时导入同一类型）
        var results = await Task.WhenAll(
            Enumerable.Range(0, 30).Select(_ => Task.Run(() => service.GetOrCreateByNameAsync("科幻"))));

        repo.AddCount.Should().Be(1);
        results.Select(t => t.Id).Distinct().Should().ContainSingle();
        results.Should().OnlyContain(t => t.Name == "科幻");
    }

    [Fact]
    public async Task GetOrCreateByNameAsync_ConcurrentDifferentNames_AllCreated()
    {
        var repo = new FakeTagRepository();
        var service = new TagService(repo);
        var names = new[] { "科幻", "动作", "喜剧", "剧情", "悬疑" };

        var results = await Task.WhenAll(names.Select(n => Task.Run(() => service.GetOrCreateByNameAsync(n))));

        results.Select(t => t.Name).Should().BeEquivalentTo(names);
        repo.AddCount.Should().Be(names.Length);
    }

    [Fact]
    public async Task GetOrCreateByNameAsync_TrimsAndReusesExisting()
    {
        var repo = new FakeTagRepository();
        var service = new TagService(repo);

        var first = await service.GetOrCreateByNameAsync("  科幻  ");
        var second = await service.GetOrCreateByNameAsync("科幻");

        first.Id.Should().Be(second.Id);
        repo.AddCount.Should().Be(1);
    }
}

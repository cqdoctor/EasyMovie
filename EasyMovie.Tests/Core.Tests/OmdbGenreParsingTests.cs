using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Moq.Protected;
using EasyMovie.Tools.MovieApi;
using Xunit;

namespace EasyMovie.Tests.Core.Tests;

/// <summary>
/// OMDb Genre 解析契约（v1.04 存量打标通路的关键一环）。
/// OMDb 返回英文逗号串，而豆瓣/TMDB 与种子标签都是中文；解析后必须：
/// - 常见类型映射成中文标签，避免标签表中英各一份；
/// - 未知类型保留原文，不丢数据；
/// - "N/A" 视为无类型（返回 null），不能造出名为 N/A 的标签。
/// </summary>
public class OmdbGenreParsingTests
{
    private static HttpClient CreateMockHttpClient(string responseJson)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(responseJson)
            });
        return new HttpClient(handler.Object);
    }

    [Fact]
    public async Task GetDetailAsync_ShouldMapEnglishGenresToChineseTags()
    {
        var json = @"{
            ""Response"": ""True"",
            ""Title"": ""Parasite"",
            ""Year"": ""2019"",
            ""Genre"": ""Drama, Thriller, Comedy"",
            ""Director"": ""Bong Joon Ho""
        }";
        var client = new OmdbApiClient("fake_key", CreateMockHttpClient(json));

        var result = await client.GetDetailAsync("Parasite|2019");

        result.Should().NotBeNull();
        result!.Genres.Should().NotBeNull();
        result.Genres!.Should().Equal("剧情", "惊悚", "喜剧");
    }

    [Fact]
    public async Task GetDetailAsync_ShouldDedupeGenres_AndKeepUnknownValues()
    {
        var json = @"{
            ""Response"": ""True"",
            ""Title"": ""Some Movie"",
            ""Year"": ""2024"",
            ""Genre"": ""Sci-Fi, sci-fi, Made-Up-Genre""
        }";
        var client = new OmdbApiClient("fake_key", CreateMockHttpClient(json));

        var result = await client.GetDetailAsync("Some Movie|2024");

        result.Should().NotBeNull();
        // 同一个类型不重复；映射不到的值保留原文，交给标签层判断
        result!.Genres.Should().Equal("科幻", "Made-Up-Genre");
    }

    [Theory]
    [InlineData("N/A")]
    [InlineData("")]
    public async Task GetDetailAsync_ShouldReturnNullGenres_ForMissingValue(string genre)
    {
        var json = @"{
            ""Response"": ""True"",
            ""Title"": ""No Genre"",
            ""Year"": ""2020"",
            ""Genre"": """ + genre + @"""
        }";
        var client = new OmdbApiClient("fake_key", CreateMockHttpClient(json));

        var result = await client.GetDetailAsync("No Genre|2020");

        result.Should().NotBeNull();
        result!.Genres.Should().BeNull();
    }
}

using Search.Core.Models;

namespace Search.Tests.Core;

public class SearchResultTests
{
    [Theory]
    [InlineData(600, 9, 56)]   // the web's page size: indexes 0..55 have offset <= 500
    [InlineData(600, 20, 26)]
    [InlineData(600, 100, 6)]
    [InlineData(10_000, 9, 56)]
    public void Create_TotalBeyondMaxOffset_ReportsOnlyServablePages(long total, int size, int expectedPages)
    {
        var result = SearchResult<JobDocument>.Create(Array.Empty<JobDocument>(), total, 0, size);

        result.TotalPages.Should().Be(expectedPages);
        result.Total.Should().Be(total);
    }

    [Theory]
    [InlineData(100, 9, 12)]
    [InlineData(500, 20, 25)]
    [InlineData(0, 9, 0)]
    public void Create_TotalWithinMaxOffset_ReportsEveryPage(long total, int size, int expectedPages)
    {
        var result = SearchResult<JobDocument>.Create(Array.Empty<JobDocument>(), total, 0, size);

        result.TotalPages.Should().Be(expectedPages);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(20)]
    [InlineData(100)]
    public void Create_LastReportedPage_IsWithinMaxOffset(int size)
    {
        var result = SearchResult<JobDocument>.Create(Array.Empty<JobDocument>(), 100_000, 0, size);

        ((long)(result.TotalPages - 1) * size).Should().BeLessThanOrEqualTo(SearchQuery.MaxOffset);
        ((long)result.TotalPages * size).Should().BeGreaterThan(SearchQuery.MaxOffset);
    }
}

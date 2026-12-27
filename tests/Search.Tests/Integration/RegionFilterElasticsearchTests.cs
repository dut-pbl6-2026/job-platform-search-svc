using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Search.Core.Models;
using Search.Infrastructure.Configuration;
using Search.Infrastructure.Services;
using Search.Tests.Infrastructure;

namespace Search.Tests.Integration;

/// <summary>
/// Runs only when SEARCH_TEST_ELASTICSEARCH_URL names a real cluster with the analysis-icu plugin
/// (the infra ES image). Matching by region depends on the analyzer, which the in-memory double cannot check.
/// </summary>
public sealed class ElasticsearchFactAttribute : FactAttribute
{
    public const string UrlVariable = "SEARCH_TEST_ELASTICSEARCH_URL";

    public ElasticsearchFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UrlVariable)))
        {
            Skip = $"Set {UrlVariable} to run against a real Elasticsearch.";
        }
    }
}

/// <summary>The <see cref="TheoryAttribute"/> counterpart of <see cref="ElasticsearchFactAttribute"/>.</summary>
public sealed class ElasticsearchTheoryAttribute : TheoryAttribute
{
    public ElasticsearchTheoryAttribute() => Skip = new ElasticsearchFactAttribute().Skip;
}

public sealed class RegionFilterElasticsearchTests : IAsyncLifetime
{
    // One job per location. The street rows hold a province name that must not count.
    private static readonly string[] Locations =
    [
        "Hà Nội", "Ha Noi", "Hải Dương",
        "Thanh Hóa", "Nghệ An", "Đà Nẵng", "Huế", "Lâm Đồng",
        "Hồ Chí Minh", "Quận 1, TP.HCM", "Bình Dương",
        "Điện Biên Phủ, Hồ Chí Minh",
        "Xa lộ Hà Nội, Hồ Chí Minh",
        "Nguyễn Huệ, Quận 1, Hồ Chí Minh",
        "Nguyễn Huệ, Huế",
        "TP.Hồ Chí Minh", "TP HCM", "TPHCM", "Ho Chi Minh City, Vietnam", "Sài Gòn", "Saigon", "HCMC",
        "TP.Đà Nẵng", "Thành phố Đà Nẵng", "Tỉnh Bình Dương", "Biên Hòa", "Tịnh Biên, An Giang",
        "Remote",
    ];

    private ElasticsearchClient? _client;
    private ElasticsearchService? _service;
    private readonly string _index = $"jobs_region_test_{Guid.NewGuid():N}";

    public async Task InitializeAsync()
    {
        var url = Environment.GetEnvironmentVariable(ElasticsearchFactAttribute.UrlVariable);
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _client = new ElasticsearchClient(new ElasticsearchClientSettings(new Uri(url)));
        var options = Options.Create(new ElasticsearchOptions { Index = _index, RefreshOnWrite = true });
        var embeddings = new FakeEmbeddingClient();
        await new ElasticsearchInitializer(_client, options, embeddings, NullLogger<ElasticsearchInitializer>.Instance)
            .EnsureIndexCreatedAsync();
        _service = new ElasticsearchService(_client, options, embeddings, NullLogger<ElasticsearchService>.Instance);

        var jobs = Locations.Select((location, i) => new JobDocument
        {
            Id = $"job-{i}",
            Title = "Nhân viên kế toán",
            Description = "Kế toán tổng hợp",
            CompanyName = "Công ty thử",
            Location = location,
        });
        (await _service.BulkIndexJobsAsync(jobs)).Should().Be(Locations.Length);
    }

    public async Task DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.Indices.DeleteAsync(_index);
        }
    }

    private async Task<string[]> LocationsFound(SearchQuery query)
    {
        var result = await _service!.SearchJobsAsync(query with { Size = 100 });
        return result.Items.Select(j => j.Location).Order(StringComparer.Ordinal).ToArray();
    }

    [ElasticsearchFact]
    public async Task North_MatchesNorthernProvinces_NotStreetsNamedAfterThem()
    {
        (await LocationsFound(new SearchQuery(Region: VietnamRegions.North)))
            .Should().BeEquivalentTo("Hà Nội", "Ha Noi", "Hải Dương");
    }

    [ElasticsearchFact]
    public async Task Central_IncludesThanhHoaAndNgheAn_AndHueButNotNguyenHueStreet()
    {
        (await LocationsFound(new SearchQuery(Region: VietnamRegions.Central)))
            .Should().BeEquivalentTo("Thanh Hóa", "Nghệ An", "Đà Nẵng", "Huế", "Lâm Đồng", "Nguyễn Huệ, Huế",
                "TP.Đà Nẵng", "Thành phố Đà Nẵng");
    }

    [ElasticsearchFact]
    public async Task South_MatchesEverySpellingOfHoChiMinh()
    {
        (await LocationsFound(new SearchQuery(Region: VietnamRegions.South)))
            .Should().BeEquivalentTo(
                "Hồ Chí Minh", "Quận 1, TP.HCM", "Bình Dương",
                "Điện Biên Phủ, Hồ Chí Minh", "Xa lộ Hà Nội, Hồ Chí Minh", "Nguyễn Huệ, Quận 1, Hồ Chí Minh",
                "TP.Hồ Chí Minh", "TP HCM", "TPHCM", "Ho Chi Minh City, Vietnam", "Sài Gòn", "Saigon", "HCMC",
                "Tỉnh Bình Dương", "Tịnh Biên, An Giang");
    }

    [ElasticsearchFact]
    public async Task RegionAndLocation_MustBothMatch()
    {
        // Both rows contain "Nguyễn Huệ"; only one is in Huế.
        (await LocationsFound(new SearchQuery(Location: "Nguyễn Huệ", Region: VietnamRegions.Central)))
            .Should().BeEquivalentTo("Nguyễn Huệ, Huế");
    }

    [ElasticsearchTheory]
    [InlineData("Hồ Chí Minh")]
    [InlineData("TP. Hồ Chí Minh")]
    [InlineData("Thành phố Hồ Chí Minh")]
    [InlineData("TP.HCM")]
    [InlineData("tphcm")]
    [InlineData("HCM")]
    [InlineData("Sài Gòn")]
    [InlineData("Ho Chi Minh City")]
    public async Task Location_AnySpellingOfHoChiMinh_FindsJobsWrittenInEveryOther(string location)
    {
        (await LocationsFound(new SearchQuery(Location: location)))
            .Should().BeEquivalentTo(
                "Hồ Chí Minh", "Quận 1, TP.HCM", "Điện Biên Phủ, Hồ Chí Minh", "Xa lộ Hà Nội, Hồ Chí Minh",
                "Nguyễn Huệ, Quận 1, Hồ Chí Minh", "TP.Hồ Chí Minh", "TP HCM", "TPHCM",
                "Ho Chi Minh City, Vietnam", "Sài Gòn", "Saigon", "HCMC");
    }

    [ElasticsearchTheory]
    [InlineData("Đà Nẵng")]
    [InlineData("TP. Đà Nẵng")]
    [InlineData("TP.Đà Nẵng")]
    [InlineData("tp da nang")]
    [InlineData("Thành phố Đà Nẵng")]
    public async Task Location_WithOrWithoutCityPrefix_FindsTheSameJobs(string location)
    {
        (await LocationsFound(new SearchQuery(Location: location)))
            .Should().BeEquivalentTo("Đà Nẵng", "TP.Đà Nẵng", "Thành phố Đà Nẵng");
    }

    [ElasticsearchTheory]
    [InlineData("Bình Dương")]
    [InlineData("Tỉnh Bình Dương")]
    [InlineData("tinh binh duong")]
    public async Task Location_WithOrWithoutProvincePrefix_FindsTheSameJobs(string location)
    {
        (await LocationsFound(new SearchQuery(Location: location)))
            .Should().BeEquivalentTo("Bình Dương", "Tỉnh Bình Dương");
    }

    [ElasticsearchFact]
    public async Task Location_TownStartingWithTinh_DoesNotFindEveryBien()
    {
        (await LocationsFound(new SearchQuery(Location: "tinh bien"))).Should().BeEquivalentTo("Tịnh Biên, An Giang");
    }

    [ElasticsearchFact]
    public async Task Location_LongerAddress_IsStillAnExactPhrase()
    {
        (await LocationsFound(new SearchQuery(Location: "Quận 1, TP.HCM"))).Should().BeEquivalentTo("Quận 1, TP.HCM");
    }
}

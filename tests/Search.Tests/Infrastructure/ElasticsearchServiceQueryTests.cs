using System.Text;
using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Search.Core.Models;
using Search.Infrastructure.Configuration;
using Search.Infrastructure.Services;

namespace Search.Tests.Infrastructure;

/// <summary>
/// Asserts the query DSL that <see cref="ElasticsearchService"/> sends, so swapping the AND/OR
/// branches or dropping the CSV split fails a test instead of only failing against a real cluster.
/// </summary>
public class ElasticsearchServiceQueryTests
{
    private const string EmptySearchResponse =
        """{"took":1,"timed_out":false,"_shards":{"total":1,"successful":1,"skipped":0,"failed":0},"hits":{"total":{"value":0,"relation":"eq"},"max_score":null,"hits":[]}}""";

    private static async Task<JsonElement> SentFilters(SearchQuery query)
    {
        var bodies = await SentBodies(query);

        // A keyword query sends two requests (BM25 + kNN); the filters live on the BM25 one.
        return bodies.Single(b => b.TryGetProperty("query", out _))
            .GetProperty("query").GetProperty("bool").GetProperty("filter");
    }

    private static async Task<IReadOnlyList<JsonElement>> SentBodies(SearchQuery query)
    {
        var bodies = new List<byte[]>();
        var settings = new ElasticsearchClientSettings(
                new SingleNodePool(new Uri("http://localhost:9200")),
                new InMemoryRequestInvoker(Encoding.UTF8.GetBytes(EmptySearchResponse)))
            .DisableDirectStreaming()
            .OnRequestCompleted(call =>
            {
                if (call.RequestBodyInBytes is { } body)
                {
                    lock (bodies)
                        bodies.Add(body);
                }
            });
        var service = new ElasticsearchService(
            new ElasticsearchClient(settings),
            Options.Create(new ElasticsearchOptions { Index = "jobs" }),
            new FakeEmbeddingClient(),
            NullLogger<ElasticsearchService>.Instance);

        await service.SearchJobsAsync(query);

        lock (bodies)
            return bodies.Select(b =>
            {
                using var parsed = JsonDocument.Parse(b);
                return parsed.RootElement.Clone();
            }).ToArray();
    }

    // The region filter travels as a wrapper query (base64 JSON): a bool with one "should" per place name.
    private static JsonElement RegionClause(JsonElement filters) =>
        Unwrap(Clauses(filters, "wrapper").Single()).GetProperty("bool");

    private static JsonElement Unwrap(JsonElement wrapper)
    {
        var json = Convert.FromBase64String(wrapper.GetProperty("query").GetString()!);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static JsonElement[] Items(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToArray() : [element];

    // The client writes a single filter clause as an object and several as an array.
    private static IEnumerable<JsonElement> Clauses(JsonElement filters, string kind) =>
        (filters.ValueKind == JsonValueKind.Array ? filters.EnumerateArray().ToArray() : [filters])
            .Where(f => f.TryGetProperty(kind, out _))
            .Select(f => f.GetProperty(kind));

    private static string[] TermsValues(JsonElement filters, string field) =>
        Clauses(filters, "terms")
            .Where(t => t.TryGetProperty(field, out _))
            .SelectMany(t => t.GetProperty(field).EnumerateArray().Select(v => v.GetString()!))
            .ToArray();

    private static string[] TermValues(JsonElement filters, string field) =>
        Clauses(filters, "term")
            .Where(t => t.TryGetProperty(field, out _))
            .Select(t => t.GetProperty(field) is { ValueKind: JsonValueKind.Object } o
                ? o.GetProperty("value").GetString()!
                : t.GetProperty(field).GetString()!)
            .ToArray();

    [Fact]
    public async Task EmploymentType_Csv_IsOneTermsClauseWithEveryValue()
    {
        var filters = await SentFilters(new SearchQuery(EmploymentType: "fulltime,PartTime"));

        TermsValues(filters, "employment_type").Should().Equal("FullTime", "PartTime");
        TermValues(filters, "employment_type").Should().BeEmpty();
    }

    [Fact]
    public async Task ExperienceLevel_Csv_IsOneTermsClauseWithEveryValue()
    {
        var filters = await SentFilters(new SearchQuery(ExperienceLevel: "Mid,Senior"));

        TermsValues(filters, "experience_level").Should().Equal("Mid", "Senior");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("or")]
    public async Task Skills_Or_IsOneTermsClause(string? skillOp)
    {
        var filters = await SentFilters(new SearchQuery(Skills: "C#,React", SkillOp: skillOp));

        TermsValues(filters, "skills").Should().Equal("C#", "React");
        TermValues(filters, "skills").Should().BeEmpty();
    }

    [Fact]
    public async Task Skills_And_IsOneTermClausePerSkill()
    {
        var filters = await SentFilters(new SearchQuery(Skills: "C#,React", SkillOp: "and"));

        TermValues(filters, "skills").Should().Equal("C#", "React");
        TermsValues(filters, "skills").Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyActiveJobs_AreSearched()
    {
        var filters = await SentFilters(new SearchQuery());

        TermValues(filters, "status").Should().Equal("Active");
    }

    [Fact]
    public async Task Region_IsOnePhrasePerPlaceName_AnyOfWhichMatches()
    {
        var filters = await SentFilters(new SearchQuery(Region: "Central"));

        var region = RegionClause(filters);
        region.GetProperty("minimum_should_match").GetRawText().Trim('"').Should().Be("1");
        var names = Items(region.GetProperty("should"))
            .Select(s => s.GetProperty("intervals").GetProperty("location").GetProperty("match"))
            .ToArray();
        names.Select(m => m.GetProperty("query").GetString())
            .Should().Equal(VietnamRegions.PlacesIn(VietnamRegions.Central).Select(p => p.Name));
        names.Should().AllSatisfy(m =>
        {
            m.GetProperty("max_gaps").GetInt32().Should().Be(0);
            m.GetProperty("ordered").GetBoolean().Should().BeTrue();
        });
    }

    [Fact]
    public async Task Region_ProvinceNamedLikeAStreet_DoesNotMatchInsideTheStreet()
    {
        var filters = await SentFilters(new SearchQuery(Region: "central"));

        var hue = Items(RegionClause(filters).GetProperty("should"))
            .Select(s => s.GetProperty("intervals").GetProperty("location").GetProperty("match"))
            .Single(m => m.GetProperty("query").GetString() == "Huế");
        hue.GetProperty("filter").GetProperty("not_contained_by").GetProperty("match")
            .GetProperty("query").GetString().Should().Be("Nguyễn Huệ");
    }

    [Fact]
    public async Task NoRegion_AddsNoRegionClause()
    {
        var filters = await SentFilters(new SearchQuery(Location: "Hà Nội"));

        Clauses(filters, "wrapper").Should().BeEmpty();
    }

    [Fact]
    public async Task RegionAndLocation_AreBothRequired()
    {
        var filters = await SentFilters(new SearchQuery(Location: "Quận 1", Region: "south"));

        Clauses(filters, "match_phrase").Should().ContainSingle();
        RegionClause(filters);
    }

    [Fact]
    public async Task Region_AlsoFiltersTheVectorSearch()
    {
        var bodies = await SentBodies(new SearchQuery(Keyword: "kế toán", Region: "north"));

        var knn = bodies.Single(b => b.TryGetProperty("knn", out _)).GetProperty("knn");
        Items(knn).Should().AllSatisfy(k =>
            Items(k.GetProperty("filter")).Where(f => f.TryGetProperty("wrapper", out _))
                .Select(f => Unwrap(f.GetProperty("wrapper")).GetRawText())
                .Should().ContainSingle().Which.Should().Contain("\"intervals\""));
    }
}

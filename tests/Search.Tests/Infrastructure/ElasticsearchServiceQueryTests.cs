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
        // A keyword query sends two requests (BM25 + kNN); the BM25 one has a top-level query.
        var bm25 = (await SentBodies(query)).Single(b => b.TryGetProperty("query", out _));
        return bm25.GetProperty("query").GetProperty("bool").GetProperty("filter");
    }

    private static async Task<JsonElement> SentKnnFilters(SearchQuery query)
    {
        var knn = (await SentBodies(query)).Single(b => b.TryGetProperty("knn", out _));
        return knn.GetProperty("knn").GetProperty("filter");
    }

    private static async Task<List<JsonElement>> SentBodies(SearchQuery query)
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
            }).ToList();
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

    [Theory]
    [InlineData("TP.HCM")]
    [InlineData("Thành phố Hồ Chí Minh")]
    [InlineData("  sai gon ")]
    public async Task Location_SpellingOfHoChiMinh_MatchesAnyOfItsSpellings(string location)
    {
        var filters = await SentFilters(new SearchQuery(Location: location));

        var any = Clauses(filters, "bool").Should().ContainSingle().Subject;
        any.GetProperty("minimum_should_match").GetRawText().Trim('"').Should().Be("1");
        Items(any.GetProperty("should"))
            .Select(s => s.GetProperty("match_phrase").GetProperty("location").GetProperty("query").GetString())
            .Should().Equal(VietnamRegions.HoChiMinhSpellings);
    }

    [Theory]
    [InlineData("Đà Nẵng")]
    [InlineData("Quận 1, TP.HCM")]
    public async Task Location_AnyOtherText_IsOneExactPhrase(string location)
    {
        var filters = await SentFilters(new SearchQuery(Location: location));

        Clauses(filters, "match_phrase").Should().ContainSingle()
            .Which.GetProperty("location").GetProperty("query").GetString().Should().Be(location);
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

    // Four jobs (millions VND): both ends, "from 30" only, "up to 15" only, negotiable.
    private static readonly Dictionary<string, (double? Min, double? Max)> SalaryJobs = new()
    {
        ["both 10-25"] = (10_000_000, 25_000_000),
        ["from 30"] = (30_000_000, null),
        ["up to 15"] = (null, 15_000_000),
        ["negotiable"] = (null, null),
    };

    private static string[] MatchingSalaryJobs(JsonElement filters) =>
        SalaryJobs.Where(j => MatchesAll(filters, j.Value)).Select(j => j.Key).ToArray();

    [Fact]
    public async Task MinSalary_KeepsJobsWithOnlyAMinimum()
    {
        var filters = await SentFilters(new SearchQuery(MinSalary: 20_000_000));

        MatchingSalaryJobs(filters).Should().BeEquivalentTo("both 10-25", "from 30");
    }

    [Fact]
    public async Task MaxSalary_KeepsJobsWithOnlyAMaximum()
    {
        var filters = await SentFilters(new SearchQuery(MaxSalary: 20_000_000));

        MatchingSalaryJobs(filters).Should().BeEquivalentTo("both 10-25", "up to 15");
    }

    [Fact]
    public async Task SalaryRange_DropsNegotiableAndNonOverlappingJobs()
    {
        var filters = await SentFilters(new SearchQuery(MinSalary: 20_000_000, MaxSalary: 28_000_000));

        // "from 30" starts above the range; "up to 15" ends below it.
        MatchingSalaryJobs(filters).Should().BeEquivalentTo("both 10-25");
    }

    [Fact]
    public async Task SalaryFilter_IsAlsoAppliedToTheVectorRetriever()
    {
        var filters = await SentKnnFilters(new SearchQuery(Keyword: "backend", MinSalary: 20_000_000));

        MatchingSalaryJobs(filters).Should().BeEquivalentTo("both 10-25", "from 30");
    }

    // Minimal evaluator for the salary part of the filter DSL: range, exists and bool.
    // Clauses on other fields (status, location, ...) are treated as matching.
    private static bool MatchesAll(JsonElement clauses, (double? Min, double? Max) job) =>
        AsArray(clauses).All(c => Matches(c, job));

    private static IEnumerable<JsonElement> AsArray(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToArray() : [element];

    private static double? Field((double? Min, double? Max) job, string field) => field switch
    {
        "salary_min" => job.Min,
        "salary_max" => job.Max,
        _ => throw new InvalidOperationException($"unexpected field {field}"),
    };

    private static bool Matches(JsonElement clause, (double? Min, double? Max) job)
    {
        if (clause.TryGetProperty("range", out var range))
        {
            var (field, bounds) = range.EnumerateObject().Select(p => (p.Name, p.Value)).Single();
            if (!field.StartsWith("salary_"))
                return true;
            var value = Field(job, field);
            if (value is null)
                return false;
            if (bounds.TryGetProperty("gte", out var gte) && value < gte.GetDouble())
                return false;
            if (bounds.TryGetProperty("lte", out var lte) && value > lte.GetDouble())
                return false;
            return true;
        }

        if (clause.TryGetProperty("exists", out var exists))
        {
            var field = exists.GetProperty("field").GetString()!;
            return !field.StartsWith("salary_") || Field(job, field) is not null;
        }

        if (clause.TryGetProperty("bool", out var b))
        {
            bool All(string kind) => !b.TryGetProperty(kind, out var c) || AsArray(c).All(x => Matches(x, job));
            if (!All("filter") || !All("must"))
                return false;
            if (b.TryGetProperty("must_not", out var mustNot) && AsArray(mustNot).Any(x => Matches(x, job)))
                return false;
            if (b.TryGetProperty("should", out var should))
            {
                var required = b.TryGetProperty("minimum_should_match", out var msm)
                    ? int.Parse(msm.ToString())
                    : b.TryGetProperty("filter", out _) || b.TryGetProperty("must", out _) ? 0 : 1;
                return AsArray(should).Count(x => Matches(x, job)) >= required;
            }

            return true;
        }

        return true;
    }
}

using Microsoft.AspNetCore.Mvc;
using Search.Api.DTOs;
using Search.Core.Interfaces;
using Search.Core.Models;

namespace Search.Api.Endpoints;

public static class SearchEndpoints
{
    private const int MaxSemanticQueryLength = 500;
    private const int MaxSemanticSize = 20;
    private const int MaxKeywordLength = 200;
    private const int MaxLocationLength = 100;
    private const int MaxCsvItems = 20;
    private const int MaxCsvItemLength = 50;

    public static void MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/search")
            .WithTags("Search");

        // GET /api/search/jobs (SRS SEARCH-01-02 -> SEARCH-01-05)
        group.MapGet("/jobs", async (
            [FromQuery] string? q,
            [FromQuery] string? location,
            [FromQuery] string? category,
            [FromQuery] string? employmentType,
            [FromQuery] string? experienceLevel,
            [FromQuery] decimal? minSalary,
            [FromQuery] decimal? maxSalary,
            [FromQuery] string? skills,
            [FromQuery] string? skillOp,
            [FromQuery] string? region,
            [FromQuery] int page = 0,
            [FromQuery] int size = 20,
            [FromQuery] string? sortBy = null,
            [FromServices] ISearchService searchService = null!,
            [FromServices] ISearchCache cache = null!,
            CancellationToken cancellationToken = default) =>
        {
            if (page < 0)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Invalid pagination",
                    Detail = "Page index must be greater than or equal to 0."
                });
            }

            if (size < 1 || size > 100)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Invalid page size",
                    Detail = "Page size must be between 1 and 100."
                });
            }

            if (!SearchQuery.IsValidSkillOp(skillOp))
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Invalid skillOp",
                    Detail = "skillOp must be 'and' or 'or' (default 'or')."
                });
            }

            if (!VietnamRegions.IsValid(region))
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Invalid region",
                    Detail = "region must be 'north', 'central' or 'south'."
                });
            }

            if (q is not null && q.Length > MaxKeywordLength)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Query too long",
                    Detail = $"Query parameter 'q' must be at most {MaxKeywordLength} characters."
                });
            }

            if (location is not null && location.Length > MaxLocationLength)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Location too long",
                    Detail = $"Location parameter must be at most {MaxLocationLength} characters."
                });
            }

            if (ExceedsCsvBounds(skills) || ExceedsCsvBounds(employmentType) || ExceedsCsvBounds(experienceLevel))
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Filter too large",
                    Detail = $"Each CSV filter accepts at most {MaxCsvItems} values of up to {MaxCsvItemLength} characters each."
                });
            }

            // long: a huge page would overflow int to a negative offset and pass the check.
            var from = (long)page * size;
            if (from > SearchQuery.MaxOffset)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Pagination limit exceeded",
                    Detail = $"Offset (page * size) must not exceed {SearchQuery.MaxOffset}. Use a more specific query to narrow results."
                });
            }

            var searchQuery = new SearchQuery(
                Keyword: q,
                Location: location,
                Category: category,
                EmploymentType: employmentType,
                ExperienceLevel: experienceLevel,
                MinSalary: minSalary,
                MaxSalary: maxSalary,
                Skills: skills,
                Page: page,
                Size: size,
                SortBy: sortBy,
                SkillOp: skillOp,
                Region: region
            );

            // Cache-aside with early return on hit (review B-1): SetAsync must
            // NOT run for cached results — it would rewrite the same value and
            // reset the TTL on every hit.
            var cached = await cache.GetAsync(searchQuery, cancellationToken);
            if (cached.Result is not null)
            {
                return Results.Ok(JobSearchResponseDto.FromResult(cached.Result));
            }

            var result = await searchService.SearchJobsAsync(searchQuery, cancellationToken);
            await cache.SetAsync(searchQuery, cached.Generation, result, cancellationToken);

            return Results.Ok(JobSearchResponseDto.FromResult(result));
        })
        .WithName("SearchJobs")
        .WithSummary("Search jobs with full-text keywords, location and filters")
        .Produces<JobSearchResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // GET /api/search/jobs/semantic: kNN over the job embeddings. Only Active jobs; no keyword or filter parameters yet.
        group.MapGet("/jobs/semantic", async (
            [FromQuery] string? q,
            [FromQuery] int size = 10,
            [FromServices] ISearchService searchService = null!,
            CancellationToken cancellationToken = default) =>
        {
            var text = q?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Missing query parameter",
                    Detail = "Query parameter 'q' is required for semantic search."
                });
            }

            if (text.Length > MaxSemanticQueryLength)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Query too long",
                    Detail = $"Query must be at most {MaxSemanticQueryLength} characters."
                });
            }

            if (size < 1 || size > MaxSemanticSize)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Invalid page size",
                    Detail = $"Size must be between 1 and {MaxSemanticSize}."
                });
            }

            try
            {
                var hits = await searchService.SearchSemanticAsync(text, size, cancellationToken);
                return Results.Ok(new SemanticSearchResponseDto(
                    hits.Select(SemanticJobDto.FromHit).ToList()));
            }
            catch (EmbeddingUnavailableException)
            {
                // No keyword fallback: a silent switch would return different results without saying so.
                return Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Semantic search unavailable",
                    detail: "The embedding service is unavailable. Retry later.");
            }
        })
        .WithName("SemanticSearchJobs")
        .WithSummary("Search jobs by meaning (embedding similarity)")
        .Produces<SemanticSearchResponseDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // GET /api/search/suggest (SRS 3.4.3)
        group.MapGet("/suggest", async (
            [FromQuery] string? q,
            [FromQuery] int limit = 10,
            [FromServices] ISearchService searchService = null!,
            CancellationToken cancellationToken = default) =>
        {
            if (string.IsNullOrWhiteSpace(q))
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Missing query parameter",
                    Detail = "Query parameter 'q' is required for suggestions."
                });
            }

            if (q.Length > MaxKeywordLength)
            {
                return Results.BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Query too long",
                    Detail = $"Query parameter 'q' must be at most {MaxKeywordLength} characters."
                });
            }

            var suggestions = await searchService.SuggestAsync(q, limit, cancellationToken);
            return Results.Ok(suggestions);
        })
        .WithName("SuggestJobs")
        .WithSummary("Get autocomplete suggestions for jobs")
        .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);
    }

    private static bool ExceedsCsvBounds(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return false;

        var items = SearchQuery.SplitCsv(csv);
        return items.Count > MaxCsvItems || items.Any(item => item.Length > MaxCsvItemLength);
    }
}

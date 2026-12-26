namespace Search.Core.Models;

public record SearchResult<T>(
    IReadOnlyList<T> Items,
    long Total,
    int Page,
    int Size,
    int TotalPages,
    string? Message = null
)
{
    public static SearchResult<T> Empty(int page = 0, int size = 20, string message = "No jobs found matching your criteria")
        => new(Array.Empty<T>(), 0, page, size, 0, message);

    /// <summary>
    /// <paramref name="total"/> is the real hit count; <c>TotalPages</c> counts only the pages
    /// whose offset is within <see cref="SearchQuery.MaxOffset"/>, so a client paging up to
    /// the last reported page never gets the endpoint's 400.
    /// </summary>
    public static SearchResult<T> Create(IReadOnlyList<T> items, long total, int page, int size)
    {
        if (size <= 0)
        {
            return new(items, total, page, size, 0);
        }

        var allPages = (total + size - 1) / size;
        var servablePages = SearchQuery.MaxOffset / size + 1;
        return new(items, total, page, size, (int)Math.Min(allPages, servablePages));
    }
}

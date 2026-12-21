namespace Search.Core.Models;

/// <summary>
/// Result of a search-cache read. <see cref="Generation"/> is the cache generation the
/// read used; a result computed after a miss must be stored under that same generation,
/// so that an invalidation landing while the query ran orphans it.
/// </summary>
public sealed record SearchCacheLookup(SearchResult<JobDocument>? Result, long Generation);

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Search.Core.Interfaces;
using Search.Infrastructure.Configuration;

namespace Search.Infrastructure.Services;

/// <summary>
/// Embeds search queries (hybrid keyword and semantic text) with a cache in front of ai-svc, so a
/// repeated query does not run the CPU model again. Query text is normalised (trimmed, whitespace
/// collapsed, lower-cased; diacritics kept) and the normalised text is what gets embedded, so every
/// variant of a query gets the same vector. Document embedding at index time does not go through here.
/// Cache failures fall through to ai-svc, like <see cref="RedisSearchCache"/>.
/// Cache misses share <see cref="HybridSearchOptions.MaxConcurrentEmbeddings"/> slots; a query that cannot
/// get one within <see cref="HybridSearchOptions.EmbeddingQueueTimeoutMs"/> is reported as unavailable,
/// which the callers already handle (hybrid falls back to keywords, semantic returns 503).
/// </summary>
public partial class QueryEmbedder
{
    /// <summary>Longer queries are embedded but not cached: they are rarely repeated.</summary>
    public const int MaxCachedQueryLength = 256;

    private static readonly TimeSpan EmbeddingTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan ModelInfoTtl = TimeSpan.FromMinutes(10);

    private readonly IEmbeddingClient _client;
    private readonly IDistributedCache _cache;
    private readonly ILogger<QueryEmbedder> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly int _maxSlots;
    private readonly TimeSpan _queueTimeout;
    private EmbeddingModelInfo? _model;
    private long _modelExpiresAt;

    public QueryEmbedder(
        IEmbeddingClient client,
        IDistributedCache cache,
        IOptions<HybridSearchOptions> options,
        ILogger<QueryEmbedder> logger)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
        var limits = options.Value;
        limits.ValidateEmbeddingLimits();
        _maxSlots = limits.MaxConcurrentEmbeddings;
        _slots = new SemaphoreSlim(_maxSlots, _maxSlots);
        _queueTimeout = TimeSpan.FromMilliseconds(limits.EmbeddingQueueTimeoutMs);
    }

    /// <summary>One vector for the query. Throws <see cref="EmbeddingUnavailableException"/> when ai-svc cannot answer.</summary>
    public async Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(text);
        if (normalized.Length > MaxCachedQueryLength)
            return await EmbedAsync(normalized, cancellationToken);

        // The model is part of the key: a new model must never be answered with the old model's vectors.
        var model = await GetModelAsync(cancellationToken);
        var key = CacheKey(model, normalized);

        var cached = await TryGetAsync(key, model.Dimension, cancellationToken);
        if (cached is not null)
            return cached;

        var vector = await EmbedAsync(normalized, cancellationToken);
        await TrySetAsync(key, vector, cancellationToken);
        return vector;
    }

    internal static string Normalize(string text) =>
        Whitespace().Replace(text.Trim(), " ").ToLowerInvariant();

    private async Task<float[]> EmbedAsync(string normalized, CancellationToken cancellationToken)
    {
        if (!await _slots.WaitAsync(_queueTimeout, cancellationToken))
        {
            _logger.LogWarning("Query embedding skipped: all {Slots} embedding slots are busy", _maxSlots);
            throw new EmbeddingUnavailableException("Embedding service is busy: no free query embedding slot.");
        }

        try
        {
            return (await _client.EmbedAsync([normalized], cancellationToken))[0];
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<EmbeddingModelInfo> GetModelAsync(CancellationToken cancellationToken)
    {
        var model = _model;
        if (model is not null && Environment.TickCount64 < Volatile.Read(ref _modelExpiresAt))
            return model;

        model = await _client.GetModelInfoAsync(cancellationToken);
        _model = model;
        Volatile.Write(ref _modelExpiresAt, Environment.TickCount64 + (long)ModelInfoTtl.TotalMilliseconds);
        return model;
    }

    private static string CacheKey(EmbeddingModelInfo model, string normalized)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
        // IDistributedCache prefixes the instance name ("search:"), giving search:emb:{model}:{dim}:{sha256}.
        return $"emb:{model.Model}:{model.Dimension}:{hash}";
    }

    private async Task<float[]?> TryGetAsync(string key, int dimension, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await _cache.GetAsync(key, cancellationToken);
            if (bytes is null || bytes.Length != dimension * sizeof(float))
                return null;
            var vector = new float[dimension];
            Buffer.BlockCopy(bytes, 0, vector, 0, bytes.Length);
            return vector;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Query embedding cache GET failed");
            return null;
        }
    }

    private async Task TrySetAsync(string key, float[] vector, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = new byte[vector.Length * sizeof(float)];
            Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
            await _cache.SetAsync(key, bytes, new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = EmbeddingTtl,
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Query embedding cache SET failed");
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

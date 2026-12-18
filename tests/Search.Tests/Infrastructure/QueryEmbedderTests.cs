using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Search.Core.Interfaces;
using Search.Infrastructure.Configuration;
using Search.Infrastructure.Services;
using Xunit;

namespace Search.Tests.Infrastructure;

public class QueryEmbedderTests
{
    private static IDistributedCache MemoryCache() =>
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private static QueryEmbedder Build(IEmbeddingClient client, IDistributedCache? cache = null, HybridSearchOptions? options = null) =>
        new(client, cache ?? MemoryCache(), Options.Create(options ?? new HybridSearchOptions()), NullLogger<QueryEmbedder>.Instance);

    [Fact]
    public async Task Repeated_query_is_embedded_once()
    {
        var client = new FakeEmbeddingClient();
        var embedder = Build(client);

        var first = await embedder.EmbedQueryAsync("java backend");
        var second = await embedder.EmbedQueryAsync("java backend");

        Assert.Single(client.Batches);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Case_and_spacing_variants_share_one_embedding_of_the_normalized_text()
    {
        var client = new FakeEmbeddingClient();
        var embedder = Build(client);

        await embedder.EmbedQueryAsync(" Java  Backend ");
        await embedder.EmbedQueryAsync("java backend");

        var batch = Assert.Single(client.Batches);
        Assert.Equal(["java backend"], batch);
    }

    [Fact]
    public async Task Vietnamese_diacritics_are_kept_in_the_key()
    {
        var client = new FakeEmbeddingClient();
        var embedder = Build(client);

        await embedder.EmbedQueryAsync("lập trình");
        await embedder.EmbedQueryAsync("lap trinh");

        Assert.Equal(2, client.Batches.Count);
    }

    [Fact]
    public async Task Long_query_is_not_cached()
    {
        var client = new FakeEmbeddingClient();
        var embedder = Build(client);
        var text = new string('a', QueryEmbedder.MaxCachedQueryLength + 1);

        await embedder.EmbedQueryAsync(text);
        await embedder.EmbedQueryAsync(text);

        Assert.Equal(2, client.Batches.Count);
    }

    [Fact]
    public async Task Broken_cache_falls_back_to_the_embedding_service()
    {
        var client = new FakeEmbeddingClient();
        var embedder = Build(client, new ThrowingCache());

        var vector = await embedder.EmbedQueryAsync("java backend");

        Assert.Equal(new float[] { 12, 1, 0 }, vector);
    }

    [Fact]
    public async Task Unavailable_embedding_service_is_reported_and_not_cached()
    {
        var client = new FakeEmbeddingClient { Fail = true };
        var embedder = Build(client);

        await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => embedder.EmbedQueryAsync("java"));
        client.Fail = false;
        await embedder.EmbedQueryAsync("java");

        Assert.Single(client.Batches);
    }

    [Fact]
    public async Task Query_waiting_longer_than_the_queue_timeout_for_a_slot_is_reported_unavailable()
    {
        var client = new BlockingEmbeddingClient();
        var embedder = Build(client, options: new HybridSearchOptions { MaxConcurrentEmbeddings = 1, EmbeddingQueueTimeoutMs = 50 });

        var inFlight = embedder.EmbedQueryAsync("first query");
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var busy = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => embedder.EmbedQueryAsync("second query"));
        client.Release.SetResult();
        await inFlight;

        Assert.Contains("busy", busy.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["first query"], client.Texts);
    }

    [Fact]
    public async Task Cached_query_is_answered_while_every_slot_is_busy()
    {
        var client = new BlockingEmbeddingClient();
        var embedder = Build(client, options: new HybridSearchOptions { MaxConcurrentEmbeddings = 1, EmbeddingQueueTimeoutMs = 50 });
        client.Release.SetResult();
        await embedder.EmbedQueryAsync("cached query");

        client.Reset();
        var inFlight = embedder.EmbedQueryAsync("slow query");
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var cached = await embedder.EmbedQueryAsync("cached query");
        client.Release.SetResult();
        await inFlight;

        Assert.Equal(new float[] { 12, 1, 0 }, cached);
    }

    [Fact]
    public void Max_concurrent_embeddings_must_be_positive()
    {
        var options = new HybridSearchOptions { MaxConcurrentEmbeddings = 0 };

        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    /// <summary>Holds every embed call until <see cref="Release"/> completes; vectors are [length, 1, 0].</summary>
    private sealed class BlockingEmbeddingClient : IEmbeddingClient
    {
        public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Texts { get; } = new();

        public void Reset()
        {
            Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Texts.Clear();
        }

        public Task<EmbeddingModelInfo> GetModelInfoAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new EmbeddingModelInfo("fake-model", 3));

        public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            lock (Texts)
                Texts.AddRange(texts);
            Started.TrySetResult();
            await Release.Task;
            return texts.Select(t => new float[] { t.Length, 1f, 0f }).ToArray();
        }
    }

    private sealed class ThrowingCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("redis down");
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("redis down");
        public void Refresh(string key) => throw new InvalidOperationException("redis down");
        public Task RefreshAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("redis down");
        public void Remove(string key) => throw new InvalidOperationException("redis down");
        public Task RemoveAsync(string key, CancellationToken token = default) => throw new InvalidOperationException("redis down");
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new InvalidOperationException("redis down");
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw new InvalidOperationException("redis down");
    }
}

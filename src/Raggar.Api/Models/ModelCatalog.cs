using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using OpenAI;
using Raggar.Api.Persistence;
using Raggar.Clients.MinerU.Models;
using Raggar.Rerank;
using System.ClientModel;

namespace Raggar.Api.Models;

/// <summary>A configured model endpoint. Rows are data, not constants, so they can be changed.</summary>
public sealed class ModelConfig
{
    public required string Id { get; set; }

    /// <summary><c>embedding</c>, <c>chat</c> or <c>rerank</c>.</summary>
    public required string Kind { get; set; }

    public string Provider { get; set; } = "openai-compatible";

    public required string BaseUrl { get; set; }

    public required string Model { get; set; }

    /// <summary>Secret reference, not the secret: a row is copied into logs and backups.</summary>
    public string? ApiKey { get; set; }

    /// <summary><c>logit</c> or <c>probability</c>; only rerankers care.</summary>
    public string? ScoreScale { get; set; }

    public int? Dimensions { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Identity of everything a client is built from.</summary>
    public string Fingerprint => $"{Kind}|{BaseUrl}|{Model}|{ApiKey}|{ScoreScale}|{Provider}";
}

/// <summary>
/// Reads model rows with a short cache, so a changed row takes effect within seconds instead of a
/// restart.
/// </summary>
/// <remarks>
/// The cache is short rather than invalidated everywhere on purpose: a stale client for a few
/// seconds is harmless, while a missing invalidation path is a bug that only shows up in
/// production. The update endpoint also invalidates explicitly, so the common case is immediate.
/// </remarks>
public sealed class ModelCatalog(IServiceScopeFactory scopeFactory, IMemoryCache cache)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    public async Task<ModelConfig?> FindAsync(string kind, string? id, CancellationToken cancellationToken)
    {
        string key = $"model:{kind}:{id ?? "(default)"}";
        if (cache.TryGetValue(key, out ModelConfig? cached))
        {
            return cached;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        ModelConfig? config = id is null
            ? await dbContext.ModelConfigs
                .Where(candidate => candidate.Kind == kind && candidate.Enabled)
                .OrderBy(candidate => candidate.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
            : await dbContext.ModelConfigs
                .FirstOrDefaultAsync(candidate => candidate.Id == id && candidate.Kind == kind, cancellationToken)
                .ConfigureAwait(false);

        cache.Set(key, config, Lifetime);
        return config;
    }

    public async Task<IReadOnlyList<ModelConfig>> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        return await dbContext.ModelConfigs
            .OrderBy(config => config.Kind)
            .ThenBy(config => config.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Returns an already-cached row, for callers that cannot await.
    /// </summary>
    /// <remarks>
    /// The AG-UI endpoint picks an agent synchronously from the request, so it cannot go to the
    /// database for the model row. Missing means "ask once through the async path first" — the
    /// startup seeder and the first chat turn both populate this cache.
    /// </remarks>
    public ModelConfig? TryGetCached(string kind, string? id = null) =>
        cache.TryGetValue($"model:{kind}:{id ?? "(default)"}", out ModelConfig? cached) ? cached : null;

    /// <summary>Drops the cached rows so the next resolve sees the new values.</summary>
    public void Invalidate()
    {
        // The cache is small (a handful of rows) and memory-only; clearing it costs nothing and
        // avoids tracking which keys a change affected.
        if (cache is MemoryCache memoryCache)
        {
            memoryCache.Clear();
        }
    }
}

/// <summary>
/// Builds and reuses clients from model rows.
/// </summary>
/// <remarks>
/// Clients are cached by <see cref="ModelConfig.Fingerprint"/>, so rotating an endpoint produces a
/// new client and keeps the old one alive until its last request finishes. That is also why the
/// embedding and chat clients are never shared: in this deployment they are different ports on the
/// same host, and one client carries one base address.
/// </remarks>
public sealed class ModelClientCache
{
    private readonly ConcurrentDictionary<string, IEmbeddingGenerator<string, Embedding<float>>> _embeddings = new();
    private readonly ConcurrentDictionary<string, IChatClient> _chats = new();
    private readonly ConcurrentDictionary<string, IReranker> _rerankers = new();

    public IEmbeddingGenerator<string, Embedding<float>> GetEmbedding(ModelConfig config)
    {
        RequireKind(config, "embedding");

        return _embeddings.GetOrAdd(config.Fingerprint, _ =>
        {
            var client = new OpenAIClient(
                new ApiKeyCredential(config.ApiKey ?? "not-needed"),
                new OpenAIClientOptions { Endpoint = new Uri(config.BaseUrl) });

            return client.GetEmbeddingClient(config.Model).AsIEmbeddingGenerator();
        });
    }

    public IChatClient GetChat(ModelConfig config)
    {
        RequireKind(config, "chat");

        return _chats.GetOrAdd(config.Fingerprint, _ =>
        {
            var client = new OpenAIClient(
                new ApiKeyCredential(config.ApiKey ?? "not-needed"),
                new OpenAIClientOptions { Endpoint = new Uri(config.BaseUrl) });

            return client.GetChatClient(config.Model).AsIChatClient();
        });
    }

    public IReranker GetReranker(ModelConfig config)
    {
        RequireKind(config, "rerank");

        return _rerankers.GetOrAdd(config.Fingerprint, _ => new RerankerHttpClient(new RerankerHttpOptions
        {
            BaseUrl = config.BaseUrl,
            Model = config.Model,
            ApiKey = config.ApiKey,
            ScoreScale = string.Equals(config.ScoreScale, "logit", StringComparison.OrdinalIgnoreCase)
                ? RerankScoreScale.Logit
                : RerankScoreScale.Probability,
        }));
    }

    private static void RequireKind(ModelConfig config, string kind)
    {
        if (!string.Equals(config.Kind, kind, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Model '{config.Id}' is configured as '{config.Kind}', not '{kind}'.");
        }
    }
}

/// <summary>Resolves the clients a request needs, from the catalog.</summary>
public sealed class ModelRuntime(ModelCatalog catalog, ModelClientCache clients)
{
    /// <summary>Embedding generator for a space's model. Throws when the row is missing or off.</summary>
    public async Task<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(
        string modelId,
        CancellationToken cancellationToken)
    {
        ModelConfig config = await catalog.FindAsync("embedding", modelId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Embedding model '{modelId}' is not in the catalog. Add it with PUT /api/models/{modelId}.");

        if (!config.Enabled)
        {
            throw new InvalidOperationException($"Embedding model '{modelId}' is disabled.");
        }

        return clients.GetEmbedding(config);
    }

    public async Task<IChatClient> ChatAsync(CancellationToken cancellationToken)
    {
        ModelConfig config = await catalog.FindAsync("chat", null, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "No enabled chat model is configured. Add one with PUT /api/models/{id}.");

        return clients.GetChat(config);
    }

    /// <summary>The reranker, or null when none is configured — degraded search is better than none.</summary>
    public async Task<IReranker?> RerankerAsync(CancellationToken cancellationToken)
    {
        ModelConfig? config = await catalog.FindAsync("rerank", null, cancellationToken).ConfigureAwait(false);
        return config is { Enabled: true } ? clients.GetReranker(config) : null;
    }
}
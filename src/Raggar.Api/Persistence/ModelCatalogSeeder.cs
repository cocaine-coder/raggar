using Microsoft.EntityFrameworkCore;
using Raggar.Api.Chat;
using Raggar.Api.Ingestion;
using Raggar.Api.Models;
using Raggar.Api.Persistence;

namespace Raggar.Api.Persistence;

/// <summary>
/// Fills the model catalog from configuration the first time it is empty.
/// </summary>
/// <remarks>
/// The catalog is the source of truth once seeded — configuration is only an initial value, which is
/// what lets an operator change an endpoint at runtime without losing it on the next restart. Only
/// the three well-known ids are seeded, so a deployment that wants different ones can simply
/// configure them.
/// </remarks>
public sealed class ModelCatalogSeeder(
    IServiceScopeFactory scopeFactory,
    EmbeddingOptions embeddingOptions,
    ChatModelOptions chatOptions,
    RerankOptions rerankOptions,
    ILogger<ModelCatalogSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        bool any = await dbContext.ModelConfigs.AnyAsync(cancellationToken).ConfigureAwait(false);
        if (any)
        {
            return;
        }

        var configs = new List<ModelConfig>
        {
            new()
            {
                Id = embeddingOptions.Model,
                Kind = "embedding",
                BaseUrl = embeddingOptions.BaseUrl.TrimEnd('/'),
                Model = embeddingOptions.Model,
                ApiKey = embeddingOptions.ApiKey,
                Dimensions = embeddingOptions.Dimensions,
                Provider = "openai-compatible",
            },
            new()
            {
                Id = chatOptions.Model,
                Kind = "chat",
                BaseUrl = chatOptions.BaseUrl.TrimEnd('/'),
                Model = chatOptions.Model,
                ApiKey = chatOptions.ApiKey,
                Provider = "openai-compatible",
            },
        };

        if (rerankOptions.Enabled)
        {
            configs.Add(new ModelConfig
            {
                Id = rerankOptions.Model,
                Kind = "rerank",
                BaseUrl = rerankOptions.BaseUrl.TrimEnd('/'),
                Model = rerankOptions.Model,
                ApiKey = rerankOptions.ApiKey,
                ScoreScale = rerankOptions.ScoreScale,
                Provider = "cohere-compatible",
            });
        }

        dbContext.ModelConfigs.AddRange(configs);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Seeded {Count} model(s): {Ids}.",
            configs.Count,
            string.Join(", ", configs.Select(config => $"{config.Kind}:{config.Id}")));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
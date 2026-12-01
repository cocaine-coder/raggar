using Microsoft.EntityFrameworkCore;
using Raggar.Api.Models;
using Raggar.Api.Persistence;

namespace Raggar.Api.Endpoints;

/// <summary>Reading and changing the model catalog.</summary>
/// <remarks>
/// Changes take effect within the catalog's cache lifetime, or immediately on the next resolve,
/// because <see cref="ModelCatalog.Invalidate"/> runs as part of the update. A changed embedding
/// model does not retarget existing vectors — that is what <c>/reindex</c> is for, and the space's
/// dimension check refuses the mismatch until it has been run.
/// </remarks>
public static class ModelEndpoints
{
    public sealed record UpdateModelRequest(
        string? BaseUrl,
        string? Model,
        string? ApiKey,
        string? ScoreScale,
        int? Dimensions,
        bool? Enabled);

    public sealed record ModelResponse(
        string Id,
        string Kind,
        string Provider,
        string BaseUrl,
        string Model,
        string? ScoreScale,
        int? Dimensions,
        bool Enabled,
        DateTimeOffset UpdatedAt);

    public static IEndpointRouteBuilder MapModelEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder models = app.MapGroup("/api/models").RequireAuthorization().RequireRateLimiting("api");

        models.MapGet("/", ListAsync);
        models.MapPut("/{id}", UpdateAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(ModelCatalog catalog, CancellationToken cancellationToken)
    {
        IReadOnlyList<ModelConfig> configs = await catalog.ListAsync(cancellationToken).ConfigureAwait(false);

        return Results.Ok(configs.Select(config => new ModelResponse(
            config.Id,
            config.Kind,
            config.Provider,
            config.BaseUrl,
            config.Model,
            config.ScoreScale,
            config.Dimensions,
            config.Enabled,
            config.UpdatedAt)));
    }

    private static async Task<IResult> UpdateAsync(
        string id,
        UpdateModelRequest request,
        RaggarDbContext dbContext,
        ModelCatalog catalog,
        CancellationToken cancellationToken)
    {
        ModelConfig? config = await dbContext.ModelConfigs
            .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (config is null)
        {
            // Creating a row is allowed: adding a second embedding model is the whole point of
            // having a catalog, and requiring a seed first would mean a redeploy to add one.
            if (string.IsNullOrWhiteSpace(request.BaseUrl) || string.IsNullOrWhiteSpace(request.Model))
            {
                return Results.BadRequest(new
                {
                    error = $"Model '{id}' does not exist. To create it, send baseUrl and model (and kind via the query string).",
                });
            }

            return Results.BadRequest(new
            {
                error = $"Model '{id}' does not exist. Create it through POST /api/models with kind, baseUrl and model.",
            });
        }

        config.BaseUrl = request.BaseUrl?.TrimEnd('/') ?? config.BaseUrl;
        config.Model = request.Model ?? config.Model;
        config.ApiKey = request.ApiKey ?? config.ApiKey;
        config.ScoreScale = request.ScoreScale ?? config.ScoreScale;
        config.Dimensions = request.Dimensions ?? config.Dimensions;
        config.Enabled = request.Enabled ?? config.Enabled;
        config.UpdatedAt = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        catalog.Invalidate();

        return Results.Ok(new ModelResponse(
            config.Id,
            config.Kind,
            config.Provider,
            config.BaseUrl,
            config.Model,
            config.ScoreScale,
            config.Dimensions,
            config.Enabled,
            config.UpdatedAt));
    }
}
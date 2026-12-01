using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Raggar.Api.Domain;
using Raggar.Api.Ingestion;
using Raggar.Api.Persistence;
using Raggar.Api.Retrieval;

namespace Raggar.Api.Endpoints;

/// <summary>Spaces, documents and search. Every route here is tenant-scoped and authenticated.</summary>
public static class SpaceEndpoints
{
    /// <summary>Largest upload accepted. MinerU itself takes larger, but a single PDF above this is a
    /// mistake more often than a requirement.</summary>
    private const long MaxUploadBytes = 200L * 1024 * 1024;

    public sealed record CreateSpaceRequest(string Name, string? EmbeddingModel, int? MaxTokens, int? OverlapTokens, int? TopK, int? RerankCap);

    public sealed record SpaceResponse(Guid Id, string Name, string EmbeddingModel, int Dimensions, int MaxTokens, int OverlapTokens, int TopK, int RerankCap);

    public sealed record SearchRequest(string Query, int? TopK);

    public sealed record EvaluateRequest(int? K, IReadOnlyList<Raggar.Api.Evaluation.EvaluationCaseRequest> Cases);

    public sealed record UploadResponse(Guid DocumentId, Guid JobId, bool Reingested);

    public static IEndpointRouteBuilder MapSpaceEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder spaces = app.MapGroup("/api/spaces").RequireAuthorization().RequireRateLimiting("api");

        spaces.MapGet("/", ListSpacesAsync);
        spaces.MapGet("/{spaceId:guid}", GetSpaceAsync);
        spaces.MapPost("/", CreateSpaceAsync);
        spaces.MapPost("/{spaceId:guid}/documents", UploadDocumentAsync).DisableAntiforgery();
        spaces.MapGet("/{spaceId:guid}/documents", ListDocumentsAsync);
        spaces.MapPost("/{spaceId:guid}/search", SearchAsync);
        spaces.MapPost("/{spaceId:guid}/reindex", ReindexAsync);
        spaces.MapPost("/{spaceId:guid}/evaluate", EvaluateAsync);

        app.MapDelete("/api/documents/{documentId:guid}", DeleteDocumentAsync).RequireAuthorization().RequireRateLimiting("api");
        app.MapGet("/api/jobs/{jobId:guid}", GetJobAsync).RequireAuthorization().RequireRateLimiting("api");

        return app;
    }

    private static async Task<IResult> ListSpacesAsync(RaggarDbContext dbContext, CancellationToken cancellationToken)
    {
        var spaces = await dbContext.Spaces
            .OrderBy(space => space.Name)
            .Select(space => new SpaceResponse(
                space.Id, space.Name, space.EmbeddingModel, space.Dimensions,
                space.MaxTokens, space.OverlapTokens, space.TopK, space.RerankCap))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(spaces);
    }

    private static async Task<IResult> GetSpaceAsync(
        Guid spaceId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var space = await dbContext.Spaces
            .Where(candidate => candidate.Id == spaceId)
            .Select(candidate => new SpaceResponse(
                candidate.Id, candidate.Name, candidate.EmbeddingModel, candidate.Dimensions,
                candidate.MaxTokens, candidate.OverlapTokens, candidate.TopK, candidate.RerankCap))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return space is null ? Results.NotFound() : Results.Ok(space);
    }

    private static async Task<IResult> DeleteDocumentAsync(
        Guid documentId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        Document? document = await dbContext.Documents
            .FirstOrDefaultAsync(candidate => candidate.Id == documentId, cancellationToken)
            .ConfigureAwait(false);

        if (document is null)
        {
            return Results.NotFound();
        }

        // Chunks go with the row (ON DELETE CASCADE). The uploaded file is removed afterwards:
        // a leftover file costs disk, a leftover row costs correctness.
        string? sourcePath = document.SourceUri;
        dbContext.Documents.Remove(document);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(sourcePath) && File.Exists(sourcePath))
        {
            try
            {
                File.Delete(sourcePath);
            }
            catch (IOException)
            {
                // Best effort: the document is gone from the index, which is what callers asked for.
            }
        }

        return Results.NoContent();
    }

    private static async Task<IResult> CreateSpaceAsync(
        CreateSpaceRequest request,
        RaggarDbContext dbContext,
        EmbeddingOptions embeddingOptions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Results.BadRequest(new { error = "name is required." });
        }

        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("A tenant is required to create a space.");

        bool exists = await dbContext.Spaces
            .AnyAsync(space => space.Name == request.Name, cancellationToken)
            .ConfigureAwait(false);

        if (exists)
        {
            return Results.Conflict(new { error = $"Space '{request.Name}' already exists." });
        }

        var space = new Space
        {
            TenantId = tenantId,
            Name = request.Name.Trim(),
            EmbeddingModel = request.EmbeddingModel ?? embeddingOptions.Model,
            Dimensions = embeddingOptions.Dimensions,
            MaxTokens = request.MaxTokens ?? 512,
            OverlapTokens = request.OverlapTokens ?? 64,
            TopK = request.TopK ?? 10,
            RerankCap = request.RerankCap ?? 50,
        };

        dbContext.Spaces.Add(space);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Results.Created(
            $"/api/spaces/{space.Id}",
            new SpaceResponse(space.Id, space.Name, space.EmbeddingModel, space.Dimensions,
                space.MaxTokens, space.OverlapTokens, space.TopK, space.RerankCap));
    }

    private static async Task<IResult> UploadDocumentAsync(
        Guid spaceId,
        HttpRequest request,
        RaggarDbContext dbContext,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
        {
            return Results.BadRequest(new { error = "multipart/form-data with a 'file' field is required." });
        }

        Space? space = await dbContext.Spaces
            .FirstOrDefaultAsync(candidate => candidate.Id == spaceId, cancellationToken)
            .ConfigureAwait(false);

        if (space is null)
        {
            return Results.NotFound(new { error = $"Space {spaceId} does not exist." });
        }

        IFormFile? file = request.Form.Files.GetFile("file");
        if (file is null || file.Length == 0)
        {
            return Results.BadRequest(new { error = "The 'file' field is empty." });
        }

        if (file.Length > MaxUploadBytes)
        {
            return Results.Problem($"Uploads are limited to {MaxUploadBytes / (1024 * 1024)} MiB.", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        string uploadsRoot = configuration["Storage:UploadsPath"] ?? Path.Combine(AppContext.BaseDirectory, "uploads");
        Directory.CreateDirectory(uploadsRoot);

        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("A tenant is required to upload a document.");

        string contentHash;
        string storedPath = Path.Combine(
            uploadsRoot,
            $"{Guid.CreateVersion7():N}{Path.GetExtension(file.FileName)}");

        await using (FileStream target = File.Create(storedPath))
        {
            await file.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }

        await using (FileStream source = File.OpenRead(storedPath))
        {
            contentHash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken).ConfigureAwait(false))
                .ToLowerInvariant();
        }

        Document? existing = await dbContext.Documents
            .FirstOrDefaultAsync(candidate => candidate.SpaceId == spaceId && candidate.ContentHash == contentHash, cancellationToken)
            .ConfigureAwait(false);

        bool reingested = existing is not null;
        Document document = existing ?? new Document
        {
            TenantId = tenantId,
            SpaceId = spaceId,
            Name = Path.GetFileName(file.FileName),
            ContentHash = contentHash,
        };

        if (reingested)
        {
            document.Version++;
        }

        document.SourceUri = storedPath;
        document.AclTags = ParseAcl(request.Form["acl"].ToString());
        document.Status = DocumentStatus.Queued;
        document.Error = null;

        if (!reingested)
        {
            dbContext.Documents.Add(document);
        }

        var job = new Job
        {
            TenantId = tenantId,
            Kind = "ingest",
            Status = "queued",
            Payload = JsonSerializer.Serialize(new { documentId = document.Id }),
        };

        dbContext.Jobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Results.Accepted(
            $"/api/jobs/{job.Id}",
            new UploadResponse(document.Id, job.Id, reingested));
    }

    private static async Task<IResult> ReindexAsync(
        Guid spaceId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        bool exists = await dbContext.Spaces
            .AnyAsync(space => space.Id == spaceId, cancellationToken)
            .ConfigureAwait(false);

        if (!exists)
        {
            return Results.NotFound(new { error = $"Space {spaceId} does not exist." });
        }

        var job = new Job
        {
            TenantId = dbContext.Scope.TenantId
                ?? throw new InvalidOperationException("A tenant is required to reindex a space."),
            Kind = "reindex",
            Status = "queued",
            Payload = JsonSerializer.Serialize(new { spaceId }),
        };

        dbContext.Jobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Results.Accepted($"/api/jobs/{job.Id}", new { jobId = job.Id });
    }

    /// <summary>Comma-separated ACL tags from the upload form; empty means space-wide.</summary>
    private static string[] ParseAcl(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                       .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static async Task<IResult> EvaluateAsync(
        Guid spaceId,
        EvaluateRequest request,
        Raggar.Api.Evaluation.EvaluationRunner runner,
        CancellationToken cancellationToken)
    {
        if (request.Cases is null || request.Cases.Count == 0)
        {
            return Results.BadRequest(new { error = "cases is required." });
        }

        var response = await runner
            .RunAsync(spaceId, request.Cases, request.K ?? 5, cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(response);
    }

    private static async Task<IResult> ListDocumentsAsync(
        Guid spaceId,
        int? limit,
        int? offset,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        int take = Math.Clamp(limit ?? 50, 1, 200);
        int skip = Math.Max(offset ?? 0, 0);

        var documents = await dbContext.Documents
            .Where(document => document.SpaceId == spaceId)
            .OrderByDescending(document => document.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(document => new
            {
                document.Id,
                document.Name,
                document.Status,
                document.Version,
                document.Error,
                document.ContentHash,
                document.CreatedAt,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(documents);
    }

    private static async Task<IResult> GetJobAsync(Guid jobId, RaggarDbContext dbContext, CancellationToken cancellationToken)
    {
        var job = await dbContext.Jobs
            .Where(candidate => candidate.Id == jobId)
            .Select(candidate => new
            {
                candidate.Id,
                candidate.Kind,
                candidate.Status,
                candidate.Attempts,
                candidate.Error,
                candidate.CreatedAt,
                candidate.StartedAt,
                candidate.FinishedAt,
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return job is null ? Results.NotFound() : Results.Ok(job);
    }

    private static async Task<IResult> SearchAsync(
        Guid spaceId,
        SearchRequest request,
        SearchService searchService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return Results.BadRequest(new { error = "query is required." });
        }

        SearchOutcome outcome = await searchService
            .SearchAsync(spaceId, request.Query, request.TopK, cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(outcome.Response);
    }
}
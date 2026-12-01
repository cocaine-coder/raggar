namespace Raggar.Api.Domain;

/// <summary>Where a document is in the ingestion state machine.</summary>
public enum DocumentStatus
{
    Queued,
    Parsing,
    Chunking,
    Embedding,
    Writing,
    Ready,
    Failed,
}

/// <summary>What a chunk came from, so retrieval can filter and the UI can render it.</summary>
public enum ChunkKind
{
    Text,
    Table,
    Code,
    Image,
}

/// <summary>A tenant. Everything else in the database hangs off this.</summary>
public sealed class Tenant
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A knowledge space: the unit of retrieval, permissions and (later) per-space tuning.
/// </summary>
public sealed class Space : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string TenantId { get; set; }
    public required string Name { get; set; }

    /// <summary>Model id from the catalog; stamped onto every chunk it produces.</summary>
    public required string EmbeddingModel { get; set; }

    /// <summary>
    /// Vector width. Fixed by the <c>chunks.embedding</c> column type, so a space whose model
    /// does not match it cannot be created — mixing widths in one column is not possible in
    /// pgvector.
    /// </summary>
    public int Dimensions { get; set; } = 1024;

    public int MaxTokens { get; set; } = 512;
    public int OverlapTokens { get; set; } = 64;
    public int TopK { get; set; } = 10;
    public int RerankCap { get; set; } = 50;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A source document and its ingestion state.</summary>
public sealed class Document : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string TenantId { get; set; }
    public Guid SpaceId { get; set; }
    public required string Name { get; set; }

    /// <summary>SHA-256 of the source bytes: the same file twice is the same document.</summary>
    public required string ContentHash { get; set; }

    public string? SourceUri { get; set; }
    public int Version { get; set; } = 1;
    public DocumentStatus Status { get; set; } = DocumentStatus.Queued;
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A retrieval unit. The vector and the search vector live beside the text so one WHERE clause
/// scopes both recalls.
/// </summary>
public sealed class Chunk : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string TenantId { get; set; }
    public Guid SpaceId { get; set; }
    public Guid DocumentId { get; set; }
    public int? Page { get; set; }
    public int Position { get; set; }
    public ChunkKind Kind { get; set; } = ChunkKind.Text;
    public required string Text { get; set; }

    /// <summary>Heading breadcrumb this chunk sits under; improves recall for thin blocks.</summary>
    public string? Context { get; set; }

    public int TokenCount { get; set; }
    public string[] AclTags { get; set; } = [];

    /// <summary>Which parser produced it (<c>mineru</c>, <c>markitdown</c>): the first thing to
    /// check when a chunk reads badly.</summary>
    public string? Parser { get; set; }

    public required string EmbeddingModel { get; set; }
    public int EmbeddingDim { get; set; }

    /// <summary>Bigram terms for the generated <c>tsv</c> column (see schema.sql).</summary>
    public string? SearchTerms { get; set; }
}

/// <summary>A unit of background work. The ingestion worker claims rows from here.</summary>
public sealed class Job : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string TenantId { get; set; }
    public required string Kind { get; set; }
    public required string Payload { get; set; }
    public string Status { get; set; } = "queued";
    public int Attempts { get; set; }
    public string? Progress { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>Anything that must never cross a tenant boundary, enforced by <c>RaggarDbContext</c>.</summary>
public interface ITenantOwned
{
    string TenantId { get; set; }
}
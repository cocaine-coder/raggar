using Microsoft.Extensions.AI;

namespace Raggar.Api.Ingestion;

/// <summary>
/// Wraps the embedding generator, which may not be configured.
/// </summary>
/// <remarks>
/// A nullable service registration is not possible — <c>AddSingleton&lt;T?&gt;</c> does not compile
/// against the <c>class</c> constraint — and resolving a missing generator would fail deep inside a
/// job instead of where the decision belongs. This holder makes "not configured" a value, so the
/// ingestion runner and the search service can each decide what that means for them.
/// </remarks>
public sealed record EmbeddingService(IEmbeddingGenerator<string, Embedding<float>>? Generator)
{
    /// <summary>True when an embedding model is available.</summary>
    public bool IsConfigured => Generator is not null;
}
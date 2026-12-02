using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Raggar.DataIngestion.Chunking;
using Raggar.Domain;
using Raggar.Models;
using Raggar.Observability;
using Raggar.Persistence;
using Raggar.DataIngestion.MinerU;
using Raggar.DataIngestion.Routing;

namespace Raggar.Ingestion;

/// <summary>
/// Runs one document through the ingestion state machine: parse, chunk, embed, write.
/// </summary>
/// <remarks>
/// The state is written to the document row at every step rather than kept in memory, because the
/// process may die mid-run and the operator needs to see where it stopped. Re-running is safe: the
/// old chunks are deleted before the new ones are inserted, so a failure never leaves two
/// generations of the same document in the index.
/// </remarks>
public sealed class IngestionRunner(
    RaggarDbContext dbContext,
    DocumentReaderRouter reader,
    ModelRuntime models,
    PgChunkStore chunkStore,
    EmbeddingOptions embeddingOptions,
    ILogger<IngestionRunner> logger)
{
    /// <summary>Ingests <paramref name="documentId"/>. Throws on failure, after marking the document failed.</summary>
    public async Task RunAsync(Guid documentId, CancellationToken cancellationToken)
    {
        Document document = await dbContext.Documents
            .FirstOrDefaultAsync(candidate => candidate.Id == documentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Document {documentId} does not exist in tenant '{dbContext.Scope.TenantId}'.");

        Space space = await dbContext.Spaces
            .FirstOrDefaultAsync(candidate => candidate.Id == document.SpaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Space {document.SpaceId} does not exist.");

        if (space.Dimensions != embeddingOptions.Dimensions)
        {
            throw new InvalidOperationException(
                $"Space '{space.Name}' expects {space.Dimensions}-dimensional vectors but the embedding model "
                + $"'{embeddingOptions.Model}' produces {embeddingOptions.Dimensions}. The chunks.embedding column "
                + "has a fixed width, so this cannot be adjusted at write time.");
        }

        using var activity = RaggarDiagnostics.Source.StartActivity("ingest");
        activity?.SetTag("rag.document_id", document.Id);
        activity?.SetTag("rag.space_id", space.Id);
        activity?.SetTag("rag.file", document.Name);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            if (string.IsNullOrWhiteSpace(document.SourceUri) || !File.Exists(document.SourceUri))
            {
                throw new FileNotFoundException("The uploaded source file is gone; upload the document again.", document.SourceUri);
            }

            await SetStatusAsync(document, DocumentStatus.Parsing, cancellationToken).ConfigureAwait(false);
            DocumentReadResult read = await reader
                .ReadWithRouteAsync(new FileInfo(document.SourceUri), document.Id.ToString(), cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            await SetStatusAsync(document, DocumentStatus.Chunking, cancellationToken).ConfigureAwait(false);
            // Slice with the space's own budget: a space tuned for long sections should not
            // inherit the global default.
            var chunker = new DocumentChunker(new DocumentChunkerOptions
            {
                MaxTokens = space.MaxTokens,
                OverlapTokens = space.OverlapTokens,
            });
            IReadOnlyList<ChunkDraft> drafts = chunker.Chunk(read.Document);
            if (drafts.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Parsing produced no text (reader '{read.ReaderName}'). Check the file and the parser tier.");
            }

            await SetStatusAsync(document, DocumentStatus.Embedding, cancellationToken).ConfigureAwait(false);
            // Resolved per run, from the space's own model row: changing the row retargets the
            // next ingest without a restart, and the dimension check below refuses a mismatch.
            var generator = await models.EmbeddingAsync(space.EmbeddingModel, cancellationToken).ConfigureAwait(false);
            float[][] vectors = await EmbedAsync(generator, drafts, cancellationToken).ConfigureAwait(false);

            await SetStatusAsync(document, DocumentStatus.Writing, cancellationToken).ConfigureAwait(false);
            var rows = new List<ChunkRow>(drafts.Count);
            for (int i = 0; i < drafts.Count; i++)
            {
                ChunkDraft draft = drafts[i];
                rows.Add(new ChunkRow(
                    Guid.CreateVersion7(),
                    document.TenantId,
                    document.SpaceId,
                    document.Id,
                    draft.Page,
                    draft.Position,
                    draft.Kind,
                    draft.Text,
                    draft.Context,
                    draft.TokenCount,
                    document.AclTags,
                    read.ReaderName,
                    embeddingOptions.Model,
                    embeddingOptions.Dimensions,
                    vectors[i],
                    SearchTerms.Build($"{draft.Context} {draft.Text}")));
            }

            await chunkStore.DeleteByDocumentAsync(document.Id, cancellationToken).ConfigureAwait(false);
            await chunkStore.WriteAsync(rows, cancellationToken).ConfigureAwait(false);

            document.Error = null;
            await SetStatusAsync(document, DocumentStatus.Ready, cancellationToken).ConfigureAwait(false);

            RaggarDiagnostics.IngestDuration.Record(stopwatch.Elapsed.TotalMilliseconds);
            activity?.SetTag("rag.chunks", rows.Count);

            logger.LogInformation(
                "Ingested document {DocumentId} ({Name}): {Chunks} chunks via {Reader}, {Tokens} tokens.",
                document.Id,
                document.Name,
                rows.Count,
                read.ReaderName,
                rows.Sum(row => row.TokenCount));
        }
        catch (Exception exception)
        {
            RaggarDiagnostics.IngestFailed.Add(1);
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, exception.Message);

            document.Status = DocumentStatus.Failed;
            document.Error = exception.Message;
            await dbContext.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<float[][]> EmbedAsync(
        IEmbeddingGenerator<string, Embedding<float>> generator,
        IReadOnlyList<ChunkDraft> drafts,
        CancellationToken cancellationToken)
    {
        var vectors = new float[drafts.Count][];

        for (int offset = 0; offset < drafts.Count; offset += embeddingOptions.BatchSize)
        {
            int count = Math.Min(embeddingOptions.BatchSize, drafts.Count - offset);
            string[] batch = new string[count];
            for (int i = 0; i < count; i++)
            {
                // The heading breadcrumb is part of what gets embedded: a table's own text is thin,
                // and retrieval quality depends on the title above it being in the vector.
                ChunkDraft draft = drafts[offset + i];
                batch[i] = string.IsNullOrEmpty(draft.Context) ? draft.Text : draft.Context + "\n" + draft.Text;
            }

            GeneratedEmbeddings<Embedding<float>> generated = await generator
                .GenerateAsync(batch, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            for (int i = 0; i < count; i++)
            {
                ReadOnlyMemory<float> vector = generated[i].Vector;
                if (vector.Length != embeddingOptions.Dimensions)
                {
                    throw new InvalidOperationException(
                        $"The embedding service returned {vector.Length}-dimensional vectors, but the model "
                        + $"'{embeddingOptions.Model}' is configured as {embeddingOptions.Dimensions}.");
                }

                vectors[offset + i] = vector.ToArray();
            }
        }

        return vectors;
    }

    private async Task SetStatusAsync(Document document, DocumentStatus status, CancellationToken cancellationToken)
    {
        document.Status = status;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
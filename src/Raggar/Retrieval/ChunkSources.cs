using Microsoft.EntityFrameworkCore;
using System.Globalization;
using Microsoft.Extensions.AI;
using Raggar.DataIngestion.Chunking;
using Raggar.Domain;
using Raggar.Ingestion;
using Raggar.Persistence;
using Raggar.Retrieval;

namespace Raggar.Retrieval;

/// <summary>What a hit points at, for citations and for the UI.</summary>
public sealed record ChunkRef(
    Guid ChunkId,
    Guid DocumentId,
    string DocumentName,
    int? Page,
    ChunkKind Kind,
    string? Context,
    int Position);

/// <summary>
/// Dense recall over <c>chunks.embedding</c>.
/// </summary>
/// <remarks>
/// The filter is part of the SQL, not a post-step: with <c>ORDER BY embedding &lt;=&gt; q LIMIT k</c>
/// Postgres applies the <c>WHERE</c> first, so a tenant never sees another tenant's nearest
/// neighbours even transiently.
/// </remarks>
public sealed class VectorChunkSource(
    RaggarDbContext dbContext,
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    string tenantId,
    Guid spaceId,
    IReadOnlyList<string> groups) : IRetrievalSource
{
    public string Name => "vector";

    public async Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        GeneratedEmbeddings<Embedding<float>> generated = await embeddings
            .GenerateAsync([query], cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        string vector = PgChunkStore.ToPgVector(generated[0].Vector.Span);

        return await ChunkSql.VectorAsync(dbContext, tenantId, spaceId, groups, vector, topK, cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// Keyword recall over the generated <c>tsv</c> column: bigrams written at index time, OR-ed at
/// query time.
/// </summary>
/// <remarks>
/// Requiring every bigram (AND) would mean a query has to match a chunk word for word to rank at
/// all; OR keeps partial matches, and the ranking function decides the rest.
/// </remarks>
public sealed class TsVectorKeywordSource(
    RaggarDbContext dbContext,
    string tenantId,
    Guid spaceId,
    IReadOnlyList<string> groups) : IRetrievalSource
{
    public string Name => "keyword";

    public Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        string? tsQuery = KeywordQuery.ToTsQuery(query);
        return tsQuery is null
            ? Task.FromResult<IReadOnlyList<RetrievedCandidate>>([])
            : ChunkSql.TsVectorAsync(dbContext, tenantId, spaceId, groups, tsQuery, topK, cancellationToken);
    }
}

/// <summary>
/// Keyword recall through PGroonga, which segments Chinese itself.
/// </summary>
/// <remarks>
/// No application-side segmentation is involved: the raw query goes to <c>&amp;@~</c>, whose query
/// syntax treats a space as AND and requires an explicit <c>OR</c> otherwise. The score is term
/// frequency — no IDF, no length normalisation — so it is a coarse ordering signal, and the
/// cross-encoder does the fine one.
/// </remarks>
public sealed class PgRoongaKeywordSource(
    RaggarDbContext dbContext,
    string tenantId,
    Guid spaceId,
    IReadOnlyList<string> groups) : IRetrievalSource
{
    public string Name => "keyword";

    public Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        string? groongaQuery = KeywordQuery.ToGroongaQuery(query);
        return groongaQuery is null
            ? Task.FromResult<IReadOnlyList<RetrievedCandidate>>([])
            : ChunkSql.PgRoongaAsync(dbContext, tenantId, spaceId, groups, groongaQuery, topK, cancellationToken);
    }
}

/// <summary>Query-string translation for the two keyword backends. Pure, so it can be tested.</summary>
public static class KeywordQuery
{
    /// <summary>Bigram terms OR-ed into a <c>tsquery</c>, or null when the query has no terms.</summary>
    public static string? ToTsQuery(string query)
    {
        string[] terms = SearchTerms.Build(query)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return terms.Length == 0 ? null : string.Join(" | ", terms);
    }

    /// <summary>
    /// Raw query terms OR-ed into PGroonga's query syntax, or null when the query has no terms.
    /// </summary>
    /// <remarks>
    /// PGroonga takes the words themselves, not bigrams — it segments them itself. Quoting each
    /// term keeps its parser from reading user input as operators.
    /// </remarks>
    public static string? ToGroongaQuery(string query)
    {
        string[] terms = query
            .Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => term.Replace("\\", string.Empty, StringComparison.Ordinal)
                                 .Replace("\"", string.Empty, StringComparison.Ordinal))
            // A term of pure punctuation would reach PGroonga's parser as syntax, not as a word.
            .Where(term => term.Any(char.IsLetterOrDigit))
            .ToArray();

        return terms.Length == 0 ? null : string.Join(" OR ", terms.Select(term => $"\"{term}\""));
    }
}

/// <summary>
/// The two recall queries, kept side by side so their filters cannot drift apart.
/// </summary>
/// <remarks>
/// Both statements are compile-time constants: the only interpolation is <see cref="AclClause"/>,
/// itself a <c>const</c>. Every runtime value — tenant, space, groups, vector, limit — is bound as
/// an Npgsql parameter, never composed into the text.
/// </remarks>
internal static class ChunkSql
{
    /// <summary>
    /// Chunks with no ACL tags are visible to everyone in the space.
    /// </summary>
    /// <remarks>
    /// Qualified with <c>c.</c> because these queries join <c>documents</c>, which has had its own
    /// <c>acl_tags</c> since migration 002 — unqualified, Postgres refuses the statement with 42702
    /// and every search returns 500.
    /// </remarks>
    private const string AclClause = "(cardinality(c.acl_tags) = 0 OR c.acl_tags && @groups)";

    public static async Task<IReadOnlyList<RetrievedCandidate>> VectorAsync(
        RaggarDbContext dbContext,
        string tenantId,
        Guid spaceId,
        IReadOnlyList<string> groups,
        string vector,
        int topK,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT c.id, c.document_id, d.name, c.page, c.kind, c.context, c.text,
                   1 - (c.embedding <=> CAST(@vector AS vector)) AS score, c."position"
              FROM chunks c
              JOIN documents d ON d.id = c.document_id
             WHERE c.tenant_id = @tenant AND c.space_id = @space AND {AclClause}
             ORDER BY c.embedding <=> CAST(@vector AS vector)
             LIMIT @limit
            """;

        return await RunAsync(
            dbContext,
            sql,
            command =>
            {
                command.Parameters.AddWithValue("vector", vector);
                command.Parameters.AddWithValue("tenant", tenantId);
                command.Parameters.AddWithValue("space", spaceId);
                command.Parameters.AddWithValue("groups", groups.ToArray());
                command.Parameters.AddWithValue("limit", topK);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<RetrievedCandidate>> TsVectorAsync(
        RaggarDbContext dbContext,
        string tenantId,
        Guid spaceId,
        IReadOnlyList<string> groups,
        string tsQuery,
        int topK,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT c.id, c.document_id, d.name, c.page, c.kind, c.context, c.text,
                   ts_rank(c.tsv, to_tsquery('simple', @query)) AS score, c."position"
              FROM chunks c
              JOIN documents d ON d.id = c.document_id
             WHERE c.tenant_id = @tenant AND c.space_id = @space AND {AclClause}
               AND c.tsv @@ to_tsquery('simple', @query)
             ORDER BY score DESC
             LIMIT @limit
            """;

        return await RunAsync(
            dbContext,
            sql,
            command => BindKeyword(command, tsQuery, tenantId, spaceId, groups, topK),
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<RetrievedCandidate>> PgRoongaAsync(
        RaggarDbContext dbContext,
        string tenantId,
        Guid spaceId,
        IReadOnlyList<string> groups,
        string groongaQuery,
        int topK,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT c.id, c.document_id, d.name, c.page, c.kind, c.context, c.text,
                   pgroonga_score(c.tableoid, c.ctid) AS score, c."position"
              FROM chunks c
              JOIN documents d ON d.id = c.document_id
             WHERE c.tenant_id = @tenant AND c.space_id = @space AND {AclClause}
               AND c.text &@~ @query
             ORDER BY score DESC
             LIMIT @limit
            """;

        return await RunAsync(
            dbContext,
            sql,
            command => BindKeyword(command, groongaQuery, tenantId, spaceId, groups, topK),
            cancellationToken).ConfigureAwait(false);
    }

    private static void BindKeyword(
        Npgsql.NpgsqlCommand command,
        string query,
        string tenantId,
        Guid spaceId,
        IReadOnlyList<string> groups,
        int topK)
    {
        command.Parameters.AddWithValue("query", query);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("space", spaceId);
        command.Parameters.AddWithValue("groups", groups.ToArray());
        command.Parameters.AddWithValue("limit", topK);
    }

    private static async Task<IReadOnlyList<RetrievedCandidate>> RunAsync(
        RaggarDbContext dbContext,
        string sql,
        Action<Npgsql.NpgsqlCommand> bind,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = dbContext.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            bind((Npgsql.NpgsqlCommand)command);

            var results = new List<RetrievedCandidate>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var reference = new ChunkRef(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    Enum.TryParse(reader.GetString(4), ignoreCase: true, out ChunkKind kind) ? kind : ChunkKind.Text,
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt32(8));

                results.Add(new RetrievedCandidate(
                    reference.ChunkId.ToString("D", CultureInfo.InvariantCulture),
                    reader.GetString(6),
                    reference,
                    reader.GetDouble(7)));
            }

            return results;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}

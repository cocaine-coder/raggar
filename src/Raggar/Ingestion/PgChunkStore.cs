using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Raggar.DataIngestion.Chunking;
using Raggar.Domain;
using Raggar.Persistence;

namespace Raggar.Ingestion;

/// <summary>A chunk plus its vector, ready to be written.</summary>
public sealed record ChunkRow(
    Guid Id,
    string TenantId,
    Guid SpaceId,
    Guid DocumentId,
    int? Page,
    int Position,
    ChunkKind Kind,
    string Text,
    string? Context,
    int TokenCount,
    string[] AclTags,
    string? Parser,
    string EmbeddingModel,
    int EmbeddingDim,
    float[] Embedding,
    string SearchTerms);

/// <summary>
/// Writes and deletes chunks with SQL rather than through EF.
/// </summary>
/// <remarks>
/// The two columns that make retrieval work — <c>embedding vector(1024)</c> and the generated
/// <c>tsv</c> — are outside the EF model on purpose (see docs/platform-design.md 9.3.1: pgvector has
/// no supported CLR type on Npgsql 11). Writing the vector as a pgvector text literal is the whole
/// workaround: one string parameter and a cast.
/// </remarks>
public sealed class PgChunkStore(RaggarDbContext dbContext)
{
    /// <summary>Number of rows per INSERT statement.</summary>
    private const int RowsPerStatement = 50;

    /// <summary>Removes every chunk of a document, for re-ingestion.</summary>
    public async Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM chunks WHERE document_id = {documentId}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inserts chunks in batches, one statement per batch.</summary>
    public async Task WriteAsync(IReadOnlyList<ChunkRow> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            NpgsqlConnection connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();

            for (int offset = 0; offset < rows.Count; offset += RowsPerStatement)
            {
                int count = Math.Min(RowsPerStatement, rows.Count - offset);
                await using var command = connection.CreateCommand();
                // The statement text contains only generated parameter names (@p0_id, ...); every
                // value, including the vector literal, travels as an NpgsqlParameter. The row count
                // is the only thing composed into it, and comes from rows.Count.
                (string sql, List<NpgsqlParameter> parameters) = BuildInsert(rows, offset, count);
                command.CommandText = sql;

                foreach (NpgsqlParameter parameter in parameters)
                {
                    command.Parameters.Add(parameter);
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static (string Sql, List<NpgsqlParameter> Parameters) BuildInsert(
        IReadOnlyList<ChunkRow> rows,
        int offset,
        int count)
    {
        var sql = new StringBuilder(512);
        var parameters = new List<NpgsqlParameter>(count * 15);

        sql.Append("INSERT INTO chunks (id, tenant_id, space_id, document_id, page, \"position\", kind, text, ")
           .Append("context, token_count, acl_tags, parser, embedding_model, embedding_dim, embedding, search_terms) VALUES ");

        for (int i = 0; i < count; i++)
        {
            ChunkRow row = rows[offset + i];
            string prefix = "p" + i.ToString(CultureInfo.InvariantCulture);

            if (i > 0)
            {
                sql.Append(',');
            }

            sql.Append('(')
               .Append('@').Append(prefix).Append("_id,")
               .Append('@').Append(prefix).Append("_tenant,")
               .Append('@').Append(prefix).Append("_space,")
               .Append('@').Append(prefix).Append("_doc,")
               .Append('@').Append(prefix).Append("_page,")
               .Append('@').Append(prefix).Append("_pos,")
               .Append('@').Append(prefix).Append("_kind,")
               .Append('@').Append(prefix).Append("_text,")
               .Append('@').Append(prefix).Append("_ctx,")
               .Append('@').Append(prefix).Append("_tokens,")
               .Append('@').Append(prefix).Append("_acl,")
               .Append('@').Append(prefix).Append("_parser,")
               .Append('@').Append(prefix).Append("_model,")
               .Append('@').Append(prefix).Append("_dim,")
               .Append("CAST(@").Append(prefix).Append("_vec AS vector),")
               .Append('@').Append(prefix).Append("_terms)")
               ;

            parameters.Add(new NpgsqlParameter(prefix + "_id", row.Id));
            parameters.Add(new NpgsqlParameter(prefix + "_tenant", row.TenantId));
            parameters.Add(new NpgsqlParameter(prefix + "_space", row.SpaceId));
            parameters.Add(new NpgsqlParameter(prefix + "_doc", row.DocumentId));
            parameters.Add(new NpgsqlParameter(prefix + "_page", (object?)row.Page ?? DBNull.Value));
            parameters.Add(new NpgsqlParameter(prefix + "_pos", row.Position));
            parameters.Add(new NpgsqlParameter(prefix + "_kind", row.Kind.ToString()));
            parameters.Add(new NpgsqlParameter(prefix + "_text", row.Text));
            parameters.Add(new NpgsqlParameter(prefix + "_ctx", (object?)row.Context ?? DBNull.Value));
            parameters.Add(new NpgsqlParameter(prefix + "_tokens", row.TokenCount));
            parameters.Add(new NpgsqlParameter(prefix + "_acl", row.AclTags));
            parameters.Add(new NpgsqlParameter(prefix + "_parser", (object?)row.Parser ?? DBNull.Value));
            parameters.Add(new NpgsqlParameter(prefix + "_model", row.EmbeddingModel));
            parameters.Add(new NpgsqlParameter(prefix + "_dim", row.EmbeddingDim));
            parameters.Add(new NpgsqlParameter(prefix + "_vec", ToPgVector(row.Embedding)));
            parameters.Add(new NpgsqlParameter(prefix + "_terms", (object?)row.SearchTerms ?? DBNull.Value));
        }

        return (sql.ToString(), parameters);
    }

    /// <summary>Formats a vector the way pgvector's text input expects: <c>[0.1,0.2,...]</c>.</summary>
    internal static string ToPgVector(ReadOnlySpan<float> vector)
    {
        var builder = new StringBuilder(vector.Length * 10);
        builder.Append('[');
        for (int i = 0; i < vector.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(vector[i].ToString("R", CultureInfo.InvariantCulture));
        }

        builder.Append(']');
        return builder.ToString();
    }
}
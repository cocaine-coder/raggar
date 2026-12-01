using Microsoft.EntityFrameworkCore;
using Npgsql;
using Raggar.Api.Persistence;

namespace Raggar.Api.Retrieval;

/// <summary>
/// Refuses to start when the configured keyword backend cannot be served by this database.
/// </summary>
/// <remarks>
/// Falling back silently would change ranking without anyone noticing: PGroonga and tsvector score
/// differently, so a server without the extension would quietly return worse results than the
/// other backend would have. Failing at startup turns that into a deployment error with a fix in
/// the message.
/// </remarks>
public sealed class SearchBackendValidator(
    IServiceScopeFactory scopeFactory,
    SearchOptions searchOptions,
    ILogger<SearchBackendValidator> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        if (searchOptions.KeywordBackend == KeywordBackend.PgRoonga)
        {
            if (!await ScalarExistsAsync(dbContext, "SELECT 1 FROM pg_extension WHERE extname = 'pgroonga'", cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "Search:KeywordBackend is PgRoonga but the pgroonga extension is not installed. "
                    + "Install it (Create extension pgroonga) or set Search:KeywordBackend to TsVector.");
            }

            if (!await ScalarExistsAsync(
                    dbContext,
                    "SELECT 1 FROM pg_indexes WHERE tablename = 'chunks' AND indexdef ILIKE '%pgroonga%'",
                    cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "The pgroonga extension is present but chunks has no pgroonga index. "
                    + "Re-run the schema (Database:InitializeSchema=true) or set Search:KeywordBackend to TsVector.");
            }

            logger.LogInformation("Keyword recall uses PGroonga over chunks.text.");
            return;
        }

        if (!await ScalarExistsAsync(
                dbContext,
                "SELECT 1 FROM information_schema.columns WHERE table_name = 'chunks' AND column_name = 'tsv'",
                cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "Search:KeywordBackend is TsVector but chunks.tsv is missing. Re-run the schema "
                + "(Database:InitializeSchema=true) or set Search:KeywordBackend to PgRoonga.");
        }

        logger.LogInformation("Keyword recall uses bigram tsvector over chunks.search_terms.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task<bool> ScalarExistsAsync(
        RaggarDbContext dbContext,
        string sql,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)dbContext.Database.GetDbConnection());
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}
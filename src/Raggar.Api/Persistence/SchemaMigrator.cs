using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Raggar.Api.Persistence;

/// <summary>
/// Applies the embedded SQL migrations in order, once each, and records what was applied.
/// </summary>
/// <remarks>
/// <para>
/// The previous bootstrap ran one idempotent script with <c>CREATE TABLE IF NOT EXISTS</c>, which
/// cannot change a table that already exists: renaming a column silently did nothing, and the
/// failure only surfaced as a runtime INSERT error. Versioned scripts fix that by making the
/// applied set explicit — this is also why the platform stops pretending SQL DDL is migration-free.
/// </para>
/// <para>
/// Each script runs inside a transaction together with its version row, so a script that fails
/// halfway leaves the database exactly as it was, and the next start retries it.
/// </para>
/// <para>
/// EF migrations are the alternative, but half of this schema cannot be expressed in the EF model
/// on Npgsql 11 (pgvector has no supported CLR type there), so the SQL would be hand-written
/// either way. Keeping it hand-written and versioned avoids two sources of truth.
/// </para>
/// </remarks>
public sealed partial class SchemaMigrator(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<SchemaMigrator> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Database:InitializeSchema", true))
        {
            logger.LogInformation("Schema migration is disabled (Database:InitializeSchema=false).");
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();

            await ExecuteAsync(connection, """
                CREATE TABLE IF NOT EXISTS schema_versions (
                  version    integer PRIMARY KEY,
                  name       text NOT NULL,
                  applied_at timestamptz NOT NULL DEFAULT now()
                )
                """, cancellationToken).ConfigureAwait(false);

            HashSet<int> applied = await LoadAppliedVersionsAsync(connection, cancellationToken).ConfigureAwait(false);

            foreach ((int version, string name, string sql) in Migrations())
            {
                if (applied.Contains(version))
                {
                    continue;
                }

                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await using (var command = new NpgsqlCommand(sql, connection, transaction))
                    {
                        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await using (var record = new NpgsqlCommand(
                        "INSERT INTO schema_versions (version, name) VALUES (@version, @name)",
                        connection,
                        transaction))
                    {
                        record.Parameters.AddWithValue("version", version);
                        record.Parameters.AddWithValue("name", name);
                        await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    logger.LogInformation("Applied schema migration {Version} ({Name}).", version, name);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HashSet<int>> LoadAppliedVersionsAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT version FROM schema_versions", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var versions = new HashSet<int>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    /// <summary>Every embedded <c>NNN_name.sql</c>, ordered by version.</summary>
    private static IEnumerable<(int Version, string Name, string Sql)> Migrations()
    {
        Assembly assembly = typeof(SchemaMigrator).Assembly;
        string prefix = $"{assembly.GetName().Name}.Persistence.Sql.Migrations.";

        var migrations = new List<(int Version, string Name, string Sql)>();
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            Match match = NamePattern().Match(resource[prefix.Length..]);
            if (!match.Success)
            {
                throw new InvalidOperationException(
                    $"Migration '{resource}' does not follow the NNN_name.sql pattern.");
            }

            using Stream stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Embedded migration '{resource}' cannot be read.");
            using var reader = new StreamReader(stream);

            migrations.Add((int.Parse(match.Groups[1].Value), match.Groups[2].Value, reader.ReadToEnd()));
        }

        migrations.Sort((left, right) => left.Version.CompareTo(right.Version));

        var duplicates = migrations.GroupBy(migration => migration.Version).Where(group => group.Count() > 1).ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"Duplicate migration versions: {string.Join(", ", duplicates.Select(group => group.Key))}.");
        }

        return migrations;
    }

    [GeneratedRegex(@"^(\d{3})_([^.]+)\.sql$")]
    private static partial Regex NamePattern();
}
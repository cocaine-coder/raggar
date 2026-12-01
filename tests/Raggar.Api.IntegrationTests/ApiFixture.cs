using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Raggar.Api.IntegrationTests;

/// <summary>
/// Hosts the real API against a real PostgreSQL, seeded with chunks that need no model calls.
/// </summary>
/// <remarks>
/// <para>
/// Gated on <c>RAGGAR_TEST_DB</c>: without a database these tests are meaningless, and skipping is
/// better than pretending. Everything here — tenant filters, ACL, delete, evaluation, rate limits —
/// has been wrong at least once in a way that compiled and passed unit tests.
/// </para>
/// <para>
/// Chunks are inserted with a keyword string and no vector, so the keyword source answers and the
/// vector source is never configured: no MinerU, no embedding service, no reranker. That keeps the
/// suite runnable in CI and honest about what it covers.
/// </para>
/// </remarks>
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TenantA = "itest-a";
    public const string TenantB = "itest-b";
    public const string DevSecret = "itest-secret";

    public string? ConnectionString { get; } = Environment.GetEnvironmentVariable("RAGGAR_TEST_DB");

    public bool Enabled => !string.IsNullOrWhiteSpace(ConnectionString);

    public ApiFixture()
    {
        // Program reads the connection string before Build(), which is earlier than any
        // ConfigureAppConfiguration callback from this factory runs. An environment variable is the
        // only channel that is already there at that point; everything else can use the callback.
        if (Enabled)
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__Raggar", ConnectionString);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Raggar"] = ConnectionString,
                ["Database:InitializeSchema"] = "true",
                ["Dev:TenantId"] = TenantA,
                ["Auth:DevSecret"] = DevSecret,
                // No models: keyword recall only, which is what the seeded chunks can serve.
                ["Models:Embedding:BaseUrl"] = "",
                ["Models:Chat:BaseUrl"] = "",
                ["Models:Rerank:BaseUrl"] = "",
                ["Limits:ApiPerMinute"] = "1000",
                ["Limits:ChatPerMinute"] = "1000",
                ["Search:KeywordBackend"] = "TsVector",
            });
        });
    }

    public async Task InitializeAsync()
    {
        if (!Enabled)
        {
            return;
        }

        await EnsureDatabaseAsync();

        // A real request, not just CreateClient: the host and its hosted services start when the
        // server is first used, and the migration service is one of them.
        using (HttpClient probe = CreateClient())
        {
            using HttpResponseMessage _ = await probe.GetAsync("/health");
        }

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        // A clean slate per run: these tests assert counts, so leftovers would make them lie.
        foreach (string statement in new[]
                 {
                     "DELETE FROM tenants WHERE id IN ('itest-a', 'itest-b')",
                     "DELETE FROM tenants WHERE id = 'itest-a'",
                 })
        {
            await using var command = new NpgsqlCommand(statement, connection);
            await command.ExecuteNonQueryAsync();
        }

        foreach (string tenant in new[] { TenantA, TenantB })
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO tenants (id, name) VALUES (@id, @id) ON CONFLICT (id) DO NOTHING", connection);
            command.Parameters.AddWithValue("id", tenant);
            await command.ExecuteNonQueryAsync();
        }
    }

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Creates the test database when it is missing, so the suite is runnable against a bare
    /// PostgreSQL. Requires permission to create databases, which the postgres superuser has.
    /// </summary>
    private async Task EnsureDatabaseAsync()
    {
        var target = new NpgsqlConnectionStringBuilder(ConnectionString);
        string database = target.Database ?? throw new InvalidOperationException("RAGGAR_TEST_DB has no Database.");

        var admin = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(admin.ConnectionString);
        await connection.OpenAsync();

        await using (var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection))
        {
            exists.Parameters.AddWithValue("name", database);
            if (await exists.ExecuteScalarAsync() is not null)
            {
                return;
            }
        }

        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", connection);
        await create.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a space with one document and the given chunks. Returns the space id.</summary>
    public async Task<Guid> SeedAsync(
        string tenantId,
        string spaceName,
        params (string Text, string SearchTerms, string[] Acl)[] chunks)
    {
        Guid spaceId = Guid.CreateVersion7();
        Guid documentId = Guid.CreateVersion7();

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        await using (var space = new NpgsqlCommand(
            """
            INSERT INTO spaces (id, tenant_id, name, embedding_model, dimensions)
            VALUES (@id, @tenant, @name, 'none', 1024)
            """, connection))
        {
            space.Parameters.AddWithValue("id", spaceId);
            space.Parameters.AddWithValue("tenant", tenantId);
            space.Parameters.AddWithValue("name", spaceName);
            await space.ExecuteNonQueryAsync();
        }

        await using (var document = new NpgsqlCommand(
            """
            INSERT INTO documents (id, tenant_id, space_id, name, content_hash, version, status)
            VALUES (@id, @tenant, @space, @name, @hash, 1, 'ready')
            """, connection))
        {
            document.Parameters.AddWithValue("id", documentId);
            document.Parameters.AddWithValue("tenant", tenantId);
            document.Parameters.AddWithValue("space", spaceId);
            document.Parameters.AddWithValue("name", $"{spaceName}.pdf");
            document.Parameters.AddWithValue("hash", Guid.NewGuid().ToString("N"));
            await document.ExecuteNonQueryAsync();
        }

        for (int i = 0; i < chunks.Length; i++)
        {
            var chunk = chunks[i];
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO chunks (id, tenant_id, space_id, document_id, page, "position", kind, text,
                                    token_count, acl_tags, embedding_model, embedding_dim, search_terms)
                VALUES (@id, @tenant, @space, @document, @page, @position, 'Text', @text,
                        10, @acl, 'none', 1024, @terms)
                """, connection);

            insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
            insert.Parameters.AddWithValue("tenant", tenantId);
            insert.Parameters.AddWithValue("space", spaceId);
            insert.Parameters.AddWithValue("document", documentId);
            insert.Parameters.AddWithValue("page", i + 1);
            insert.Parameters.AddWithValue("position", i);
            insert.Parameters.AddWithValue("text", chunk.Text);
            insert.Parameters.AddWithValue("acl", chunk.Acl);
            insert.Parameters.AddWithValue("terms", chunk.SearchTerms);
            await insert.ExecuteNonQueryAsync();
        }

        return spaceId;
    }

    /// <summary>Authorizes as a dev token for one tenant, optionally carrying groups.</summary>
    public async Task<HttpClient> ClientForAsync(string tenantId, params string[] groups)
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Dev-Secret", DevSecret);

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/dev-token",
            new { tenantId, groups = groups.Length == 0 ? null : groups });

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<TokenResponse>()
            ?? throw new InvalidOperationException("No token returned.");

        client.DefaultRequestHeaders.Remove("X-Dev-Secret");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload.AccessToken);
        return client;
    }

    private sealed record TokenResponse(string AccessToken);
}
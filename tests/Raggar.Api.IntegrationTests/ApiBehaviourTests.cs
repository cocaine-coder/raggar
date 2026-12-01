using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Raggar.Api.IntegrationTests;

/// <summary>
/// Behaviours that compiled and passed unit tests while being wrong at least once.
/// </summary>
/// <remarks>Requires <c>RAGGAR_TEST_DB</c>; without it every test returns immediately.</remarks>
public sealed class ApiBehaviourTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static readonly (string Text, string SearchTerms, string[] Acl)[] BiosChunks =
    [
        ("BIOS 更新的前提是板内版本高于 7.61。", "bios 更新 新的 前提", []),
        ("点击下载菜单里的 BIOS 更新。", "下载 载菜 菜单 单里 bios 更新", []),
        ("财务专用附录。", "财务 务专 专用 用附 附录", ["finance"]),
    ];

    [Fact]
    public async Task Health_does_not_require_a_token()
    {
        if (!fixture.Enabled) return;

        HttpResponseMessage response = await fixture.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_dev_token_endpoint_needs_the_secret()
    {
        if (!fixture.Enabled) return;

        HttpClient anonymous = fixture.CreateClient();
        HttpResponseMessage response = await anonymous.PostAsJsonAsync(
            "/api/auth/dev-token", new { tenantId = ApiFixture.TenantA });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Spaces_are_only_visible_to_their_own_tenant()
    {
        if (!fixture.Enabled) return;

        await fixture.SeedAsync(ApiFixture.TenantA, "alpha-docs", BiosChunks[0]);
        await fixture.SeedAsync(ApiFixture.TenantB, "beta-docs", BiosChunks[0]);

        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        var names = await alpha.GetFromJsonAsync<List<SpaceDto>>("/api/spaces");

        Assert.NotNull(names);
        Assert.Contains(names, space => space.Name == "alpha-docs");
        Assert.DoesNotContain(names, space => space.Name == "beta-docs");
    }

    [Fact]
    public async Task Keyword_search_finds_a_chunk_and_reports_its_page()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "search-docs", BiosChunks[0], BiosChunks[1]);
        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        HttpResponseMessage response = await alpha.PostAsJsonAsync(
            $"/api/spaces/{spaceId}/search", new { query = "BIOS 更新", topK = 5 });

        response.EnsureSuccessStatusCode();
        SearchDto? result = await response.Content.ReadFromJsonAsync<SearchDto>();

        Assert.NotNull(result);
        Assert.NotEmpty(result.Hits);
        // Seeds put the chunks on consecutive pages; every hit must carry one.
        Assert.All(result.Hits, hit => Assert.NotNull(hit.Page));
        Assert.Contains(result.Hits, hit => hit.Text.Contains("BIOS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_tenants_space_answers_404_rather_than_500()
    {
        if (!fixture.Enabled) return;

        Guid spaceOfB = await fixture.SeedAsync(ApiFixture.TenantB, "foreign-docs", BiosChunks[0]);
        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        HttpResponseMessage response = await alpha.PostAsJsonAsync(
            $"/api/spaces/{spaceOfB}/search", new { query = "BIOS" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Acl_tags_hide_chunks_from_callers_without_the_group()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "acl-docs", BiosChunks[2]);

        using HttpClient withoutGroup = await fixture.ClientForAsync(ApiFixture.TenantA);
        using HttpClient withGroup = await fixture.ClientForAsync(ApiFixture.TenantA, "finance");

        SearchDto hidden = await SearchAsync(withoutGroup, spaceId, "财务");
        SearchDto visible = await SearchAsync(withGroup, spaceId, "财务");

        Assert.Empty(hidden.Hits);
        Assert.NotEmpty(visible.Hits);
    }

    [Fact]
    public async Task Deleting_a_document_removes_it_from_the_index()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "delete-docs", BiosChunks[0]);
        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        Assert.NotEmpty((await SearchAsync(alpha, spaceId, "BIOS")).Hits);

        List<DocumentDto> documents = (await alpha.GetFromJsonAsync<List<DocumentDto>>(
            $"/api/spaces/{spaceId}/documents"))!;

        HttpResponseMessage deleted = await alpha.DeleteAsync($"/api/documents/{documents[0].Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await SearchAsync(alpha, spaceId, "BIOS")).Hits);
    }

    [Fact]
    public async Task Evaluation_scores_a_known_case_and_counts_a_miss()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "eval-docs", BiosChunks[0]);
        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        SearchDto found = await SearchAsync(alpha, spaceId, "BIOS 更新");
        string hitId = found.Hits[0].ChunkId.ToString("D");

        HttpResponseMessage response = await alpha.PostAsJsonAsync(
            $"/api/spaces/{spaceId}/evaluate",
            new
            {
                k = 5,
                cases = new object[]
                {
                    new { query = "BIOS 更新", relevantKeys = new[] { hitId } },
                    new { query = "月球含水率", relevantKeys = new[] { Guid.Empty.ToString("D") } },
                },
            });

        response.EnsureSuccessStatusCode();
        EvaluationDto? report = await response.Content.ReadFromJsonAsync<EvaluationDto>();

        Assert.NotNull(report);
        Assert.Equal(2, report.CaseCount);
        Assert.Equal(0.5, report.RecallAtK, 3);
        Assert.Single(report.Missed);
    }

    [Fact]
    public async Task Evaluation_can_be_annotated_by_page_instead_of_chunk_id()
    {
        if (!fixture.Enabled) return;

        // Chunk ids change on every reindex; a page range does not, which is the point.
        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "page-eval", BiosChunks[0], BiosChunks[1]);
        using HttpClient alpha = await fixture.ClientForAsync(ApiFixture.TenantA);

        HttpResponseMessage response = await alpha.PostAsJsonAsync(
            $"/api/spaces/{spaceId}/evaluate",
            new
            {
                k = 5,
                cases = new object[]
                {
                    new { query = "BIOS 更新的前提", relevant = new[] { new { fromPage = 1, toPage = 1 } } },
                },
            });

        response.EnsureSuccessStatusCode();
        EvaluationDto? report = await response.Content.ReadFromJsonAsync<EvaluationDto>();

        Assert.NotNull(report);
        Assert.Equal(1.0, report.RecallAtK, 3);
        Assert.Empty(report.Missed);
    }

    [Fact]
    public async Task The_chat_rate_limit_returns_429()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, "limit-docs", BiosChunks[0]);

        // A dedicated host with a limit of two, so the test does not depend on the fixture's.
        using var limited = fixture.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Limits:ChatPerMinute"] = "2",
                ["Limits:ApiPerMinute"] = "1000",
            })));

        using HttpClient alpha = await limited.CreateClientWithTenantAsync(ApiFixture.TenantA);

        var statuses = new List<HttpStatusCode>();
        for (int i = 0; i < 4; i++)
        {
            HttpResponseMessage response = await alpha.PostAsJsonAsync(
                $"/api/spaces/{spaceId}/chat", new { query = "BIOS", stream = false });
            statuses.Add(response.StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    private static async Task<SearchDto> SearchAsync(HttpClient client, Guid spaceId, string query)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/spaces/{spaceId}/search", new { query, topK = 5 });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchDto>())!;
    }

    private sealed record SpaceDto(Guid Id, string Name);

    private sealed record DocumentDto(Guid Id, string Name);

    private sealed record HitDto(Guid ChunkId, int? Page, string Text);

    private sealed record SearchDto(List<HitDto> Hits);

    private sealed record MissedDto(string Query);

    private sealed record EvaluationDto(int CaseCount, double RecallAtK, List<MissedDto> Missed);
}

/// <summary>Token helper for hosts built outside the fixture.</summary>
internal static class ClientExtensions
{
    public static async Task<HttpClient> CreateClientWithTenantAsync(
        this WebApplicationFactory<Program> factory,
        string tenantId)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Dev-Secret", ApiFixture.DevSecret);

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/dev-token", new { tenantId });

        response.EnsureSuccessStatusCode();
        JsonElement token = await response.Content.ReadFromJsonAsync<JsonElement>();

        client.DefaultRequestHeaders.Remove("X-Dev-Secret");
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        return client;
    }
}
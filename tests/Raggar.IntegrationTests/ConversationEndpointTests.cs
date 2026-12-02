using System.Net;
using Npgsql;

namespace Raggar.IntegrationTests;

/// <summary>
/// The conversation surface: list, read back, delete, and the tenant boundary around all three.
/// </summary>
/// <remarks>
/// Requires <c>RAGGAR_TEST_DB</c>; without it every test returns immediately. Conversations are
/// seeded directly because producing one through /chat would need a live model, and these routes
/// are about storage and scoping, not generation.
/// </remarks>
[Collection(ApiCollection.Name)]
public sealed class ConversationEndpointTests(ApiFixture fixture)
{
    [Fact]
    public async Task Listing_derives_titles_from_the_first_question()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, $"conv-list-{Guid.NewGuid():N}");
        Guid conversationId = await SeedConversationAsync(
            ApiFixture.TenantA, spaceId, "简历里有哪些项目经历？", "两个项目。");

        HttpClient client = await fixture.ClientForAsync(ApiFixture.TenantA);
        var summaries = await client.GetFromJsonAsync<List<ConversationSummary>>(
            $"/api/spaces/{spaceId}/conversations");

        ConversationSummary summary = Assert.Single(summaries!, item => item.Id == conversationId);
        Assert.Equal("简历里有哪些项目经历？", summary.Title);
        Assert.Equal(2, summary.MessageCount);
    }

    [Fact]
    public async Task Messages_come_back_in_order()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, $"conv-msg-{Guid.NewGuid():N}");
        Guid conversationId = await SeedConversationAsync(
            ApiFixture.TenantA, spaceId, "第一个问题", "第一个回答", "第二个问题", "第二个回答");

        HttpClient client = await fixture.ClientForAsync(ApiFixture.TenantA);
        var messages = await client.GetFromJsonAsync<List<MessageItem>>(
            $"/api/conversations/{conversationId}/messages");

        Assert.Equal(
            ["user:第一个问题", "assistant:第一个回答", "user:第二个问题", "assistant:第二个回答"],
            messages!.Select(message => $"{message.Role}:{message.Text}"));
        Assert.Equal([1, 2, 3, 4], messages!.Select(message => message.Seq));
    }

    [Fact]
    public async Task Deleting_removes_the_conversation_and_its_messages()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, $"conv-del-{Guid.NewGuid():N}");
        Guid conversationId = await SeedConversationAsync(ApiFixture.TenantA, spaceId, "会被删掉的问题");

        HttpClient client = await fixture.ClientForAsync(ApiFixture.TenantA);
        HttpResponseMessage deleted = await client.DeleteAsync($"/api/conversations/{conversationId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        HttpResponseMessage gone = await client.GetAsync($"/api/conversations/{conversationId}/messages");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM conversation_messages WHERE conversation_id = @id", connection);
        count.Parameters.AddWithValue("id", conversationId);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Another_tenants_conversation_is_a_404_everywhere()
    {
        if (!fixture.Enabled) return;

        Guid spaceId = await fixture.SeedAsync(ApiFixture.TenantA, $"conv-iso-{Guid.NewGuid():N}");
        Guid conversationId = await SeedConversationAsync(ApiFixture.TenantA, spaceId, "别人的对话");

        HttpClient intruder = await fixture.ClientForAsync(ApiFixture.TenantB);

        HttpResponseMessage messages = await intruder.GetAsync($"/api/conversations/{conversationId}/messages");
        Assert.Equal(HttpStatusCode.NotFound, messages.StatusCode);

        HttpResponseMessage delete = await intruder.DeleteAsync($"/api/conversations/{conversationId}");
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        var summaries = await intruder.GetFromJsonAsync<List<ConversationSummary>>(
            $"/api/spaces/{spaceId}/conversations");
        Assert.Empty(summaries!);

        // And the owner still has it: the 404s above hid it, they did not remove it.
        HttpClient owner = await fixture.ClientForAsync(ApiFixture.TenantA);
        HttpResponseMessage stillThere = await owner.GetAsync($"/api/conversations/{conversationId}/messages");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
    }

    /// <summary>Inserts a conversation and its messages the way the history provider would have.</summary>
    private async Task<Guid> SeedConversationAsync(string tenantId, Guid spaceId, params string[] turns)
    {
        Guid conversationId = Guid.CreateVersion7();

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        await using (var conversation = new NpgsqlCommand(
            """
            INSERT INTO conversations (id, tenant_id, space_id, message_count)
            VALUES (@id, @tenant, @space, @count)
            """, connection))
        {
            conversation.Parameters.AddWithValue("id", conversationId);
            conversation.Parameters.AddWithValue("tenant", tenantId);
            conversation.Parameters.AddWithValue("space", spaceId);
            conversation.Parameters.AddWithValue("count", turns.Length);
            await conversation.ExecuteNonQueryAsync();
        }

        for (int i = 0; i < turns.Length; i++)
        {
            await using var message = new NpgsqlCommand(
                """
                INSERT INTO conversation_messages (id, tenant_id, conversation_id, seq, role, text)
                VALUES (@id, @tenant, @conversation, @seq, @role, @text)
                """, connection);

            message.Parameters.AddWithValue("id", Guid.CreateVersion7());
            message.Parameters.AddWithValue("tenant", tenantId);
            message.Parameters.AddWithValue("conversation", conversationId);
            message.Parameters.AddWithValue("seq", i + 1);
            message.Parameters.AddWithValue("role", i % 2 == 0 ? "user" : "assistant");
            message.Parameters.AddWithValue("text", turns[i]);
            await message.ExecuteNonQueryAsync();
        }

        return conversationId;
    }

    private sealed record ConversationSummary(Guid Id, Guid SpaceId, string? Title, int MessageCount);

    private sealed record MessageItem(int Seq, string Role, string Text);
}
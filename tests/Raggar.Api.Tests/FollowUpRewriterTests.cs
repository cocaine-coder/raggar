using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Raggar.Api.Chat;

namespace Raggar.Api.Tests;

/// <summary>
/// The rewrite is where multi-turn quietly breaks: an empty answer is not an error, and treating it
/// as one leaves the follow-up searching its own bare wording.
/// </summary>
public sealed class FollowUpRewriterTests
{
    private static readonly ChatTurn[] Turns =
    [
        new("user", "BIOS 怎么更新？"),
        new("assistant", "先确认版本。"),
    ];

    [Fact]
    public async Task A_rewrite_is_used_when_the_model_returns_one()
    {
        var rewriter = Rewriter(new StubChatClient("BIOS 更新的具体步骤是什么？"));

        string query = await rewriter.RewriteAsync(new StubChatClient("BIOS 更新的具体步骤是什么？"), "具体步骤呢？", Turns, default);

        Assert.Equal("BIOS 更新的具体步骤是什么？", query);
    }

    [Fact]
    public async Task An_empty_rewrite_falls_back_to_the_previous_question_plus_the_follow_up()
    {
        // What a reasoning model does when the budget is spent thinking: finish=length, no text.
        var client = new StubChatClient(text: string.Empty);
        var rewriter = Rewriter(client);

        string query = await rewriter.RewriteAsync(client, "具体步骤呢？", Turns, default);

        Assert.Equal("BIOS 怎么更新？ 具体步骤呢？", query);
    }

    [Fact]
    public async Task A_failing_rewrite_falls_back_to_the_typed_query()
    {
        var client = new ThrowingChatClient();
        var rewriter = Rewriter(client);

        string query = await rewriter.RewriteAsync(client, "具体步骤呢？", Turns, default);

        Assert.Equal("具体步骤呢？", query);
    }

    [Fact]
    public async Task Without_history_the_query_is_untouched()
    {
        var client = new StubChatClient("不该被调用");
        var rewriter = Rewriter(client);

        Assert.Equal("独立问题", await rewriter.RewriteAsync(client, "独立问题", [], default));
        Assert.Equal(0, client.Calls);
    }

    private static FollowUpRewriter Rewriter(IChatClient client) => new(
        new ChatModelOptions { RewriteFollowUps = true },
        NullLogger<FollowUpRewriter>.Instance);

    private class StubChatClient(string text) : IChatClient
    {
        public int Calls { get; private set; }

        public virtual Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingChatClient : StubChatClient
    {
        public ThrowingChatClient() : base(string.Empty)
        {
        }

        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("model is down");
    }
}

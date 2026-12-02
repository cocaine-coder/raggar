using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Raggar.Chat;

namespace Raggar.Tests;

/// <summary>
/// The provider's contract, tested without a database and without a model.
/// </summary>
/// <remarks>
/// These are the two bugs the hand-rolled history had: the model was shown stale or duplicated
/// messages, and nothing bounded how much history went out. Both are observable here.
/// </remarks>
public sealed class ConversationHistoryProviderTests
{
    [Fact]
    public async Task SecondTurnShowsTheFirstTurnExactlyOnce()
    {
        var store = new InMemoryHistoryStore();
        var client = new RecordingChatClient();
        var conversationId = Guid.CreateVersion7();

        await AskAsync(client, store, conversationId, "第一个问题");
        await AskAsync(client, store, conversationId, "第二个问题");

        // The model's second call must see the first exchange, once.
        Assert.Equal(
            ["user:第一个问题", "assistant:回答 1", "user:第二个问题"],
            client.Calls[1].Select(Describe));

        // And storage holds each message once — not the history again.
        Assert.Equal(
            ["user:第一个问题", "assistant:回答 1", "user:第二个问题", "assistant:回答 2"],
            store.Messages.Select(message => $"{message.Role}:{message.Text}"));
    }

    [Fact]
    public async Task HistoryIsBoundedToTheMessageWindow()
    {
        var store = new InMemoryHistoryStore();
        var conversationId = Guid.CreateVersion7();

        for (int i = 1; i <= 30; i++)
        {
            await store.AppendAsync(
                conversationId,
                "dev",
                [new StoredMessage(i % 2 == 1 ? "user" : "assistant", $"第 {i} 条")]);
        }

        var provider = new ConversationHistoryProvider(store, conversationId, "dev", maxMessages: 24);
        var agent = new ChatClientAgent(
            new RecordingChatClient(),
            new ChatClientAgentOptions { ChatHistoryProvider = provider });

        await agent.RunAsync("新问题");

        Assert.Equal(24, provider.ProvidedHistory.Count);
        Assert.Equal("第 7 条", provider.ProvidedHistory[0].Text);
        Assert.Equal("第 30 条", provider.ProvidedHistory[^1].Text);
    }

    [Fact]
    public async Task AFailedCallStoresNoHistory()
    {
        var store = new InMemoryHistoryStore();
        var conversationId = Guid.CreateVersion7();
        var agent = new ChatClientAgent(
            new ThrowingChatClient(),
            new ChatClientAgentOptions
            {
                ChatHistoryProvider = new ConversationHistoryProvider(store, conversationId, "dev"),
            });

        await Assert.ThrowsAnyAsync<Exception>(() => agent.RunAsync("会失败的问题"));

        // ChatHistoryProvider.InvokedCoreAsync returns early when InvokeException is set, so the
        // framework stores nothing for a failed turn. ChatService records the question in
        // query_logs instead — asserted by the integration tests, not here.
        Assert.Empty(store.Messages);
    }

    [Fact]
    public async Task HistoryFromAnotherConversationIsNeverLoaded()
    {
        var store = new InMemoryHistoryStore();
        var mine = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        await store.AppendAsync(other, "dev", [new StoredMessage("user", "别人的问题")]);

        var provider = new ConversationHistoryProvider(store, mine, "dev");
        var agent = new ChatClientAgent(
            new RecordingChatClient(),
            new ChatClientAgentOptions { ChatHistoryProvider = provider });

        await agent.RunAsync("我的问题");

        Assert.Empty(provider.ProvidedHistory);
    }

    private static async Task AskAsync(
        RecordingChatClient client,
        InMemoryHistoryStore store,
        Guid conversationId,
        string question)
    {
        var agent = new ChatClientAgent(
            client,
            new ChatClientAgentOptions
            {
                ChatHistoryProvider = new ConversationHistoryProvider(store, conversationId, "dev"),
            });

        await agent.RunAsync(question);
    }

    private static string Describe(ChatMessage message) =>
        $"{(message.Role == ChatRole.Assistant ? "assistant" : "user")}:{message.Text}";

    /// <summary>Stands in for Postgres; keeps the ordering and scoping rules the provider relies on.</summary>
    private sealed class InMemoryHistoryStore : IConversationHistoryStore
    {
        private readonly Dictionary<Guid, List<StoredMessage>> _byConversation = [];

        public IEnumerable<StoredMessage> Messages => _byConversation.Values.SelectMany(list => list);

        public Task<IReadOnlyList<StoredMessage>> LoadAsync(
            Guid conversationId,
            int takeLast,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<StoredMessage> messages = _byConversation.TryGetValue(conversationId, out var list)
                ? list.TakeLast(takeLast).ToList()
                : [];

            return Task.FromResult(messages);
        }

        public Task AppendAsync(
            Guid conversationId,
            string tenantId,
            IReadOnlyList<StoredMessage> messages,
            CancellationToken cancellationToken = default)
        {
            if (!_byConversation.TryGetValue(conversationId, out var list))
            {
                list = [];
                _byConversation[conversationId] = list;
            }

            list.AddRange(messages.Where(message => message.Text.Trim().Length > 0));
            return Task.CompletedTask;
        }
    }

    /// <summary>Answers with a numbered reply and remembers what the model was shown.</summary>
    private sealed class RecordingChatClient : IChatClient
    {
        public List<List<ChatMessage>> Calls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            List<ChatMessage> call = [.. messages];
            Calls.Add(call);

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"回答 {Calls.Count}")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("model is down");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
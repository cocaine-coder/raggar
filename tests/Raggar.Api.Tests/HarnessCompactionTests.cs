using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;

namespace Raggar.Api.Tests;
// The compaction budget is [Experimental("MAAI001")]; this file exists to pin its behaviour.

/// <summary>
/// Compaction is why the chat uses a harness agent, so it should be shown doing something rather
/// than assumed from a configuration property.
/// </summary>
#pragma warning disable MAAI001
public sealed class HarnessCompactionTests
{
    [Fact]
    public async Task A_long_conversation_stays_bounded_instead_of_growing_without_limit()
    {
        var client = new RecordingChatClient();
        AIAgent agent = client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "test",
            // Deliberately tiny, so twenty turns cross it; the real budget is thousands.
            MaxContextWindowTokens = 200,
            CompactionStrategy = new ContextWindowCompactionStrategy(maxContextWindowTokens: 200, maxOutputTokens: 64),
        });

        AgentSession session = await agent.CreateSessionAsync();
        for (int i = 0; i < 20; i++)
        {
            await agent.RunAsync($"第 {i} 问：{new string('问', 200)}", session);
        }

        // Without compaction each call would carry every earlier turn, so the last request would grow
        // linearly with the conversation. Bounded means something was summarized.
        int messagesInLastCall = client.Calls[^1].Count;
        Assert.True(
            messagesInLastCall < 20,
            $"The last request carried {messagesInLastCall} messages; compaction did not run.");
    }

    [Fact]
    public async Task A_short_conversation_is_left_alone()
    {
        var client = new RecordingChatClient();
        AIAgent agent = client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "test",
            MaxContextWindowTokens = 30_000,
            CompactionStrategy = new ContextWindowCompactionStrategy(30_000, 256),
        });

        AgentSession session = await agent.CreateSessionAsync();
        await agent.RunAsync("第一问", session);
        await agent.RunAsync("第二问", session);

        // The previous turn must still be visible: compaction that fires early loses history.
        Assert.Contains(client.Calls[^1], message => message.Text?.Contains("第一问", StringComparison.Ordinal) == true);
    }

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
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "好的")));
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
}
#pragma warning restore MAAI001

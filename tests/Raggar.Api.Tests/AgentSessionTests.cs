using System.ClientModel.Primitives;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Raggar.Api.Tests;

/// <summary>
/// The agent session is the conversation's memory, so its serialize/restore round trip is the
/// contract that keeps a chat coherent across requests.
/// </summary>
public sealed class AgentSessionTests
{
    [Fact]
    public async Task A_restored_session_still_remembers_the_earlier_turns()
    {
        var client = new RecordingChatClient();
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = "test",
            ChatOptions = new ChatOptions { Instructions = "answer briefly" },
        });

        AgentSession first = await agent.CreateSessionAsync();
        await agent.RunAsync("第一问", first);

        // What the API stores in conversations.session and reads back on the next request.
        JsonElement serialized = await agent.SerializeSessionAsync(first);
        AgentSession restored = await agent.DeserializeSessionAsync(serialized);
        await agent.RunAsync("第二问", restored);

        List<ChatMessage> secondCall = client.Calls[^1];
        Assert.Contains(secondCall, message => message.Text?.Contains("第一问", StringComparison.Ordinal) == true);
        Assert.Contains(secondCall, message => message.Text?.Contains("第二问", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Without_a_session_each_call_is_independent()
    {
        var client = new RecordingChatClient();
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions());

        await agent.RunAsync("第一问");
        await agent.RunAsync("第二问");

        Assert.DoesNotContain(client.Calls[^1], message => message.Text?.Contains("第一问", StringComparison.Ordinal) == true);
    }

    /// <summary>Answers with a fixed string and records every message list it was given.</summary>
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

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Chat;

/// <summary>
/// Supplies the retrieved blocks to the agent as context.
/// </summary>
/// <remarks>
/// <para>
/// This is the documented place for retrieval results: an <see cref="AIContextProvider"/> registered
/// on the agent, not a message the service hand-assembles. Keeping it here means the chat service
/// never builds a prompt, and the provider can be tested on its own.
/// </para>
/// <para>
/// The search itself has already run: the service needs the outcome to decide whether to call the
/// model at all, and spending a model call to discover "nothing relevant" is the one thing a RAG
/// system should never do. So this provider formats a known result rather than triggering a fresh
/// query, which keeps the refusal decision deterministic.
/// </para>
/// </remarks>
public sealed class RetrievedContextProvider : MessageAIContextProvider
{
    private readonly AssembledContext _context;
    private readonly IReadOnlyDictionary<string, ChunkRef> _references;

    public RetrievedContextProvider(AssembledContext context, IReadOnlyDictionary<string, ChunkRef> references)
    {
        _context = context;
        _references = references;
    }

    /// <summary>Citations, numbered exactly as the injected blocks were numbered.</summary>
    public IReadOnlyList<Citation> Citations => ChatPrompt.ToCitations(_context, _references);

    /// <summary>Injects one message carrying the sources; the question stays where the client put it.</summary>
    protected override ValueTask<IEnumerable<ChatMessage>> ProvideMessagesAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        // The provider runs once per model call, so the message is rebuilt if the model calls
        // again — cheap, and it keeps the injected text identical to what the citations claim.
        return new ValueTask<IEnumerable<ChatMessage>>(
        [
            new ChatMessage(ChatRole.User, ChatPrompt.BuildSourcesMessage(_context, _references)),
        ]);
    }
}
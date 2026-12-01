using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Raggar.Api.Chat;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Endpoints;

/// <summary>
/// Retrieves on demand for the AG-UI surface.
/// </summary>
/// <remarks>
/// The <c>/chat</c> path searches first because it must decide about refusal before spending a model
/// call, and because it returns citations. AG-UI has neither stage, so this provider does the search
/// when the model call is about to happen — the same queries, one step later in the pipeline.
/// </remarks>
public sealed class SearchingContextProvider(SearchService searchService, Guid spaceId) : MessageAIContextProvider
{
    /// <summary>Citations from the most recent retrieval, for logging.</summary>
    public IReadOnlyList<Citation> Citations { get; private set; } = [];

    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideMessagesAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        string? query = context.RequestMessages
            .LastOrDefault(message => message.Role == ChatRole.User)?.Text;

        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        SearchOutcome outcome = await searchService
            .SearchAsync(spaceId, query, topK: null, cancellationToken)
            .ConfigureAwait(false);

        if (outcome.Hits.Count == 0)
        {
            return [new ChatMessage(ChatRole.User, "资料：没有检索到相关内容。如果无法回答，请直接说资料中没有相关信息。")];
        }

        var references = outcome.Hits
            .Where(hit => hit.Payload is ChunkRef)
            .ToDictionary(hit => hit.Key, hit => (ChunkRef)hit.Payload!, StringComparer.Ordinal);

        AssembledContext assembled = new ContextAssembler(new ContextAssemblerOptions()).Assemble(outcome.Hits);
        Citations = ChatPrompt.ToCitations(assembled, references);

        return [new ChatMessage(ChatRole.User, ChatPrompt.BuildSourcesMessage(assembled, references))];
    }
}
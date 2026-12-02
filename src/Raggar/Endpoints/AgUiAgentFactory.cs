using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Raggar.Chat;
using Raggar.Models;
using Raggar.Retrieval;

namespace Raggar.Endpoints;

/// <summary>
/// Builds an agent for the AG-UI endpoint, which needs one synchronously per request.
/// </summary>
/// <remarks>
/// <para>
/// This is a <em>second</em> chat surface, not a replacement for <c>/chat</c>. AG-UI carries the
/// conversation and the text; it has no place to put page-level citations or the query log, and a
/// refusal decided up front has to become a model instruction instead of a short-circuit. Anything
/// that needs the citation contract keeps using <c>/chat</c>.
/// </para>
/// <para>
/// The agent is built from the cached chat model: the selector cannot await, so it must not go to
/// the database. A cold cache means the row has not been read yet, which the caller reports as a
/// 503 rather than guessing a model.
/// </para>
/// </remarks>
public sealed class AgUiAgentFactory(ModelCatalog catalog, ModelClientCache clients, ILogger<AgUiAgentFactory> logger)
    : BackgroundService
{
    /// <summary>
    /// The chat model row, refreshed in the background.
    /// </summary>
    /// <remarks>
    /// The AG-UI selector is synchronous, so it cannot query for the row. Without this snapshot the
    /// endpoint answered 404 on every request — the route matched and the selector returned null,
    /// which looks exactly like "no such route".
    /// </remarks>
    private volatile ModelConfig? _chat;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _chat = await catalog.FindAsync("chat", null, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not refresh the chat model for the AG-UI endpoint.");
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>The agent for this request, or null when no chat model is known yet.</summary>
    public AIAgent? Create(IServiceProvider services, Guid spaceId)
    {
        ModelConfig? config = _chat;
        if (config is not { Enabled: true })
        {
            return null;
        }

        var options = services.GetRequiredService<ChatModelOptions>();
        var searchService = services.GetRequiredService<SearchService>();

        // Same tool as /chat: the model decides when to look. AG-UI has no citation contract, so the
        // tool's recorded sources are simply unused here.
        var tool = new SpaceSearchTool(searchService, spaceId, services.GetRequiredService<ILogger<SpaceSearchTool>>());

        return clients.GetChat(config).AsAIAgent(new ChatClientAgentOptions
        {
            Name = "raggar",
            Description = "Answers questions about the documents of one knowledge space.",
            ChatOptions = new ChatOptions
            {
                Instructions = options.SystemPrompt,
                MaxOutputTokens = options.MaxOutputTokens,
                Temperature = options.Temperature,
                Tools = [AIFunctionFactory.Create(tool.SearchAsync, "search_documents")],
            },
        });
    }
}

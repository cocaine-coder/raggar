using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Raggar.Api.Models;
using Raggar.Api.Observability;
using Raggar.Api.Persistence;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Chat;

/// <summary>A source the answer cites, numbered as it appears in the text.</summary>
public sealed record Citation(int Index, Guid ChunkId, Guid DocumentId, string DocumentName, int? Page, string? Context);

/// <summary>The result of one question.</summary>
public sealed record ChatAnswer(
    string Answer,
    IReadOnlyList<Citation> Citations,
    Guid ConversationId,
    Guid QueryLogId,
    bool Answered,
    bool Degraded,
    long ElapsedMilliseconds);

/// <summary>One event in a streamed answer: either a text delta or the final summary.</summary>
public sealed record ChatStreamEvent(string Type, string? Text, ChatAnswer? Final);

/// <summary>
/// Answers a question from the space's own documents, on a Microsoft Agent Framework agent.
/// </summary>
/// <remarks>
/// <para>
/// This class orchestrates and nothing else: retrieve, run the agent, persist, report. Everything
/// with a decision in it lives next door — <see cref="ConversationStore"/> owns the session row,
/// <see cref="FollowUpRewriter"/> owns follow-up rewriting, <see cref="QueryLogWriter"/> owns the
/// log row, and <see cref="ChatPrompt"/> owns the prompt and citation numbering.
/// </para>
/// <para>
/// Retrieval stays deterministic code: the ACL filter, the fusion, the cross-encoder, the refusal
/// threshold and the citation numbers are not the model's to decide. The agent carries the
/// conversation and writes the answer.
/// </para>
/// </remarks>
public sealed class ChatService(
    SearchService searchService,
    ModelRuntime models,
    ChatModelOptions options,
    FollowUpRewriter rewriter,
    ConversationStore conversations,
    QueryLogWriter queryLogs,
    RaggarDbContext dbContext,
    ILogger<ChatService> logger)
{
    /// <summary>Answers without streaming.</summary>
    public async Task<ChatAnswer> AnswerAsync(
        Guid spaceId,
        string query,
        int? topK,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Turn turn = await PrepareAsync(spaceId, query, topK, conversationId, cancellationToken).ConfigureAwait(false);

        string answer;
        if (turn.Answerable)
        {
            AgentResponse response = await turn.Agent
                .RunAsync(turn.Query, turn.Session, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            answer = response.Text ?? string.Empty;
        }
        else
        {
            answer = options.NoAnswerText;
        }

        return await FinishAsync(turn, answer, started, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Streams the answer, then emits one final event carrying citations and the log id.</summary>
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        Guid spaceId,
        string query,
        int? topK,
        Guid? conversationId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Turn turn = await PrepareAsync(spaceId, query, topK, conversationId, cancellationToken).ConfigureAwait(false);

        if (!turn.Answerable)
        {
            ChatAnswer refusal = await FinishAsync(turn, options.NoAnswerText, started, CancellationToken.None)
                .ConfigureAwait(false);

            yield return new ChatStreamEvent("delta", options.NoAnswerText, null);
            yield return new ChatStreamEvent("done", null, refusal);
            yield break;
        }

        var builder = new System.Text.StringBuilder();

        await foreach (AgentResponseUpdate update in turn.Agent
            .RunStreamingAsync(turn.Query, turn.Session, cancellationToken: cancellationToken)
            .ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(update.Text))
            {
                continue;
            }

            builder.Append(update.Text);
            yield return new ChatStreamEvent("delta", update.Text, null);
        }

        // Finished with a token that cannot be cancelled: a client disconnecting mid-answer is
        // exactly when the record matters most, and the tokens are already spent.
        ChatAnswer final = await FinishAsync(turn, builder.ToString(), started, CancellationToken.None)
            .ConfigureAwait(false);

        yield return new ChatStreamEvent("done", null, final);
    }

    /// <summary>Retrieves, restores the session, and assembles the prompt for this turn.</summary>
    private async Task<Turn> PrepareAsync(
        Guid spaceId,
        string query,
        int? topK,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);

        var conversation = await conversations
            .LoadOrCreateAsync(spaceId, conversationId, cancellationToken)
            .ConfigureAwait(false);

        string searchQuery = await rewriter
            .RewriteAsync(chatClient, query, conversations.ReadTurns(conversation), cancellationToken)
            .ConfigureAwait(false);

        SearchOutcome search = await searchService
            .SearchAsync(spaceId, searchQuery, topK, cancellationToken)
            .ConfigureAwait(false);

        var references = search.Hits
            .Where(hit => hit.Payload is ChunkRef)
            .ToDictionary(hit => hit.Key, hit => (ChunkRef)hit.Payload!, StringComparer.Ordinal);

        var assembler = new ContextAssembler(new ContextAssemblerOptions
        {
            MaxCharacters = options.MaxContextCharacters,
            // No adjacent-chunk merging: a merged block cites the page it starts on rather than the
            // page the quoted sentence is on.
        });

        AssembledContext context = assembler.Assemble(search.Hits);

        // The retrieved blocks reach the model through a context provider, which is where Agent
        // Framework puts run-scoped context; the service never assembles a prompt itself.
        var provider = new RetrievedContextProvider(context, references);
        AIAgent agent = CreateAgent(chatClient, provider);
        AgentSession session = await ConversationStore
            .RestoreSessionAsync(agent, conversation, cancellationToken)
            .ConfigureAwait(false);

        return new Turn(
            conversation,
            agent,
            session,
            provider,
            search,
            query,
            searchQuery,
            ChatPrompt.IsAnswerable(search.Response, options.MinRerankScore));
    }

    /// <summary>
    /// Builds the answering agent.
    /// </summary>
    /// <remarks>
    /// A harness agent, not a bare chat agent, for one concrete reason: compaction. A long
    /// conversation with several cited blocks per turn eventually exceeds the window, and the
    /// harness knows how to summarize what came before instead of failing or silently truncating.
    /// The retrieved context still arrives through the provider.
    /// </remarks>
    private AIAgent CreateAgent(IChatClient chatClient, RetrievedContextProvider provider)
    {
        // MaxContextWindowTokens is marked [Experimental("MAAI001")]: the compaction budget may
        // change shape. Suppressed here and only here, because compaction is the whole reason this
        // uses a harness agent — if the API disappears, the fallback is a bare ChatClientAgent and
        // an explicit manual trim, not a silent behaviour change.
#pragma warning disable MAAI001
        return chatClient.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "raggar",
            Description = "Answers questions about the documents of one knowledge space.",
            // The budget alone does nothing: without a strategy the harness keeps every message.
            // Measured — twenty turns went through uncompacted until this line existed.
            CompactionStrategy = new ContextWindowCompactionStrategy(
                options.MaxContextTokens,
                options.MaxOutputTokens),
            MaxContextWindowTokens = options.MaxContextTokens,
            MaximumIterationsPerRequest = 4,
            ChatOptions = new ChatOptions
            {
                Instructions = options.SystemPrompt,
                MaxOutputTokens = options.MaxOutputTokens,
                Temperature = options.Temperature,
            },
            AIContextProviders = [provider],
        });
#pragma warning restore MAAI001
    }

    /// <summary>Persists the session, logs the query, and builds the response.</summary>
    private async Task<ChatAnswer> FinishAsync(
        Turn turn,
        string answer,
        long started,
        CancellationToken cancellationToken)
    {
        long elapsed = Environment.TickCount64 - started;

        try
        {
            // The session is the conversation's memory: persist it before the log, which is
            // allowed to fail on its own.
            await conversations
                .StageAsync(turn.Conversation, turn.Agent, turn.Session, turn.Question, answer, cancellationToken)
                .ConfigureAwait(false);

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not persist the conversation for '{Query}'.", turn.Question);
        }

        Guid queryLogId = await queryLogs.WriteAsync(
            new QueryLogEntry(
                turn.Conversation.SpaceId,
                turn.Question,
                turn.SearchQuery,
                turn.Search.Response.Hits,
                turn.Answerable,
                answer.Length,
                elapsed,
                turn.Search.Response.Degraded),
            cancellationToken).ConfigureAwait(false);

        RaggarDiagnostics.ChatDuration.Record(elapsed);
        if (!turn.Answerable)
        {
            RaggarDiagnostics.ChatRefused.Add(1);
        }

        return new ChatAnswer(
            answer,
            turn.Answerable ? turn.Provider.Citations : [],
            turn.Conversation.Id,
            queryLogId,
            turn.Answerable,
            turn.Search.Response.Degraded,
            elapsed);
    }

    /// <summary>Everything one turn needs, so both entry points share one preparation path.</summary>
    private sealed record Turn(
        Domain.Conversation Conversation,
        AIAgent Agent,
        AgentSession Session,
        RetrievedContextProvider Provider,
        SearchOutcome Search,
        string Query,
        string SearchQuery,
        bool Answerable)
    {
        public string Question => Query;
    }
}
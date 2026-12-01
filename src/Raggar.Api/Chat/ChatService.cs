using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Raggar.Api.Domain;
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
public sealed record ChatStreamEvent(string Type, string? Text, ChatAnswer? Final, Func<Task<ChatAnswer>>? Persist = null);

/// <summary>
/// Answers a question from the space's own documents, using a Microsoft Agent Framework agent.
/// </summary>
/// <remarks>
/// <para>
/// The split of responsibilities is deliberate. Retrieval stays deterministic code: it applies the
/// ACL filter, the fusion and the cross-encoder, and it produces the citation numbers and the
/// refusal decision. The agent owns what a model is actually better at — carrying the conversation
/// and writing the answer — and its session is where that conversation lives.
/// </para>
/// <para>
/// The session is serialized into the tenant's own row after every turn and never handed to a
/// client. Agent Framework's guidance is explicit on this: session state is sensitive, and a client
/// that could supply it could inject history or fabricate pending tool approvals.
/// </para>
/// </remarks>
public sealed class ChatService(
    SearchService searchService,
    ModelRuntime models,
    ChatModelOptions options,
    RaggarDbContext dbContext,
    ILogger<ChatService> logger)
{
    /// <summary>How many recent exchanges are kept for follow-up rewriting.</summary>
    private const int RecentTurnLimit = 4;

    /// <summary>
    /// Options for the agent session round trip, or null to use the agent's own.
    /// </summary>
    /// <remarks>
    /// Null matters: the agent supplies a serializer that knows its session and message types. A
    /// hand-made <see cref="JsonSerializerOptions"/> replaces that resolver and the very first
    /// serialize fails with "metadata for type ChatClientAgentSession was not provided". Order is
    /// preserved by storing the session as text rather than jsonb, so the agent's defaults are
    /// enough.
    /// </remarks>
    private static readonly JsonSerializerOptions? SessionJson = null;

    /// <summary>Answers without streaming.</summary>
    public async Task<ChatAnswer> AnswerAsync(
        Guid spaceId,
        string query,
        int? topK,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;

        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);
        Turn turn = await PrepareAsync(spaceId, query, topK, conversationId, chatClient, cancellationToken)
            .ConfigureAwait(false);

        string answer;
        if (!turn.Answerable)
        {
            answer = options.NoAnswerText;
        }
        else
        {
            AgentResponse response = await turn.Agent
                .RunAsync(turn.Input, turn.Session, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            answer = response.Text ?? string.Empty;
        }

        return await CompleteAsync(turn, answer, started, cancellationToken).ConfigureAwait(false);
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

        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);
        Turn turn = await PrepareAsync(spaceId, query, topK, conversationId, chatClient, cancellationToken)
            .ConfigureAwait(false);

        if (!turn.Answerable)
        {
            ChatAnswer refusal = await CompleteAsync(turn, options.NoAnswerText, started, CancellationToken.None)
                .ConfigureAwait(false);

            yield return new ChatStreamEvent("delta", options.NoAnswerText, null);
            yield return new ChatStreamEvent("done", null, refusal);
            yield break;
        }

        var builder = new System.Text.StringBuilder();

        await foreach (AgentResponseUpdate update in turn.Agent
            .RunStreamingAsync(turn.Input, turn.Session, cancellationToken: cancellationToken)
            .ConfigureAwait(false))
        {
            string? text = update.Text;
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            builder.Append(text);
            yield return new ChatStreamEvent("delta", text, null);
        }

        // Logged and persisted with a token that cannot be cancelled: a client disconnecting
        // mid-answer is precisely when the record matters most, and the tokens are already paid for.
        ChatAnswer final = await CompleteAsync(turn, builder.ToString(), started, CancellationToken.None)
            .ConfigureAwait(false);

        yield return new ChatStreamEvent("done", null, final);
    }

    /// <summary>Builds the agent, restores the session, retrieves, and assembles the prompt.</summary>
    private async Task<Turn> PrepareAsync(
        Guid spaceId,
        string query,
        int? topK,
        Guid? conversationId,
        IChatClient chatClient,
        CancellationToken cancellationToken)
    {
        Conversation conversation = await LoadOrCreateConversationAsync(spaceId, conversationId, cancellationToken)
            .ConfigureAwait(false);

        AIAgent agent = CreateAgent(chatClient);

        AgentSession session = conversation.Session is { Length: > 0 } state
            ? await agent.DeserializeSessionAsync(JsonDocument.Parse(state).RootElement.Clone(), SessionJson, cancellationToken)
                .ConfigureAwait(false)
            : await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyList<ChatTurn> recentTurns = ReadRecentTurns(conversation);

        string searchQuery = await ResolveSearchQueryAsync(chatClient, query, recentTurns, cancellationToken)
            .ConfigureAwait(false);

        SearchOutcome outcome = await searchService
            .SearchAsync(spaceId, searchQuery, topK, cancellationToken)
            .ConfigureAwait(false);

        var references = new Dictionary<string, ChunkRef>(StringComparer.Ordinal);
        foreach (RetrievalHit hit in outcome.Hits)
        {
            if (hit.Payload is ChunkRef reference)
            {
                references[hit.Key] = reference;
            }
        }

        var assembler = new ContextAssembler(new ContextAssemblerOptions
        {
            MaxCharacters = options.MaxContextCharacters,
            // Deliberately no adjacent-chunk merging: a merged block cites the page it starts on
            // rather than the page the quoted sentence is on.
        });

        AssembledContext context = assembler.Assemble(outcome.Hits);

        return new Turn(
            conversation,
            agent,
            session,
            ChatPrompt.BuildUserMessage(query, context, references),
            ChatPrompt.ToCitations(context, references),
            outcome,
            searchQuery,
            ChatPrompt.IsAnswerable(outcome.Response, options.MinRerankScore));
    }

    /// <summary>Creates the agent for one turn. Agent instances are cheap; sessions carry the state.</summary>
    private AIAgent CreateAgent(IChatClient chatClient) => new ChatClientAgent(
        chatClient,
        new ChatClientAgentOptions
        {
            Name = "raggar",
            Description = "Answers questions about the documents of one knowledge space.",
            ChatOptions = new ChatOptions
            {
                Instructions = options.SystemPrompt,
                MaxOutputTokens = options.MaxOutputTokens,
                Temperature = options.Temperature,
            },
        });

    /// <summary>
    /// Persists the agent session, appends the exchange, writes the query log and builds the answer.
    /// </summary>
    private async Task<ChatAnswer> CompleteAsync(
        Turn turn,
        string answer,
        long started,
        CancellationToken cancellationToken)
    {
        long elapsed = Environment.TickCount64 - started;
        Guid queryLogId = Guid.Empty;

        try
        {
            // The session is the conversation's memory; losing it would make the next turn amnesiac,
            // so it is persisted before the log entry, which is allowed to fail.
            JsonElement state = await turn.Agent
                .SerializeSessionAsync(turn.Session, SessionJson, cancellationToken)
                .ConfigureAwait(false);

            turn.Conversation.Session = state.GetRawText();
            turn.Conversation.RecentTurns = JsonSerializer.Serialize(AppendTurns(turn.Conversation, turn.Question, answer));
            turn.Conversation.MessageCount += 2;
            turn.Conversation.UpdatedAt = DateTimeOffset.UtcNow;

            QueryLog log = BuildLog(turn, answer, elapsed);
            dbContext.QueryLogs.Add(log);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            queryLogId = log.Id;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The answer is already computed; a storage failure must not throw it away.
            logger.LogWarning(exception, "Could not persist the conversation or the query log for '{Query}'.", turn.Question);
        }

        RaggarDiagnostics.ChatDuration.Record(elapsed);
        if (!turn.Answerable)
        {
            RaggarDiagnostics.ChatRefused.Add(1);
        }

        return new ChatAnswer(
            answer,
            turn.Answerable ? turn.Citations : [],
            turn.Conversation.Id,
            queryLogId,
            turn.Answerable,
            turn.Search.Response.Degraded,
            elapsed);
    }

    private QueryLog BuildLog(Turn turn, string answer, long elapsed) => new()
    {
        TenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("Logging a query requires a tenant."),
        SpaceId = turn.Conversation.SpaceId,
        Query = turn.Question,
        Rewritten = string.Equals(turn.SearchQuery, turn.Question, StringComparison.Ordinal) ? null : turn.SearchQuery,
        HitKeys = JsonSerializer.Serialize(turn.Search.Response.Hits.Select(hit => hit.ChunkId.ToString("D"))),
        RerankScores = JsonSerializer.Serialize(turn.Search.Response.Hits.Select(hit => hit.RerankScore)),
        HitCount = turn.Search.Response.Hits.Count,
        Answered = turn.Answerable,
        AnswerChars = answer.Length,
        LatencyMilliseconds = elapsed,
        Degraded = turn.Search.Response.Degraded,
    };

    private async Task<Conversation> LoadOrCreateConversationAsync(
        Guid spaceId,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("A conversation requires a tenant.");

        if (conversationId is { } id)
        {
            Conversation? existing = await dbContext.Conversations
                .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
                .ConfigureAwait(false);

            if (existing is null || existing.SpaceId != spaceId)
            {
                // Another tenant's conversation is indistinguishable from a missing one, on purpose.
                throw new NotFoundException($"Conversation {id} does not exist.");
            }

            return existing;
        }

        var created = new Conversation { TenantId = tenantId, SpaceId = spaceId };
        dbContext.Conversations.Add(created);
        return created;
    }

    /// <summary>
    /// Rewrites a follow-up into a standalone question, using the recent turns as plain text.
    /// </summary>
    /// <remarks>
    /// Retrieval sees one string, so a follow-up has no retrievable content of its own. Failure
    /// falls back to the typed query: an unrewritten follow-up answers worse, an exception answers
    /// nothing.
    /// </remarks>
    private async Task<string> ResolveSearchQueryAsync(
        IChatClient chatClient,
        string query,
        IReadOnlyList<ChatTurn> recentTurns,
        CancellationToken cancellationToken)
    {
        if (!options.RewriteFollowUps || recentTurns.Count == 0)
        {
            logger.LogInformation(
                "Follow-up rewrite skipped (enabled={Enabled}, recentTurns={Turns}).",
                options.RewriteFollowUps,
                recentTurns.Count);
            return query;
        }

        try
        {
            ChatResponse response = await chatClient.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, "你负责把追问改写成可以独立检索的问题。只输出问题本身。"),
                    new ChatMessage(ChatRole.User, ChatPrompt.BuildRewriteMessage(recentTurns, query)),
                ],
                new ChatOptions { MaxOutputTokens = options.RewriteMaxTokens, Temperature = 0 },
                cancellationToken).ConfigureAwait(false);

            string? rewritten = ChatPrompt.SanitizeRewrite(response.Text);

            if (rewritten is null)
            {
                // An empty rewrite is not an error to retry into: the model either spent its budget
                // on reasoning or decided to say nothing. Concatenating the previous question is
                // deterministic and keeps the follow-up retrievable.
                string fallback = ChatPrompt.BuildFallbackQuery(recentTurns, query);
                logger.LogInformation(
                    "Follow-up rewrite was empty (finish={Finish}, contents=[{Contents}]); falling back to '{Fallback}'.",
                    response.FinishReason,
                    string.Join(",", response.Messages.SelectMany(message => message.Contents).Select(content => content.GetType().Name)),
                    fallback);

                return fallback;
            }

            logger.LogInformation("Follow-up rewrite: '{Query}' -> '{Rewritten}'.", query, rewritten);
            return rewritten;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Follow-up rewrite failed; searching the typed query instead.");
            return query;
        }
    }

    private static IReadOnlyList<ChatTurn> ReadRecentTurns(Conversation conversation)
    {
        if (string.IsNullOrWhiteSpace(conversation.RecentTurns))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ChatTurn>>(conversation.RecentTurns) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<ChatTurn> AppendTurns(Conversation conversation, string question, string answer)
    {
        List<ChatTurn> turns = [.. ReadRecentTurns(conversation)];
        turns.Add(new ChatTurn("user", question));
        turns.Add(new ChatTurn("assistant", answer));

        return turns.Count > RecentTurnLimit * 2
            ? turns[^RecentTurnLimit..]
            : turns;
    }

    /// <summary>Everything one turn needs, so the streaming and non-streaming paths share it.</summary>
    private sealed record Turn(
        Conversation Conversation,
        AIAgent Agent,
        AgentSession Session,
        string Input,
        IReadOnlyList<Citation> Citations,
        SearchOutcome Search,
        string SearchQuery,
        bool Answerable)
    {
        public string Question => Search.Response.Query;
    }
}
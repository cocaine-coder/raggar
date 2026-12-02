using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Raggar.Models;
using Raggar.Observability;
using Raggar.Persistence;
using Raggar.Retrieval;

namespace Raggar.Chat;

/// <summary>A source the answer cites, numbered as the tool numbered it.</summary>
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
/// Answers questions about a space with an Agent Framework harness agent.
/// </summary>
/// <remarks>
/// <para>
/// Retrieval is a <em>tool the model calls</em>, not a pipeline this service runs first. An earlier
/// version rewrote the follow-up, searched once, gated on a rerank threshold and assembled a prompt;
/// it refused "你知道什么" and "项目" outright, because their bare wording retrieves nothing even
/// though the conversation already held the answer. Deciding whether a question is answerable is the
/// model's job — it is the only participant that can see the conversation.
/// </para>
/// <para>
/// What stays deterministic and outside the model: the tenant and ACL filtering inside the search
/// tool, the citation numbering, and the query log. Those are audit and safety concerns, not
/// judgement calls.
/// </para>
/// <para>
/// The session — the conversation's memory — is serialized into the tenant's own row after every
/// turn and never handed to a client, per Agent Framework's guidance that session state must not
/// come from the caller.
/// </para>
/// </remarks>
public sealed class ChatService(
    SearchService searchService,
    ModelRuntime models,
    ChatModelOptions options,
    ConversationStore conversations,
    QueryLogWriter queryLogs,
    RaggarDbContext dbContext,
    ILogger<ChatService> logger)
{
    /// <summary>Answers without streaming.</summary>
    public async Task<ChatAnswer> AnswerAsync(
        Guid spaceId,
        string query,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Turn turn = await PrepareAsync(spaceId, query, conversationId, cancellationToken).ConfigureAwait(false);

        string answer;
        try
        {
            AgentResponse response = await turn.Agent
                .RunAsync(query, turn.Session, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            answer = ReadAnswer(response.Text, turn);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RaggarDiagnostics.ChatFailed.Add(1);
            throw new ChatFailedException(exception.Message, exception);
        }

        return await FinishAsync(turn, answer, started, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Streams the answer, then emits one final event with the cited sources.</summary>
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        Guid spaceId,
        string query,
        Guid? conversationId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Turn turn = await PrepareAsync(spaceId, query, conversationId, cancellationToken).ConfigureAwait(false);

        var builder = new System.Text.StringBuilder();

        await foreach (AgentResponseUpdate update in turn.Agent
            .RunStreamingAsync(query, turn.Session, cancellationToken: cancellationToken)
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
        // exactly when the record matters most.
        string answer = ReadAnswer(builder.ToString(), turn);
        ChatAnswer final = await FinishAsync(turn, answer, started, CancellationToken.None).ConfigureAwait(false);

        yield return new ChatStreamEvent("done", null, final);
    }

    /// <summary>
    /// Warns instead of returning an empty answer.
    /// </summary>
    /// <remarks>
    /// The model in this deployment is a reasoning model: when the output budget runs out it returns
    /// reasoning and no text, and the caller sees a bubble with "…" and no error. An empty answer is
    /// a failure worth naming, not a success with zero characters.
    /// </remarks>
    private string ReadAnswer(string? text, Turn turn)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        logger.LogWarning(
            "The model returned no text (tools called: {Queries}). Raise Chat:MaxOutputTokens if this repeats.",
            turn.Tool.Queries);

        RaggarDiagnostics.ChatFailed.Add(1);
        return "模型这次没有返回内容（输出预算可能被推理耗尽），请重试或提高 Chat:MaxOutputTokens。";
    }

    private async Task<Turn> PrepareAsync(
        Guid spaceId,
        string query,
        Guid? conversationId,
        CancellationToken cancellationToken)
    {
        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);

        var conversation = await conversations
            .LoadOrCreateAsync(spaceId, conversationId, cancellationToken)
            .ConfigureAwait(false);

        var tool = new SpaceSearchTool(searchService, spaceId, logger);
        AIAgent agent = CreateAgent(chatClient, tool);
        AgentSession session = await ConversationStore
            .RestoreSessionAsync(agent, conversation, cancellationToken)
            .ConfigureAwait(false);

        return new Turn(conversation, agent, session, tool, query);
    }

    /// <summary>
    /// Builds the answering agent: our instructions plus the search tool, nothing else.
    /// </summary>
    /// <remarks>
    /// Deliberately a plain <see cref="ChatClientAgent"/> and not a harness agent. The harness adds
    /// its own operating instructions — todos, file memory, "what I can do" — and the model followed
    /// those instead of ours: every question came back as a description of the assistant's
    /// capabilities, with the search tool never called. Compaction was the only reason to use it,
    /// and a 262k-token window does not need compaction yet.
    /// </remarks>
    private AIAgent CreateAgent(IChatClient chatClient, SpaceSearchTool tool) => new ChatClientAgent(
        chatClient,
        new ChatClientAgentOptions
        {
            Name = "raggar",
            Description = "Answers questions about the documents of one knowledge space.",
            ChatOptions = new ChatOptions
            {
                Instructions = options.SystemPrompt,
                MaxOutputTokens = options.MaxOutputTokens,   // null = no limit
                Temperature = options.Temperature,
                Tools = [AIFunctionFactory.Create(tool.SearchAsync, "search_documents")],
            },
        });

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
            await conversations
                .StageAsync(turn.Conversation, turn.Agent, turn.Session, turn.Question, answer, cancellationToken)
                .ConfigureAwait(false);

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not persist the conversation for '{Query}'.", turn.Question);
        }

        IReadOnlyList<Citation> citations = turn.Tool.Citations;

        // "Answered" means the model produced text: a conversational turn may legitimately have no
        // citations, and a turn with citations may still have failed to produce an answer.
        bool answered = !string.IsNullOrWhiteSpace(answer) && !answer.StartsWith("模型这次没有返回内容", StringComparison.Ordinal);

        Guid queryLogId = await queryLogs.WriteAsync(
            new QueryLogEntry(
                turn.Conversation.SpaceId,
                turn.Question,
                turn.Tool.Queries,
                [.. citations.Select(citation => new QueryLogHit(citation.ChunkId))],
                answered,
                answer.Length,
                elapsed,
                Degraded: false),
            cancellationToken).ConfigureAwait(false);

        RaggarDiagnostics.ChatDuration.Record(elapsed);
        if (!answered)
        {
            RaggarDiagnostics.ChatRefused.Add(1);
        }

        return new ChatAnswer(answer, citations, turn.Conversation.Id, queryLogId, answered, false, elapsed);
    }

    /// <summary>Everything one turn needs; both entry points share one preparation path.</summary>
    private sealed record Turn(
        Domain.Conversation Conversation,
        AIAgent Agent,
        AgentSession Session,
        SpaceSearchTool Tool,
        string Question);
}

/// <summary>The model call failed; the message is meant for the caller.</summary>
public sealed class ChatFailedException(string message, Exception innerException) : Exception(message, innerException);

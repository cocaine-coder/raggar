using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Raggar.Api.Domain;
using Raggar.Api.Persistence;
using Raggar.Api.Models;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Chat;

/// <summary>A source the answer cites, numbered as it appears in the text.</summary>
public sealed record Citation(int Index, Guid ChunkId, Guid DocumentId, string DocumentName, int? Page, string? Context);

/// <summary>The result of one question.</summary>
public sealed record ChatAnswer(
    string Answer,
    IReadOnlyList<Citation> Citations,
    Guid QueryLogId,
    bool Answered,
    bool Degraded,
    long ElapsedMilliseconds);

/// <summary>One event in a streamed answer: either a text delta or the final summary.</summary>
public sealed record ChatStreamEvent(string Type, string? Text, ChatAnswer? Final);

/// <summary>
/// Answers a question from the space's own documents.
/// </summary>
/// <remarks>
/// <para>
/// The retrieved blocks are assembled by <see cref="ContextAssembler"/>, which also assigns the
/// citation numbers — so the numbers in the prompt, in the answer and in the returned
/// <see cref="Citation"/> list cannot drift apart. Building the prompt separately and renumbering
/// afterwards is how citations end up pointing at the wrong document.
/// </para>
/// <para>
/// Every question is logged, answered or refused: the refusals are the most useful rows in
/// <c>query_logs</c>, because they name exactly what the corpus is missing.
/// </para>
/// </remarks>
public sealed class ChatService(
    SearchService searchService,
    ModelRuntime models,
    ChatModelOptions options,
    RaggarDbContext dbContext,
    ILogger<ChatService> logger)
{
    /// <summary>Answers without streaming.</summary>
    public async Task<ChatAnswer> AnswerAsync(Guid spaceId, string query, int? topK, CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Prepared prepared = await PrepareAsync(spaceId, query, topK, cancellationToken).ConfigureAwait(false);

        if (!prepared.Answerable)
        {
            return await LogAsync(prepared, options.NoAnswerText, answered: false, started, cancellationToken)
                .ConfigureAwait(false) with { Citations = [] };
        }

        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);
        ChatResponse response = await chatClient
            .GetResponseAsync(prepared.Messages, RequestOptions(), cancellationToken)
            .ConfigureAwait(false);

        return await LogAsync(prepared, response.Text ?? string.Empty, answered: true, started, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Streams the answer, then emits one final event carrying citations and the log id.</summary>
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        Guid spaceId,
        string query,
        int? topK,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long started = Environment.TickCount64;
        Prepared prepared = await PrepareAsync(spaceId, query, topK, cancellationToken).ConfigureAwait(false);

        if (!prepared.Answerable)
        {
            ChatAnswer refusal = await LogAsync(prepared, options.NoAnswerText, answered: false, started, CancellationToken.None)
                .ConfigureAwait(false) with { Citations = [] };
            yield return new ChatStreamEvent("delta", options.NoAnswerText, null);
            yield return new ChatStreamEvent("done", null, refusal);
            yield break;
        }

        var builder = new StringBuilder();
        IChatClient chatClient = await models.ChatAsync(cancellationToken).ConfigureAwait(false);

        await foreach (ChatResponseUpdate update in chatClient
            .GetStreamingResponseAsync(prepared.Messages, RequestOptions(), cancellationToken)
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

        // Logged with a token that cannot be cancelled: the client disconnecting mid-answer is
        // exactly the case where the log is most interesting, and it is already paid for.
        ChatAnswer final = await LogAsync(prepared, builder.ToString(), answered: true, started, CancellationToken.None)
            .ConfigureAwait(false);

        yield return new ChatStreamEvent("done", null, final);
    }

    private async Task<Prepared> PrepareAsync(Guid spaceId, string query, int? topK, CancellationToken cancellationToken)
    {
        SearchOutcome outcome = await searchService
            .SearchAsync(spaceId, query, topK, cancellationToken)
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
            // Deliberately no DocumentIdSelector/ChunkPositionSelector: merging adjacent chunks
            // makes one block out of several pages, and a citation then points at the page the
            // block starts on rather than the page the quoted sentence is on. Page accuracy is
            // worth more here than a shorter prompt.
        });

        AssembledContext context = assembler.Assemble(outcome.Hits);
        IReadOnlyList<Citation> citations = ChatPrompt.ToCitations(context, references);
        bool answerable = ChatPrompt.IsAnswerable(outcome.Response, options.MinRerankScore);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, options.SystemPrompt),
            new(ChatRole.User, ChatPrompt.BuildUserMessage(query, context, references)),
        };

        return new Prepared(spaceId, query, outcome, context, citations, messages, answerable);
    }

    private ChatOptions RequestOptions() => new()
    {
        MaxOutputTokens = options.MaxOutputTokens,
        Temperature = options.Temperature,
    };

    private async Task<ChatAnswer> LogAsync(
        Prepared prepared,
        string answer,
        bool answered,
        long started,
        CancellationToken cancellationToken)
    {
        long elapsed = Environment.TickCount64 - started;

        var log = new QueryLog
        {
            TenantId = dbContext.Scope.TenantId
                ?? throw new InvalidOperationException("Logging a query requires a tenant."),
            SpaceId = prepared.SpaceId,
            Query = prepared.Query,
            HitKeys = JsonSerializer.Serialize(prepared.Search.Response.Hits.Select(hit => hit.ChunkId.ToString("D"))),
            RerankScores = JsonSerializer.Serialize(prepared.Search.Response.Hits.Select(hit => hit.RerankScore)),
            HitCount = prepared.Search.Response.Hits.Count,
            Answered = answered,
            AnswerChars = answer.Length,
            LatencyMilliseconds = elapsed,
            Degraded = prepared.Search.Response.Degraded,
        };

        try
        {
            dbContext.QueryLogs.Add(log);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Losing a log row must not lose the answer the user already paid for.
            logger.LogWarning(exception, "Could not write the query log for '{Query}'.", prepared.Query);
        }

        return new ChatAnswer(
            answer,
            prepared.Citations,
            log.Id,
            answered,
            prepared.Search.Response.Degraded,
            elapsed);
    }

    private sealed record Prepared(
        Guid SpaceId,
        string Query,
        SearchOutcome Search,
        AssembledContext Context,
        IReadOnlyList<Citation> Citations,
        IReadOnlyList<ChatMessage> Messages,
        bool Answerable);
}
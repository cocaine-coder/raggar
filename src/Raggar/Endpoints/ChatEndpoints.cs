using System.Net.ServerSentEvents;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Raggar.Chat;

namespace Raggar.Endpoints;

/// <summary>
/// Asking questions about a space.
/// </summary>
/// <remarks>
/// <c>stream: true</c> switches the response to server-sent events: one event per token, then a
/// final event carrying the citations and the log id. The non-streaming path returns the same
/// shape in one piece, so a client can implement one parser for both.
/// </remarks>
public static class ChatEndpoints
{
    /// <summary>
    /// <c>ConversationId</c> continues an earlier conversation; omit it to start one. The
    /// conversation state itself stays on the server — a client receives an id, never a session.
    /// </summary>
    /// <remarks>
    /// There is no <c>topK</c>: retrieval is a tool the model calls, and it chooses how many
    /// snippets it needs per lookup.
    /// </remarks>
    public sealed record ChatRequest(string Query, bool Stream, Guid? ConversationId);

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/spaces/{spaceId:guid}/chat", HandleAsync)
            .RequireAuthorization()
            .RequireRateLimiting("chat");

        // AG-UI is a second, standards-shaped surface for AG-UI clients: conversation and text only
        // — no page citations, no query log, no up-front refusal. /chat remains the contract with
        // those guarantees.
        app.MapAGUIServer("/api/agui/{spaceId:guid}", httpContext =>
            {
                Guid spaceId = Guid.TryParse(httpContext.Request.RouteValues["spaceId"]?.ToString(), out Guid id)
                    ? id
                    : Guid.Empty;

                var factory = httpContext.RequestServices.GetRequiredService<AgUiAgentFactory>();
                return factory.Create(httpContext.RequestServices, spaceId);
            })
            .RequireAuthorization()
            .RequireRateLimiting("chat");

        return app;
    }

    private static async Task<IResult> HandleAsync(
        Guid spaceId,
        ChatRequest request,
        ChatService chatService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return Results.BadRequest(new { error = "query is required." });
        }

        if (!request.Stream)
        {
            ChatAnswer answer = await chatService
                .AnswerAsync(spaceId, request.Query, request.ConversationId, cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(answer);
        }

        return TypedResults.ServerSentEvents(ToEvents(chatService, spaceId, request, cancellationToken));
    }

    /// <summary>
    /// Projects the service's events onto SSE items.
    /// </summary>
    /// <remarks>
    /// The event type carries the shape: <c>delta</c> events have text, the <c>done</c> event has
    /// the citations. A client that only wants the final answer can ignore every delta.
    /// </remarks>
    private static async IAsyncEnumerable<SseItem<ChatStreamEvent>> ToEvents(
        ChatService chatService,
        Guid spaceId,
        ChatRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (ChatStreamEvent streamEvent in chatService
            .StreamAsync(spaceId, request.Query, request.ConversationId, cancellationToken)
            .ConfigureAwait(false))
        {
            yield return new SseItem<ChatStreamEvent>(streamEvent, streamEvent.Type);
        }
    }
}
using Microsoft.EntityFrameworkCore;
using Raggar.Domain;
using Raggar.Persistence;

namespace Raggar.Endpoints;

/// <summary>
/// Conversations: list them, read one back, delete one.
/// </summary>
/// <remarks>
/// <para>
/// The chat endpoint creates conversations and the history provider fills them, but until now
/// nothing exposed them: a client that refreshed the page lost the conversation even though every
/// message was still in the database. These routes are that missing surface.
/// </para>
/// <para>
/// Titles are derived from the first question rather than stored: one source of truth, and a
/// conversation that has no messages yet (created but never answered) simply has no title.
/// </para>
/// <para>
/// Tenant isolation is the DbContext's query filter, the same invariant every other route relies
/// on; another tenant's conversation id is a 404, never a 403 that confirms it exists.
/// </para>
/// </remarks>
public static class ConversationEndpoints
{
    /// <summary>How many conversations one listing returns, most recently touched first.</summary>
    private const int ListLimit = 100;

    /// <summary>How much of the first question becomes the title.</summary>
    private const int TitleChars = 60;

    public sealed record ConversationSummary(
        Guid Id,
        Guid SpaceId,
        string? Title,
        int MessageCount,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    public sealed record ConversationMessageItem(int Seq, string Role, string Text, DateTimeOffset CreatedAt);

    public static IEndpointRouteBuilder MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/spaces/{spaceId:guid}/conversations", ListAsync)
            .RequireAuthorization()
            .RequireRateLimiting("api");

        app.MapGet("/api/conversations/{conversationId:guid}/messages", MessagesAsync)
            .RequireAuthorization()
            .RequireRateLimiting("api");

        app.MapDelete("/api/conversations/{conversationId:guid}", DeleteAsync)
            .RequireAuthorization()
            .RequireRateLimiting("api");

        return app;
    }

    private static async Task<IResult> ListAsync(
        Guid spaceId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        List<ConversationSummary> conversations = await dbContext.Conversations
            .Where(conversation => conversation.SpaceId == spaceId)
            .OrderByDescending(conversation => conversation.UpdatedAt)
            .Take(ListLimit)
            .Select(conversation => new ConversationSummary(
                conversation.Id,
                conversation.SpaceId,
                dbContext.ConversationMessages
                    .Where(message => message.ConversationId == conversation.Id)
                    .OrderBy(message => message.Seq)
                    .Select(message => message.Text)
                    .FirstOrDefault(),
                conversation.MessageCount,
                conversation.CreatedAt,
                conversation.UpdatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(conversations.Select(conversation => conversation with
        {
            Title = Truncate(conversation.Title),
        }));
    }

    private static async Task<IResult> MessagesAsync(
        Guid conversationId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        bool exists = await dbContext.Conversations
            .AnyAsync(conversation => conversation.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);

        if (!exists)
        {
            return Results.NotFound();
        }

        List<ConversationMessageItem> messages = await dbContext.ConversationMessages
            .Where(message => message.ConversationId == conversationId)
            .OrderBy(message => message.Seq)
            .Select(message => new ConversationMessageItem(message.Seq, message.Role, message.Text, message.CreatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(messages);
    }

    private static async Task<IResult> DeleteAsync(
        Guid conversationId,
        RaggarDbContext dbContext,
        CancellationToken cancellationToken)
    {
        Conversation? conversation = await dbContext.Conversations
            .FirstOrDefaultAsync(candidate => candidate.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return Results.NotFound();
        }

        // Messages go with it: the foreign key cascades in the database, and removing the loaded
        // rows here keeps the same unit of work honest even if the cascade were ever dropped.
        dbContext.ConversationMessages.RemoveRange(
            dbContext.ConversationMessages.Where(message => message.ConversationId == conversationId));
        dbContext.Conversations.Remove(conversation);

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static string? Truncate(string? title) =>
        title is null ? null
        : title.Length <= TitleChars ? title
        : string.Concat(title.AsSpan(0, TitleChars), "…");
}
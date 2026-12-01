using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Raggar.Api.Domain;
using Raggar.Api.Persistence;

namespace Raggar.Api.Chat;

/// <summary>
/// Owns the conversation row: the agent's session, the recent turns, and the tenant check.
/// </summary>
/// <remarks>
/// <para>
/// Two things live in one row for one reason: the session is the agent's memory and the recent turns
/// are the rewriter's input. Keeping both here means the rest of the chat code never touches session
/// serialization or the JSON shape of a turn.
/// </para>
/// <para>
/// The session is stored as text. <c>jsonb</c> canonicalises key order, and System.Text.Json only
/// accepts its polymorphic <c>$type</c> metadata ahead of the properties it describes — a session
/// round-tripped through jsonb fails to deserialize. Serialization options stay null so the agent's
/// own resolver is used; supplying custom options replaces it and the first serialize throws.
/// </para>
/// </remarks>
public sealed class ConversationStore(RaggarDbContext dbContext, ILogger<ConversationStore> logger)
{
    /// <summary>How many exchanges are kept for follow-up rewriting.</summary>
    private const int RecentTurnLimit = 4;

    /// <summary>Loads the conversation, or starts one. Another tenant's id is reported as missing.</summary>
    public async Task<Conversation> LoadOrCreateAsync(Guid spaceId, Guid? conversationId, CancellationToken cancellationToken)
    {
        if (conversationId is { } id)
        {
            Conversation? existing = await dbContext.Conversations
                .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
                .ConfigureAwait(false);

            if (existing is null || existing.SpaceId != spaceId)
            {
                throw new NotFoundException($"Conversation {id} does not exist.");
            }

            return existing;
        }

        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("A conversation requires a tenant.");

        var created = new Conversation { TenantId = tenantId, SpaceId = spaceId };
        dbContext.Conversations.Add(created);
        return created;
    }

    /// <summary>Restores the agent session for this conversation, or creates a fresh one.</summary>
    public static async Task<AgentSession> RestoreSessionAsync(
        AIAgent agent,
        Conversation conversation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(conversation.Session))
        {
            return await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
        }

        using JsonDocument document = JsonDocument.Parse(conversation.Session);
        return await agent
            .DeserializeSessionAsync(document.RootElement.Clone(), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Turns from the last few exchanges, for the rewriter.</summary>
    public IReadOnlyList<ChatTurn> ReadTurns(Conversation conversation)
    {
        if (string.IsNullOrWhiteSpace(conversation.RecentTurns))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ChatTurn>>(conversation.RecentTurns) ?? [];
        }
        catch (JsonException exception)
        {
            // A malformed copy only costs the rewrite; the agent session still has the real history.
            logger.LogWarning(exception, "Conversation {Id} has unreadable recent turns.", conversation.Id);
            return [];
        }
    }

    /// <summary>Persists the session and appends the exchange. Does not save; the caller owns the unit of work.</summary>
    public async Task StageAsync(
        Conversation conversation,
        AIAgent agent,
        AgentSession session,
        string question,
        string answer,
        CancellationToken cancellationToken)
    {
        JsonElement state = await agent
            .SerializeSessionAsync(session, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        conversation.Session = state.GetRawText();
        conversation.RecentTurns = JsonSerializer.Serialize(Append(conversation, question, answer));
        conversation.MessageCount += 2;
        conversation.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private List<ChatTurn> Append(Conversation conversation, string question, string answer)
    {
        List<ChatTurn> turns = [.. ReadTurns(conversation)];
        turns.Add(new ChatTurn("user", question));
        turns.Add(new ChatTurn("assistant", answer));

        return turns.Count > RecentTurnLimit * 2 ? turns[^RecentTurnLimit..] : turns;
    }
}
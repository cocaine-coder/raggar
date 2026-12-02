using Microsoft.EntityFrameworkCore;
using Raggar.Domain;
using Raggar.Persistence;

namespace Raggar.Chat;

/// <summary>
/// Owns the conversation row and the tenant check.
/// </summary>
/// <remarks>
/// History itself is not here: a <see cref="ChatHistoryProvider"/> reads and writes
/// <c>conversation_messages</c>, which is Agent Framework's extension point for exactly that. This
/// class used to serialize the whole agent session into the row as well, which was a second copy of
/// the conversation that could disagree with what the model was shown.
/// </remarks>
public sealed class ConversationStore(RaggarDbContext dbContext)
{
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

    /// <summary>
    /// Marks the conversation as touched. Does not save; the caller owns the unit of work.
    /// </summary>
    /// <remarks>
    /// One save for the whole turn: the provider's message rows and this row go together, so the
    /// history and the conversation's timestamps cannot be committed half-way.
    /// </remarks>
    public void Touch(Conversation conversation)
    {
        conversation.MessageCount += 2;
        conversation.UpdatedAt = DateTimeOffset.UtcNow;
    }
}

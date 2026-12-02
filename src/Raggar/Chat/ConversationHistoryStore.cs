using Microsoft.EntityFrameworkCore;
using Raggar.Domain;
using Raggar.Persistence;

namespace Raggar.Chat;

/// <summary>One stored message, as the history provider sees it.</summary>
public sealed record StoredMessage(string Role, string Text);

/// <summary>
/// Where a conversation's messages live.
/// </summary>
/// <remarks>
/// Deliberately an interface: the provider's behaviour — what it shows the model and what it stores —
/// is worth testing without a database, and it should not care which store backs it.
/// </remarks>
public interface IConversationHistoryStore
{
    /// <summary>Returns the most recent messages in chronological order, oldest first.</summary>
    Task<IReadOnlyList<StoredMessage>> LoadAsync(
        Guid conversationId,
        int takeLast,
        CancellationToken cancellationToken = default);

    /// <summary>Appends messages that are not already stored, preserving order.</summary>
    Task AppendAsync(
        Guid conversationId,
        string tenantId,
        IReadOnlyList<StoredMessage> messages,
        CancellationToken cancellationToken = default);
}

/// <summary>Postgres-backed history, one row per message.</summary>
public sealed class ConversationHistoryStore(RaggarDbContext dbContext) : IConversationHistoryStore
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredMessage>> LoadAsync(
        Guid conversationId,
        int takeLast,
        CancellationToken cancellationToken = default)
    {
        List<StoredMessage> messages = await dbContext.ConversationMessages
            .Where(message => message.ConversationId == conversationId)
            .OrderByDescending(message => message.Seq)
            .Take(takeLast)
            .Select(message => new StoredMessage(message.Role, message.Text))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        messages.Reverse();
        return messages;
    }

    /// <inheritdoc />
    public async Task AppendAsync(
        Guid conversationId,
        string tenantId,
        IReadOnlyList<StoredMessage> messages,
        CancellationToken cancellationToken = default)
    {
        if (messages.Count == 0)
        {
            return;
        }

        int seq = await dbContext.ConversationMessages
            .Where(message => message.ConversationId == conversationId)
            .Select(message => (int?)message.Seq)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0;

        foreach (StoredMessage message in messages)
        {
            // Agent Framework can hand the same turn to InvokedAsync more than once (a tool loop
            // ends several model calls); a repeated tail is not a new message.
            string text = message.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            dbContext.ConversationMessages.Add(new ConversationMessage
            {
                TenantId = tenantId,
                ConversationId = conversationId,
                Seq = ++seq,
                Role = message.Role,
                Text = text,
            });
        }
    }
}
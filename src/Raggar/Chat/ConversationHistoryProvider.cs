using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Raggar.Chat;

/// <summary>
/// Conversation memory for one turn, read from and written to the conversation's own rows.
/// </summary>
/// <remarks>
/// <para>
/// Agent Framework owns the history contract: <see cref="ChatHistoryProvider"/> decides what the
/// model is shown before a turn and what is kept after it. This class only supplies the storage
/// policy, which is the part that is ours — how much history is worth sending, and where it lives.
/// </para>
/// <para>
/// It replaces two things this project used to do by hand: a serialized <c>AgentSession</c> blob that
/// duplicated the messages, and a <c>recent_turns</c> copy kept only for the follow-up rewriter.
/// Both could drift from what the model actually saw, and neither could be inspected.
/// </para>
/// <para>
/// One instance serves one turn: it is created with the conversation it belongs to, so a provider
/// can never read across conversations, and it remembers what it handed out in
/// <see cref="ProvideChatHistoryAsync"/> to avoid storing that history again.
/// </para>
/// </remarks>
public sealed class ConversationHistoryProvider(
    IConversationHistoryStore store,
    Guid conversationId,
    string tenantId,
    int maxMessages = 24) : ChatHistoryProvider
{
    private IReadOnlyList<ChatMessage> _provided = [];

    /// <summary>What was sent to the model as history, exposed for logging and tests.</summary>
    public IReadOnlyList<ChatMessage> ProvidedHistory => _provided;

    /// <inheritdoc />
    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StoredMessage> stored = await store
            .LoadAsync(conversationId, maxMessages, cancellationToken)
            .ConfigureAwait(false);

        _provided = stored
            .Select(message => new ChatMessage(ParseRole(message.Role), message.Text))
            .ToList();

        return _provided;
    }

    /// <inheritdoc />
    protected override async ValueTask StoreChatHistoryAsync(
        InvokedContext context,
        CancellationToken cancellationToken = default)
    {
        // A failed call still happened: the question was asked, so it belongs in the record even
        // though there is no answer to pair it with.
        List<StoredMessage> fresh = [.. NewRequestMessages(context.RequestMessages)];

        if (context.ResponseMessages is not null)
        {
            fresh.AddRange(context.ResponseMessages
                .Where(message => message.Text is { Length: > 0 })
                .Select(message => new StoredMessage(RoleName(message.Role), message.Text)));
        }

        await store.AppendAsync(conversationId, tenantId, fresh, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops the leading messages this provider already handed out.
    /// </summary>
    /// <remarks>
    /// Whether <see cref="ChatHistoryProvider.InvokedContext.RequestMessages"/> contains the supplied
    /// history or only the caller's new messages is a detail of the agent implementation, so this
    /// compares instead of assuming: the provided history is a prefix, and anything after the
    /// longest matching prefix is new.
    /// </remarks>
    private IEnumerable<StoredMessage> NewRequestMessages(IEnumerable<ChatMessage> requestMessages)
    {
        List<ChatMessage> request = [.. requestMessages];
        int overlap = 0;

        while (overlap < request.Count && overlap < _provided.Count &&
            string.Equals(request[overlap].Text, _provided[overlap].Text, StringComparison.Ordinal))
        {
            overlap++;
        }

        return request
            .Skip(overlap)
            .Where(message => message.Text is { Length: > 0 })
            .Select(message => new StoredMessage(RoleName(message.Role), message.Text));
    }

    private static ChatRole ParseRole(string role) => role switch
    {
        "assistant" => ChatRole.Assistant,
        "system" => ChatRole.System,
        "tool" => ChatRole.Tool,
        _ => ChatRole.User,
    };

    private static string RoleName(ChatRole role) =>
        role == ChatRole.Assistant ? "assistant"
        : role == ChatRole.System ? "system"
        : role == ChatRole.Tool ? "tool"
        : "user";
}
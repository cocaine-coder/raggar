using Microsoft.Extensions.AI;

namespace Raggar.Api.Chat;

/// <summary>
/// Turns a follow-up into a question that can be searched on its own.
/// </summary>
/// <remarks>
/// Retrieval sees one string, so "具体步骤呢？" has nothing to match. This is the only place that
/// knows how that is fixed, which keeps two quirks out of the chat service: reasoning models can
/// spend the whole rewrite budget thinking and return no text, and a rewrite that fails must not
/// fail the turn.
/// </remarks>
public sealed class FollowUpRewriter(ChatModelOptions options, ILogger<FollowUpRewriter> logger)
{
    public async Task<string> RewriteAsync(
        IChatClient chatClient,
        string query,
        IReadOnlyList<ChatTurn> recentTurns,
        CancellationToken cancellationToken)
    {
        if (!options.RewriteFollowUps || recentTurns.Count == 0)
        {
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

            if (ChatPrompt.SanitizeRewrite(response.Text) is { } rewritten)
            {
                logger.LogInformation("Follow-up rewrite: '{Query}' -> '{Rewritten}'.", query, rewritten);
                return rewritten;
            }

            // An empty rewrite is not worth retrying: the model either spent its budget on
            // reasoning or chose to say nothing. Concatenation is deterministic and keeps the
            // follow-up retrievable.
            string fallback = ChatPrompt.BuildFallbackQuery(recentTurns, query);
            logger.LogInformation(
                "Follow-up rewrite was empty (finish={Finish}); falling back to '{Fallback}'.",
                response.FinishReason,
                fallback);

            return fallback;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Follow-up rewrite failed; searching the typed query instead.");
            return query;
        }
    }
}
using System.Text;
using Microsoft.Extensions.AI;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Chat;

/// <summary>
/// One earlier exchange as plain text.
/// </summary>
/// <remarks>
/// This is not the conversation's history — the agent session owns that. It exists because
/// follow-up rewriting needs the last turns as strings, and reading them back out of a serialized
/// session would couple us to its shape.
/// </remarks>
public sealed record ChatTurn(string Role, string Content);

/// <summary>
/// Turns an assembled context into the prompt and the citation list.
/// </summary>
/// <remarks>
/// Citation numbers come from <see cref="ContextAssembler"/> and are reused verbatim, so the number
/// the model writes, the number in the prompt and the number the client renders are the same one.
/// Renumbering afterwards is how citations silently point at the wrong document.
/// </remarks>
public static class ChatPrompt
{
    /// <summary>
    /// Renders the retrieved blocks and the question into one user message.
    /// </summary>
    /// <remarks>
    /// Each block is labelled with its document and page, because a model that can see "p.10"
    /// writes "第 10 页 [2]" instead of a bare "[2]" — and a citation nobody can locate is not a
    /// citation.
    /// </remarks>
    public static string BuildUserMessage(
        string query,
        AssembledContext context,
        IReadOnlyDictionary<string, ChunkRef> references)
    {
        var builder = new StringBuilder(context.Text.Length + 256);
        builder.AppendLine("资料：");
        builder.AppendLine();

        foreach (ContextBlock block in context.Blocks)
        {
            builder.Append('[').Append(block.Citation).Append("] ").AppendLine(Label(block, references));
            builder.AppendLine(block.Text);
            builder.AppendLine();
        }

        builder.Append("问题：").Append(query);
        return builder.ToString();
    }

    /// <summary>
    /// Builds the prompt that turns a follow-up into a standalone question.
    /// </summary>
    /// <remarks>
    /// Retrieval sees a single string, so a follow-up has to be restated before it can be searched.
    /// Only the last few turns are included: the rewrite needs the topic, not the whole
    /// conversation, and a long prompt here costs the same as a long answer.
    /// </remarks>
    public static string BuildRewriteMessage(IReadOnlyList<ChatTurn> history, string query, int maxTurns = 4)
    {
        var builder = new StringBuilder();
        builder.AppendLine("把下面的追问改写成可以独立检索的问题。");
        builder.AppendLine("只输出问题本身，不要解释，不要加引号或编号。");
        builder.AppendLine();

        int start = Math.Max(0, history.Count - maxTurns);
        for (int i = start; i < history.Count; i++)
        {
            ChatTurn turn = history[i];
            if (string.IsNullOrWhiteSpace(turn.Content))
            {
                continue;
            }

            builder.Append(turn.Role?.ToLowerInvariant() == "assistant" ? "助手：" : "用户：")
                   .AppendLine(turn.Content.Trim());
        }

        builder.Append("追问：").Append(query.Trim());
        return builder.ToString();
    }

    /// <summary>
    /// A search query that needs no model call: the last question plus this follow-up.
    /// </summary>
    /// <remarks>
    /// Used when the rewrite comes back empty — which reasoning models do whenever the output
    /// budget is spent on thinking. Concatenation retrieves worse than a real rewrite, but far
    /// better than searching "具体步骤呢？" on its own, which matches nothing at all.
    /// </remarks>
    public static string BuildFallbackQuery(IReadOnlyList<ChatTurn> recentTurns, string query)
    {
        ChatTurn? lastUserQuestion = recentTurns
            .LastOrDefault(turn => string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase));

        return lastUserQuestion is null || string.IsNullOrWhiteSpace(lastUserQuestion.Content)
            ? query
            : $"{lastUserQuestion.Content.Trim()} {query.Trim()}";
    }

    /// <summary>
    /// Cleans up whatever the model returned for a rewrite, or null when nothing usable came back.
    /// </summary>
    /// <remarks>
    /// Models answer with quotes, a lead-in like "改写后：", or several lines. Only the first
    /// non-empty line is kept, because a rewrite that spills into an explanation would be searched
    /// as prose.
    /// </remarks>
    public static string? SanitizeRewrite(string? rewrite, int maxChars = 200)
    {
        if (string.IsNullOrWhiteSpace(rewrite))
        {
            return null;
        }

        string line = rewrite
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;

        int colon = line.IndexOfAny(['：', ':']);
        if (colon >= 0 && colon + 1 < line.Length && line.Length - colon < maxChars)
        {
            line = line[(colon + 1)..];
        }

        line = line.Trim().Trim('\"', '\'', '「', '」', '“', '”', '*').Trim();

        if (line.Length == 0)
        {
            return null;
        }

        return line.Length <= maxChars ? line : line[..maxChars];
    }

    /// <summary>The citation list, numbered exactly as the prompt numbered the blocks.</summary>
    public static IReadOnlyList<Citation> ToCitations(
        AssembledContext context,
        IReadOnlyDictionary<string, ChunkRef> references)
    {
        var citations = new List<Citation>(context.Blocks.Count);

        foreach (ContextBlock block in context.Blocks)
        {
            if (!TryFirstReference(block, references, out ChunkRef? reference))
            {
                continue;
            }

            citations.Add(new Citation(
                block.Citation,
                reference.ChunkId,
                reference.DocumentId,
                reference.DocumentName,
                reference.Page,
                reference.Context));
        }

        return citations;
    }

    /// <summary>
    /// Whether the retrieved hits are worth sending to the model at all.
    /// </summary>
    /// <remarks>
    /// A cross-encoder's negative score is a reliable "not in the corpus" signal: with logits,
    /// relevant hits measured 2.1–3.3 and an absent topic measured -7.9 to -9.6. Asking anyway is
    /// how a RAG system starts inventing answers. Without a reranker there is no such signal, so
    /// hits are treated as answerable rather than silently refusing every question.
    /// </remarks>
    public static bool IsAnswerable(SearchResponse search, double minRerankScore)
    {
        if (search.Hits.Count == 0)
        {
            return false;
        }

        if (!search.Hits.Any(hit => hit.RerankScore is not null))
        {
            return true;
        }

        return search.Hits.Any(hit => hit.RerankScore >= minRerankScore);
    }

    private static string Label(ContextBlock block, IReadOnlyDictionary<string, ChunkRef> references)
    {
        if (!TryFirstReference(block, references, out ChunkRef? reference))
        {
            return block.Label ?? "资料";
        }

        string page = reference.Page is { } number ? $" p.{number}" : string.Empty;
        return $"{reference.DocumentName}{page}";
    }

    private static bool TryFirstReference(
        ContextBlock block,
        IReadOnlyDictionary<string, ChunkRef> references,
        out ChunkRef reference)
    {
        foreach (string key in block.HitKeys)
        {
            if (references.TryGetValue(key, out ChunkRef? found))
            {
                reference = found;
                return true;
            }
        }

        reference = null!;
        return false;
    }
}

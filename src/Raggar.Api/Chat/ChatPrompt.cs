using System.Text;
using Raggar.Api.Retrieval;
using Raggar.Retrieval;

namespace Raggar.Api.Chat;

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
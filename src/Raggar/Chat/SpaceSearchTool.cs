using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.AI;
using Raggar.Retrieval;

namespace Raggar.Chat;

/// <summary>
/// The agent's retrieval tool: it searches one space and hands back numbered snippets.
/// </summary>
/// <remarks>
/// <para>
/// This replaces the service-side pipeline that used to run before the model: rewrite the follow-up,
/// search once, gate on the rerank score, then assemble a prompt. That pipeline made the service the
/// authority on whether a question was answerable, and it was wrong in the obvious way — "你知道什么"
/// and "项目" were refused because their bare wording retrieves nothing, even though the conversation
/// already held the answer.
/// </para>
/// <para>
/// As a tool, the model decides when to look and what to search for, using the conversation it can
/// see. The citation numbers are assigned here, in the order results were first returned, so the
/// numbers in the answer point at the snippets this tool produced.
/// </para>
/// </remarks>
public sealed class SpaceSearchTool(SearchService searchService, Guid spaceId, ILogger logger)
{
    private readonly List<ChunkRef> _references = [];
    private readonly List<string> _queries = [];

    /// <summary>Sources returned during this turn, deduplicated and numbered from 1.</summary>
    public IReadOnlyList<Citation> Citations =>
    [
        .. _references
            .Select((reference, index) => new Citation(
                index + 1,
                reference.ChunkId,
                reference.DocumentId,
                reference.DocumentName,
                reference.Page,
                reference.Context)),
    ];

    /// <summary>Every query the agent issued this turn, for the query log.</summary>
    public string Queries => string.Join(" | ", _queries);

    /// <summary>Search the space. Called by the model, not by us.</summary>
    [Description(
        "在知识空间里检索资料片段。回答任何关于文档内容的问题之前都应该先调用；"
        + "检索词用具体的名词短语，不要用“这个”“它”这类代词。返回带页码的编号片段，回答时用 [编号] 引用。")]
    public async Task<string> SearchAsync(
        [Description("检索词，例如「吴江区智慧 项目」")] string query,
        [Description("返回片段条数，1-8，默认 5")] int topK = 5,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "检索词为空。";
        }

        _queries.Add(query);

        int limit = Math.Clamp(topK, 1, 8);
        SearchOutcome outcome = await searchService
            .SearchAsync(spaceId, query, limit, cancellationToken)
            .ConfigureAwait(false);

        if (outcome.Hits.Count == 0)
        {
            logger.LogInformation("Tool search '{Query}' returned nothing.", query);
            return "没有检索到相关片段。不要编造；如果没有别的线索，就说明资料里没有相关内容。";
        }

        // Citations are numbered as they first appear, so a snippet the model re-retrieves keeps its
        // original number instead of shifting every number after it.
        var builder = new StringBuilder();
        int added = 0;

        foreach (RetrievalHit hit in outcome.Hits)
        {
            if (hit.Payload is not ChunkRef reference)
            {
                continue;
            }

            int existing = _references.FindIndex(candidate => candidate.ChunkId == reference.ChunkId);
            if (existing < 0)
            {
                _references.Add(reference);
                existing = _references.Count - 1;
            }

            string page = reference.Page is { } number ? $" p.{number.ToString(CultureInfo.InvariantCulture)}" : string.Empty;

            builder.Append('[').Append(existing + 1).Append("] ")
                   .Append(reference.DocumentName).Append(page)
                   .AppendLine();
            builder.AppendLine(hit.Text);
            builder.AppendLine();

            added++;
        }

        logger.LogInformation(
            "Tool search '{Query}' returned {Count} snippet(s), {Total} cited so far.",
            query,
            added,
            _references.Count);

        return added == 0 ? "没有检索到相关片段。" : builder.ToString().TrimEnd();
    }
}

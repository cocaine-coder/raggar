using System.Text.Json.Serialization;

namespace Raggar.Evaluation;

/// <summary>One question with the keys a good answer must be built from.</summary>
/// <param name="Query">The question, phrased the way a user would.</param>
/// <param name="RelevantKeys">
/// Keys of the passages that answer it. They must match what the pipeline emits
/// (<see cref="Retrieval.RetrievalHit.Key"/>), so a corpus loaded here can be scored directly.
/// </param>
/// <param name="Id">Optional stable identifier, for reporting.</param>
public sealed record EvaluationCase(string Query, IReadOnlyList<string> RelevantKeys, string? Id = null);

/// <summary>What a pipeline returned for one case.</summary>
/// <param name="Query">The question.</param>
/// <param name="RetrievedKeys">Keys in the order the pipeline returned them.</param>
/// <param name="RelevantKeys">Keys that answer it.</param>
public sealed record QueryOutcome(
    string Query,
    IReadOnlyList<string> RetrievedKeys,
    IReadOnlyList<string> RelevantKeys);

/// <summary>Per-case scores.</summary>
/// <param name="Query">The question.</param>
/// <param name="FirstRelevantRank">1-based rank of the first relevant hit; 0 when none of the
/// first k is relevant.</param>
/// <param name="Recall">Share of the relevant keys that made it into the first k.</param>
/// <param name="Ndcg">Binary nDCG@k.</param>
public sealed record QueryReport(string Query, int FirstRelevantRank, double Recall, double Ndcg);

/// <summary>Aggregate scores over a corpus.</summary>
/// <param name="CaseCount">Cases evaluated.</param>
/// <param name="K">Cut-off the scores were computed at.</param>
/// <param name="RecallAtK">Mean recall@k.</param>
/// <param name="Mrr">Mean reciprocal rank of the first relevant hit.</param>
/// <param name="NdcgAtK">Mean nDCG@k.</param>
/// <param name="Cases">Per-case scores, in corpus order.</param>
public sealed record EvaluationReport(
    int CaseCount,
    int K,
    double RecallAtK,
    double Mrr,
    double NdcgAtK,
    IReadOnlyList<QueryReport> Cases)
{
    /// <summary>A one-line summary, for logs and CI output.</summary>
    public override string ToString() =>
        $"k={K} cases={CaseCount} recall={RecallAtK:F3} mrr={Mrr:F3} ndcg={NdcgAtK:F3}";
}

/// <summary>The three scores, computed the boring way.</summary>
/// <remarks>
/// Relevance is binary here: a key either answers the question or it does not. That keeps a corpus
/// annotatable by hand, which matters more than graded relevance for the decisions these numbers
/// drive (chunk size, k, whether reranking helps).
/// </remarks>
public static class RetrievalMetrics
{
    /// <summary>Share of the relevant keys present in the first <paramref name="k"/> hits.</summary>
    /// <param name="retrieved">Retrieved keys, best first.</param>
    /// <param name="relevant">Keys that answer the question.</param>
    /// <param name="k">Cut-off.</param>
    public static double Recall(IReadOnlyList<string> retrieved, IReadOnlyList<string> relevant, int k)
    {
        ArgumentNullException.ThrowIfNull(retrieved);
        ArgumentNullException.ThrowIfNull(relevant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        if (relevant.Count == 0)
        {
            return 0;
        }

        HashSet<string> window = Window(retrieved, k);
        return (double)relevant.Distinct(StringComparer.Ordinal).Count(window.Contains) / relevant.Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>1-based rank of the first relevant hit within k, or 0 when there is none.</summary>
    /// <param name="retrieved">Retrieved keys, best first.</param>
    /// <param name="relevant">Keys that answer the question.</param>
    /// <param name="k">Cut-off.</param>
    public static int FirstRelevantRank(IReadOnlyList<string> retrieved, IReadOnlyList<string> relevant, int k)
    {
        ArgumentNullException.ThrowIfNull(retrieved);
        ArgumentNullException.ThrowIfNull(relevant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        HashSet<string> wanted = [.. relevant];

        for (int i = 0; i < Math.Min(retrieved.Count, k); i++)
        {
            if (wanted.Contains(retrieved[i]))
            {
                return i + 1;
            }
        }

        return 0;
    }

    /// <summary>Binary nDCG at <paramref name="k"/>.</summary>
    /// <param name="retrieved">Retrieved keys, best first.</param>
    /// <param name="relevant">Keys that answer the question.</param>
    /// <param name="k">Cut-off.</param>
    public static double Ndcg(IReadOnlyList<string> retrieved, IReadOnlyList<string> relevant, int k)
    {
        ArgumentNullException.ThrowIfNull(retrieved);
        ArgumentNullException.ThrowIfNull(relevant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        HashSet<string> wanted = [.. relevant];
        if (wanted.Count == 0)
        {
            return 0;
        }

        double dcg = 0;
        for (int i = 0; i < Math.Min(retrieved.Count, k); i++)
        {
            if (wanted.Contains(retrieved[i]))
            {
                dcg += 1d / Math.Log2(i + 2);   // rank 1 → log2(2) = 1
            }
        }

        double ideal = 0;
        for (int i = 0; i < Math.Min(wanted.Count, k); i++)
        {
            ideal += 1d / Math.Log2(i + 2);
        }

        return ideal == 0 ? 0 : dcg / ideal;
    }

    private static HashSet<string> Window(IReadOnlyList<string> retrieved, int k) =>
        [.. retrieved.Take(k)];
}

/// <summary>Scores a set of outcomes.</summary>
public static class Evaluator
{
    /// <summary>Computes the report for <paramref name="outcomes"/> at cut-off
    /// <paramref name="k"/>.</summary>
    /// <param name="outcomes">One outcome per case.</param>
    /// <param name="k">Cut-off, defaulting to 5.</param>
    public static EvaluationReport Evaluate(IReadOnlyList<QueryOutcome> outcomes, int k = 5)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        if (outcomes.Count == 0)
        {
            return new EvaluationReport(0, k, 0, 0, 0, []);
        }

        var cases = new List<QueryReport>(outcomes.Count);
        double recall = 0;
        double mrr = 0;
        double ndcg = 0;

        foreach (QueryOutcome outcome in outcomes)
        {
            int rank = RetrievalMetrics.FirstRelevantRank(outcome.RetrievedKeys, outcome.RelevantKeys, k);
            double caseRecall = RetrievalMetrics.Recall(outcome.RetrievedKeys, outcome.RelevantKeys, k);
            double caseNdcg = RetrievalMetrics.Ndcg(outcome.RetrievedKeys, outcome.RelevantKeys, k);

            recall += caseRecall;
            ndcg += caseNdcg;
            mrr += rank == 0 ? 0 : 1d / rank;

            cases.Add(new QueryReport(outcome.Query, rank, caseRecall, caseNdcg));
        }

        int count = outcomes.Count;
        return new EvaluationReport(count, k, recall / count, mrr / count, ndcg / count, cases);
    }
}

/// <summary>A JSON case file: <c>{ "name": "...", "cases": [ ... ] }</c>.</summary>
/// <param name="Name">Optional corpus name, for reporting.</param>
/// <param name="Cases">The cases.</param>
public sealed record EvaluationCorpus(string? Name, IReadOnlyList<EvaluationCase> Cases)
{
    /// <summary>Parses a corpus from JSON.</summary>
    /// <param name="json">Corpus JSON.</param>
    /// <exception cref="System.Text.Json.JsonException">The JSON is not a corpus.</exception>
    public static EvaluationCorpus Load(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        return System.Text.Json.JsonSerializer.Deserialize(json, EvaluationJsonContext.Default.EvaluationCorpus)
            ?? throw new System.Text.Json.JsonException("The corpus document was empty.");
    }

    /// <summary>Parses a corpus from a stream.</summary>
    /// <param name="stream">Corpus JSON stream.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<EvaluationCorpus> LoadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        EvaluationCorpus? corpus = await System.Text.Json.JsonSerializer
            .DeserializeAsync(stream, EvaluationJsonContext.Default.EvaluationCorpus, cancellationToken)
            .ConfigureAwait(false);

        return corpus ?? throw new System.Text.Json.JsonException("The corpus document was empty.");
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(EvaluationCorpus))]
[JsonSerializable(typeof(EvaluationCase))]
internal sealed partial class EvaluationJsonContext : JsonSerializerContext;
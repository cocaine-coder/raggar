using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Raggar.Observability;

/// <summary>
/// The platform's own trace and metric names.
/// </summary>
/// <remarks>
/// <para>
/// Framework instrumentation answers "which endpoint was slow". This answers "which stage of
/// retrieval was slow" and "how often does the reranker fail", which is what actually gets tuned:
/// a 600 ms search is a different problem depending on whether the time went into the embedding
/// call, the SQL, or the cross-encoder.
/// </para>
/// <para>
/// Names are stable strings because dashboards and alerts reference them; renaming one is a
/// breaking change for whoever wired the alert.
/// </para>
/// </remarks>
public static class RaggarDiagnostics
{
    public const string SourceName = "Raggar";
    public const string MeterName = "Raggar";

    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(MeterName);

    /// <summary>One search, end to end.</summary>
    public static readonly Histogram<double> SearchDuration =
        Meter.CreateHistogram<double>("rag.search.duration", "ms", "Time from query to ranked hits.");

    /// <summary>How many hits a search returned.</summary>
    public static readonly Histogram<int> SearchHits =
        Meter.CreateHistogram<int>("rag.search.hits", "hits", "Hits returned per search.");

    /// <summary>Searches where at least one stage degraded.</summary>
    public static readonly Counter<long> SearchDegraded =
        Meter.CreateCounter<long>("rag.search.degraded", "searches", "Searches served with a failed stage.");

    /// <summary>One document, from parse to written chunks.</summary>
    public static readonly Histogram<double> IngestDuration =
        Meter.CreateHistogram<double>("rag.ingest.duration", "ms", "Time to ingest one document.");

    public static readonly Counter<long> IngestFailed =
        Meter.CreateCounter<long>("rag.ingest.failed", "documents", "Documents that failed to ingest.");

    /// <summary>One answered question, including the model call.</summary>
    public static readonly Histogram<double> ChatDuration =
        Meter.CreateHistogram<double>("rag.chat.duration", "ms", "Time from question to final answer.");

    /// <summary>Questions whose model call failed or returned no text at all.</summary>
    public static readonly Counter<long> ChatFailed =
        Meter.CreateCounter<long>("rag.chat.failed", "questions", "Questions whose model call failed or returned no text.");

    /// <summary>Questions answered without calling the model, because nothing relevant was found.</summary>
    public static readonly Counter<long> ChatRefused =
        Meter.CreateCounter<long>("rag.chat.refused", "questions", "Questions answered with 'not in the corpus'.");

    /// <summary>Jobs that exhausted their attempts.</summary>
    public static readonly Counter<long> JobsFailed =
        Meter.CreateCounter<long>("rag.jobs.failed", "jobs", "Jobs that gave up after the last attempt.");
}
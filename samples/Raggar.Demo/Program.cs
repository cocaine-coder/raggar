using System.ClientModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using OpenAI;
using Raggar.Clients.MinerU;
using Raggar.Clients.MinerU.Models;
using Raggar.DataIngestion.MinerU;
using Raggar.Rerank;
using Raggar.Retrieval;

// End-to-end RAG over one document, against real services:
//
//   MinerU (parse) → IngestionDocument → chunks → vector + keyword recall → RRF → rerank
//                  → context → chat model → answer
//
// Every stage is replaceable: the vector store is an IRetrievalSource, the reranker an IReranker,
// the model an IChatClient. Nothing here is specific to these servers.

string docPath = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "assets", "demo.docx");

string question = args.Length > 1 ? args[1] : "哪个矿区的含水率最高？排水系统该先查哪里？";

string mineruBase = Env("MINERU_BASE", "http://172.16.2.100:8000");
string embeddingBase = Env("EMBEDDING_BASE", "http://10.168.2.104:18082/v1");
string embeddingModel = Env("EMBEDDING_MODEL", "tutu-embed");
string rerankBase = Env("RERANK_BASE", "http://10.168.2.104:18081/v1");
string rerankModel = Env("RERANK_MODEL", "tutu-rerank");
string chatBase = Env("CHAT_BASE", "http://10.168.2.104:18080/v1");
string chatModel = Env("CHAT_MODEL", "tutu");
string apiKey = Env("API_KEY", "sk-local");

Console.OutputEncoding = Encoding.UTF8;

// ---- 1. Parse the document with MinerU ------------------------------------------------

using var mineruHttp = new HttpClient { BaseAddress = new Uri(mineruBase), Timeout = TimeSpan.FromMinutes(10) };
var mineru = new MinerUClient(mineruHttp);

// MinerUReader takes the document itself: it submits the file, waits for the archive, and maps
// it. MinerUContentListReader is still there for output produced earlier.
// basic is the default: it works on servers where the heavy tiers cannot initialise their
// models, and it still produces the structured output (tables, page numbers). Override with
// MINERU_TIER=flash|basic|standard|advanced.
var tier = Enum.TryParse(Env("MINERU_TIER", "basic"), ignoreCase: true, out Tier parsedTier)
    ? parsedTier
    : Tier.Basic;

var readerOptions = new MinerUReaderOptions { Tier = tier };

var parseWatch = Stopwatch.StartNew();
IngestionDocument document;

try
{
    document = await new MinerUReader(mineru, readerOptions).ReadAsync(new FileInfo(docPath));
}
catch (MinerUApiException exception) when (
    readerOptions.Tier is Tier.Standard or Tier.Advanced
    && exception.Error?.Type == "engine_error")
{
    // The model-backed tiers need a device configured on the server (MinerU reads it from
    // mineru.json / MINERU_DEVICE_MODE). Without it every parse fails inside the engine, so
    // fall back to the text tier instead of dying on a server-side configuration problem.
    Console.WriteLine($"   服务端跑不了 {readerOptions.Tier} 档：{exception.Error?.Message}");
    Console.WriteLine("   → 降级到 flash（只做文本抽取，不走向量/版面模型）");
    readerOptions.Tier = Tier.Flash;
    document = await new MinerUReader(mineru, readerOptions).ReadAsync(new FileInfo(docPath));
}

parseWatch.Stop();

List<IngestionDocumentElement> elements = [.. document.EnumerateContent()];
Console.WriteLine($"== 1. 解析  {Path.GetFileName(docPath)}  tier={readerOptions.Tier}  {parseWatch.ElapsedMilliseconds} ms");
Console.WriteLine($"== 2. IngestionDocument  id={Path.GetFileName(document.Identifier)}"
    + $"  sections={document.Sections.Count}  elements={elements.Count}");

// ---- 3. Chunk -------------------------------------------------------------------------

List<Chunk> chunks = Chunk(document, maxChars: 120);
Console.WriteLine($"== 3. 切块  {chunks.Count} 块");

// ---- 4. Embedding + two recall sources ------------------------------------------------

// One client per endpoint: the embedding and chat services listen on different ports, and an
// embedding-only server rejects a chat request with a confusing 500.
OpenAIClient embeddingClient = CreateClient(embeddingBase, apiKey);
OpenAIClient chatClient = CreateClient(chatBase, apiKey);

IEmbeddingGenerator<string, Embedding<float>> embedder =
    embeddingClient.GetEmbeddingClient(embeddingModel).AsIEmbeddingGenerator();

var embedWatch = Stopwatch.StartNew();
VectorSource vector = await VectorSource.CreateAsync(chunks, embedder, question);
embedWatch.Stop();

Console.WriteLine($"== 4. 向量化  model={embeddingModel} dims={vector.Dimensions} {embedWatch.ElapsedMilliseconds} ms");

var keyword = new KeywordSource(chunks);

// ---- 5. Retrieve: two sources → RRF → rerank ------------------------------------------

using var rerankHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
var reranker = new RerankerHttpClient(rerankHttp, new RerankerHttpOptions
{
    BaseUrl = rerankBase,
    Model = rerankModel,
    ApiKey = apiKey,

    // This backend answers raw logits (e.g. 7.84 / -11.03), not 0..1 probabilities.
    ScoreScale = RerankScoreScale.Logit,
    Timeout = TimeSpan.FromSeconds(30),
});

var pipeline = new RetrievalPipeline(
    [vector, keyword],
    reranker,
    new RetrievalPipelineOptions { MaxCandidatesForRerank = 20 });

RetrievalResult retrieved = await pipeline.RetrieveAsync(question, topK: 10, limit: 3);

Console.WriteLine($"== 5. 检索  sources={retrieved.Diagnostics.SourceCount}"
    + $" candidates={retrieved.Diagnostics.CandidateCount}"
    + $" both-sources={retrieved.Diagnostics.MultiSourceCount}"
    + $" reranked={retrieved.Diagnostics.Reranked} {retrieved.Diagnostics.ElapsedMilliseconds} ms");

int rank = 0;
foreach (RetrievalHit hit in retrieved.Hits)
{
    Chunk chunk = (Chunk)hit.Payload!;
    Console.WriteLine($"   #{++rank}"
        + $" fusion={hit.FusionScore:F4}"
        + $" rerank={(hit.RerankScore is { } score ? score.ToString("F3") : "null")}"
        + $" sources={hit.ListCount}"
        + $"  {OneLine(hit.Text, 46)}");
}

// ---- 6. Context -----------------------------------------------------------------------

var assembler = new ContextAssembler(new ContextAssemblerOptions
{
    MaxCharacters = 2000,
    DocumentIdSelector = hit => ((Chunk)hit.Payload!).DocumentId,
    ChunkPositionSelector = hit => ((Chunk)hit.Payload!).Position,
});

AssembledContext context = assembler.Assemble(retrieved.Hits);
Console.WriteLine($"== 6. 上下文  blocks={context.Diagnostics.BlockCount}"
    + $" merged={context.Diagnostics.MergedChunkCount} chars={context.Diagnostics.Characters}");

string prompt = $"""
    你是资料问答助手。只依据下面的资料回答，并在句末标注引用编号（如 [1]）。
    资料不足以回答时，直接说“资料中没有提到”，不要编造。

    资料：
    {context.Text}

    问题：{question}
    """;

// ---- 7. Answer ------------------------------------------------------------------------

IChatClient chat = chatClient.GetChatClient(chatModel).AsIChatClient();

var chatWatch = Stopwatch.StartNew();
ChatResponse response = await chat.GetResponseAsync(prompt);
chatWatch.Stop();

Console.WriteLine($"== 7. 回答  model={chatModel} {chatWatch.ElapsedMilliseconds} ms"
    + $" tokens={response.Usage?.OutputTokenCount}");
Console.WriteLine(new string('-', 70));
Console.WriteLine(response.Text);
Console.WriteLine(new string('-', 70));

// ---- helpers --------------------------------------------------------------------------

static OpenAIClient CreateClient(string endpoint, string key) =>
    new(new ApiKeyCredential(key), new OpenAIClientOptions { Endpoint = new Uri(endpoint) });

static string Env(string name, string fallback) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

static string OneLine(string text, int max)
{
    string flat = text.Replace('\n', ' ').Replace("\r", string.Empty);
    return flat.Length <= max ? flat : flat[..max] + "…";
}

/// <summary>Packs consecutive elements into chunks that keep the page they start on.</summary>
static List<Chunk> Chunk(IngestionDocument document, int maxChars)
{
    var chunks = new List<Chunk>();
    var builder = new StringBuilder();
    int page = 1;

    foreach (IngestionDocumentElement element in document.EnumerateContent())
    {
        // MinerU 4 does not report heading levels, so headers are rare here; keep their text.
        string text = element.GetMarkdown();
        if (string.IsNullOrWhiteSpace(text))
        {
            continue;
        }

        text = text.Trim();

        if (builder.Length > 0 && builder.Length + text.Length + 1 > maxChars)
        {
            chunks.Add(new Chunk(chunks.Count, builder.ToString(), page));
            builder.Clear();
        }

        if (builder.Length == 0)
        {
            page = element.PageNumber ?? page;
        }
        else
        {
            builder.Append('\n');
        }

        builder.Append(text);
    }

    if (builder.Length > 0)
    {
        chunks.Add(new Chunk(chunks.Count, builder.ToString(), page));
    }

    return chunks;
}

internal sealed record Chunk(int Position, string Text, int Page)
{
    public string DocumentId { get; } = "demo";
}

/// <summary>
/// Dense recall over the official <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/>: embed the
/// chunks once, then cosine against the query. A real deployment swaps this for a vector store —
/// same interface, one line in the pipeline constructor.
/// </summary>
internal sealed class VectorSource : IRetrievalSource
{
    private readonly IReadOnlyList<Chunk> _chunks;
    private readonly IReadOnlyList<ReadOnlyMemory<float>> _vectors;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embedder;

    private VectorSource(
        IReadOnlyList<Chunk> chunks,
        IReadOnlyList<ReadOnlyMemory<float>> vectors,
        IEmbeddingGenerator<string, Embedding<float>> embedder)
    {
        _chunks = chunks;
        _vectors = vectors;
        _embedder = embedder;
    }

    public string Name => "vector";

    public int Dimensions => _vectors.Count == 0 ? 0 : _vectors[0].Length;

    public static async Task<VectorSource> CreateAsync(
        IReadOnlyList<Chunk> chunks,
        IEmbeddingGenerator<string, Embedding<float>> embedder,
        string _)
    {
        GeneratedEmbeddings<Embedding<float>> generated =
            await embedder.GenerateAsync([.. chunks.Select(chunk => chunk.Text)]);

        return new VectorSource(chunks, [.. generated.Select(item => item.Vector)], embedder);
    }

    public async Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        GeneratedEmbeddings<Embedding<float>> queryEmbedding =
            await _embedder.GenerateAsync([query], cancellationToken: cancellationToken);

        ReadOnlyMemory<float> queryVector = queryEmbedding[0].Vector;

        IReadOnlyList<RetrievedCandidate> hits =
        [
            .. _chunks
                .Select((chunk, index) => (chunk, score: Cosine(queryVector.Span, _vectors[index].Span)))
                .OrderByDescending(pair => pair.score)
                .Take(topK)
                .Select(pair => new RetrievedCandidate(
                    $"chunk-{pair.chunk.Position}",
                    pair.chunk.Text,
                    pair.chunk,
                    pair.score)),
        ];

        return hits;
    }

    private static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double dot = 0;
        double leftNorm = 0;
        double rightNorm = 0;

        for (int i = 0; i < left.Length; i++)
        {
            dot += left[i] * right[i];
            leftNorm += left[i] * left[i];
            rightNorm += right[i] * right[i];
        }

        return leftNorm == 0 || rightNorm == 0 ? 0 : dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }
}

/// <summary>
/// Lexical recall over character bigrams with TF-IDF: no tokenizer, which is what makes it work
/// for Chinese out of the box, and it catches the exact numbers a dense model blurs away.
/// </summary>
internal sealed class KeywordSource : IRetrievalSource
{
    private readonly IReadOnlyList<Chunk> _chunks;
    private readonly Dictionary<string, double> _idf = new(StringComparer.Ordinal);

    public KeywordSource(IReadOnlyList<Chunk> chunks)
    {
        _chunks = chunks;

        int total = Math.Max(chunks.Count, 1);
        foreach (string term in chunks.SelectMany(chunk => Terms(chunk.Text)).Distinct(StringComparer.Ordinal))
        {
            int frequency = chunks.Count(chunk => Terms(chunk.Text).Contains(term, StringComparer.Ordinal));
            _idf[term] = Math.Log((total + 1d) / (frequency + 0.5));
        }
    }

    public string Name => "keyword";

    public Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, double> queryTerms = CountTerms(query);

        IReadOnlyList<RetrievedCandidate> hits =
        [
            .. _chunks
                .Select(chunk => (chunk, score: Cosine(queryTerms, CountTerms(chunk.Text))))
                .Where(pair => pair.score > 0)
                .OrderByDescending(pair => pair.score)
                .Take(topK)
                .Select(pair => new RetrievedCandidate(
                    $"chunk-{pair.chunk.Position}",
                    pair.chunk.Text,
                    pair.chunk,
                    pair.score)),
        ];

        return Task.FromResult(hits);
    }

    private static double Cosine(Dictionary<string, double> left, Dictionary<string, double> right)
    {
        double dot = 0;
        double leftNorm = 0;
        double rightNorm = 0;

        foreach ((string term, double weight) in left)
        {
            leftNorm += weight * weight;
            if (right.TryGetValue(term, out double other))
            {
                dot += weight * other;
            }
        }

        foreach (double weight in right.Values)
        {
            rightNorm += weight * weight;
        }

        return leftNorm == 0 || rightNorm == 0 ? 0 : dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    private Dictionary<string, double> CountTerms(string text)
    {
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string term in Terms(text))
        {
            double idf = _idf.TryGetValue(term, out double known) ? known : Math.Log((_chunks.Count + 1d) / 0.5);
            weights[term] = weights.TryGetValue(term, out double weight) ? weight + idf : idf;
        }

        return weights;
    }

    /// <summary>Character bigrams: no dictionary, no tokenizer, works the same for Chinese and
    /// English-ish text.</summary>
    private static IEnumerable<string> Terms(string text)
    {
        string normalized = new([.. text.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c))]);
        if (normalized.Length == 0)
        {
            yield break;
        }

        if (normalized.Length == 1)
        {
            yield return normalized;
            yield break;
        }

        for (int i = 0; i < normalized.Length - 1; i++)
        {
            yield return normalized.Substring(i, 2);
        }
    }
}
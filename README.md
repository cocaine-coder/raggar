# raggar

RAG 相关库的集合。目前只有一块：**rerank 的 HTTP 客户端**（薄层，不内嵌推理引擎）。

## 为什么是薄客户端

模型服务（Ollama / TEI / llama-server / vLLM / 云厂商 / 自有网关）由部署方负责，库只负责
**协议兼容** 和那几件每个后端都要、但没人愿意各写一遍的事：

- 按服务端每请求上限切 batch（TEI `--max-client-batch-size` 默认 32）
- 按模型窗口截断 passage（不整条丢弃）
- 限并发、只重试值得重试的失败（429/5xx/传输失败，4xx 不重试）
- 失败时**降级回检索顺序**，不失败调用方的整轮问答
- 把「重排分」和「检索分」分开保存（两者不在同一把尺子上）

## 包

| 包 | 内容 |
| --- | --- |
| `Raggar.Rerank.Abstractions` | `IReranker`、`RerankCandidate`、`RerankItem`、`RerankResponse`、`RerankDiagnostics` |
| `Raggar.Rerank` | `RerankerHttpClient`：Cohere 兼容 + TEI 两种 wire |
| `Raggar.Retrieval` | `ReciprocalRankFusion` + `RetrievalPipeline`（零外部依赖） |
| `Raggar.DataIngestion.MinerU` | `MinerUReader`（文档→`IngestionDocument`）+ `MinerUContentListReader`（产物→`IngestionDocument`） |
| `Raggar.Clients.MinerU` | MinerU HTTP 客户端（上传 / 解析 / 任务轮询 / 取回 zip） |
| `Raggar.Filters` | 后端无关的过滤模型：多租户 / 空间 / ACL，渲染成 LINQ 谓词或你后端的查询 |
| `Raggar.Evaluation` | recall@k / MRR / nDCG@k + JSON 语料 + `RetrievalPipeline` 评测 runner |

## 用法

### Cohere 兼容（newapi 网关 / Jina / SiliconFlow / vLLM / llama-server）

```csharp
using Raggar.Rerank;
using Raggar.Rerank;

var options = new RerankerHttpOptions
{
    BaseUrl = "http://10.168.2.104:18081/v1",  // OpenAI 风格的 /v1 结尾；已含 /rerank 时原样使用
    ApiKey  = Environment.GetEnvironmentVariable("NEWAPI_KEY"),
    Model   = "tutu-rerank",
    // Protocol 默认 CohereCompatible，路径默认 /v1/rerank（BaseUrl 已带 /v1 时不会重复拼接）
    ScoreScale = RerankScoreScale.Logit,     // 这个后端返回裸 logit，不是 0..1 概率
};

using var http = new HttpClient();           // 由调用方拥有（注意不是 BaseAddress）
IReranker reranker = new RerankerHttpClient(http, options);

RerankCandidate[] candidates =
[
    new("第一段召回文本",  Payload: chunkId1, RetrievalScore: 0.83),
    new("第二段召回文本",  Payload: chunkId2, RetrievalScore: 0.77),
];

RerankResponse response = await reranker.RerankAsync(query, candidates, topN: 5);

foreach (RerankItem item in response.Items)
{
    // item.Index           → 原始候选位置
    // item.Payload         → 你自己的对象，原样带回
    // item.RetrievalScore  → 向量/BM25 的分，没被覆盖
    // item.RelevanceScore  → 重排分（降级时为 null）
}

if (!response.IsReranked)
{
    // 服务挂了/超时/协议不对：Items 是原检索顺序，可以直接照用
    logger.LogWarning("rerank degraded: {Outcome} {Error}",
        response.Diagnostics.Outcome, response.Diagnostics.Error);
}
```

### 依赖注入 / IHttpClientFactory

```csharp
services.AddRerankerHttp(o =>
{
    o.BaseUrl    = configuration["Rerank:BaseUrl"]!;
    o.Model      = configuration["Rerank:Model"]!;
    o.ApiKey     = configuration["Rerank:ApiKey"];
    o.ScoreScale = RerankScoreScale.Logit;
    o.Timeout    = TimeSpan.FromSeconds(30);
});

// 注入 IReranker（单例），或具体类型 RerankerHttpClient
public sealed class RetrievalService(IReranker reranker) { /* ... */ }
```

- `configure` 在注册时**立即执行并校验**，配错在启动时报，不留到第一次查询
- 命名 client 的 `Timeout` 被设为 `InfiniteTimeSpan`，deadline 由 `RerankerHttpOptions.Timeout` 按请求控制
  （否则 100 秒的 `HttpClient` 默认值会先把你 2 分钟的 rerank 掐掉，报错还更难懂）
- `PooledConnectionLifetime = 5min`，所以 reranker 可以安全地做单例，不会卡在过期 DNS 上
- 返回 `IHttpClientBuilder`，可以继续挂 Polly / 代理 / 测试替身：

```csharp
services.AddRerankerHttp(...).ConfigurePrimaryHttpMessageHandler(() => myHandler);
```

### 无容器场景（控制台 / 脚本 / 测试）

```csharp
// 自己拥有传输，Dispose 时一起释放；第二个参数可选，用于代理、客户端证书或测试桩
using var reranker = new RerankerHttpClient(options, handler: null);

// 借用调用方的 HttpClient，Dispose 时不会释放它
var borrowed = new RerankerHttpClient(httpClient, options);
```

### TEI（本地自托管，safetensors）

```bash
docker run --gpus all -p 8080:80 -v $PWD/data:/data \
  ghcr.io/huggingface/text-embeddings-inference:latest \
  --model-id BAAI/bge-reranker-v2-m3
```

```csharp
var options = new RerankerHttpOptions
{
    BaseUrl  = "http://localhost:8080",
    Protocol = RerankWireProtocol.Tei,   // 路径默认 /rerank，且不发送 model 字段
    // RawScores = true,                 // 要 logit 而不是 0..1 概率时才开
};

var reranker = new RerankerHttpClient(http, options);
```

### llama-server（GGUF）

```bash
llama-server -m bge-reranker-v2-m3-Q4_K_M.gguf --reranking --port 8080
# 端点：POST /v1/rerank（Jina 兼容，别名 /rerank /reranking /v1/reranking）
```

客户端用默认的 `CohereCompatible` 即可，`Model` 填服务器实际加载的名字（llama-server 会校验）。

## 混合检索：RRF 融合

向量分和关键词分不可比，加在一起没有意义；能加的是**位置**。

```csharp
using Raggar.Retrieval;

IReadOnlyList<FusedCandidate<Chunk>> fused = ReciprocalRankFusion.Fuse(
    [vectorHits, keywordHits],          // 各自已按相关度排好序
    chunk => chunk.Id,                  // 跨列表认人，否则同一段会被当成两个
    k: 60,                              // 默认值，越大越平滑
    topN: 50,
    weights: [1.0, 0.6]);               // 可选：更信向量那一路
```

`k = 60` 时 rank 1 得 0.0164、rank 10 得 0.0143 —— 前几名不会压倒性地赢，这正是两路都"有点对"时想要的效果。返回的 `FusedCandidate` 带 `BestRank` 和 `ListCount`（几路都命中），可用来做诊断或阈值。

融合后的列表再交给 rerank 就是完整的两段式：**召回看 Recall，重排看 Precision**。

## 检索管线

管线不自己实现向量库也不实现 embedding：向量这一侧接 **`Microsoft.Extensions.VectorData`**（官方抽象 + 你现有的 provider），关键词/BM25 那侧包一下你自己的索引。两边都只是一个两方法的接口。

```csharp
using Microsoft.Extensions.VectorData;
using Raggar.Retrieval;

sealed class VectorSource(VectorStoreCollection<string, DocChunk> collection) : IRetrievalSource
{
    public string Name => "vector";

    public async Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query, int topK, CancellationToken ct)
    {
        // 集合上注册了 IEmbeddingGenerator：直接搜文本，embedding 由 VectorData 内部完成
        IAsyncEnumerable<VectorSearchResult<DocChunk>> hits = collection.SearchAsync<string>(
            query, topK, new VectorSearchOptions<DocChunk> { ScoreThreshold = 0.2f }, ct);

        // 非对称模型（e5 的 "query: "、qwen3-embedding 的 instruct）或要复用缓存向量时，
        // 改成自己 embed 再按向量搜：
        //   ReadOnlyMemory<float> v = await embedder.GenerateVectorAsync("query: " + query, cancellationToken: ct);
        //   hits = collection.SearchAsync<ReadOnlyMemory<float>>(v, topK, null, ct);

        var candidates = new List<RetrievedCandidate>(topK);
        await foreach (VectorSearchResult<DocChunk> hit in hits.ConfigureAwait(false))
        {
            candidates.Add(new RetrievedCandidate(hit.Record.Id, hit.Record.Text, hit.Record, hit.Score));
        }

        return candidates;
    }
}
```

> 这两条搜索路径（`SearchAsync<string>` 自动 embed vs `SearchAsync<ReadOnlyMemory<float>>` 自带向量）就是全部需要知道的事 —— 所以没有特意为此开一个包。

关键词那侧就是十几行：

```csharp
sealed class Bm25Source(Bm25Index index) : IRetrievalSource
{
    public string Name => "keyword";

    public Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(string query, int topK, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RetrievedCandidate>>(
            [.. index.Search(query, topK).Select(h => new RetrievedCandidate(h.Id, h.Text, h.Payload, h.Score))]);
}
```

```csharp
var pipeline = new RetrievalPipeline(
    [vectorSource, new KeywordSource(bm25)],   // 名字要唯一：weights 用它做 key
    reranker,                                   // 可选，IReranker（不配就是纯融合）
    new RetrievalPipelineOptions
    {
        FusionK = 60,
        MaxCandidatesForRerank = 50,            // cross-encoder 成本与这个数字线性
        SourceTimeout = TimeSpan.FromSeconds(2), // 慢的那一路不能拖住整轮
        SourceWeights = new Dictionary<string, double> { ["vector"] = 1.0, ["keyword"] = 0.6 },
    });

RetrievalResult result = await pipeline.RetrieveAsync(query, topK: 50, limit: 5);

foreach (RetrievalHit hit in result.Hits)
{
    // hit.SourceScore  – 某一路给的最好分
    // hit.FusionScore  – RRF 分（单路时为 null）
    // hit.RerankScore  – cross-encoder 分（未重排/降级时为 null）
    // hit.ListCount    – 几路都命中它（多路召回时最强的信号）
    // hit.BestRank     – 它在任一路里的最好名次
    // hit.Text         – 原文，不是 reranker 看到的截断版
}
```

三个行为值得记住：

- **单路不走融合**：只有一个 source 时保它自己的顺序，`FusionScore` 为 `null`（融合一路没意义）。所以“谁做融合”由你传几个 source 决定，不是一个开关。
- **source 挂了降级**：丢那一路、记进 `Diagnostics.Errors`，其余照常走；**只有全部失败才抛** `RetrievalException`。超时也走同一条路（`SourceTimeout`）。
- **rerank 挂了也降级**：保留融合顺序，`Diagnostics.Reranked = false`。

多路召回时先看两个诊断：

```csharp
result.Diagnostics.MultiSourceCount   // 至少两路都命中的候选数
result.Diagnostics.Errors             // "tag: timed out after 00:00:02" 这种
```

如果配了多路但 `MultiSourceCount == 0`，几乎一定是**键没对齐**（wiki 返回 doc id、向量返回 chunk id），而不是召回为空。要“至少两路命中才留”的话，在组装前用 `hit.ListCount >= 2` 筛一次即可。

## 上下文组装

`RetrievalPipeline` 回答的是“命中了哪几块”，喂给模型前还差一步：

```csharp
using Raggar.Retrieval;

var assembler = new ContextAssembler(new ContextAssemblerOptions
{
    MaxCharacters = 6000,                                   // 硬预算（含 [n] 前缀与分隔符）
    DocumentIdSelector = hit => ((Chunk)hit.Payload!).DocumentId,
    ChunkPositionSelector = hit => ((Chunk)hit.Payload!).Position,
    TokenCounter = text => text.Length / 2,                 // 只用于诊断，不参与预算
    Include = hit => hit.RerankScore is null || hit.RerankScore > 0,  // 可选：过低就不喂
});

AssembledContext context = assembler.Assemble(result.Hits);

string prompt = $"""
    使用下面的资料回答，并在句末标注引用编号、如无依据就直说不知道。

    {context.Text}
    """;
```

三件事值得记住：

- **相邻块会拼回去**：同一 document 的 n / n+1 / n+2 合并成一段（`ChunkSeparator` 连接），引用编号取最靠前的那次命中。不合并的话，你会把一句被切碎的话当成三句无关的话喂给模型。
- **预算是渲染后的长度**（含 `[1] ` 前缀和分隔符），所以 `Diagnostics.Characters <= MaxCharacters` 是真保证。**第一块超预算时截断而不是丢弃**（丢最好的命中给更差的腾位置是错的），后面的超预算块跳过、但循环继续，让更短的块仍有机会进来。
- **去重按空白归一化后的文本**：同一段常常从两路检索各来一次，付两倍的窗口没有意义。

`Counter.Diagnostics` 里的 `FilteredCount / DuplicateCount / MergedChunkCount / DroppedCount / TruncatedCount / EstimatedTokens` 建议直接打进日志：上下文里少了什么，比答错了更难查。

## 写入侧：MinerU reader

`Microsoft.Extensions.DataIngestion` **已经有** reader/chunker/writer 三件套（含 `VectorStoreWriter` 的按文档替换旧 chunk），所以写入侧我们不重复造——但它的 `MarkItDownReader` 要 Python 环境，且中文 PDF 的表格/公式解析不如 MinerU。于是只补 reader，两个类型、一条流水线：

| 类型 | 吃进去 | 什么时候用 |
| --- | --- | --- |
| **`MinerUReader`** | **原始文档**（PDF / DOCX / 图片） | 常规路径：交给 `IngestionPipeline`，端到端 |
| `MinerUContentListReader` | MinerU 的产物（zip / `structured_content.json` / `_content_list.json`） | 产物已经存在：批量离线、重跑不想再付一次解析、别的工具产出 |

```csharp
services.AddMinerUClient(o => o.BaseAddress = new Uri("http://localhost:8000"));

var mineru = provider.GetRequiredService<IMinerUClient>();
var reader = new MinerUReader(mineru, new MinerUReaderOptions
{
    Tier = Tier.Standard,        // flash | basic | standard | advanced
    OcrMode = OcrMode.Auto,
    // PageRange = "1-5,8",
});

// 这就是官方 reader 该有的样子：给它文档，不是中间产物
IngestionDocument document = await reader.ReadAsync(new FileInfo("./report.pdf"));

// 之后：new IngestionPipeline<float>(reader, chunker, writer)
```

`MinerUReader` 内部只做四件事：把流读成字节 → `InlineSource` 提交 → 要 `OutputFormat.Zip` → 交给 `MinerUContentListReader` 映射。`identifier` 会作为 `VectorStoreWriter` 增量替换的键。

只有产物、没有文档时走另一条：

```csharp
var mapper = new MinerUContentListReader();     // 不依赖 HTTP 客户端
IngestionDocument document = await mapper.ReadAsync(
    new MemoryStream(zipBytes), identifier: "report-2026", mediaType: "application/zip");
```

### 映射与坑

| MinerU 块 | 变成 |
| --- | --- |
| `doc_title` / `paragraph_title` / `title` | `IngestionDocumentHeader`（`Level` 取块里的 `level`，缺省时 doc=1、paragraph=2），并开新 section |
| `text` + `text_level`（≤3 的格式） | 同上：标题开新 section |
| `text` / `equation` / `code` | `IngestionDocumentParagraph` |
| `list` | `- item` 拼接的 `Paragraph` |
| `table` | `IngestionDocumentTable`：**HTML 或 markdown 解析成 2D cells** + 重新渲染成表格，caption/footnote 保留（4.x 的 caption 是 `{bbox, content}` 对象，不是字符串） |
| `image` | `IngestionDocumentImage`：`img_path` / `image_path` / **`image_source`** 都认，caption 作 `AlternativeText`，字节从相邻目录或 zip 读 |
| `header` / `footer` / `page_number` | **默认丢弃** —— 每页重复的页眉页脚只会污染检索、白吃预算；`new MinerUContentListReader(keepPageHeadersAndFooters: true)` 可保留 |
| 未知类型 | 有 `text` 就当 `Paragraph`，没有就跳过（MinerU 加新块类型不会让解析列） |

> 实测（basic 档、14 页中文 PDF）：页眉有 21 个被标成 `header`，还有 3 个被 MinerU 误标成 `text` —— 类型过滤能清掉大部分，纯文本重复只能靠上层去重。

每个元素带 `PageNumber`（MinerU 的 0-based `page_idx` 转 1-based）和 `Metadata["bbox"]`（有就带），引用可以精确到页面上的矩形。

三种输入格式，都得认：

| 版本 | 格式 | 特点 |
| --- | --- | --- |
| MinerU ≤ 3（magic-pdf） | `*_content_list.json`：**扁平数组** | 有 `text_level` / `bbox` |
| MinerU 4 | `structured_content.json`：`pages[].blocks[]` | 表格已是 **markdown**；**根目录、无子目录** |
| MinerU 4 | `middle_json.json`：同结构但 `content` 是行内数组 | 表格是 **HTML**，作为 `structured_content` 的回退 |

zip 里按这个优先序找；一次请求多个文档时靠 `identifier` 匹配目录，**匹配不上就报错而不是猜**（猜错会静默入库错误的文档）。图片从 zip 内按 `img_path` 读，不解压到磁盘。

> MinerU 4.0.x **不输出标题层级**：所有块都是 `text`，`text_level` 恒空。所以 `HeaderChunker` 在 v4 输出上没有可用信号，应该用 token/段落切分。这是版本能力的差别，不是 parser 的锅。
>
> 客户端走 source-gen 的 JSON 元数据（`Internal/MinerUJsonContext.cs`），和其余包一样 AOT-clean。新增响应类型时记得在 `MinerUJsonContext` 上加一行 `[JsonSerializable(typeof(你的类型))]`，否则会在运行时报一个说明得很清楚的异常，而不是悄悄返回空对象。

## 多租户 / 空间过滤

同一份过滤条件要同时约束向量库、关键词索引和权限校验 —— 在三个地方用三种方言各写一遍，就是数据泄露的起点。所以先把条件写成**数据**：

```csharp
using Raggar.Filters;

Filter scope = Filter.ForTenant(tenantId, spaceIds);      // tenant_id = ? AND space_id IN (...)

// 送进向量库的 LINQ 谓词
var renderer = new ExpressionFilterRenderer<ChunkRecord>()
    .Map("tenant_id", r => r.TenantId)
    .Map("space_id", r => r.SpaceId)
    .Map("page", r => r.Page);

Expression<Func<ChunkRecord, bool>> predicate = scope.Render(renderer);
// → new VectorSearchOptions<ChunkRecord> { Filter = predicate }
```

- **字段映射是显式的**（`Map("tenant_id", r => r.TenantId)`），不是按名字反射 —— 名字反射在裁剪/AOT 下会被裁掉，而且拼错要等到运行时
- `In` 渲染成 OR 链而不是 `values.Contains(x)`：前者每个 provider 都翻译得了
- **空列表 = 匹配零条**（fail-closed）。`ForTenant(tenant, [])` 不是"不限空间"，而是"什么也搜不到" —— 权限过滤要往关的方向失败
- 同一个 `Filter` 树还能喂给你自己的 SQL/Qdrant 渲染器（实现 `IFilterRenderer<T>` 走一遍树即可）

> ⚠ 过滤要快，字段必须建索引。官方 `VectorStoreWriter` 把 metadata 写成**非索引**数据字段（源码注释明说），所以现在这套过滤在官方 writer 写入的数据上是全表扫。要真正生效，得有一个自定义 writer 在 collection definition 里把这些字段标成 `IsIndexed` —— 这是下一步。

## 评测

参数（chunk 大小、topK、`MaxCandidatesForRerank`、RRF 权重、阈值）靠感觉调，就是平台化的最大风险。所以先把语料和指标做出来：

```json
{
  "name": "mocks",
  "cases": [
    { "id": "q1", "query": "哪个矿区含水率最高？", "relevant_keys": ["page-3", "page-4"] },
    { "query": "更新 BIOS 的步骤是什么？", "relevant_keys": ["page-12"] }
  ]
}
```

`relevant_keys` 用的就是 `RetrievalHit.Key`（也就是你的 `RetrievedCandidate.Key`），所以语料能直接打分：

```csharp
EvaluationCorpus corpus = EvaluationCorpus.Load(File.ReadAllText("cases.json"));

var report = await new PipelineEvaluator(pipeline).RunAsync(corpus.Cases, k: 5);
// k=5 cases=42 recall=0.813 mrr=0.702 ndcg=0.741

foreach (QueryReport c in report.Cases.Where(c => c.FirstRelevantRank == 0))
    Console.WriteLine($"没召回到：{c.Query}");   // 这些才是真正要看的
```

三个指标都是二值相关（相关/不相关），因为手标语料要能标得动；`nDCG` 用 `1/log2(rank+1)`，空期望为 0。**改一个参数跑一次 `dotnet test`**，比在平台上点来点去靠谱。

## 语义约定

| 约定 | 原因 |
| --- | --- |
| `RelevanceScore` 与 `RetrievalScore` 分开 | cross-encoder 分数是绝对判断，不可与向量余弦比较；融合要用 RRF（看序不看分） |
| 不向服务端发送 `top_n` | 各家语义不一致（TEI 没这个字段），截断一律本地做 |
| 降级返回检索顺序、不抛异常 | rerank 是增强，不是关键路径 |
| `Diagnostics.Scale` 标明 probability / logit | logit 用概率阈值会「几乎拒掉一切」 |
| 后端刻度要**显式声明**：`ScoreScale = Logit` | 有些 rerank 服务（llama.cpp 风格，比如 `tutu-rerank`）返回的是裸 logit，例如 `7.84 / -7.75 / -11.03`；当成概率就会全被判为「不相关」 |
| `SigmoidLogits = true` 可把 logit 压成 0..1 | 需要沿用概率阈值的场景（等价于 TEI 的 `raw_scores: false` 在服务端做的事） |
| TEI 返回条数不等于输入条数 → 报错 | 静默重排比失败更糟 |

## NativeAOT

五个库全部开了 `IsAotCompatible`，JSON 一律走 source-gen，没有反射序列化：

| 包 | 上下文 | 备注 |
| --- | --- | --- |
| `Raggar.Rerank` | `Wire/RerankJsonContext.cs` | |
| `Raggar.Clients.MinerU` | `Internal/MinerUJsonContext.cs` | 枚举用自带的 `SnakeCaseEnumConverter<T>`（`JsonStringEnumConverter` 不 AOT-safe，而且不转 snake_case） |
| 其余三个 | 无 JSON | 纯逻辑 / 只构造 `IngestionDocument` |

实测：`Raggar.Rerank` 与 `Raggar.Clients.MinerU` 都用 `-p:PublishAot=true` 发布过（无警告，产物 ~6MB），
并把 AOT 产物对着真实服务跑通（`/v1/health`、`/v1/tiers`、枚举解析、多态 body、zip 取回都正确）。

## 开发

```bash
dotnet test Raggar.sln
```

wire 层的断言基于 `Golden/*.json` 固定响应体，不需要起真实服务；`FakeHttpHandler` 记录实际发出的请求体。

### 对真实后端跑一次（可选）

```bash
RAGGAR_RERANK_BASEURL=http://10.168.2.104:18081/v1 \
RAGGAR_RERANK_MODEL=tutu-rerank \
RAGGAR_RERANK_APIKEY=*** dotnet test Raggar.sln --filter Live
```

不设这三个环境变量时 `RerankerHttpLiveTests` 直接返回，所以默认单测不依赖网络、仓库里也不留密钥。

## 不在本库范围

向量库、切块、RRF 融合、缓存、MAF/M.E.AI 胶水。等客户端稳定后按需另开包。

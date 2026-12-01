# .NET 生态里的 Rerank 调研（2026-12）

> 疑问起点：MAF（Microsoft Agent Framework）只有 Embedding 服务（`IEmbeddingGenerator`），没有 rerank。
> 调研结论：**这个缺口不是 MAF 漏了，而是整个 .NET / Microsoft.Extensions.AI 层都没有官方抽象**，
> 但生态里的第三方实现已经不少，且有一条自己写（≈300 行）完全可行的路。

---

## 决策记录（2026-12-01）

调研完之后的结论，**与下面第 0 节的推荐不同**，以此为准：

1. **不内嵌推理引擎**（否决 ONNX 自写、否决 LLamaSharp 进程内、否决托管 llama-server）。
   模型服务由部署方提供：Ollama / TEI / llama-server / vLLM / 云厂商 / 自有网关。
2. **只做 HTTP 薄客户端**：`Raggar.Rerank.Abstractions` + `Raggar.Rerank`，
   两种 wire —— Cohere 兼容（事实标准，覆盖网关/Jina/vLLM/llama-server）与 TEI 原生。
3. **真正的差异化在治理层**，不是推理：batch 切分、passage 截断、并发上限、只重试该重试的、
   降级回检索顺序、重排分与检索分分开、分数刻度（probability vs logit）。
4. **embedding 侧不自己写**：llama-server / TEI / Ollama 都提供 OpenAI 兼容或原生接口，
   MAF 的 `AsIEmbeddingGenerator()` 直接可用。rerank 才是 OpenAI 规范里缺失、必须自己补的那块。

参考实现：**腾讯 WeKnora**（38k★，Go）—— 本地 embedding = Ollama（`internal/models/embedding/ollama.go`，
靠 `keep_alive` 把显存生命周期丢给 Ollama），本地 rerank = 自建 HF TEI（`providers/huggingface_tei.go`），
**全仓库无 GGUF/llama.cpp 代码**。它的 `RerankAPI`（cohere/dashscope/nim/pinecone/tei/...）矩阵、
`ScoreScale`、`RerankOutcome`、`PassageLimiter` 是本库直接借鉴的部分。

已落地：`src/Raggar.Rerank.Abstractions`、`src/Raggar.Rerank`（23 个测试，AOT 发布已验证）。

---

## 0. 结论速览（历史调研，路线已被上面的决策取代）

| 路线 | 代表 | 适合 | 风险 |
|---|---|---|---|
| **A. 用现成本地库** | `LMSupply.Reranker`、`Kjarni` | 想最快跑通，接受第三方 native 依赖 | 都要拉 native 二进制（llama-server / Rust CDLL），AOT 与部署变复杂 |
| **B. 自己写 ONNX 封装（推荐）** | `Rag.NET.Reranking.Onnx` 当参考实现 | 想做成自己的库，依赖只要 `Microsoft.ML.OnnxRuntime` + `Microsoft.ML.Tokenizers` | 主要工作在 **tokenizer**，不在推理 |
| **C. 远程 HTTP provider** | Cohere 兼容 `/rerank`（Cohere / Jina / TEI / vLLM / llama.cpp / SiliconFlow / newapi 网关） | 已有网关或 GPU 服务；和 MAF 的 embedding 一样走 HTTP | 依赖外部服务 |

事实标准：**Cohere 的 `/v2/rerank` 请求体**（`{model, query, documents, top_n, return_documents}`）
→ 已被 TEI、vLLM、llama.cpp、SiliconFlow、Jina 等大量实现兼容。写 HTTP 客户端就按这个形状写，
一个实现通吃所有后端。你现有 Workbench 用的 newapi 网关（`/v1/rerank`）也在这一族里。

---

## 1. 官方侧现状（为什么 MAF 没有）

- `Microsoft.Extensions.AI` 提供 `IEmbeddingGenerator`、`IChatClient`，**没有任何 rerank / cross-encoder 抽象**。
- 相关提案（仍未实现）：
  - **dotnet/extensions#7507** `Proposal: Add Retrieval Pipeline Abstractions (Microsoft.Extensions.DataRetrieval)`
    — open，label `api-suggestion`，2026-11-29 还有评论。提案里给了 `IReranker`：
    ```csharp
    public interface IReranker
    {
        Task<IReadOnlyList<RetrievalChunk>> RerankAsync(
            string query, IReadOnlyList<RetrievalChunk> chunks, CancellationToken ct = default);
    }
    ```
    以及 `RetrievalPipeline` / `RetrievalQueryProcessor` / `RetrievalResultProcessor`（对应已有的
    `Microsoft.Extensions.DataIngestion` 的读侧对称面）。
  - PR dotnet/extensions#7508 是同一提案的实现 PR。
  - dotnet/extensions#7764 是更泛的 "provider-neutral abstraction for decision-oriented AI models"。
- 评论里有一条很关键的实践反馈（Laurianti）：**rerank 分数不要覆盖检索分数**，
  文档场景用 RRF 融合（cross-encoder 序 + 关键词序）比纯 cross-encoder 序更好；代码场景 rerank 反而变差，要能关。
  → 自己设计 API 时把 `RelevanceScore` 和原 `Score` 分开（Rag.NET 就是这么做的）。

**结论**：MAF 不需要给你 rerank —— rerank 属于"检索管线"层，是工具内部实现。
在 Agent 里就是 `search_knowledge(query)` 工具：向量召回 top-50 → rerank → 返回 top-5。

---

## 2. NuGet 生态清单（数据取自 NuGet API，2026-12-01）

### 2.1 本地推理（模型跑在 C# 进程里）

| 包 | 版本 | 下载 | TFM | 实现 | 备注 |
|---|---|---|---|---|---|
| **LMSupply.Reranker** | 0.144.0 | 40.3k | net10.0 | **ONNX + GGUF（llama-server）** | MIT，`iyulab/lm-supply`(13★，2026-11-29 push)。零配置自动下模型、按硬件分档、GPU 自动；内置模型别名 `default/fast/quality/large/multilingual/multilingual-fast` |
| **Kjarni** | 0.8.3 | 5.9k | net8.0 | 自研 **Rust native engine**（一个 CDLL，`glibc` 外零依赖） | 同一 engine 供 embeddings/rerank/chat/STT，agent 侧有 `Kjarni.Extensions.AI`；但 rerank 只注册了 `minilm-l6-v2-cross-encoder`（英文 22M），宣称可加载注册表外模型（支持 BERT/XLM-R 族） |
| **Rag.NET.Reranking.Onnx** | 3.0.0 | 4.1k | — | **ONNX Runtime + Microsoft.ML.Tokenizers** | MIT，`MarcelRoozekrans/Rag.NET`(25★，2026-12-01 push)。BERT WordPiece(`vocab.txt`) 与 **XLM-R SentencePiece**(`sentencepiece.bpe.model`，bge-reranker-v2-m3) 双 tokenizer；在 BEIR(SciFact/FiQA/ArguAna) 上做过消融 |
| Rag.NET.Reranking.Cohere | 3.0.0 | 4.0k | — | Cohere API | 同一框架的远端 provider |
| **ToolUp.Rerankers.Local** | 0.39.5 | 3.2k | — | 纯 CPU ONNX cross-encoder，`IReranker` | NuGet verified publisher；模型由运维预置（推荐 `mxbai-rerank-xsmall-v1`） |
| ElBruno.Reranking | 0.6.0 | 1.2k | net8.0 | BGE ONNX + Claude API | MIT，4★，2026-08 后没动过；有 Blazor 演示组件 |
| Lyntai.Providers.Onnx | 3.5.3 | 0.9k | — | ONNX（bi-encoder 嵌入 / cross-encoder 重排） | "no server, no port" 定位，偏 provider 全家桶 |
| Orkeon.Rag.Onnx | 1.4.0 | 0.9k | — | ONNX cross-encoder | 配套 `Orkeon.Rag.Onnx.Model` 直接内嵌 `ms-marco-MiniLM-L-6-v2` int8 权重（Apache-2.0），开箱离线 |
| LexiSharp.Onnx | 1.3.1 | 0.6k | — | `ICrossEncoderScorer`，BERT/WordPiece + SentencePiece | 体积小、接口分层干净，可读性好 |
| Starlings.Models.Bert | 0.5.0 | 0.2k | — | 钉版 BERT ONNX（fp32 CPU）+ 自带 tokenizer | 不依赖 `Microsoft.ML.Tokenizers`（WordPiece / XLM-R Unigram 自己实现） |
| FluxIndex.Providers.LMSupply | 0.108.0 | 30k* | net10.0 | 把 LMSupply 接进 FluxIndex 检索引擎 | *下载量计在 `FluxIndex.Providers.OpenAI`（30k） |
| HPD-RAG.RerankerProviders.OnnxRuntime | 0.5.0 | 0.2k | — | 本地 ONNX cross-encoder | 同上系列还有 Cohere/Jina/TEI provider |
| AIKernel.Providers.Reranker | 0.3.0.1 | ~0 | — | 钉版 mMARCO MiniLM FP32 ONNX | 太早期 |
| PyRagix.Net | 0.3.2 | 0.4k | — | 本地 RAG 全家桶（FAISS+BM25+ONNX cross-encoder） | 整套框架 |

### 2.2 远端 / 云 rerank provider

| 包 | 说明 |
|---|---|
| `Asgard.Loki.Rerank` + `.Cohere` `.Jina` `.SiliconFlow` `.Ali`(DashScope) `.SGLang` `.OpenAICompatible` | 最完整的"多 provider + OpenAI 兼容 wire"拆分，1.2.0，每个 ~350 下载；`OpenAICompatible` 那个就是你接 newapi/TEI/vLLM 用的 |
| `VoyageAI.Sdk` / `VoyageAI.Sdk.Abstractions` / **`VoyageAI.AgentFramework`** | Voyage 官方风格 SDK（HttpClientFactory + Polly v8 + 限流）；`AgentFramework` 包明确做 MAF 集成的 search stage |
| `Rag.NET.Reranking.Cohere` | Cohere 专用，带 telemetry |
| `RAGToolkit.AI.DataRetrieval.Tei` / `HPD-RAG.RerankerProviders.HuggingFace` | HuggingFace TEI |
| `SemanticKernel.Rankers.Abstractions` `.BM25` `.Pipelines` | 词法/BM25 排序器（不是 cross-encoder），可作为 rerank 的廉价前置或降级 |
| `Microsoft.Extensions.AI` | 无 rerank（见 §1） |

> 顺带排除：`VectorRAG.Net` 标称 3994 万下载但只有一个 1.0.2 版本、无仓库可查，属于下载量异常包，不建议引用。

---

## 3. 自己写本地 cross-encoder 要处理的技术点

### 3.1 推理本身很简单
```
input_ids[.], attention_mask[.], (token_type_ids[.])   // [batch, seq]
        ↓ ONNX session.Run
logits [batch,1]  →  score = σ(logit)   （bge 系用 sigmoid；单调所以排序用 logit 也行）
```
- 坑：不同导出的输出名/形状不一样（`logits` / `output` / `[batch,2]`），要按 metadata 自适应。
- 坑：`token_type_ids` 有的模型不需要（XLM-R 不需要），多喂会报"不期望的输入"。
- 静态 shape 的导出（由你 `optimum-cli export onnx` 时决定）会让 dynamic batching 失效，
  自己导出时务必用 dynamic axes。

### 3.2 tokenizer 才是真正的工作量（也是最容易错的地方）
Rag.NET 的 csproj 里留着一条血泪注释：曾有一轮 BEIR 评测
**"destroying 26% of every document as [UNK]"** —— 就是把 XLM-R 的 SentencePiece 当 BERT WordPiece 用。
后续 issue #926（`bge-reranker-v2-m3` 加不进去）→ #1007（补 SentencePiece 支持）就是这个修复过程。

要点：
- **BERT 系**（`ms-marco-MiniLM-*`、`bge-reranker-base/large`）：`vocab.txt` + WordPiece，`[CLS] q [SEP] d [SEP]`。
- **XLM-R 系**（`bge-reranker-v2-m3`、`jina-reranker-v2`、`mxbai-rerank`）：`sentencepiece.bpe.model`(Unigram)，
  special tokens `<s> </s>`，pair 格式实际是 `<s> query </s></s> doc </s>`（**注意中间两个 `</s>`**）。
- `Microsoft.ML.Tokenizers` 提供 `BertTokenizer` 与 `SentencePieceTokenizer`，够用；
  想吃 `tokenizer.json` 的通用路径要看库版本（`PreTrainedTokenizer` 支持较新，需实测）。
- 中文/日文场景必须选 XLM-R/SentencePiece 那族，否则整段退化（见上面的 26% UNK）。

### 3.3 长度、批、性能
- `MaxLength` 一般 512；`bge-reranker-v2-m3` 支持到 8192（长文档要看显存/内存）。
- 单条打分 vs 批量：batch 内 padding 到最长，batch 8~32 在 CPU 上吞吐明显好于 1。
- **经验量级（务必在自己机器上实测）**：
  - `ms-marco-MiniLM-L-6`（22M，~90MB）CPU 单对几毫秒 → 重排 50 条约百毫秒级；
  - `bge-reranker-v2-m3`（568M，ONNX fp32 ~2.3GB）CPU 单对几十毫秒 → 50 条数秒，
    实际会拖垮交互体验；要么开 GPU EP，要么用 GGUF Q4（`gpustack/bge-reranker-v2-m3-GGUF` ~440MB）走 llama-server，
    要么 int8 动态量化 ONNX。
- ONNX Runtime EP：CPU / CUDA / DirectML 三档切换（和你 `seg-dotnet` 的 `-p:OrtRuntime=` 玩法一致）。
- **NativeAOT**：ONNX Runtime 必须 `TrimmerRootAssembly`（用程序集名 `Microsoft.ML.OnnxRuntime`，
  不是包名 `Microsoft.ML.OnnxRuntime.Managed` —— 你在 seg-dotnet 已经踩过这个坑）；
  llama-server / Kjarni 这种带 native 二进制的方案 AOT 和单文件发布都会更麻烦。

### 3.4 分数语义
cross-encoder 的分数是"这个 query 和这段文本有多匹配"的绝对判断，**和向量余弦不可比**。
所以：
- 不要覆盖原 `Score`（Rag.NET 的 `RerankResult` 单独放 `RelevanceScore` 并明确注释不可比）；
- 想融合就用 RRF（rank 融合，不用分数）；
- 设阈值要按模型单独校准（`ScoreNormalizer` 这种事 LMSupply 里有一个，可以借鉴）。

---

## 4. 模型候选（本地可跑）

| 模型 | 参数 | 语言 | 备注 |
|---|---|---|---|
| `cross-encoder/ms-marco-MiniLM-L-6-v2` | 22M | 英 | 速度基准，`onnx-community`/`Xenova` 有现成 ONNX |
| `cross-encoder/ms-marco-MiniLM-L-12-v2` | 33M | 英 | 略强，仍很快 |
| `BAAI/bge-reranker-base` | 278M | 中英 | 中文可用 |
| `BAAI/bge-reranker-v2-m3` | 568M | 100+ | **多语首选**；`onnx-community/bge-reranker-v2-m3-ONNX`、GGUF Q4 都有 |
| `mixedbread-ai/mxbai-rerank-xsmall-v1` | 小 | 多语 | ToolUp 的默认推荐，性价比好 |
| `jinaai/jina-reranker-v2-base-multilingual` | 278M | 多语 | 长上下文友好 |
| `Alibaba-NLP/gte-multilingual-reranker-base` | 306M | 多语 | MTEB 上常排前列 |
| `Qwen3-Reranker-0.6B` | 0.6B | 多语 | 是 **generation 式**（输出 yes/no 概率），不是单 logit，接现有 ONNX 管线要额外处理 |

选型直觉（中文/混合语料为主）：`bge-reranker-v2-m3`（int8 或 Q4）为主力，`mxbai-rerank-xsmall` 做快速档。

---

## 5. 如果做成自己的库：建议切分

```
raggar/
  src/Raggar.Rerank.Abstractions        IReranker / RerankResult / RerankOptions
  src/Raggar.Rerank.Onnx                CrossEncoderReranker（OnnxRuntime）+ IPairTokenizer
                                        ├ BertWordPiecePairTokenizer
                                        └ XlmRSentencePiecePairTokenizer
  src/Raggar.Rerank                CohereCompatibleReranker（Cohere/Jina/TEI/vLLM/llama.cpp/SiliconFlow/newapi）
  src/Raggar.Rerank.Agents              MAF/M.E.AI 胶水（DelegatingAIFunction 或 AIContextProvider）
```

接口对齐 dotnet/extensions#7507 的方向（将来能平滑替换）：

```csharp
public interface IReranker
{
    Task<IReadOnlyList<RerankResult>> RerankAsync(
        string query, IReadOnlyList<RerankCandidate> candidates,
        int? topN = null, CancellationToken ct = default);
}

public readonly record struct RerankCandidate(string Content, object? Payload = null, double? OriginalScore = null);
public readonly record struct RerankResult(int Index, double RelevanceScore, RerankCandidate Candidate); // 分数不覆盖原分
```

Abstractions 里只放"跨 provider 一定存在"的东西：
`TopN`、`MaxLength`、`BatchSize`、`ReturnDocuments`；
模型路径/tokenizer 路径/EP 都留在各实现的 Options 里。

---

## 6. 参考链接

- dotnet/extensions#7507 Retrieval Pipeline Abstractions（含 `IReranker` 提案）
  https://github.com/dotnet/extensions/issues/7507
- Rag.NET（含 `Rag.NET.Reranking.Onnx` 源码，参考价值最高）
  https://github.com/MarcelRoozekrans/Rag.NET
  - `src/Rag.NET.Reranking.Onnx/{OnnxReranker,XlmRobertaPairTokenizer,CrossEncoderPairTokenizer}.cs`
- LMSupply（ONNX + GGUF 两条路、模型注册表、硬件分档）
  https://github.com/iyulab/lm-supply ・ `docs/reranker.md`
- Kjarni（Rust native engine，一个 CDLL 多语言）
  https://github.com/kjarni-ai/kjarni ・ https://kjarni.ai/blog/reranking/
- llama.cpp 服务端 rerank：`--rerank/--reranking`，`POST /v1/rerank`（Jina 兼容，别名 `/rerank` `/reranking`）
- Cohere Rerank v2 API（事实标准请求体）
  https://docs.cohere.com/reference/rerank
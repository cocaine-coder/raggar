# Raggar 平台设计（Minimal API）

> 目标：多租户 RAG 平台 —— 文档进、知识空间、检索、带引用回答、可换模型、可评测。
> 本文只定设计，不写代码。参考 **腾讯 WeKnora**（Go，38k★）的取舍，但**不照搬**它的实现面。

---

## 0. 边界：库 vs 平台

| | 归属 | 现在的状态 |
| --- | --- | --- |
| rerank 协议 + 治理 | **库** `Raggar.Rerank` | 完成，AOT-clean |
| 融合 / 多路召回 / 上下文组装 | **库** `Raggar.Retrieval` | 完成 |
| MinerU 解析（客户端 + reader） | **库** `Raggar.DataIngestion.MinerU` | 完成 |
| 评测指标 | **库** `Raggar.Evaluation` | 完成 |
| 写入编排、租户/空间/ACL、模型目录、作业队列、检索日志、API | **平台** | 本文 |

平台的判断标准：**凡是需要"谁在用、哪个空间、哪版模型"才能决定的事，都归平台**。
所以过滤模型（`Filter`）、模型选择、chunk 归属全部在平台，不进库。

---

## 1. 项目结构

单仓库多项目，平台一个 Web 项目 + 内部的文件夹模块（先不拆 assembly，避免过早分层）：

```text
raggar/
├── src/                        ← 库（已完成）
│   ├── Raggar.Rerank.Abstractions/
│   ├── Raggar.Rerank/
│   ├── Raggar.Retrieval/
│   ├── Raggar.DataIngestion.MinerU/
│   ├── Raggar.Clients.MinerU/
│   └── Raggar.Evaluation/
├── samples/Raggar.Demo/        ← 端到端脚本（保留，当集成测试的样例）
└── src/Raggar.Api/             ← 平台（新建）
    ├── Domain/                 Chunk / Document / Space / Tenant / ModelConfig / Job
    ├── Persistence/            EF Core：DbContext、迁移、仓储
    ├── Ingestion/              作业编排：MinerU → chunk → embed → write
    ├── Retrieval/              VectorSource / KeywordSource / Filter / QueryPipeline
    ├── Chat/                   prompt 组装、IChatClient、SSE 流式
    ├── Models/                 模型目录（embedding / rerank / chat 配置行 + 工厂）
    ├── Evaluation/             语料、评测端点
    ├── Endpoints/              Minimal API 路由
    └── Program.cs
```

> 名字建议 `Raggar.Api`（而不是裸 `Raggar`）：仓库里已经有 `Raggar.Rerank` 等包，裸 `Raggar` 会让人以为它是"根命名空间"，而实际它是服务。

---

## 2. 数据模型（表）

| 表 | 关键列 | 说明 |
| --- | --- | --- |
| `tenants` | `id, name, api_key_hash, enabled` | API key 只存哈希 |
| `spaces` | `id, tenant_id, name, embedding_model_id, dimensions, chunker, top_k, rerank_cap` | WeKnora 的 *knowledge base*。**空间是检索和权限的单位** |
| `documents` | `id, space_id, tenant_id, name, content_hash, source_uri, status, error, version, created_at` | `content_hash` 用于去重；`version` 每次重解析 +1 |
| `chunks` | `id, document_id, tenant_id, space_id, page, position, kind, text, token_count, acl_tags, embedding_model, embedding_dim, image_ref` | `kind ∈ {text, table, code, image}`；`acl_tags` 用于空间内再细分权限 |
| `jobs` | `id, tenant_id, kind, payload, status, attempts, progress, error, started_at, finished_at` | 写入侧状态机；也复用给"重建索引" |
| `model_configs` | `id, kind, provider, base_url, model, api_key_ref, score_scale, dimensions, context_length, enabled, version` | `kind ∈ {embedding, rerank, chat}`；**配置是数据，不是常量** |
| `query_logs` | `id, tenant_id, space_id, query, rewritten, candidate_count, hit_keys, rerank_scores, latency_ms, answer_chars, degraded` | 评测集的原料 |

设计取舍：

- **向量存哪**：P0 用 `Microsoft.Extensions.VectorData` 的 provider（见 §9 待定），chunk 正文/元数据在关系库，向量在向量库，靠 `chunk.id` 对齐。
- **`acl_tags` 是数组**：空间内再分权限（部门/项目）。过滤条件 = `tenant_id AND space_id AND acl_tags ⊇ 用户组`。具体表达见 §5。
- **不存 embedding 字节**：换模型要重建，所以 `chunks.embedding_model/embedding_dim` 是**校验字段**，不是缓存。

---

## 3. 写入侧（Ingestion）

状态机（`jobs.status`）：

```text
queued → parsing → chunking → embedding → writing → ready
                                    ↘ failed（attempts++, 保留 error）
```

编排（每一步都能重跑，靠 `jobs.payload` 幂等）：

1. **解析**：`MinerUReader`（我们已有）→ `IngestionDocument`。作业里存 `document.version`。
2. **切块**：`IIngestionChunker`。默认按标题层级切（MinerU basic 档有 `doc_title`/`paragraph_title`），超长再按 token 折；表格整块保留 + 前置 caption。
3. **打标**：每个 chunk 写入 `tenant_id / space_id / acl_tags / page / position / kind / embedding_model`。
4. **向量化**：`IEmbeddingGenerator`（官方接口），批量 + 并发上限。
5. **写入**：**自定义 `ChunkWriter`**（不用官方 `VectorStoreWriter`，原因见 §4）：
   - 建 collection 时把 `tenant_id / space_id / acl_tags / document_id` 标成 **`IsIndexed`**
   - 先 upsert 新 chunk，成功后按 `document_id` 删旧版本（或先删后写 + `version` 字段，二者选一，避免同一文档出现两代 chunk 共存）
6. **收尾**：`documents.status = ready`，删除旧 `version` 的 chunk，写日志。

必须解决的问题（demo 阶段已经暴露的）：

- **MinerU 只有 basic 可用**（standard/advanced 服务端 device 未配）→ 平台的解析质量上限就是这个。作业里记录 `parse_tier`，便于以后重解析。
- **页眉污染**：MinerU 会把页眉误标成 `text`（实测 24 个里 3 个）→ 切块时对**跨页重复文本**做一次去重（同文档内出现 >3 次且长度 < 60 的块，判为页眉丢弃）。
- **异步**：`MinerUReader` 现在是同步等 11–37s。平台必须走 `/v1/tasks`（202 + 轮询），作业状态对应 MinerU 的 task 状态。

---

## 4. 为什么要自己的 `ChunkWriter`

官方 `VectorStoreWriter` 有两点不满足平台：

1. **metadata 不建索引**（源码注释明说 "for now we leave it as non-indexed"）→ 租户/空间过滤变全表扫。
2. **collection definition 由它自己生成**，没有钩子加 `IsIndexed` 或自定义字段类型。

所以平台自己写（约 150 行）：`GetCollection(name, new VectorStoreCollectionDefinition { Properties = {...} })` + `UpsertAsync` 批 + `DeleteAsync` 按文档。**这同时解决"向量版本治理"** —— 写入时 stamp `embedding_model`，重建时按空间扫描不一致的 chunk。

---

## 5. 过滤（原 `Raggar.Filters` 的内容搬到这里）

`Filter` 树本身有价值（同一条件约束向量库、关键词索引、ACL 三处），但**形状取决于平台的字段**，所以放在 `Raggar.Api.Retrieval`：

```csharp
Filter scope = Filter.And(
    Filter.Eq("tenant_id", tenantId),
    Filter.In("space_id", allowedSpaces),
    Filter.AnyTag("acl_tags", userGroups));      // 数组包含任一
```

三个硬约束：

- **tenant 只能来自认证信息**，绝不接受 body/query 里的 tenant。
- **空集合 = 拒绝**（fail-closed）：没有可访问空间时返回空结果，不是"全部"。
- 渲染成 LINQ 谓词喂 `VectorSearchOptions.Filter`，渲染成 SQL 喂关键词索引 —— **一份条件，两个后端**。

---

## 6. 读取侧（复用库，组装）

```text
query ──► (可选) 改写 ──► VectorSource ┐
                       └─► KeywordSource ┴─► RRF ──► rerank ──► ContextAssembler ──► IChatClient
```

- `VectorSource : IRetrievalSource` — `VectorData` 查询 + 上面的 filter
- `KeywordSource : IRetrievalSource` — P0 用进程内 BM25（见 §9），同 filter
- `RetrievalPipeline([vector, keyword], reranker)` + `ContextAssembler` — 都是现有库
- 参数（`topK`、`MaxCandidatesForRerank`、RRF 权重、上下文预算）从 `spaces` 行读，可按空间调

**检索日志**写 `query_logs`：命中了哪些 key、各路分数、是否降级、耗时。这是评测语料的唯一来源，平台最值钱的数据。

---

## 7. API 面（Minimal API）

```text
POST   /api/spaces                         创建空间
GET    /api/spaces                         当前租户的空间
POST   /api/spaces/{id}/documents          上传（multipart）→ { jobId }
GET    /api/spaces/{id}/documents          列表（含状态）
DELETE /api/documents/{id}                 删除文档 + chunk
POST   /api/documents/{id}/reparse         重解析（version+1）

GET    /api/jobs/{id}                      状态/进度/错误
GET    /api/jobs?status=failed             作业列表

POST   /api/spaces/{id}/search             { query, topK, filters } → hits（含 fusion/rerank 分）
POST   /api/spaces/{id}/chat               { query, stream } → answer + citations（SSE）

GET    /api/models                         模型目录
PUT    /api/models/{id}                    改配置（热切换）
POST   /api/spaces/{id}/evaluate           { corpus } → recall/mrr/ndcg
POST   /api/spaces/{id}/reindex            { embeddingModelId } → { jobId }
```

认证：`Authorization: Bearer <api-key>` → 解析出 `tenant_id` + `user_groups`。所有路由走一个 endpoint filter 注入 `TenantContext`。

---

## 8. 从 WeKnora 抄什么 / 不抄什么

**抄**：

- **模型目录是数据**（它的 `models.json` + provider 矩阵）→ `model_configs` 表 + `provider` 枚举；`score_scale` 显式（logit / probability），跨后端阈值才可比
- **协议与治理分层**：协议只管 wire，批/并发/截断/降级放共享层（我们库里已经是这个结构）
- **每步都能降级**：source 失败丢那一路、rerank 失败保序，只有全部失败才报错
- **检索诊断对象**：它的 `RerankDiagnostics`/`RerankOutcome` 我们已有同款

**不抄**：

- 它的多协议全家桶（我们 embedding/chat 走官方 `Microsoft.Extensions.AI`，rerank 已有客户端）
- 内嵌解析服务（MinerU 是独立服务）
- 前端、多模态优先、Wiki 生成 —— 等核心跑通再说

---

## 9. 待定项（写代码前必须拍板）

| 问题 | 选项 | 影响 |
| --- | --- | --- |
| **存储** | SQLite（P0） / Postgres（P1 起） | SQLite 简单，但没有 pgvector、没有 `tsvector`；Postgres 一步到位但要多起一个服务 |
| **向量库** | `VectorData` + `CommunityToolkit.VectorData.InMemory`（P0） / `.PgVector` / Qdrant | 注意：官方抽象 11.x，CommunityToolkit provider 按 9.7/10.x 编译，要先验证共存（之前标过的风险，至今未验） |
| **关键词索引** | 进程内 BM25（零依赖，10 万 chunk 内够） / SQLite FTS5（中文弱） / Postgres 全文（中文要 zhparser/pg_bigm） | 决定 P0 能不能单进程跑起来 |
| **认证** | 静态 API key（P0） / JWT + 租户 claim | 影响 `TenantContext` 的形状 |
| **解析 tier** | 先 basic（现状） / 等服务端 device 修好上 standard | 决定 chunk 质量和表格处理策略 |

---

## 10. 阶段划分

**P0（骨架，能跑通一条链）**
tenants/spaces/documents/chunks/jobs 表 + 上传 → 作业 → MinerU → 切块 → embed → 写
+ `/search` 返回带分数的 hits（先不接 chat）

**P1（问答）**
两路召回 + RRF + rerank + ContextAssembler + `IChatClient` + SSE + `query_logs`

**P2（治理）**
模型目录热切换、`/evaluate` 端点 + 基线语料、租户/空间/ACL 过滤、自定义 writer + 重建索引

**P3（运维）**
限流/配额、后台重建作业、可观测性（OTel）、备份、管理界面

---

## 11. 验收标准（每阶段）

- **P0**：上传一篇 PDF → `GET /documents` 显示 ready → `/search` 能召回「含水率 15.8%」那段
- **P1**：同一个问题返回带 `[1]` 引用的答案，`query_logs` 能还原这次检索的全过程
- **P2**：语料 20 条跑出基线（recall@5 / MRR / nDCG@5），改 `chunk size` 或 `rerank cap` 后数字变化可解释；删掉 embedding 模型重配后 `/reindex` 能全量重建且检索仍正确
- **P3**：慢查询/降级可从 OTel 观察到

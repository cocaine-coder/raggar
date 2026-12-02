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
│   ├── Raggar.DataIngestion.Chunking/
│   ├── Raggar.Clients.MinerU/
│   └── Raggar.Evaluation/
├── samples/Raggar.Demo/        ← 端到端脚本（保留，当集成测试的样例）
└── src/Raggar/             ← 平台（新建）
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

> 名字建议 `Raggar`（而不是裸 `Raggar`）：仓库里已经有 `Raggar.Rerank` 等包，裸 `Raggar` 会让人以为它是"根命名空间"，而实际它是服务。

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

`Filter` 树本身有价值（同一条件约束向量库、关键词索引、ACL 三处），但**形状取决于平台的字段**，所以放在 `Raggar.Retrieval`：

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

### 抄

- **模型目录是数据**（它的 `models.json` + provider 矩阵）→ `model_configs` 表 + `provider` 枚举；`score_scale` 显式（logit / probability），跨后端阈值才可比
- **协议与治理分层**：协议只管 wire，批/并发/截断/降级放共享层（我们库里已经是这个结构）
- **每步都能降级**：source 失败丢那一路、rerank 失败保序，只有全部失败才报错
- **检索诊断对象**：它的 `RerankDiagnostics`/`RerankOutcome` 我们已有同款

### 不抄

- 它的多协议全家桶（我们 embedding/chat 走官方 `Microsoft.Extensions.AI`，rerank 已有客户端）
- 内嵌解析服务（MinerU 是独立服务）
- 前端、多模态优先、Wiki 生成 —— 等核心跑通再说

---

## 9. 技术决策（已定）

**全 Postgres 栈** —— 一个服务解决存储、向量、全文、迁移，P0 没有"先这样以后再说"的技术债。

| 项 | 决定 | 理由 |
| --- | --- | --- |
| 数据库 | **Postgres + `pgvector`** | 向量、全文、关系数据一个引擎；备份/迁移/权限都只有一套 |
| 向量 | **`chunks.embedding vector(1024)` + HNSW（cosine）** | 不用 `Microsoft.Extensions.VectorData`：少一层抽象、没有 provider 版本共存问题（这个风险之前一直没验证过），SQL 直接可调 |
| 关键词 | **数据库全文索引**（`tsvector` + GIN） | 与向量同事务、同过滤条件；中文分词方案见下 |
| 认证 | **JWT + claims** | `tenant_id` / `groups` / `spaces` 从 token 读，为以后接 SSO 铺路 |
| 解析 | MinerU（当前 basic 档） | 服务端 device 修好再上 standard |

### 9.1 中文全文：两个后端，可切换（已实现并实测）

Postgres 原生 `to_tsvector` 不会切中文词。两个可行方案：

| 方案 | 需要什么 | 特点 |
| --- | --- | --- |
| `zhparser` | 服务器装扩展 `CREATE EXTENSION zhparser` | 真分词，质量最好；受扩展可用性限制 |
| **应用侧 bigram + `simple` 配置** | 无扩展 | 应用把文本切成空格分隔的 bigram（`含水 水率 率试…`），`to_tsvector('simple', …)` 建 GIN 索引，查询同样处理。中文/英文都能用，行为完全确定 |

**P0 做成了可切换的两个后端**（`Search:KeywordBackend`），启动时校验服务器能不能提供：

| 后端 | 命中中文 | 排序 | 代价 |
| --- | --- | --- | --- |
| `PgRoonga` | **零预处理**，`&@~ '含水率'` 直接命中（实测子串`水率`也命中） | `pgroonga_score` 是**词频**，无 IDF/长度归一化 | 索引更大、写入更慢；需扩展 |
| `TsVector` | 需应用侧 bigram 写 `search_terms` | `ts_rank`，区分度弱 | 零扩展、小索引 |

实测（2026-12-01，PG 18.6 / pgvector 0.8.7 / pgroonga 4.1.0）：同一批块、同一批查询，两个后端
**前 3 名完全相同** —— 因为排序由 rerank 决定。`Search:KeywordBackend` 配错（如选了 PgRoonga 但
没装扩展）**启动即失败**，不会静默降级改变排序。

### 9.2 Schema（P0）

```sql
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE tenants (
  id           text PRIMARY KEY,
  name         text NOT NULL,
  enabled      boolean NOT NULL DEFAULT true,
  created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE spaces (
  id                  uuid PRIMARY KEY,
  tenant_id           text NOT NULL REFERENCES tenants(id),
  name                text NOT NULL,
  embedding_model     text NOT NULL,          -- model_configs.id
  dimensions          int  NOT NULL,          -- 必须是 1024（列类型固定）
  max_tokens          int  NOT NULL DEFAULT 512,
  overlap_tokens      int  NOT NULL DEFAULT 64,
  top_k               int  NOT NULL DEFAULT 10,
  rerank_cap          int  NOT NULL DEFAULT 50,
  created_at          timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE documents (
  id           uuid PRIMARY KEY,
  tenant_id    text NOT NULL,
  space_id     uuid NOT NULL REFERENCES spaces(id),
  name         text NOT NULL,
  content_hash text NOT NULL,                 -- 去重/幂等
  source_uri   text,
  version      int  NOT NULL DEFAULT 1,
  status       text NOT NULL,                 -- queued|parsing|chunking|embedding|writing|ready|failed
  error        text,
  created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX documents_dedup ON documents (space_id, content_hash);

CREATE TABLE chunks (
  id              uuid PRIMARY KEY,
  tenant_id       text NOT NULL,
  space_id        uuid NOT NULL,
  document_id     uuid NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
  page            int,
  position        int  NOT NULL,
  kind            text NOT NULL,              -- text|table|code|image
  text            text NOT NULL,
  token_count     int,
  acl_tags        text[] NOT NULL DEFAULT '{}',
  embedding_model text NOT NULL,
  embedding_dim   int  NOT NULL,
  embedding       vector(1024),
  search_terms    text,                       -- 应用侧 bigram，空格分隔
  tsv             tsvector GENERATED ALWAYS AS (to_tsvector('simple', coalesce(search_terms,''))) STORED
);

CREATE INDEX chunks_vec   ON chunks USING hnsw (embedding vector_cosine_ops);
CREATE INDEX chunks_pgroonga ON chunks USING pgroonga (text);  -- 可选后端，见 9.1
CREATE INDEX chunks_fts   ON chunks USING gin (tsv);
CREATE INDEX chunks_scope ON chunks (tenant_id, space_id);
CREATE INDEX chunks_doc   ON chunks (document_id);

CREATE TABLE jobs (
  id         uuid PRIMARY KEY,
  tenant_id  text NOT NULL,
  kind       text NOT NULL,                   -- ingest|reindex
  payload    jsonb NOT NULL,
  status     text NOT NULL,
  attempts   int  NOT NULL DEFAULT 0,
  progress   jsonb,
  error      text,
  created_at timestamptz NOT NULL DEFAULT now(),
  started_at timestamptz,
  finished_at timestamptz
);
CREATE INDEX jobs_todo ON jobs (status, created_at);

CREATE TABLE model_configs (
  id           text PRIMARY KEY,              -- 例如 tutu-embed
  kind         text NOT NULL,                 -- embedding|rerank|chat
  provider     text NOT NULL,                 -- openai-compatible|cohere-compatible|tei
  base_url     text NOT NULL,
  model        text NOT NULL,
  api_key_ref  text,                          -- 引用环境变量/密钥库，不存明文
  score_scale  text,                          -- probability|logit（rerank 用）
  dimensions   int,
  context_len  int,
  enabled      boolean NOT NULL DEFAULT true
);

CREATE TABLE query_logs (
  id          uuid PRIMARY KEY,
  tenant_id   text NOT NULL,
  space_id    uuid NOT NULL,
  query       text NOT NULL,
  top_k       int  NOT NULL,
  candidate_count int,
  hit_keys    jsonb,                          -- [{key, fusion, rerank, sources}]
  degraded    boolean NOT NULL DEFAULT false,
  latency_ms  int,
  answer_chars int,
  created_at  timestamptz NOT NULL DEFAULT now()
);
```

两个必须记住的约束：

- **`embedding vector(1024)` 是固定维度** —— 同一张表里不能混 1024 和 768 维。所以 `spaces.dimensions` 必须等于 1024，创建空间时校验；将来要支持多维度，只能分表或分列（不要指望 pgvector 放宽）。
- **过滤条件必须走索引**：`(tenant_id, space_id)` 复合索引 + `acl_tags` 用 `GIN (acl_tags)`（P2 再加）。HNSW 检索是 `ORDER BY embedding <=> $1 LIMIT k`，**过滤条件写在 `WHERE` 里**，Postgres 会先过滤再取近邻（必要时可先用 `SET LOCAL hnsw.ef_search` 调召回）。

### 9.3 依赖包（已实测还原 + 编译）

平台目标框架 **net11.0**；库 `net11.0;net10.0` 双目标（`Directory.Build.props`），版本集中在 `Directory.Packages.props`。

| 用途 | 包 | 版本 |
| --- | --- | --- |
| 认证 | **`MinimalApi.Extensions.Security`** | 1.0.3 |
| 数据 | **`MinimalApi.Extensions.EFCore`**（池化 + 租户注入）、**`MinimalApi.Extensions.EFCore.Npgsql`**（jsonb 动态序列化） | 1.0.3 |
| 数据 | `Npgsql.EntityFrameworkCore.PostgreSQL` | 11.0.0（**必须 net11**，10.x 及以下没有 net11 资产） |
| 模型 | `Microsoft.Extensions.AI.OpenAI` | 11.0.1 |
| 后台作业 | 无第三方：`IHostedService` + `jobs` 表（`FOR UPDATE SKIP LOCKED`） | — |
| 其余 | `Raggar.Rerank` / `Raggar.Retrieval` / `Raggar.Clients.MinerU` / `Raggar.DataIngestion.MinerU` / `Raggar.Evaluation` | 本项目 0.1.x |

> `Microsoft.Extensions.AI.OpenAI` / `DataIngestion.Abstractions` / `Extensions.Http` 都有 net10+net11 资产，双目标库不用任何条件编译。

### 9.3.1 向量类型：**不要用 `Pgvector` 包**

实测结论（nuget 元数据 + 还原编译）：

| 包 | 目标 | 依赖 | 结论 |
| --- | --- | --- | --- |
| `Pgvector.EntityFrameworkCore` 0.3.0 | **仅 net8.0** | Npgsql.EntityFrameworkCore.PostgreSQL **9.0.1** | 与 EF Core 11 不匹配，`UseVector()` 的插件 API 是 EF9 时代的，**运行时风险** |
| `Pgvector` 0.3.2 | net6.0 / netstandard2.0 | **Npgsql 8.0.5** | ADO 层类型映射对 Npgsql 11 无保证 |

所以**模型里不出现 `Vector` 类型**，向量走 pgvector 的文本输入格式 + 显式 cast，纯 Npgsql 就够：

```csharp
// 写：float[] → "[0.1,0.2,…]"（pgvector 的文本输入格式），由 Postgres 转 vector
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT INTO chunks (id, tenant_id, space_id, document_id, position, kind, text,
                        acl_tags, embedding_model, embedding_dim, embedding)
    VALUES ({c.Id}, {c.TenantId}, {c.SpaceId}, {c.DocumentId}, {c.Position}, {c.Kind}, {c.Text},
            {c.AclTags}, {c.EmbeddingModel}, {c.Dimension}, {text}::vector)
    """, ct);

// 读：距离在 SQL 里算，应用只拿分数
SELECT id, text, 1 - (embedding <=> {q}::vector) AS score
FROM chunks
WHERE tenant_id = {tenant} AND space_id = {space}
ORDER BY embedding <=> {q}::vector
LIMIT {k};
```

代价：向量不参与 EF 的变更跟踪（我们也不需要 —— 写入是整块批量、读取只取分数）。收益：不绑任何 pgvector .NET 包，不会被它的 Npgsql 版本卡住。

> 这也顺带印证了 §9 的取舍：全 Postgres 栈里，向量只当"一种列类型"，不当 ORM 对象。

### 9.4 认证与租户注入（用 `MinimalApi.Extensions`）

```csharp
// 1) 认证：JWT + 刷新令牌（access 10 分钟，刷新令牌只在 /auth/refresh 用）
builder.Services.AddJwtBearer(new SecurityJwtBearerOptions
{
    SecretKey = cfg["Jwt:SecretKey"]!,           // ≥32 字节，启动即校验
    Issuer = "raggar", Audience = "raggar",
    RequireIssuer = true, RequireAudience = true,
    AccessTokenExpirySeconds = 600,              // 快速刷新：10 分钟
    RefreshTokenExpirySeconds = 14 * 24 * 3600,
});

// 2) 数据：池化 DbContext + 每请求注入租户（DbContext 复用池，但状态每次重设）
builder.Services.AddPooledDbContext<RagDbContext, RagDbContextScopedFactory>(o =>
    o.UseNpgsql(cfg.GetConnectionString("rag"), npgsql =>
    {
        npgsql.ConfigureJson();                  // jsonb ↔ POCO（jobs.payload / query_logs.hit_keys）
    }));

public sealed class RagDbContextScopedFactory(
    IDbContextFactory<RagDbContext> pooled,
    ITenantContext tenant) : DbContextScopedFactory<RagDbContext>(pooled)
{
    protected override void OnCreateDbContext(RagDbContext db) => db.Scope = tenant.Scope;
}
```

**租户是 DbContext 的不变量，不是每个查询的纪律**（漏写一次 `WHERE tenant_id` 就是数据泄露）：

```csharp
protected override void OnModelCreating(ModelBuilder b) =>
    b.Entity<Chunk>().HasQueryFilter(c => !Scope.IsSet || c.TenantId == Scope.TenantId);

public override Task<int> SaveChangesAsync(CancellationToken ct = default)
{
    foreach (var e in ChangeTracker.Entries<ITenantOwned>())
    {
        if (e.State == EntityState.Added && e.Entity.TenantId != Scope.TenantId)
            throw new InvalidOperationException("cross-tenant write blocked");
        if (e.State == EntityState.Modified && e.Entity.TenantId != Scope.TenantId)
            throw new InvalidOperationException("cross-tenant update blocked");
    }
    return base.SaveChangesAsync(ct);
}
```

`Scope.IsSet` 只允许后台作业（索引重建、评测批跑）为 `false`；**业务端点必须受过滤**。`IgnoreQueryFilters()` 在平台代码里禁止出现（除 `Persistence/Admin`）。

**刷新时的权限失效**（这是"快速刷新"的真正价值 —— access token 只有 10 分钟，撤权最多落后 10 分钟）：

```csharp
public sealed class TenantClaimsProvider(RagDbContext db) : IRefreshTokenClaimsProvider
{
    // 返回 null = 拒绝刷新：租户被禁用 / 用户被移出空间，立即生效
    public IEnumerable<Claim>? GetClaims(ClaimsPrincipal p)
    {
        var tenantId = p.FindFirst("tenant_id")?.Value;
        return TenantRules.IsActive(db, tenantId) ? TenantRules.Claims(db, tenantId) : null;
    }
}
```

生产再加 `ISecurityTokenValidator` 做 `jti`/`sid` 黑名单（登出即时生效）。

### 9.5 剩下两个真实风险

1. **扩展可用性**：`pgvector` 必须有；`zhparser` 可选。**P0 开始前要确认服务器能装 `vector` 扩展**（`CREATE EXTENSION vector` 成功）。
2. **MinerU 的 device 问题**：`standard`/`advanced` 仍然失败，P0 只能吃 `basic` 的解析质量（表格/公式上限就在这）。

## 9.6 切片方案（P0 已实现）

平台自己写切块器（`Raggar.Ingestion.DocumentChunker`），不用官方 chunker —— 理由是实测的：
官方 `ElementsChunker` 构造 `IngestionChunk` 时只传 `(text, document, context)`，**element 的
`PageNumber` 被丢掉，metadata 一个字都不写**。而平台要出页码引用、要按 `kind` 过滤。

| 规则 | 取值 | 为什么 |
| --- | --- | --- |
| 边界 | 标题层级内累积 | 语义单元是节，不是滑动窗口 |
| 上限 | 512 tokens（`spaces.max_tokens`） | embedding 上下文 1024 含问句，取一半 |
| 重叠 | 64 tokens，只加在强制切分处 | 每块都重叠 = 白烧 12% embedding |
| 表格/代码 | 整块，超预算也不切 | 切一半的表格不是"半个有用"，是没用 |
| 标题 | 进 chunk 的 `context`，同时进 `search_terms` | 表格块语义薄，靠标题才召回得到 |
| 页眉页脚 | 同一短行（<60 字符）出现在 ≥3 页 → 丢弃 | MinerU 把页眉标成 text，类型过滤拦不住 |
| 页码 | 块内第一个元素所在页 | 引用要准到页 |

token 计数用估算器（CJK 1 token/字，其余 4 字符/token），可替换 —— 切片不该依赖某个模型。

## 9.7 集成测试（已落地）

`tests/Raggar.IntegrationTests` 用 `WebApplicationFactory` 跑**真实 API + 真实 PostgreSQL**，
用 `RAGGAR_TEST_DB` 开关（未设置则全部跳过，而不是假装通过）。

- 用例不依赖任何外部模型服务：播种的 chunk 只带关键词串、不带向量 → 只走 keyword 召回，
  所以 MinerU / embedding / rerank 都不需要。
- 覆盖的都是"编译通过、单元测试通过、但真库上错过一次"的行为：
  租户隔离、ACL 隐藏、删除文档后索引清空、评测指标、限流 429、跨租户 404。
- 一个坑：`Program.cs` 在 `Build()` 之前读连接串，而 `WebApplicationFactory` 的
  `ConfigureAppConfiguration` 在那之后才生效 → 连接串只能走**环境变量**（`ConnectionStrings__Raggar`）。

`dotnet test tests/Raggar.IntegrationTests` + `RAGGAR_TEST_DB=...` 即可。

## 10. 阶段划分

### P0（完成 2026-12-01）
tenants/spaces/documents/chunks/jobs 表 + 上传 → 作业 → 路由解析 → 切块 → embed → 写
+ `/search` 两路召回 + RRF + rerank，返回带页码/上下文的 hits

验收实测（PG 18.6 @ localhost:54321）：
- 上传 `AHL-GEC-IDE使用教程.pdf` → job `done` → 文档 `ready`，6 块 / 2248 tokens / 解析器 `mineru`
- 检索「BIOS 烧录」→ 命中 p10，`rerank=3.338`；「导入工程」→ 表格块 p4 排第一（2.139）
- 语料里没有的「含水率」→ 三块 rerank 全负（-7.9 ~ -9.6），可当"无答案"阈值
- 两个关键词后端（PgRoonga / tsvector）前 3 名一致

### P1（完成 2026-12-01）
两路召回 + RRF + rerank + `ContextAssembler` + `IChatClient` + SSE + `query_logs`

实测（同一篇 PDF，6 块）：
- `POST /chat`（非流式）：question → 221 字带 `[n]` 引用的答案，4.7s；引用页码**准到页**（[1] p.10 = BIOS 更新）
- `POST /chat {stream:true}`：`text/event-stream`，**69 个 delta 事件**，末尾 `done` 事件带 6 条引用，5.0s
- 拒答：语料外问题 → 不调模型，142ms 返回"资料中没有"，`citations=[]`
- `query_logs` 每问一行（answered / hit_count / answer_chars / latency / rerank_scores JSON）

**阈值校准（实测，不是拍脑袋）**：rerank 是裸 logit，最好命中分随表述波动很大 ——
「导入工程」2.14 但「导入工程怎么操作？」**-0.73**；语料外问题 -6.4 ~ -9.9。
所以 `Chat:MinRerankScore` 默认 **-2**（守在 0 会把绕一点的正确问题误拒）。P2 该按空间从
`query_logs` 校准，而不是用全局常数。

### P2（完成 2026-12-01）
- **版本化迁移**：`schema_versions` + `Migrations/NNN_*.sql`，每个脚本在事务里跑并在 `schema_versions` 记一行。
  取代原来的 `CREATE TABLE IF NOT EXISTS` —— 那个**改不了已有的表**：改列名静默无效果，只会在运行时
  变成 INSERT 报 `42703`（真踩到过）。
- **`POST /spaces/{id}/reindex`**：改切片参数或 embedding 模型后重建；一个文档失败不中断其余。
- **`POST /spaces/{id}/evaluate`**：跑 `Raggar.Evaluation` 的 recall/MRR/nDCG，并列出 top-k 未命中的用例。
- **ACL 落地**：上传带 `acl` 标签 → 写进 document → 透传到每个 chunk → 检索按 JWT 的 `groups` 过滤。
  实测：打 `acl=finance` 后无组令牌 **0 命中**、finance 组 3 命中；去掉标签恢复。
- **模型目录**：`model_configs` 表 + `GET/PUT /api/models`，客户端按配置指纹缓存；改行后 1s 内生效。
  实测：把 rerank 的 `baseUrl` 改成死端口 → `degraded=true`、`rerank=null` 但**仍返回结果**（优雅降级），改回即恢复。

### P3（进行中 2026-12-01）
- ✅ **按租户限流**：`api` 120/min、`chat` 20/min，令牌桶按 tenant claim 分区（实测 24 连击 → 5 个 429）。
- ✅ **作业重试 + 退避**：`attempts`/`available_at`，失败回到 `queued` 并延迟 `RetryDelaySeconds × attempt`，
  超过 `Jobs:MaxAttempts`（默认 3）才终态 failed。实测轨迹：失败→重排(2)→失败→3→failed。
- ✅ **深健康检查**：`/health` 只报活；`/health/ready` 查数据库 + pgvector + 当前关键词索引 + 队列积压，
  返回逐项 JSON。积压/失败过多报 `Degraded`（不摘流量），数据库不通报 `Unhealthy`。
- ✅ **集成测试**：9 个真库用例（见 §9.7）。
- ✅ **可观测性**：OpenTelemetry 接入（AspNetCore + HttpClient + 自定义 `Raggar` source/meter）。
  自定义指标：`rag.search.duration/hits/degraded`、`rag.ingest.duration/failed`、
  `rag.chat.duration/refused`、`rag.jobs.failed`；搜索/入库/问答各有一个带 `rag.space_id` 等标签的 span。
  `OTEL_CONSOLE=1` 本地打印，`OTEL_EXPORTER_OTLP_ENDPOINT` 接采集器，都默认关闭。
  实测：`Activity.DisplayName: search` 595ms、`rag.search.hits` 直方图已导出。
- ✅ **备份/恢复演练**：`scripts/pg-backup.sh backup|verify|restore`，容器名按端口自动探测。
  实测恢复后 `chunks=6 / embedding=6 / migrations=6 / vector=0.8.7 / hnsw_indexes=1`。
- ✅ **运维手册**：`docs/operations.md`（环境变量、健康检查、迁移、备份、模型目录、故障排查顺序）。
- ⬜ 管理界面。

---

## 11. 验收标准（每阶段）

- **P0**：上传一篇 PDF → `GET /documents` 显示 ready → `/search` 能召回「含水率 15.8%」那段
- **P1**：同一个问题返回带 `[1]` 引用的答案，`query_logs` 能还原这次检索的全过程
- **P2**：语料 20 条跑出基线（recall@5 / MRR / nDCG@5），改 `chunk size` 或 `rerank cap` 后数字变化可解释；删掉 embedding 模型重配后 `/reindex` 能全量重建且检索仍正确
- **P3**：慢查询/降级可从 OTel 观察到### 9.6.1 Chat：朴素 agent + 检索即 tool（已实现）

```csharp
new ChatClientAgent(chatClient, new ChatClientAgentOptions {
    ChatOptions = new ChatOptions {
        Instructions = options.SystemPrompt,
        Tools = [AIFunctionFactory.Create(tool.SearchAsync, "search_documents")],
        MaxOutputTokens = options.MaxOutputTokens,
    },
});
await agent.RunAsync(question, session);
```

**检索是模型调用的 tool，不是服务层先跑的管线。** 之前那一版（改写追问 → 预检索 → rerank 阈值门槛 → 拼 prompt）
在真实对话里直接崩了：

| 症状 | 原因 |
| --- | --- |
| 「你知道什么」「项目」被拒答 | 裸问题检索不到东西，而我的 rerank 阈值（-2）判它"不可回答"—— 但对话里已经有答案 |
| 回答是 `""`（界面显示 `...`） | reasoning 模型把 `max_tokens` 全用在思考上，`finish_reason=length`、正文为空 |
| 回答断在半句（`**吴江区智慧`） | 同上，正文写到一半被截断 |

现在：模型看到会话历史，自己决定要不要查、查什么、查几条；引用编号由 tool 按首次出现顺序分配；
`answered` 以"是否产出了正文"为准，不再用检索分数推断。

**输出预算**：`Chat:MaxOutputTokens` 默认 **20000**（可空，`null` 表示完全不发该字段由服务端决定）。
推理模型的思考与正文共用这个预算，之前 512 的配置会得到空正文或断在半句的回答；
改成 20000 后同一条"完整列出项目经历"的问题返回 **1656 字、结尾完整、23.4s**。

**实测（同一会话，简历库）**：
- 「你知道什么」→ 258 字自然回答，不检索、0 引用（正确）
- 「项目」→ 调 tool，3 条引用（p.1/p.1/p.2）→ 答出「吴江区智慧数字文保管理系统」
- 「简历里都写着什么项目」→ 调 tool → 项目全周期管理 / WBS / 里程碑

**会话记忆 = `ChatHistoryProvider`（框架的扩展点，不是自制存储）**：
`ConversationHistoryProvider : ChatHistoryProvider` 实现 `ProvideChatHistoryAsync`（模型该看到什么）
和 `StoreChatHistoryAsync`（该留下什么），背后是 `conversation_messages` 表（迁移 008，每消息一行、
`seq` 单调、租户查询过滤器）。窗口默认最近 24 条。存储经 `IConversationHistoryStore` 接口隔离，
单测不打数据库。

之前手写的两样东西都删了：`conversations.session` 序列化 blob（迁移 009）和 `recent_turns` 副本
（迁移 007）——它们是同一份对话的第二、第三份拷贝，会和模型实际看到的内容漂移。
失败轮次框架不存历史（`InvokedCoreAsync` 遇异常直接 return），问题由 `query_logs` 留痕
（`ChatService.LogFailureAsync`，流式路径用 finally 补记）。

### 9.6.2 为什么不用 Harness（走过，退回来）

为了"上下文压缩"接过 `Microsoft.Agents.AI.Harness`（`AsHarnessAgent` + `ContextWindowCompactionStrategy`）。
两个实测结论：

1. **压缩要显式策略**：只设 `MaxContextWindowTokens` 不生效（`CompactionStrategy` 默认 null），
   20 轮后请求里仍有 59 条消息。
2. **代价是它的行事风格**：harness 自带"待办/文件记忆/我能做什么"的操作指令，压过了我们的提示词 ——
   所有问题都变成 agent 自我介绍，tool 一次都没被调用。

所以退回到朴素 `ChatClientAgent`：262k 窗口目前不需要压缩，而"人设污染"是真实损失。
需要压缩时再引入，且要在它之上覆盖指令。



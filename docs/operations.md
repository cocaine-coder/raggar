# 运维手册（Raggar）

## 环境变量

| 变量 | 作用 | 默认 |
| --- | --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Development` 会读 `appsettings.Development.json` | Production |
| `ASPNETCORE_URLS` | 监听地址 | `http://localhost:5000` |
| `ConnectionStrings__Raggar` | Postgres 连接串（`Program` 在 Build 前读，只能走环境变量/配置文件） | 配置文件 |
| `Auth__DevSecret` | 开启 `/api/auth/dev-token`（P0 用，未设则 404） | 空 |
| `Dev__TenantId` | 启动时播种这个租户 | 空 |
| `Database__InitializeSchema` | 启动时跑迁移 | `true` |
| `Search__KeywordBackend` | `PgRoonga` 或 `TsVector`；与服务器不符则**启动失败** | `PgRoonga` |
| `Limits__ApiPerMinute` / `Limits__ChatPerMinute` | 按租户令牌桶 | 120 / 20 |
| `Jobs__MaxAttempts` / `Jobs__RetryDelaySeconds` | 作业重试次数与退避基数 | 3 / 30 |
| `Health__QueueBacklogLimit` / `Health__FailedJobLimit` | 就绪检查降级阈值 | 100 / 10 |
| `OTEL_CONSOLE=1` | 本地打印 span/metric | 关 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 接 OTel 采集器 | 关 |

## 健康检查

```bash
curl localhost:5080/health          # 存活，无依赖
curl localhost:5080/health/ready    # 数据库 + pgvector + 关键词索引 + 队列积压（逐项 JSON）
```text

`Unhealthy` 表示依赖不可用（应摘流量），`Degraded` 表示积压/失败过多（搜索仍可用，不应摘流量）。

## 迁移

`src/Raggar/Persistence/Sql/Migrations/NNN_*.sql`，启动时按序执行，每个脚本与版本行同事务，
记录在 `schema_versions`。加一个迁移 = 加一个文件；**不要**改已发布的脚本。

## 备份与恢复

```bash
./scripts/pg-backup.sh backup backups/      # pg_dump -Fc，68K/6 块量级
./scripts/pg-backup.sh verify <dump>        # 恢复到临时库并核对行数/扩展/索引，然后删库
./scripts/pg-backup.sh restore <dump>       # 覆盖当前库（--clean）
```

容器名**自动按 54321 端口探测**（实际名是 `bizdog-pg`）。`verify` 是这个脚本的重点：
没做过恢复演练的备份只是文件。实测输出：

```text
tenants=2 spaces=1 documents=1 chunks=6 chunks_with_embedding=6 migrations=6
vector=0.8.7 hnsw_indexes=1
```

## 输出预算

`Chat:MaxOutputTokens` 默认 20000，`null` = 不发该字段（完全交给服务端）。
这个后端是推理模型：思考与正文共用一个预算，调小会得到空正文或半句回答（512 时实测到过）。

## 模型目录

```bash
GET  /api/models                  # 三类模型（embedding / chat / rerank）及其 endpoint
PUT  /api/models/{id}             # 改 baseUrl / model / enabled / scoreScale；1 秒内生效
```text

- 换 embedding 模型后**必须** `POST /api/spaces/{id}/reindex`，否则 old vectors 与新模型不兼容
  （`spaces.dimensions` 与 `chunks.embedding vector(1024)` 都固定，改维度要新表）。
- 改 rerank 的 `baseUrl` 是最直接的热切换验证方式：指到死端口 → 搜索 `degraded=true`、`rerank=null`
  但**仍返回结果**（优雅降级）。

## 重建索引

```bash
POST /api/spaces/{id}/reindex     # 202 + jobId
GET  /api/jobs/{jobId}            # status / attempts / error
```

改了切片参数（`spaces.max_tokens`/`overlap_tokens`）或换了 embedding 模型后都要跑一次。
单篇文档失败不会中断其余文档，但**全部失败会让作业终态失败**并进入重试。

## 控制台（开发用）

`/` 由 API 直接发布 `src/Raggar/wwwroot`（React 构建产物）：

- 右上：`X-Dev-Secret` + 租户 → 取 token；空间下拉自动加载
- 左栏：上传（可带 acl 标签）、重建索引、文档状态；关键词检索（显示 fusion / rerank / 源数）
- 右栏：问答（流式开关）、引用 chip（带页码）、会话 id

已验证：真实浏览器里流式回答 + 6 条引用（p.10/9/6/4/1/4）+ 检索面板 5 条命中。

## AG-UI 端点（可选）

`POST /api/agui/{spaceId}` 是标准的 AG-UI 服务端（`Microsoft.Agents.AI.Hosting.AGUI.AspNetCore`），
返回 `text/event-stream`：`RUN_STARTED` → `REASONING_MESSAGE_*` → `TEXT_MESSAGE_*` → `RUN_FINISHED`。

- **它是第二套接口**：只有对话与文本，**没有页码引用、没有 query log、没有调模型前的拒答**。
- 需要引用/审计的一律走 `/api/spaces/{id}/chat`。
- 同步选择器的坑：`MapAGUIServer(pattern, ctx => agent)` 是同步的，拿不到异步的目录查询 →
  用后台每 30s 刷新的快照；快照为空时选择器返回 null，表现是 **404 而不是 500**（排查时要记得）。

## 故障排查顺序

1. `GET /health/ready` —— 依赖是否齐全（数据库 / pgvector / 关键词索引 / 队列）。
2. `GET /api/jobs/{id}` —— `attempts` 与 `error`，重试轨迹能看出是瞬时故障还是确定性失败。
3. `SELECT query, rewritten, answered, hit_count, rerank_scores FROM query_logs ORDER BY created_at DESC`
   —— 拒答是"语料没有"还是"改写错了"，`rewritten` 一列就能分辨。
4. `OTEL_CONSOLE=1` 起一份，观察 `rag.search.duration` 花在 embedding 还是 rerank（<500ms 正常，
   600ms+ 通常是 rerank 或 embedding 慢）。

## 镜像拉取（ghcr.io 代理）

Docker `registry-mirrors` 只镜像 Docker Hub；ghcr.io 需代理前缀。用
`scripts/ghcr-pull.sh ghcr.io/<owner>/<image>:tag`（默认 `ghcr.nju.edu.cn`，`GHCR_MIRROR` 可覆盖）：
经代理拉取后重标签回 `ghcr.io` 引用，不改 daemon、不重启 docker。详见
`docker/pg-vector-roonga-gis/README.md`。

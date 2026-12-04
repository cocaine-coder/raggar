# pg-vector-roonga-gis

Postgres 18 image with three extensions preinstalled and enabled on first init:

| Extension | Source | Purpose |
| --- | --- | --- |
| **pgvector** | PGDG apt (`postgresql-18-pgvector`) | vector similarity search (HNSW / IVFFlat) |
| **PostGIS 3** | PGDG apt (`postgresql-18-postgis-3`) | spatial types and indexes |
| **PGroonga** | Groonga apt (`postgresql-18-pgdg-pgroonga`) | full-text search that segments CJK with no preprocessing |

Base: `postgres:18-trixie` (Debian 13, PGDG build) — the same line as the deployment
this project already runs (PG 18.6). `groonga-normalizer-mysql` is included for better
CJK normalization.

## Run

```bash
docker run -d --name raggar-pg \
  -e POSTGRES_PASSWORD=123456 \
  -e POSTGRES_DB=raggar \
  -p 54321:5432 \
  -v raggar-pg-data:/var/lib/postgresql/data \
  ghcr.io/<owner>/raggar/pg-vector-roonga-gis:latest
```

The init script enables `vector`, `postgis` and `pgroonga` in `POSTGRES_DB` **only when
the data directory is empty**. An existing volume keeps its own extensions; to add them
to an existing database, run `CREATE EXTENSION` yourself.

## Verify

```sql
SELECT extname, extversion FROM pg_extension ORDER BY extname;
-- postgis | 3.x
-- pgroonga | 4.x
-- vector | 0.8.x

-- CJK full-text, no dictionary or preprocessing:
SELECT '含水率试验' &@~ '水率';   -- true (PGroonga bigram matches the substring)

-- vector:
SELECT '[1,2,3]'::vector <-> '[3,2,1]'::vector;

-- spatial:
SELECT ST_Distance(ST_MakePoint(0,0), ST_MakePoint(1,1));
```

## Build locally

```bash
docker build -t raggar-pg-vector-roonga-gis docker/pg-vector-roonga-gis
```

## Published image

Built and pushed to GHCR by `.github/workflows/publish-pg-image.yml` on changes to this
folder (and on demand). Tags: `latest`, `pg18`, and `sha-<commit>`.

## 在中国大陆拉取（ghcr.io 代理）

Docker 的 `registry-mirrors`（daemon.json）**只镜像 Docker Hub，对 ghcr.io 无效**。
ghcr.io 直连常失败，需走代理主机名前缀。本仓库提供 helper：拉取后重标签回原始
`ghcr.io` 引用，`docker run ghcr.io/...` 无需改动，且**不需要改 daemon / 重启 docker**。

```bash
# 在 WSL（docker daemon 所在）里：
bash scripts/ghcr-pull.sh ghcr.io/cocaine-coder/raggar/pg-vector-roonga-gis:latest
# 默认代理 ghcr.nju.edu.cn，可用 GHCR_MIRROR 覆盖
```

等价手工命令：

```bash
docker pull ghcr.nju.edu.cn/cocaine-coder/raggar/pg-vector-roonga-gis:latest
docker tag  ghcr.nju.edu.cn/cocaine-coder/raggar/pg-vector-roonga-gis:latest \
            ghcr.io/cocaine-coder/raggar/pg-vector-roonga-gis:latest
```

镜像约 1GB，经代理拉取需几分钟； manifest 探测 `https://ghcr.nju.edu.cn/v2/<path>/manifests/latest`
返回 200 即通路正常。
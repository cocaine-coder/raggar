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
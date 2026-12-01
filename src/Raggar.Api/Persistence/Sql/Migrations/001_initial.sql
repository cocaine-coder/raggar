-- 001: the initial platform schema.
--
-- Migration scripts are applied in file-name order by SchemaMigrator and recorded in
-- schema_versions. Each script runs once, inside a transaction: a partially applied schema is
-- worse than none, because it looks like a working one.
--
-- Written as SQL rather than EF migrations because the parts that matter cannot live in the EF
-- model on Npgsql 11: the pgvector column, the HNSW index and the generated tsvector.

-- Written as SQL rather than EF migrations because half of it cannot be expressed in the EF
-- model on Npgsql 11: pgvector has no supported CLR type there, and a generated tsvector column
-- is not something the model tracks. Keeping one script for both keeps the two from drifting.
--
-- Idempotent: the initialiser runs it at startup.

CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS tenants (
  id         text PRIMARY KEY,
  name       text NOT NULL,
  enabled    boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS spaces (
  id              uuid PRIMARY KEY,
  tenant_id       text NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
  name            text NOT NULL,
  embedding_model text NOT NULL,
  dimensions      integer NOT NULL,
  max_tokens      integer NOT NULL DEFAULT 512,
  overlap_tokens  integer NOT NULL DEFAULT 64,
  top_k           integer NOT NULL DEFAULT 10,
  rerank_cap      integer NOT NULL DEFAULT 50,
  created_at      timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_spaces_tenant_id_name ON spaces (tenant_id, name);

CREATE TABLE IF NOT EXISTS documents (
  id           uuid PRIMARY KEY,
  tenant_id    text NOT NULL,
  space_id     uuid NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
  name         text NOT NULL,
  content_hash text NOT NULL,
  source_uri   text,
  version      integer NOT NULL DEFAULT 1,
  status       text NOT NULL,
  error        text,
  created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_documents_space_id_content_hash ON documents (space_id, content_hash);
CREATE INDEX IF NOT EXISTS ix_documents_tenant_id_status ON documents (tenant_id, status);

CREATE TABLE IF NOT EXISTS chunks (
  id              uuid PRIMARY KEY,
  tenant_id       text NOT NULL,
  space_id        uuid NOT NULL,
  document_id     uuid NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
  page            integer,
  "position"      integer NOT NULL,
  kind            text NOT NULL,
  text            text NOT NULL,
  context         text,
  token_count     integer NOT NULL DEFAULT 0,
  acl_tags        text[] NOT NULL DEFAULT '{}',
  parser          text,
  embedding_model text NOT NULL,
  embedding_dim   integer NOT NULL,
  embedding       vector(1024),
  search_terms    text,
  tsv             tsvector GENERATED ALWAYS AS (to_tsvector('simple', coalesce(search_terms, ''))) STORED
);

CREATE INDEX IF NOT EXISTS ix_chunks_tenant_id_space_id ON chunks (tenant_id, space_id);
CREATE INDEX IF NOT EXISTS ix_chunks_document_id ON chunks (document_id);
CREATE INDEX IF NOT EXISTS ix_chunks_tsv ON chunks USING gin (tsv);

-- Keyword backend B: PGroonga over the raw text, which segments Chinese itself. Optional — a
-- stock PostgreSQL image has neither the extension nor the index, and the tsvector backend above
-- is then the only usable one. Search:KeywordBackend decides which is used, and the startup check
-- refuses to run with a backend the server cannot serve.
DO $pgroonga$
BEGIN
  CREATE EXTENSION IF NOT EXISTS pgroonga;
  EXECUTE 'CREATE INDEX IF NOT EXISTS ix_chunks_pgroonga ON chunks USING pgroonga (text)';
EXCEPTION WHEN OTHERS THEN
  RAISE NOTICE 'pgroonga unavailable (%): keyword recall must use KeywordBackend=TsVector.', SQLERRM;
END
$pgroonga$;
CREATE INDEX IF NOT EXISTS ix_chunks_acl_tags ON chunks USING gin (acl_tags);

-- HNSW needs no training, so a fresh install is immediately usable; list count is tuned at P2.
CREATE INDEX IF NOT EXISTS ix_chunks_embedding ON chunks USING hnsw (embedding vector_cosine_ops);

CREATE TABLE IF NOT EXISTS jobs (
  id          uuid PRIMARY KEY,
  tenant_id   text NOT NULL,
  kind        text NOT NULL,
  payload     jsonb NOT NULL,
  status      text NOT NULL,
  attempts    integer NOT NULL DEFAULT 0,
  progress    jsonb,
  error       text,
  created_at  timestamptz NOT NULL DEFAULT now(),
  started_at  timestamptz,
  finished_at timestamptz
);

CREATE INDEX IF NOT EXISTS ix_jobs_status_created_at ON jobs (status, created_at);

CREATE TABLE IF NOT EXISTS query_logs (
  id          uuid PRIMARY KEY,
  tenant_id   text NOT NULL,
  space_id    uuid NOT NULL,
  query       text NOT NULL,
  hit_keys    jsonb,
  rerank_scores jsonb,
  hit_count   integer NOT NULL DEFAULT 0,
  answered    boolean NOT NULL DEFAULT false,
  answer_chars integer NOT NULL DEFAULT 0,
  latency_ms  bigint NOT NULL DEFAULT 0,
  degraded    boolean NOT NULL DEFAULT false,
  created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_query_logs_tenant_id_space_id_created_at ON query_logs (tenant_id, space_id, created_at DESC);
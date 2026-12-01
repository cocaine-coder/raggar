-- 003: the model catalog.
--
-- Endpoints, models and their wire conventions move out of appsettings and into a table, so
-- swapping a reranker or adding an embedding model is a row change rather than a redeploy. Rows
-- are seeded from configuration at startup when the table is empty (see ModelCatalogSeeder).

CREATE TABLE IF NOT EXISTS model_configs (
  id          text PRIMARY KEY,
  kind        text NOT NULL,
  provider    text NOT NULL DEFAULT 'openai-compatible',
  base_url    text NOT NULL,
  model       text NOT NULL,
  api_key     text,
  score_scale text,
  dimensions  integer,
  enabled     boolean NOT NULL DEFAULT true,
  updated_at  timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_model_configs_kind_enabled ON model_configs (kind, enabled);

-- 002: per-document ACL tags, propagated to every chunk the document produces.
--
-- Chunks already carry acl_tags (001) and retrieval already filters on them; this is what lets an
-- upload say who may see it. Empty means "everyone in the space", which is the common case and the
-- reason the filter is written as cardinality = 0 OR overlap.

ALTER TABLE documents
  ADD COLUMN IF NOT EXISTS acl_tags text[] NOT NULL DEFAULT '{}';

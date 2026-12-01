-- 004: keep the query that was actually retrieved against.
--
-- A follow-up ("具体步骤呢？") has no retrievable content on its own, so it is rewritten into a
-- standalone question first. Recording both the typed and the rewritten query is what makes a
-- refusal debuggable: was the corpus empty, or was the rewrite wrong?

ALTER TABLE query_logs
  ADD COLUMN IF NOT EXISTS rewritten text;

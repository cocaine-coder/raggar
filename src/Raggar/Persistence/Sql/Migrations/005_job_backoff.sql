-- 005: retry bookkeeping for the job queue.
--
-- attempts already counted claims, but nothing ever retried: a failed job stayed failed. available_at
-- is what keeps a retry from being instant, so a broken parser cannot spin the worker at full speed.

ALTER TABLE jobs
  ADD COLUMN IF NOT EXISTS available_at timestamptz;

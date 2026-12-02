-- 007: drop conversations.recent_turns.
--
-- It existed only so the service could rewrite a follow-up into a search query before retrieving.
-- Retrieval is now a tool the model calls, using the session's own history, so the copy is dead
-- weight: one more thing that could disagree with the agent's memory.

ALTER TABLE conversations
  DROP COLUMN IF EXISTS recent_turns;

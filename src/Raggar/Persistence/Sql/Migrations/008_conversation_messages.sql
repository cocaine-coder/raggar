-- 008: conversation history as rows, owned by a ChatHistoryProvider.
--
-- History used to be a serialized agent session blob plus a hand-maintained recent-turns copy. Both
-- were mine, both could disagree with reality, and neither could be queried. Agent Framework has a
-- ChatHistoryProvider extension point for exactly this; the rows below are its storage.

CREATE TABLE IF NOT EXISTS conversation_messages (
  id              uuid PRIMARY KEY,
  tenant_id       text NOT NULL,
  conversation_id uuid NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
  seq             integer NOT NULL,
  role            text NOT NULL,
  text            text NOT NULL,
  created_at      timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_conversation_messages_conversation_id_seq
  ON conversation_messages (conversation_id, seq);

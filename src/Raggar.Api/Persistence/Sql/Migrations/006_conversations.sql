-- 006: server-side conversations.
--
-- An agent session holds the message history, and Agent Framework's guidance is explicit that
-- serialized session state must stay server-side: it is sensitive, and accepting it from a client
-- would let a caller inject history (and pending tool approvals) into the model.
--
-- recent_turns is a bounded copy of the last few exchanges. It is not a second history — the agent
-- session owns that — it exists because follow-up rewriting needs the previous turns as plain text,
-- and reading them back out of the serialized session would mean depending on its shape.

CREATE TABLE IF NOT EXISTS conversations (
  id            uuid PRIMARY KEY,
  tenant_id     text NOT NULL,
  space_id      uuid NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
  -- text, not jsonb: jsonb canonicalises key order, and the serialized agent session carries
  -- MEAI's polymorphic '$type' metadata that must stay ahead of the properties it describes.
  session       text,
  recent_turns  jsonb,
  message_count integer NOT NULL DEFAULT 0,
  created_at    timestamptz NOT NULL DEFAULT now(),
  updated_at    timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_conversations_tenant_id_space_id_updated_at
  ON conversations (tenant_id, space_id, updated_at DESC);

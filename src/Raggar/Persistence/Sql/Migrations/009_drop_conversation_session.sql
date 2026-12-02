-- 009: drop conversations.session.
--
-- History is now conversation_messages, read and written by a ChatHistoryProvider. The serialized
-- agent session was a second copy of the same conversation, and the copy that could silently drift
-- from what the model was actually shown.
--
-- Existing conversations are unaffected: their messages were never in the blob, so a conversation
-- started before this migration keeps its rows and its history.

ALTER TABLE conversations
  DROP COLUMN IF EXISTS session;

-- Runs once, against POSTGRES_DB, when the data directory is first initialized.
-- Each extension is installed in the image; this just enables it in the database.
CREATE EXTENSION IF NOT EXISTS vector;
CREATE EXTENSION IF NOT EXISTS postgis;
CREATE EXTENSION IF NOT EXISTS pgroonga;
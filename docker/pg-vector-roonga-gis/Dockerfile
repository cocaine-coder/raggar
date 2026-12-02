# Postgres 18 with pgvector + PostGIS + PGroonga.
#
# The base matches the deployment this project already runs: PG 18.6 on Debian trixie,
# PGDG build. The official postgres image ships the PGDG apt repository, so pgvector and
# PostGIS install straight from it; PGroonga comes from the Groonga repository, which
# builds it against PGDG's PostgreSQL (the -pgdg- package variant).
FROM postgres:18-trixie

RUN set -eux; \
    apt-get update; \
    apt-get install -y --no-install-recommends \
        ca-certificates \
        lsb-release \
        wget \
        postgresql-18-pgvector \
        postgresql-18-postgis-3 \
    ; \
    # Groonga apt source, then PGroonga for PGDG's PostgreSQL 18.
    wget -q "https://packages.groonga.org/debian/groonga-apt-source-latest-$(lsb_release --codename --short).deb" \
        -O /tmp/groonga-apt-source.deb; \
    apt-get install -y --no-install-recommends /tmp/groonga-apt-source.deb; \
    apt-get update; \
    apt-get install -y --no-install-recommends \
        postgresql-18-pgdg-pgroonga \
        groonga-normalizer-mysql \
    ; \
    rm -f /tmp/groonga-apt-source.deb; \
    rm -rf /var/lib/apt/lists/*

# Enable the three extensions in the database created on first init. This only runs
# against an empty data directory; an existing volume keeps whatever it already has.
COPY initdb/10-extensions.sql /docker-entrypoint-initdb.d/10-extensions.sql

HEALTHCHECK --interval=10s --timeout=5s --start-period=30s --retries=5 \
    CMD pg_isready -U "${POSTGRES_USER:-postgres}" -d "${POSTGRES_DB:-postgres}" || exit 1
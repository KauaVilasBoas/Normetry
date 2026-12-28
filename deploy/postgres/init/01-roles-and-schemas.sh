#!/usr/bin/env bash
# Database bootstrap, run once by the postgres image's initdb hook (/docker-entrypoint-initdb.d) on an
# empty data directory. Passwords come only from the environment: see deploy/postgres/README.md.
# The entrypoint sources this file when it is not executable, so it must work both ways.
set -e

: "${POSTGRES_DB:?must be set (normetry)}"
: "${CORE_OWNER_PASSWORD:?must be set}"
: "${AI_OWNER_PASSWORD:?must be set}"
: "${APP_CORE_PASSWORD:?must be set}"
: "${CORE_DISPATCHER_PASSWORD:?must be set}"
: "${APP_AI_PASSWORD:?must be set}"
: "${CORPUS_INGESTOR_PASSWORD:?must be set}"

# \getenv reads the passwords inside psql: they never appear on a command line or in this file.
psql -v ON_ERROR_STOP=1 --no-psqlrc --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
\getenv core_owner_password CORE_OWNER_PASSWORD
\getenv ai_owner_password AI_OWNER_PASSWORD
\getenv app_core_password APP_CORE_PASSWORD
\getenv core_dispatcher_password CORE_DISPATCHER_PASSWORD
\getenv app_ai_password APP_AI_PASSWORD
\getenv corpus_ingestor_password CORPUS_INGESTOR_PASSWORD

-- No role is a superuser, bypasses RLS, or creates roles or databases.
CREATE ROLE core_owner LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'core_owner_password';
CREATE ROLE ai_owner LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'ai_owner_password';
CREATE ROLE app_core LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'app_core_password';
CREATE ROLE core_dispatcher LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'core_dispatcher_password';
CREATE ROLE app_ai LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'app_ai_password';
CREATE ROLE corpus_ingestor LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD :'corpus_ingestor_password';

CREATE EXTENSION IF NOT EXISTS vector;
-- Objects live only in core and ai; nobody creates anything in public.
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
-- No temp tables either: a pooled connection could otherwise carry one into another tenant's request.
REVOKE TEMPORARY ON DATABASE :"DBNAME" FROM PUBLIC;

-- Each owner owns one schema and has no privilege on the other. Migrations (EF Core for core,
-- Alembic for ai) run as the owner; ai must exist before Alembic writes ai.alembic_version.
CREATE SCHEMA core AUTHORIZATION core_owner;
CREATE SCHEMA ai AUTHORIZATION ai_owner;
-- The permission store of the Lumen.Authorization library (ADR 016). The library names the schema
-- (capital L, so always quoted) and creates its tables and its migrations history in it; the core
-- migration step runs its migrations as core_owner, who cannot create a schema.
CREATE SCHEMA "Lumen" AUTHORIZATION core_owner;

-- App roles get DML on what the owner creates later, never ownership. RLS restricts the rows.
GRANT USAGE ON SCHEMA core TO app_core;
-- No default privileges in "Lumen": a core migration grants app_core what the library needs on
-- each table and nothing on the history. Its tables have no tenant column and no RLS.
GRANT USAGE ON SCHEMA "Lumen" TO app_core;
ALTER DEFAULT PRIVILEGES FOR ROLE core_owner IN SCHEMA core
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_core;
ALTER DEFAULT PRIVILEGES FOR ROLE core_owner IN SCHEMA core
  GRANT USAGE ON SEQUENCES TO app_core;
-- core_dispatcher lists the tenants the background services visit: no default grants, the core
-- migrations grant it SELECT on core.outbox_tenants and nothing else.
GRANT USAGE ON SCHEMA core TO core_dispatcher;

GRANT USAGE ON SCHEMA ai TO app_ai, corpus_ingestor;
ALTER DEFAULT PRIVILEGES FOR ROLE ai_owner IN SCHEMA ai
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_ai;
ALTER DEFAULT PRIVILEGES FOR ROLE ai_owner IN SCHEMA ai
  GRANT USAGE ON SEQUENCES TO app_ai;
-- corpus_ingestor gets no default grants: the ai migrations grant it only the corpus tables it writes.

-- PostgreSQL lets PUBLIC execute every new function. Not for the owners' functions: a migration
-- that adds one grants EXECUTE to the roles that need it. This is the global form, because a
-- per-schema default cannot take away a global one.
ALTER DEFAULT PRIVILEGES FOR ROLE core_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE ai_owner REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
SQL

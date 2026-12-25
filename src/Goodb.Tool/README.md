# goodb (CLI)

The `goodb` command-line tool (Feature 014) — a thin front-end over the `Goodb.Migrations` engine
(`MigrationRunner`). Built with **ConsoleAppFramework** (source-generated, AOT-friendly).

## Commands

```bash
goodb migration create   --name <name> [--migrations-dir migrations]
goodb migration apply    [--connection <cs>] [--allow-destructive] [--migrations-dir migrations]
goodb migration baseline [--connection <cs>] [--migrations-dir migrations]
goodb migration status   [--connection <cs>] [--migrations-dir migrations]
goodb migration dry-run  --provider <postgres|sqlite> [--migration <id>] [--migrations-dir migrations]
```

- **create** — diffs the current GoodbQL model (from the generator-emitted
  `SchemaSnapshotRegistry`) against the last migration's snapshot and writes a new
  `migrations/<ordinal>_<name>.json` (neutral operations + post snapshot + parent hash). No DB needed.
- **apply** — renders pending migrations to per-dialect SQL and runs them in order, each in a
  transaction, recording `goodb_migration_history`. Idempotent; refuses on a divergent history;
  destructive migrations require `--allow-destructive`. Connection via `--connection` or `GOODB_DB`.
  Foreign keys are added after every table and column of the migration; rows that refer to nothing make it fail without
  changing anything (see the schema guide).
  Processes that start together take turns on PostgreSQL (an advisory lock that `EnsureCreated` takes too), and each
  migration runs once.
  A migration written by an earlier version with a `regex` constraint cannot be applied: it holds `CHECK` over the bare
  pattern. Delete that migration and the ones after it, none of which has been applied, and run `create` again.
- **baseline** — records the first migration as applied without running it, for a PostgreSQL database that already has its
  tables. Refuses when the history has a migration or a table or column is missing; lists the constraints it does not find
  by name; does not compare types. See `docs/guides/existing-databases.md`.
- **status** — reports `UpToDate` / `Pending` / `Drift` / `Diverged`. A change that no migration can express is drift
  too: `status` and `create` name it, and it has to be made by hand.
- **dry-run** — prints the SQL a migration would run for a chosen provider, **without touching a
  database** (SQLite reports operations it cannot express).

## Prototype scope / status

- **PostgreSQL-first** for apply; SQLite is dry-run preview only. Forward-only (no down-migrations).
- The engine + workflow are exercised by `tests/Goodb.Migrations.Tests` (DB-free) and
  `tests/Goodb.Migrations.FunctionalTests` (real PostgreSQL via Testcontainers).
- **Pending integration**: the generator-side `SchemaSnapshot` emitter (registers the current compiled
  model into `SchemaSnapshotRegistry`) is not yet wired, so `create`/`status` print a clear message when
  no snapshot is loaded. The `MigrationRunner` API (driven by the tests) is the proven surface meanwhile.

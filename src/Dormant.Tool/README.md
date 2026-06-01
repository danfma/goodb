# dormant (CLI)

The `dormant` command-line tool (Feature 014) — a thin front-end over the `Dormant.Migrations` engine
(`MigrationRunner`). Built with **ConsoleAppFramework** (source-generated, AOT-friendly).

## Commands

```bash
dormant migration create   --name <name> [--migrations-dir migrations]
dormant migration apply    [--connection <cs>] [--allow-destructive] [--migrations-dir migrations]
dormant migration status   [--connection <cs>] [--migrations-dir migrations]
dormant migration dry-run  --provider <postgres|sqlite> [--migration <id>] [--migrations-dir migrations]
```

- **create** — diffs the current DormantQL model (from the generator-emitted
  `SchemaSnapshotRegistry`) against the last migration's snapshot and writes a new
  `migrations/<ordinal>_<name>.json` (neutral operations + post snapshot + parent hash). No DB needed.
- **apply** — renders pending migrations to per-dialect SQL and runs them in order, each in a
  transaction, recording `dormant_migration_history`. Idempotent; refuses on a divergent history;
  destructive migrations require `--allow-destructive`. Connection via `--connection` or `DORMANT_DB`.
- **status** — reports `UpToDate` / `Pending` / `Drift` / `Diverged`.
- **dry-run** — prints the SQL a migration would run for a chosen provider, **without touching a
  database** (SQLite reports operations it cannot express).

## Prototype scope / status

- **PostgreSQL-first** for apply; SQLite is dry-run preview only. Forward-only (no down-migrations).
- The engine + workflow are exercised by `tests/Dormant.Migrations.Tests` (DB-free) and
  `tests/Dormant.Migrations.FunctionalTests` (real PostgreSQL via Testcontainers).
- **Pending integration**: the generator-side `SchemaSnapshot` emitter (registers the current compiled
  model into `SchemaSnapshotRegistry`) is not yet wired, so `create`/`status` print a clear message when
  no snapshot is loaded. The `MigrationRunner` API (driven by the tests) is the proven surface meanwhile.

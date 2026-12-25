# goodb (CLI)

The `goodb` command-line tool (Feature 014) — a thin front-end over the `Goodb.Migrations` engine
(`MigrationRunner`). Built with **ConsoleAppFramework** (source-generated, AOT-friendly).

## Commands

```bash
goodb migration create   [--name <name>] [<project options>] [--migrations-dir <folder>]
goodb migration apply    [--connection <cs>] [--allow-destructive] [--migrations-dir <folder>]
goodb migration baseline [--connection <cs>] [--migrations-dir <folder>]
goodb migration status   [--connection <cs>] [<project options>] [--migrations-dir <folder>]
goodb migration dry-run  [--provider <postgres|sqlite>] [--migration <id>] [--migrations-dir <folder>]

<project options>: [--project <folder or .csproj>] [--no-build] [--configuration <name>] [--framework <tfm>]
```

A walk from an empty folder to the second migration is in [`docs/guides/migrations.md`](../../docs/guides/migrations.md).
`--migrations-dir` is relative to the current folder, also with `--project`, and is `migrations` by default.

- **create** — reads the schema of the project, diffs it against the last migration's snapshot and writes a new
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
- **status** — reports `UpToDate` / `Pending` / `Drift` / `Diverged`. Drift needs the schema of a project; without one it
  says that drift was not checked. A change that no migration can express is drift too: `status` and `create` name it, and
  it has to be made by hand.
- **dry-run** — prints the SQL a migration would run for a chosen provider, **without touching a
  database** (SQLite reports operations it cannot express).

`apply`, `baseline` and `dry-run` work from the migration files alone.

A command that is used wrongly ends with a message on standard error and an exit code that is not 0.

## How the schema of a project is read

As `dotnet ef` reads a model:

1. The project is `--project`, or the one `.csproj` of the current folder.
2. `dotnet build` runs, unless `--no-build`. `dotnet msbuild` then tells the path of the assembly and of what it refers to.
3. The assembly is loaded in an `AssemblyLoadContext` of its own, which shares `Goodb.Abstractions` with the tool, and the
   module initializers of the project, and of the projects and packages it refers to that hold a schema, run. They register their
   snapshots in `SchemaSnapshotRegistry`, which adds them up. The entry point never runs.

The tool is not published as AOT, so it may use reflection here. The generated code does not.

## Scope

- **PostgreSQL-first** for apply; SQLite is dry-run preview only. Forward-only (no down-migrations).
- Tests: `tests/Goodb.Migrations.Tests` (no database) and `tests/Goodb.Migrations.FunctionalTests` (real PostgreSQL via
  Testcontainers, the tool run as a process over temporary projects).

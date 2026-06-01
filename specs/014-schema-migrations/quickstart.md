# Quickstart: Schema Migrations

The `dormant` migration workflow, once implemented. Mirrors GelData's edit → create → apply loop.

## Prerequisites

- .NET 10 SDK.
- The `dormant` tool installed (`dotnet tool install`/`dotnet tool restore`; `PackAsTool` command
  `dormant`).
- For `apply`/`status`: a reachable PostgreSQL database (`DORMANT_DB` connection string; Docker locally /
  in CI). `create` and `dry-run` need no database.

## The loop

```bash
# 1. Edit the declarative schema (.dqls), e.g. add a member to an entity.

# 2. Capture the change as a migration (no DB needed).
dormant migration create --name add_todo_priority
#   → writes migrations/0002_add_todo_priority.json (neutral ops + post snapshot + parent hash)
#   → "No schema changes." if nothing changed

# 3. Preview the SQL per provider, without applying (optional).
dormant migration dry-run --output-sql --provider postgres
dormant migration dry-run --output-sql --provider sqlite     # reports any unsupported op for SQLite

# 4. Apply pending migrations to the database.
export DORMANT_DB="Host=localhost;Username=postgres;Password=postgres;Database=app"
dormant migration apply
#   → applies each pending migration in order, in a transaction; records history
#   → "Already up to date." when nothing is pending
#   → destructive migration requires:  dormant migration apply --allow-destructive

# 5. Check state any time.
dormant migration status
#   → up-to-date | pending <ids> | drift (run create) | diverged (rebase)

# 6. Commit the schema change AND the new migration artifact together.
```

## Divergence (git-style)

If someone else added a migration and you pull it, your locally-pending change now forks from an old
head. `create`/`apply` will refuse with a rebase instruction: re-run `dormant migration create` on top of
the updated chain so your migration chains onto the new head.

## What the prototype does / does not do

| Does | Does not (prototype) |
|---|---|
| Deterministic model-vs-snapshot diff | Live-database introspection for the diff |
| Sequential-ordinal, hash-chained artifacts | Timestamp ids; automated divergent-chain merge |
| Additive ops + drops flagged destructive | Data-aware column-type alterations |
| Apply on PostgreSQL (transactional, idempotent) | Apply on SQLite (SQLite is dry-run only) |
| Forward-only | Automatic down-migrations / rollback |
| Dry-run SQL preview per provider | Interactive rename/ambiguity prompts |

## Where to look (after implementation)

| Thing | Location |
|---|---|
| Neutral snapshot + op types | `src/Dormant.Abstractions/Migrations/` |
| Diff, runtime DDL render, runner, history | `src/Dormant.Migrations/` |
| Generator snapshot emitter | `src/Dormant.SourceGeneration/Schema/SchemaSnapshotEmitter.cs` |
| CLI | `src/Dormant.Tool/Program.cs` |
| Migration artifacts | `<consumer>/migrations/*.json` |
| End-to-end tests | `tests/Dormant.Migrations.FunctionalTests/` |
```

## Verification

- Generator determinism: re-running the build on the same schema yields a byte-identical snapshot.
- `dotnet test --solution Dormant.slnx` (Docker up) runs the diff unit tests + the PG functional suite
  (create → apply → status → divergence → dry-run).

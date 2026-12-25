# Contract: Migration CLI Commands

The `dormant` tool (`Dormant.Tool`, `PackAsTool`, command `dormant`) exposes the migration workflow. Each
command is a thin front-end over the programmatic `MigrationRunner` API in `Dormant.Migrations` (which
the functional tests drive directly). The tool resolves the current model snapshot from the loaded
consumer assembly's `ISchemaSnapshotProvider` registry, and the database connection from `--connection`
or the `DORMANT_DB` environment variable.

## `dormant migration create [--name <name>]`

- **Purpose**: Capture the change between the current model snapshot and the last migration's
  `PostSnapshot` as a new migration artifact.
- **Behavior**:
  - No change since head → print "No schema changes." and write nothing (FR-006).
  - Diverged chain (head hash ≠ fork point) → refuse; print rebase instructions (FR-004, SC-005).
  - Otherwise → write `migrations/<nextOrdinal>_<slug(name)>.json` with ops, post snapshot, parent hash,
    content hash; mark `IsDestructive` if any op is destructive; report which ops were generated and any
    `UnsupportedChange` items that need manual handling.
- **Exit codes**: `0` created or no-op; non-zero on divergence/corruption.

## `dormant migration apply [--allow-destructive] [--connection <cs>]`

- **Purpose**: Bring the target database up to the latest migration.
- **Behavior**:
  - Initialize the history table if absent (FR-017).
  - Compute pending = chain − applied (by id+hash from the history table).
  - Up to date → "Already up to date.", apply nothing (FR-008, SC-003).
  - Divergence (unknown applied id, hash mismatch on an applied migration, DB ahead of chain) → refuse +
    report (FR-010, edge cases).
  - A pending destructive migration without `--allow-destructive` → stop before applying it; instruct the
    operator (FR-011, SC-006).
  - Apply each pending migration's rendered DDL **in order, each in a transaction**; on failure roll back
    that migration and stop without recording it (FR-009).
  - Record `(id, name, contentHash, appliedAt)` per applied migration.
- **Exit codes**: `0` applied/up-to-date; non-zero on divergence, blocked-destructive, or apply failure.

## `dormant migration status [--connection <cs>]`

- **Purpose**: Report the current state.
- **Does not wait** for an `apply` that runs: where the history table exists, it is read without the schema lock, and
  a migration that is being applied is still `pending`.
- **Output** (one classification, plus details):
  - `up-to-date` — applied == chain and no drift.
  - `pending` — lists pending migration ids/names (FR-012).
  - `drift` — current snapshot ≠ head.PostSnapshot; suggests `migration create`.
  - `diverged` — local-chain vs DB-history inconsistency; shows the head hashes involved.
- **Exit codes**: `0` for up-to-date/pending/drift (informational); non-zero optional for diverged.

## `dormant migration dry-run [--migration <id>] --output-sql --provider <postgres|sqlite>`

- **Purpose**: Render a migration's neutral operations to SQL for a chosen provider and print them
  **without touching any database** (FR-012a, SC-009).
- **Behavior**:
  - Default target = latest migration (or `--migration <id>`).
  - Render each operation via the runtime DDL renderer for `--provider`.
  - For a provider whose dialect cannot express an operation (e.g. SQLite drop-constraint), print the
    operation as **unsupported for that provider** rather than emitting invalid SQL (edge case).
  - No connection required; zero side effects.
- **Exit codes**: `0` always (informational), non-zero only on bad arguments.

## Cross-cutting

- **Connection**: `--connection` overrides `DORMANT_DB`; apply/status require it, create/dry-run do not.
- **Determinism**: `create` output is byte-identical across machines for the same change (SC-007).
- **No interactive prompts** in this prototype (rename/ambiguity detection is out of scope); ambiguous
  changes surface as `UnsupportedChange` text for manual handling.

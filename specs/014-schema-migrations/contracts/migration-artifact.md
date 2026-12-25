# Contract: Migration Artifact + History Table

## On-disk artifact

- **Location**: `migrations/` under the consumer's schema directory (next to `.dqls`), version-controlled.
- **File name**: `<id>_<slug(name)>.json`, where `<id>` is the zero-padded sequential ordinal (`0001`).
- **Format**: deterministic JSON (stable key order; no whitespace/time/machine variance). Illustrative:

```jsonc
{
  "schemaVersion": 1,
  "id": "0002",
  "name": "add_todo_priority",
  "parentHash": "sha256:<contentHash of 0001>",
  "contentHash": "sha256:<hash over canonical(id,name,parentHash,operations,postSnapshot)>",
  "isDestructive": false,
  "operations": [
    { "op": "addColumn", "table": { "schema": "todo", "name": "todo" },
      "column": { "name": "priority", "dslType": "Int", "notNull": true, "primaryKey": false, "default": "0" } }
  ],
  "postSnapshot": { "schemaVersion": 1, "schemas": ["todo"], "tables": [ /* full state after this migration */ ] }
}
```

- **Members**: each column of `postSnapshot`, and of `createTable` and `addColumn` in `operations`, says the `member` it
  holds. It is left out when unknown, so an artifact written before it keeps its `contentHash`. A tool from before it
  drops the field when it recomputes the hash of a newer artifact, and reports it as edited.
- **Entities**: each table of `postSnapshot`, and of `createTable` in `operations`, says the `entity` it holds, as
  `module.Entity`. It is left out when unknown, with the same consequences as `member`.
- **SQLite check text**: a `Check` of `postSnapshot` or of an operation may say `SqliteCheckSql`, what SQLite reads in place
  of `CheckSql` where rewriting that cannot give it (a computed whole number compared with a `Decimal` or a `Float`). It is
  left out when unneeded, with the same consequences as `member`. The differ does not compare it, so that it never drops
  and adds a constraint on PostgreSQL; an artifact written before it keeps the SQLite preview it had.
- **Hashing**: `contentHash = sha256(canonicalJson(id, name, parentHash, operations, postSnapshot))`.
  `parentHash` = the previous migration's `contentHash` (root sentinel for `0001`). `appliedAt` is NEVER
  part of the artifact or its hash (it lives only in the DB history) — preserves determinism (SC-007).
- **Immutability**: artifacts are append-only; editing one changes its `contentHash`, which (a) breaks the
  chain link for the next migration and (b) mismatches the DB history record → detected (FR-005, SC-008).
- **Chain**: the ordered set of artifacts; head = highest ordinal. `parentHash` linkage MUST be
  contiguous; a break signals corruption/tampering and blocks create/apply.

## Divergence / rebase semantics

- At `create`/`apply`, the tool recomputes the head from disk. If the pending change's fork point hash
  ≠ the current head `contentHash` (a migration was inserted by someone else), the operation is refused
  with a **rebase** instruction: regenerate the pending migration on top of the new head (re-run `create`
  after pulling). Automated merge of divergent chains is out of scope for the prototype.

## History table (target database, tool-managed)

- **Name**: `goodb_migration_history` (created `IF NOT EXISTS` on first use — FR-017).
- **Columns**: `id` (text, PK), `name` (text), `content_hash` (text), `applied_at` (timestamptz default
  now).
- **Semantics**: one row per applied migration. The applied set = rows; pending = chain − applied (by id).
- **Divergence checks** (apply/status):
  - an `id` in history not present in the local chain → DB ahead / foreign history;
  - an `id` present in both but with differing `content_hash` → migration edited after apply;
  - either → refuse + report (FR-010).
- **Recording**: a migration is recorded only after its DDL transaction commits (FR-009); a failed apply
  leaves no row.

## Operation → DDL rendering (runtime, per dialect)

- Each `MigrationOperation` renders via `IMigrationDdlRenderer` for the session/`--provider` `DialectId`:
  - `CreateSchema` → `CREATE SCHEMA IF NOT EXISTS …` (PostgreSQL); no-op for SQLite (schema folded).
  - `CreateTable` → full `CREATE TABLE …` (reuses neutral column/constraint rendering).
  - `AddColumn` → `ALTER TABLE … ADD COLUMN …`.
  - `DropColumn` → `ALTER TABLE … DROP COLUMN …` (PostgreSQL); SQLite: dry-run reports limited support.
  - `AddConstraint` → `ALTER TABLE … ADD CONSTRAINT …`.
  - `DropConstraint` → `ALTER TABLE … DROP CONSTRAINT …` (PostgreSQL); SQLite: dry-run reports unsupported.
  - `RenameConstraint` → `ALTER TABLE … RENAME CONSTRAINT …`, where the old name exists (PostgreSQL); SQLite: unsupported.
    It renames a primary key that keeps its columns, and a constraint recorded under a name longer than 63 bytes.
  - `isPrimaryKey` on a drop or a rename: PostgreSQL acts on the table's primary key, whatever it is called.
  - `isRepeatedUnique` on a drop: a `unique` that repeats another constraint over the same columns, dropped only where the
    database has a unique constraint of that name that no foreign key depends on. It is not destructive.
  - `isRepeatedUnique` on an addition: a `unique` that repeated another until now, added only where the database has no
    constraint of that name.
  - Both are left out of the artifact when false.
  - Two cases are left to the developer, and only a database migrated before repeated constraints were recognized can
    have them. A repeated `unique` whose name goes to other columns while a foreign key depends on it: PostgreSQL
    refuses the addition because the name exists, and the foreign key has to be made again first. A repeated `unique`
    that leaves the schema by itself: it stays in the database, where it changes nothing but keeps its name.
  - A key that took its name from a repeated `unique` gets its own back in two renames, by way of a temporary name.
  - A `Regex` constraint → `CHECK ("column" ~ 'pattern')` (PostgreSQL); left out on SQLite.
- A primary key of one column is the same constraint whether the snapshot marks it on the column or lists it: moving it
  between a member and its entity is no change.
- Whatever gives a name up (constraint drops, table drops, then renames) comes before whatever takes one, across all
  the tables of a migration. A constraint whose name
  another one takes by rename steps aside under a temporary name first.
- PostgreSQL renders all prototype ops (apply target). SQLite is **dry-run only**; ops it cannot express
  are reported as unsupported-for-provider rather than emitted as invalid SQL.

# Phase 1 Data Model: Schema Migrations

Neutral, serializable types (no provider/dialect specifics). Shapes are illustrative; field names settle
in implementation. All hashed content is canonical (stable order, no time/machine values).

## Schema snapshot (the "model" side of the diff)

- **SchemaSnapshot**
  - `SchemaVersion: int` — format version of the snapshot itself (compatibility surface).
  - `Schemas: IReadOnlyList<string>` — distinct module/DB schema names.
  - `Tables: IReadOnlyList<TableSnapshot>` — ordered (stable) for determinism.
- **TableSnapshot**
  - `Schema: string?` · `Name: string` (resolved DB names)
  - `Columns: IReadOnlyList<ColumnSnapshot>`
  - `Constraints: IReadOnlyList<ConstraintSnapshot>`
  - `Entity: string?` (`module.Entity`; a table that passes to another entity is an unsupported
    change, unless it is a rename; left out when unknown)
- **ColumnSnapshot**
  - `Name: string` · `DslType: string` (neutral DormantQL type, e.g. `String`/`Int`/`Uuid`)
  - `NotNull: bool` · `PrimaryKey: bool` · `Default: string?`
  - `Member: string?` (the member the column holds; a column that passes to another member is an unsupported
    change, unless it is a rename; left out when unknown, as in migrations written before it)
- **ConstraintSnapshot**
  - `Kind: { PrimaryKey, Unique, Check, ForeignKey, Regex }` · `Name: string` (deterministic/pinned)
  - `Columns: IReadOnlyList<string>` (for PK/unique/multi-member) · `CheckSql: string?` (neutral; the pattern of a `Regex`)
  - `SqliteCheckSql: string?` (the one dialect-specific value: the SQLite form of a check that its renderer cannot rewrite
    from `CheckSql`; SQLite is the only other dialect, so it is a property and not a set of variants)

> Mirrors the generator's `ColumnDef`/`ConstraintDef` shape so emission is a direct projection of the
> resolved `SchemaModel`. Hashable to a stable `contentHash`.

## Migration operation IR (the "change" the diff produces)

- **MigrationOperation** (closed set for the prototype; each renders to per-dialect DDL):
  - `CreateSchema(name)`
  - `CreateTable(TableSnapshot)` — full table
  - `DropTable(schema, name)` — **destructive**
  - `AddColumn(table, ColumnSnapshot)`
  - `DropColumn(table, column)` — **destructive**
  - `AddConstraint(table, ConstraintSnapshot)`
  - `DropConstraint(table, constraintName)` — **destructive** (may invalidate data expectations)
  - `RenameConstraint(table, constraintName, newName)`
- An artifact with `RenameConstraint` or `Regex` needs a tool that knows them.
- Each operation exposes `IsDestructive: bool`.
- **Unsupported change**: when the differ sees a change it cannot safely express (e.g. column type
  change), it does NOT emit an operation; it records an `UnsupportedChange(description)` surfaced to the
  developer (not written as an executable op).

## Migration artifact (on disk, version-controlled)

- **Migration**
  - `Id: string` — sequential ordinal, zero-padded (`0001`).
  - `Name: string` — human-readable.
  - `ParentHash: string` — contentHash of the previous migration, or a fixed root sentinel for the first.
  - `ContentHash: string` — hash over canonical(Operations + PostSnapshot) (+ Id, Name, ParentHash).
  - `Operations: IReadOnlyList<MigrationOperation>` — the neutral change.
  - `PostSnapshot: SchemaSnapshot` — the schema state after this migration (the next diff's "before").
  - `IsDestructive: bool` — true if any operation is destructive.
- **File**: `migrations/<Id>_<slug(Name)>.json`, deterministic JSON (stable key order).

## Migration chain

- **MigrationChain** — ordered migrations loaded from the migrations directory.
  - `Head` = highest-ordinal migration (its `ContentHash` is the chain head hash).
  - Validity: each migration's `ParentHash` equals the previous migration's `ContentHash` (linear,
    tamper-evident). A break = corruption/tampering.
  - **Fork point**: the head the working change was authored against. If, at `create`/`apply` time, the
    on-disk head's `ContentHash` differs from what the pending change forked from, the chain has
    **diverged** → rebase required.

## Applied-migration history (in the target database)

- **MigrationRecord** (extends the existing port type)
  - `Id: string` · `Name: string` · `Hash: string` (the applied migration's ContentHash) · `AppliedAt`
- **History table** (`goodb_migration_history`, created `IF NOT EXISTS` on first use): one row per
  applied migration — `id`, `name`, `content_hash`, `applied_at`.
- **Divergence** (apply/status): an applied `id` not present in the local chain, an applied row whose
  `content_hash` ≠ the local migration's `ContentHash` (edited-after-apply), or the DB containing
  migrations beyond the local head (DB ahead) → refuse + report.

## State transitions (status categories)

```text
up-to-date    : applied == chain  AND  current snapshot == head.PostSnapshot
pending       : chain has migrations not in applied (and no divergence)
drift         : current snapshot != head.PostSnapshot (uncaptured schema change → run create)
diverged      : local chain head hash != fork point  OR  DB history inconsistent with local chain
```

## Validation rules (→ requirements)

- Sequential ordinal ids are gap-free and ordered (FR-002).
- `ParentHash` chaining is enforced; a mismatch blocks create/apply with a rebase instruction (FR-003/004,
  SC-005).
- Drops are flagged destructive at create and gated at apply (FR-011, SC-006).
- Apply is transactional per migration and idempotent overall (FR-007/008/009, SC-003).
- Applying the full chain to a fresh DB == from-scratch full-schema create (FR-013, SC-002).
- Same schema change → byte-identical artifact (FR-016, SC-007): canonical JSON, ordinal id, no
  time/machine values inside hashed content (`AppliedAt` lives only in the DB history, never in the
  artifact hash).

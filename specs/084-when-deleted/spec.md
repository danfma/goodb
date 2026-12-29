# Feature Specification: `@when_deleted(delete | null)` on a reference

**Feature Branch**: `feat/when-deleted`

**Created**: 2026-12-28

**Status**: Approved syntax

**Amends**: [024](../024-foreign-keys/spec.md) FR-003 (which fixed every foreign key delete rule to `NO ACTION` and disallowed choosing `ON DELETE`).

## Context

Foreign keys in Goodb previously used the database default (`NO ACTION`), refusing the deletion of any referenced row. Deleting an aggregate root or removing an optional link required manually deleting or updating every dependent table first.

```goql
entity Contract {
  account: Account @when_deleted(delete);   # the account goes, its contracts go
  lead: Lead? @when_deleted(null);          # the lead goes, the contract stays with no lead
}
```

`@when_deleted(delete)` emits `ON DELETE CASCADE` on the foreign key; `@when_deleted(null)` emits `ON DELETE SET NULL`. Without `@when_deleted`, nothing changes: `NO ACTION` (no `ON DELETE` clause), producing byte-for-byte identical SQL.

## Requirements

### Placement and arguments

- **FR-001**: `@when_deleted` MUST only be allowed on a to-one reference to an entity that produces a foreign key: inside a concrete `entity`, an `abstract entity`, or a `trait`, and referencing a concrete `entity` or an `external entity`.
  - Placing `@when_deleted` on a value property, collection (`Set`/`List`/`Bag`/`Map`), value collection, `entity`, `abstract entity`, `trait`, `scalar`, `module`, `alias`, `extension`, `session`, `function`, or `record` MUST be an error (`ORM036` / `ORM595`).
  - Placing `@when_deleted` on a reference declared inside an `external entity` MUST be an error (`ORM595`): Goodb does not create, alter, or manage an external entity's table or foreign keys.
  - `@when_deleted` takes no database prefix (`@postgres::when_deleted` and `@sqlite::when_deleted` are refused) and cannot be repeated on the same member (`ORM107`).
- **FR-002**: `@when_deleted` MUST take exactly one positional unquoted word: `delete` or `null`. Any other word, quoted literal, named argument, missing argument, or extra argument MUST be an error (`ORM595`).

### `null` rules

- **FR-003**: `@when_deleted(null)` MUST require an optional reference (`Target?` or `Target(…)?`), and none of the reference's own columns may be part of the entity's primary key (`ORM596`).
- **FR-004**: For a reference that shares columns of its owner (`Lead(tenant_id: tenant_id)?`):
  - `@when_deleted(delete)` emits `ON DELETE CASCADE` on both PostgreSQL and SQLite with no restriction.
  - `@when_deleted(null)` nulls only the reference's own columns, emitting `ON DELETE SET NULL ("lead_id", …)` (PostgreSQL 15+). Because SQLite has no column-scoped `SET NULL`, it MUST be an error (`ORM597`) unless the project targets PostgreSQL alone (`<GoodbDatabase>PostgreSql</GoodbDatabase>`, [077](../077-postgres-only/spec.md)). It is told only of a reference that `ORM596` has nothing against, by a concrete entity.
  - A non-shared optional reference (including a reference to a composite primary key) emits plain `ON DELETE SET NULL` on both databases. For a composite key, all own columns become `NULL` together, satisfying the all-or-none check constraint.
- **FR-005**: When declared in an `abstract entity` or `trait`, `@when_deleted` is inherited by every concrete entity that extends it, and semantic rules (`ORM596`, `ORM597`) are checked on each concrete entity (reported once per cause at the declaration).

### Migrations

- **FR-006**: Migrations (`.goml`) accept `@when_deleted(delete | null)` on references in `create entity`, `add`, `alter`, and `restore`.
  - `migration create` compares the delete rule of each reference and writes `alter entity E { alter ref: Target … @when_deleted(…); }` (or restates without `@when_deleted` when reverting to default). Changing a delete rule drops no data by itself and MUST NOT require `--allow-destructive`.
  - On PostgreSQL (`apply` and `script`), a changed rule drops the foreign key and adds it again with the new rule (wrapping forced-RLS tables in `NO FORCE`/`FORCE` as usual). Adding the key validates all existing rows under `SHARE ROW EXCLUSIVE` on both tables (following `ACCESS EXCLUSIVE` from `DROP CONSTRAINT` until transaction commit); the guide documents this lock behavior and the `declare` / `NOT VALID` alternative for large tables.
  - On SQLite (`apply` and `script`):
    - Creating a table includes `ON DELETE CASCADE` / `ON DELETE SET NULL` in `CREATE TABLE`.
    - Adding a single-column reference with `@when_deleted` runs in place via `ALTER TABLE … ADD COLUMN … CONSTRAINT … REFERENCES … ON DELETE …` (scriptable).
    - Changing the rule on an existing reference requires a table rebuild (`apply` runs with `PRAGMA foreign_keys = OFF`, losing no child rows; `script` refuses the rebuild with `ORM243`).
    - Rebuilding a parent table whose child references it with `ON DELETE CASCADE` MUST lose no child rows.
  - A migration declaring `@when_deleted(null)` on a shared-part reference replays under `TargetDatabase.PostgreSql` ([077](../077-postgres-only/spec.md)) and is refused when applied to or scripted for SQLite.

### Catalog inspection (`status`, `apply`, `baseline`)

- **FR-007**:
  - Where the schema declares a delete rule (`@when_deleted(delete)`, `@when_deleted(null)`, or a collection table's `ON DELETE CASCADE`) and the database's foreign key has a different delete rule, a different `SET NULL` column list on PostgreSQL, or is missing:
    - `status` MUST report `Standing.Diverged` with `ORM598`.
    - `baseline` and `apply` MUST list it in their notes without refusing.
  - Where the schema declares no delete rule (`NO ACTION`) and the database has a non-default delete rule (such as an adopted database with `ON DELETE CASCADE`):
    - `status` MUST emit a remark in `Warnings` at most, NEVER a failure or divergence (`Standing.UpToDate`).
    - `baseline` MUST succeed with a remark.
  - When an adopted database with `ON DELETE CASCADE` later adds `@when_deleted(delete)` to its schema and runs `create` + `apply`, both PostgreSQL and SQLite MUST apply cleanly without losing rows, and `status` afterwards MUST be `UpToDate` with no warning or divergence.

### Database-level behavior (for the guide, each proved)

- **FR-008**: Each of the following database behaviors MUST be proved on real PostgreSQL and SQLite databases and documented in the schema guide:
  1. **Policies do not hold it**: on PostgreSQL, `ON DELETE CASCADE` and `ON DELETE SET NULL` bypass `@postgres::policy` (including `force: true`), deleting or nulling rows hidden from the current session.
  2. **A counted `@concurrency` member does not count**: `ON DELETE SET NULL` updates referencing rows without incrementing `@concurrency`.
  3. **Row count of `delete`**: a `delete` mutation returns only the rows deleted from its own table, not cascaded or nulled children.
  4. **Triggers run**: database `AFTER DELETE` / `AFTER UPDATE` triggers on referencing tables fire when rows are cascaded or nulled.
  5. **Index matters for speed**: without `@index` over the referencing columns, parent deletes scan the child table; with `@index`, the database uses the index.
  6. **Migration `delete` data statements on SQLite**: SQLite migrations run with `PRAGMA foreign_keys = OFF`, so a `.goml` `delete` data statement does not trigger `ON DELETE CASCADE` or `ON DELETE SET NULL` and the pre-commit `PRAGMA foreign_key_check` refuses orphaned children (`ORM244`); PostgreSQL runs `ON DELETE` actions during migration `delete` statements as usual.

### Tooling and documentation

- **FR-009**:
  - Both Tree-sitter grammars (`goodbql`, `goml`) and both TextMate grammars recognize and highlight `@when_deleted(delete)` and `@when_deleted(null)`.
  - Completion offers `@when_deleted($0)` on to-one references, and offers `delete` and `null` inside `@when_deleted(…)`.
  - Hover shows the SQL delete action on the reference member and explains `@when_deleted` when hovering the annotation.
  - Documentation updated: `docs/guides/goodbql-schema.md`, `docs/guides/existing-databases.md`, `llms.txt`, `tooling/RELEASES.md`, and `CLAUDE.md`.

## Diagnostics

| Code | Severity | Meaning |
| --- | --- | --- |
| `ORM595` | Error | Invalid `@when_deleted` argument or target (must be `delete` or `null` on a managed to-one reference) |
| `ORM596` | Error | `@when_deleted(null)` requires an optional reference with none of its own columns in the primary key |
| `ORM597` | Error | `@when_deleted(null)` on a reference with shared parts requires `<GoodbDatabase>PostgreSql</GoodbDatabase>` (PostgreSQL 15+) |
| `ORM598` | Error | Foreign key delete rule in the database differs from the schema (`status` divergence) |

## To prove

On PostgreSQL and SQLite:
- Both rules (`@when_deleted(delete)` and `@when_deleted(null)`), and unchanged default (`NO ACTION`).
- A chain of three tables (e.g. `Account` <- `Contract` <- `Invoice` / `Note`).
- A tree over itself (self-referencing entity with `delete` and with `null`).
- A reference to a composite primary key (several parts), with both `delete` and `null`.
- A reference with a shared part: `delete` on both databases; `null` (`SET NULL (col)`) on PostgreSQL with `<GoodbDatabase>PostgreSql</GoodbDatabase>` (and `ORM597` without it).
- A reference in a `@unique` key, with both `delete` and `null` (multiple rows becoming `NULL`).
- A SQLite rebuild (both rebuilding the parent table and rebuilding the child table to change the rule) losing no child row.
- A database adopted with `ON DELETE CASCADE` before and after the schema declares `@when_deleted(delete)`, plus mismatch detection in `status` (`ORM598`).
- All six database-level behaviors in FR-008, plus PostgreSQL lock modes during foreign key recreation.

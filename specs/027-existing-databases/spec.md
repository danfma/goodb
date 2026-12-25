# Feature Specification: Existing Databases

**Feature Branch**: `027-existing-databases`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: "Users may map a schema onto a database whose names they cannot change."

## Context

Goodb derived every table and column name. A database that already exists has its own names, so a schema could not be mapped onto it,
and a migration tool that only knows how to create could not take it over. On SQLite, which has no schemas, the derived name
`{module}_{entity}` was also ambiguous: `C` of module `a_b` and `B_C` of module `a` were both `a_b_c`.

## Requirements

### SQLite table names

- **FR-001**: The SQLite table of an entity without `db` MUST be named `{module}.{entity}`, by the generator and by migrations. A module
  name cannot hold a dot, so the first dot separates the two. PostgreSQL SQL does not change.
- **FR-002**: Two entities that come to one table on SQLite MUST be a build error (`ORM013`). SQLite ignores the case of ASCII letters,
  quoted or not, so names that differ in that alone are one table.
- **FR-003**: `db("…")` MUST be the exact name of the SQLite table, with no module prefix. On PostgreSQL the table stays in the schema
  of its module. References, foreign keys, collections, backlinks and indexes follow the same name.
- **FR-004**: The schema snapshot MUST record that a name came from `db`, on every table and operation that names one. A migration
  written before this feature MUST keep its content hash, and a snapshot that only gains that mark MUST NOT produce a migration.

### Columns of references

- **FR-005**: `annotation column("…")` on a to-one reference MUST name its column exactly, with no `_id` added. Without it the column is
  `<reference>_id`. The C# member (`WriterId`) does not change. The foreign key is `{table}_{column}_fkey`.
- **FR-006**: The annotation on a collection, which has no column, MUST be a build error (`ORM036`). Two members that come to one column,
  ignoring the case of ASCII letters, MUST be a build error (`ORM013`).
- **FR-007**: `constraint unique on (…)` and an entity-level `constraint check (…)` MUST accept a to-one reference, which stands for its
  column. A reference could not be named there before.

### Baseline

- **FR-008**: `migration baseline` MUST record the first migration as applied without running it, on PostgreSQL only. SQLite gets a
  message that says so.
- **FR-009**: It MUST refuse, changing nothing, when the history already has a migration, or when a table or a column of the migration
  does not exist, and name what is missing.
- **FR-010**: It MUST report, without refusing, each constraint of the migration that it does not find by name. It does not compare
  types, and its output says so.
- **FR-011**: After it, `status` and `apply` MUST go on from the second migration.

### Schemas

- **FR-012**: `db("…")` after `module X` MUST name the PostgreSQL schema of the tables of the module, and
  `entity E db("schema", "table")` the schema and table of one entity, both as written. With one name, `db` on an entity
  is the table, in the schema of the module. The C# namespace MUST NOT change.
- **FR-013**: References between entities of different schemas MUST work, foreign keys included.
- **FR-014**: `EnsureCreated` and migrations MUST create a schema that is missing, and MUST NOT fail on `public` for a role
  that may not create schemas.
- **FR-015**: On SQLite a two-part name MUST be its table part alone, and an entity without `db` MUST be
  `{schema of the module}.{entity}`, where the schema is the one that `db` gives the module, if it does.
- **FR-016**: `ORM013` MUST look at the final names on each database: on PostgreSQL the schema and the table.
- **FR-017**: Files of one module that declare entities, or write `db` after `module`, MUST agree on it (`ORM100`).

## Limits

- A SQLite database created by an earlier version has to have its tables renamed by hand; `EnsureCreated` would create empty ones
  beside them.
- A migration written before this feature does not say which names came from `db`, so its SQLite `dry-run` prints the derived ones.
- Writing `db` over the name an entity already had changes nothing on PostgreSQL, so no migration tells a SQLite database to rename.
- The primary key declared on a member has no constraint name, so the baseline does not look for it.
- Values that another tool stored in SQLite in another format (`Decimal`, `Uuid`, dates) are not converted.
- No schema is generated from a database.
- A schema other than `public` that a module names needs the right to create schemas, even when it exists, as module
  schemas already did.
- To a migration, a table that changes schema is one table dropped and another created.

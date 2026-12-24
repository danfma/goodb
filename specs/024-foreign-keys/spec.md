# Feature Specification: Foreign Keys

**Feature Branch**: `024-foreign-keys`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: "Goodb creates the `<reference>_id` column but no `FOREIGN KEY`." The maintainer approved generating the constraint.

## Context

Both databases accepted a reference to a row that does not exist. A shape then dropped the orphan and an entity query returned it, so two
reads of the same data disagreed.

## Requirements

- **FR-001**: Every to-one reference to an entity with a single-column key MUST produce a foreign key, on both databases. The key is one
  member with `constraint primary`, or `constraint primary on (member)` on the entity. An abstract entity has no table and a composite
  key has no single column: references to them produce none.
- **FR-002**: The constraint MUST be named `{table}_{column}_fkey` (for example `article_writer_id_fkey`).
- **FR-003**: The delete rule is the default of the databases (no action): deleting a referenced row fails. `on delete` cannot be chosen.
- **FR-004**: The `<reference>_id` column MUST have the type of the key it refers to.
- **FR-005**: `EnsureCreated` MUST work whatever the order of the entities, including a reference to the same entity and two entities that
  reference each other. PostgreSQL gets the foreign keys after all tables are created; SQLite declares them in `CREATE TABLE`. It adds
  them only to the tables it creates, as it does with every other constraint.
- **FR-006**: The SQLite provider MUST enforce foreign keys on every connection it opens. A connection string with `Foreign Keys=False`
  MUST be refused.
- **FR-007**: `migration create` MUST add the foreign keys that the last snapshot does not have, as additions. Foreign keys that go away
  MUST be dropped before any table or column is. Migrations written before this feature keep their content hash.
- **FR-008**: `migration apply` MUST add the foreign keys after every table and column of the migration exists. If rows refer to nothing,
  it MUST fail inside the transaction of the migration, change nothing, and name the table, the column and the constraint.
- **FR-009**: SQLite cannot add or drop a constraint of an existing table: `dry-run` reports those operations as unsupported.

## Limits

- PostgreSQL does not index the referencing column, and Goodb does not create the index.
- Two entities whose references to each other are both required cannot be inserted: the constraints are not deferrable.
- `EnsureCreated` does not add foreign keys to a table that exists. On PostgreSQL a migration does; on SQLite the table has to be rebuilt.
- PostgreSQL cuts names to 63 bytes, the constraint name included.
- A member that changes the type of a key, or of a reference to it, is reported by `migration create` and not applied.

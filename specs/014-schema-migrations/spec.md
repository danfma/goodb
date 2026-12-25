# Feature Specification: Schema Migrations

> **Historical record.** The syntax in this feature's documents is the one of its time. `from Entity alias`, `@parameter`, `orderby` and `limit`/`offset` were removed by feature 016, and `.dql`/`.dqls` files are now `.goql`. For today's syntax see the [guides](../../docs/guides/queries-and-mutations.md).

**Feature Branch**: `014-schema-migrations`

**Created**: 2026-06-01

**Status**: Draft

**Input**: User description: "Vamos tentar prototipar uma tool que possa se integrar em nosso projeto e criar um modelo de migração, com uma ideia semelhante àquela do GelData (https://docs.geldata.com/reference/datamodel/migrations)."

## Context

Today Dormant can only create a schema from scratch: the generated initialization applies the full set
of `CREATE TABLE IF NOT EXISTS` statements (`SchemaInitializer.EnsureCreatedAsync`). There is no way to
**evolve** an existing database when the declarative DormantQL schema (`.dqls`) changes — the migration
ports (`IMigrationStore`, `MigrationRecord`) and the command-line tool (`Dormant.Tool`) are placeholders.
The project constitution (Principle IV — First-Class Tooling) requires tooling to "manage database schema
migrations (create, apply, roll back, inspect status)."

This feature prototypes a **migration tool**, integrated into the project, modelled on the
GelData/EdgeDB workflow: the developer edits the declarative schema, runs a command that captures the
change as an ordered, version-controlled **migration**, applies it to the database, and can inspect what
is applied versus pending. Unlike GelData (which diffs against a live server), Dormant computes the
change by diffing the **current DormantQL schema** against a **recorded snapshot** of the schema as of
the last migration — deterministic and aligned with Dormant's build-time philosophy. Migrations form a
**hash-chained, git-style history**: each migration records the version (hash) of the schema state it
forked from, and the tool refuses to create or apply a migration whose fork point no longer matches the
current head, forcing the developer to **rebase/merge** their change first.

## Clarifications

### Session 2026-06-01

- Q: How does `migration create` detect schema changes? → A: Deterministic diff of the **current
  DormantQL schema against a recorded snapshot** from the last migration (no live-DB introspection for
  the diff). The database stores only the applied-migration history.
- Q: Plus a concurrency model? → A: **Git-style hash-chaining.** Each migration records the version
  (hash) of the prior schema state / parent migration it forked from. If the migration head has advanced
  to a different hash than the developer's fork point, creating or applying is blocked until the
  developer rebases/merges their changes onto the new head.
- Q: Rollback strategy? → A: **Forward-only** (GelData-style). To undo a change, edit the schema and
  create a new migration; history is immutable. No automatic down-migrations.
- Q: Prototype breadth? → A: **Core loop** — create (diff → migration), apply (in order), status
  (applied/pending/drift), with a destructive-operation guard. **PostgreSQL-first.** No interactive
  rename/ambiguity detection in this prototype.
- Q: Migration id/name scheme? → A: **Sequential ordinal** (`0001`, `0002`, …) plus a human-readable
  name. Deterministic and reproducible across machines (a timestamp id would break determinism); the
  ordinal also gives the chain an obvious order.
- Q: Which schema changes must the prototype detect and generate? → A: **Additive changes plus
  flagged drops.** Create entity/table, add member/column, add constraint are generated normally; drops
  (remove entity or member) are detected and generated but **marked destructive** (gated at apply).
  Type/constraint *alterations* are best-effort; anything not safely derivable is reported rather than
  guessed.
- Q: How is the migration content represented? → A: A **dialect-neutral operation list (IR)** embedded
  in the artifact, rendered to per-dialect SQL at apply time via the existing per-dialect renderers. A
  **dry-run preview** command (`--output-sql --provider <provider>`) renders and prints the SQL for a
  chosen provider without applying, so the operations stay reviewable.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Create a migration from schema changes (Priority: P1)

A developer changes the declarative DormantQL schema (adds an entity, adds a member, changes a
constraint) and runs the tool's "create migration" command. The tool compares the current schema to the
snapshot recorded by the last migration, derives the change, and writes a new migration artifact: an
ordered, named, immutable file that records the operations to evolve the database, the schema snapshot
after the change, and the hash of the parent it forked from. The developer commits this artifact to
version control alongside the schema change.

**Why this priority**: This is the heart of the feature and the MVP — without change capture there is no
migration model. It delivers value on its own: a developer can record schema evolution as reviewable,
version-controlled artifacts even before automated apply is used in earnest.

**Independent Test**: Starting from a schema with one recorded migration, change the schema, run create,
and verify a new migration artifact is produced that (a) is ordered after the previous one, (b) records
the parent's hash, (c) captures the detected change, and (d) leaves the working tree's schema and the
new snapshot consistent. Running create again with no further schema change produces nothing ("no
changes").

**Acceptance Scenarios**:

1. **Given** a schema with migration history at head H, **When** the developer adds a new entity and runs
   create, **Then** a new migration ordered after H is produced, recording H's hash as its parent and the
   operations needed to add the entity's table.
2. **Given** no change since the last migration, **When** the developer runs create, **Then** the tool
   reports "no schema changes" and writes nothing.
3. **Given** a change that would drop data (remove an entity or member), **When** create runs, **Then**
   the migration is marked as containing a destructive operation so it cannot be applied unnoticed.
4. **Given** the migration head has advanced (someone else added a migration) so the developer's recorded
   fork point no longer matches the current head hash, **When** the developer runs create, **Then** the
   tool refuses and instructs the developer to rebase/merge their pending change onto the new head.

---

### User Story 2 - Apply pending migrations (Priority: P1)

A developer (or CI) runs the tool's "apply" command against a target database. The tool determines which
migrations have not yet been applied (by consulting the migration-history table in the database),
applies each pending migration in order within a transaction, and records each as applied. Re-running
when the database is already current is a safe no-op.

**Why this priority**: Capturing migrations is only useful if they can be applied. Together with US1 this
forms the minimum usable loop: change → create → apply.

**Independent Test**: Against a fresh database, apply all migrations and verify the resulting schema
matches a from-scratch full-schema creation of the same model. Re-run apply and verify it reports
"already up to date" and changes nothing.

**Acceptance Scenarios**:

1. **Given** a database with no migration history and a chain of migrations, **When** apply runs, **Then**
   every migration is applied in order and recorded, and the schema matches the current model.
2. **Given** a database already at the latest migration, **When** apply runs, **Then** nothing is applied
   and the tool reports it is up to date.
3. **Given** a migration that fails partway, **When** apply runs, **Then** that migration's changes are
   rolled back (not partially applied) and it is not recorded as applied.
4. **Given** the database's recorded history diverges from the local migration chain (a hash mismatch on
   an already-applied migration, or an unknown applied migration), **When** apply runs, **Then** the tool
   refuses and reports the divergence rather than applying on top of an inconsistent history.
5. **Given** a pending migration flagged as destructive, **When** apply runs without explicit
   confirmation, **Then** the destructive migration is not applied silently; the developer must
   acknowledge the data-loss risk.

---

### User Story 3 - Inspect migration status (Priority: P2)

A developer runs the tool's "status" command to understand the current state: which migrations are
applied to the target database, which are pending, whether the working schema has changes not yet
captured in a migration ("drift"), and whether the local chain and the database history agree.

**Why this priority**: Status makes the create/apply loop safe and understandable, but the loop functions
without it; hence P2.

**Independent Test**: In each of three set-ups — fully migrated, pending migrations not yet applied, and
schema changed but no migration created — run status and verify it reports the correct category.

**Acceptance Scenarios**:

1. **Given** the database is at the latest migration and the schema is unchanged, **When** status runs,
   **Then** it reports "up to date" with no pending migrations and no drift.
2. **Given** migrations exist that are not applied to the database, **When** status runs, **Then** it
   lists them as pending.
3. **Given** the schema has changed since the last migration, **When** status runs, **Then** it reports
   uncaptured drift and suggests creating a migration.
4. **Given** the database history and local chain diverge, **When** status runs, **Then** it reports the
   divergence and the head hashes involved.

---

### Edge Cases

- An applied migration file is edited after the fact → the tool detects the hash mismatch and reports
  tampering rather than trusting the changed content.
- Two developers branch from the same head and each create a migration → the second to integrate gets a
  fork-point/head hash mismatch and must rebase their migration onto the other's (git-style), keeping the
  chain linear.
- The migration-history table does not yet exist in the target database → the tool creates/initializes it
  on first use.
- A migration is created but its schema snapshot is missing/corrupt → create/status surfaces a clear
  error instead of producing an inconsistent chain.
- Applying to a database that is **ahead** of the local chain (has migrations the developer doesn't have)
  → refuse and report, rather than downgrade.
- A destructive change (drop entity/member, tighten a constraint that existing rows violate) → flagged at
  create time and gated at apply time; the tool never destroys data without explicit acknowledgement.
- A change that is not safely derivable as an operation (e.g. an ambiguous type alteration) → the tool
  reports it for manual handling rather than emitting a wrong or lossy operation.
- A dry-run requested for a provider whose dialect cannot express an operation → the preview reports the
  unsupported operation for that provider rather than emitting invalid SQL.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The tool MUST detect schema changes by computing a deterministic difference between the
  current DormantQL schema and a recorded snapshot of the schema as of the last migration (no live
  database introspection is required to compute the diff).
- **FR-002**: The tool MUST produce, for a detected change, a migration artifact that is ordered after
  the previous migration via a **sequential ordinal identifier** (`0001`, `0002`, …) plus a
  human-readable name, records the operations to evolve the database as a **dialect-neutral operation
  list**, and embeds a snapshot of the post-change schema.
- **FR-002a**: The detectable/generatable change set for this prototype MUST include additive changes —
  create entity (table), add member (column), add constraint — generated normally; and **drops** (remove
  entity or member), generated but flagged destructive (see FR-011). Type/constraint **alterations** are
  best-effort: when a change is not safely derivable, the tool MUST report it clearly instead of emitting
  an incorrect operation.
- **FR-002b**: The migration's operations MUST be stored dialect-neutrally and rendered to provider SQL
  at apply time via the existing per-dialect rendering boundary (not stored as one provider's SQL text).
- **FR-003**: Each migration MUST record the version (hash) of the parent state/migration it forked from,
  forming a hash-chained linear history (a git-style chain).
- **FR-004**: The tool MUST refuse to create or apply a migration when the developer's fork point hash
  does not match the current migration head, and MUST instruct the developer to rebase/merge their change
  onto the new head.
- **FR-005**: Migration artifacts MUST be immutable and version-controllable (committed alongside the
  schema change); editing an applied migration MUST be detectable via its recorded hash.
- **FR-006**: Running create with no schema change MUST report "no changes" and write no artifact.
- **FR-007**: The tool MUST apply pending migrations to a target database in chain order, each within a
  transaction, recording each applied migration in a migration-history table it manages in that database.
- **FR-008**: Apply MUST be idempotent: when the database is already at the latest migration, it MUST make
  no changes and report "up to date".
- **FR-009**: If a migration fails during apply, its changes MUST be rolled back (not partially applied)
  and it MUST NOT be recorded as applied.
- **FR-010**: The tool MUST detect and refuse to proceed when the database's recorded history diverges
  from the local chain (unknown applied migration, hash mismatch on an applied migration, or database
  ahead of local chain), reporting the divergence.
- **FR-011**: The tool MUST identify migrations that contain destructive operations (operations that can
  lose data) at create time, and MUST NOT apply them without explicit developer acknowledgement.
- **FR-012**: The tool MUST report migration status: applied migrations, pending migrations, uncaptured
  schema drift, and any divergence between the local chain and the database history.
- **FR-012a**: The tool MUST provide a **dry-run preview** that renders a migration's neutral operations
  to SQL for a chosen provider (`--output-sql --provider <provider>`) and prints them **without
  applying** anything to a database, so the developer can review the exact statements per provider.
- **FR-013**: Applying the full migration chain to a fresh database MUST produce a schema equivalent to a
  from-scratch full-schema creation of the same model (the migration path and the create-from-scratch
  path converge).
- **FR-014**: The migration commands MUST be exposed through the project's existing command-line tool and
  be runnable via a single documented entry point.
- **FR-015**: The tool MUST target PostgreSQL for this prototype; the design MUST NOT preclude adding
  other providers later (the provider/dialect boundary is respected).
- **FR-016**: The same schema change MUST always yield the same migration content (deterministic), so
  migrations are reviewable and reproducible across machines.
- **FR-017**: The tool MUST initialize its migration-history bookkeeping in the target database on first
  use if it is absent.

### Key Entities *(include if feature involves data)*

- **Migration**: An ordered, immutable unit of schema evolution. Carries a **sequential ordinal id** and
  a human-readable name, the parent fork-point hash, its own content/version hash, a **dialect-neutral
  operation list** to evolve the database, and a snapshot of the post-change schema. May be flagged as
  destructive (contains a drop or other data-loss operation).
- **Schema snapshot**: A captured representation of the declarative DormantQL schema at a point in the
  chain, used as the "before" side of the next diff and to detect drift. Hashable for chaining.
- **Migration chain (history)**: The linear, hash-chained sequence of migrations under version control;
  its latest entry is the head.
- **Applied-migration record**: A row in the target database's migration-history table identifying a
  migration that has been applied (id + hash), used to compute pending vs applied and to detect
  divergence. (Builds on the existing `IMigrationStore` / `MigrationRecord` ports.)
- **Migration tool (CLI)**: The integrated command-line surface exposing create, apply, and status.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A developer can capture a schema change as a committed migration with a single command, and
  re-running with no change produces nothing.
- **SC-002**: Applying the full migration chain to a fresh PostgreSQL database yields a schema that
  matches a from-scratch full-schema creation of the same model in 100% of the exercised cases.
- **SC-003**: Re-running apply on an up-to-date database makes zero changes and reports "up to date".
- **SC-004**: Status correctly classifies each of: up-to-date, pending-migrations, and uncaptured-drift,
  in 100% of the exercised set-ups.
- **SC-005**: When the migration head has advanced beyond the developer's fork point, the tool blocks
  create/apply and directs a rebase in 100% of divergence cases (no silent apply on a mismatched chain).
- **SC-006**: A destructive change is never applied without explicit acknowledgement (0 silent data-loss
  applies in the exercised cases).
- **SC-007**: The same schema change produces byte-identical migration content across machines/runs
  (deterministic) — the sequential ordinal id and neutral operations contain no machine- or
  time-dependent values.
- **SC-009**: The dry-run preview renders a migration's operations to valid SQL for the requested
  provider and applies nothing to any database (0 side effects).
- **SC-008**: Editing an already-applied migration is detected as a hash mismatch rather than silently
  trusted.

## Assumptions

- "Prototype" means the **core create/apply/status loop** with the git-style chaining and destructive
  guard, targeting **PostgreSQL** first. Interactive rename/ambiguity prompts (GelData's question flow)
  and automatic down-migrations are **out of scope** for this prototype.
- The diff is **model-to-model** (current DormantQL schema vs recorded snapshot), not live-database
  introspection; the database is consulted only for the applied-migration history (and, at apply time,
  to enforce the changes). Detecting drift between the database and the model beyond the recorded history
  is out of scope for the prototype.
- Migrations are **forward-only**; reverting is done by authoring a new migration. The existing
  `IMigrationStore.RevertAsync` port may remain unused by this prototype.
- The migration content is derived from the same build-time schema knowledge Dormant already uses to
  generate DDL; producing the "before" snapshot is part of this feature (the generator/tooling captures
  it). Operations are stored **dialect-neutral** and rendered to provider SQL through the existing
  per-dialect rendering boundary; exact artifact file format, naming, and storage location are planning
  details (the id is a sequential ordinal).
- The dry-run preview targets any provider whose dialect renderer exists (PostgreSQL now; SQLite already
  present in the codebase), even though apply is exercised on PostgreSQL for this prototype.
- Migration artifacts live in the repository under version control next to the schema; the developer
  commits schema change + migration together, mirroring GelData's `dbschema/migrations` convention.
- The tool runs as part of `Dormant.Tool` and uses the existing provider to execute DDL and read/write
  the migration-history table; it requires a reachable PostgreSQL database for apply/status (Docker in
  local/CI, per existing convention).
- Concurrency reconciliation ("rebase/merge") means the developer regenerates their pending migration on
  top of the new head; the tool detects the need and reports it, but a fully automated merge of divergent
  migrations is out of scope for the prototype.

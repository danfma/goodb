# Phase 0 Research: Schema Migrations

Grounded in the existing codebase (generator IR/renderers, migration ports, Tool) and the GelData model.
No open NEEDS CLARIFICATION remain after `/speckit-specify` + `/speckit-clarify`.

## D1 — Where the current schema snapshot comes from (generator-emitted registry)

- **Decision**: The generator emits the resolved `SchemaModel` as a **dialect-neutral
  `SchemaSnapshot`** and registers it at module init via `[ModuleInitializer]`, exactly like
  `EntityBindings.Register<T>()`. A runtime `ISchemaSnapshotProvider` registry exposes the current
  model's snapshot to the tool with **zero reflection**.
- **Rationale**: The full structured schema (`EntityModel`/`PropertyModel`/`ConstraintModel`) exists only
  in the `netstandard2.0` generator; the runtime only had pre-rendered DDL strings on `IEntityBinding`.
  Emitting a neutral snapshot reuses the proven registry pattern and keeps the model-to-model diff
  deterministic and reflection-free (Principle V).
- **Alternatives rejected**: Runtime introspection of `IEntityBinding.CreateTableSql` strings (would
  require parsing SQL back into structure — fragile); live-database introspection (excluded by the spec).

## D2 — Snapshot/op types live in Abstractions; engine in a new Dormant.Migrations

- **Decision**: `SchemaSnapshot`, `MigrationOperation`, `ISchemaSnapshotProvider` go in
  `Dormant.Abstractions.Migrations` (stable kernel, referenced by both generator and engine). The engine
  (`SchemaDiffer`, runtime DDL renderer, artifact/chain, history store, `MigrationRunner`) is a new
  `Dormant.Migrations` library. `Dormant.Tool` is a thin CLI over `MigrationRunner`.
- **Rationale**: Feature-first layout; contracts in the kernel, engine + dev-tooling deps isolated.
  Keeps `Core`/`Abstractions` dependency-light (no ConsoleAppFramework/STJ leakage into the kernel).
- **Alternatives rejected**: Putting everything in `Core` (drags tooling/serialization into the engine);
  putting contracts in `Dormant.Migrations` (generator would depend on the engine just for types).

## D3 — Runtime per-dialect DDL rendering for operations (net-new)

- **Decision**: A runtime `IMigrationDdlRenderer` keyed by `DialectId`, with `PostgreSqlMigrationDdl`
  (full, used for apply + dry-run) and `SqliteMigrationDdl` (dry-run/best-effort). Renders the prototype
  op set: create/drop table, add/drop column, add/drop constraint, create schema. Reuses the neutral
  DormantQL→SQL type map and identifier-quoting rules (shared helpers).
- **Rationale**: The existing `Ir/Dialects` renderers are in the analyzer assembly (netstandard2.0) and
  unreachable at runtime; ops are computed at tool-run time, so rendering must be runtime-available.
- **Alternatives rejected**: Reusing analyzer renderers at runtime (impossible without Roslyn at runtime);
  storing pre-rendered SQL in the artifact (the clarified decision stores neutral ops; SQL is produced on
  demand, incl. dry-run per provider). Full dialect-mapping extraction into a shared lib is deferred.
- **Note**: PostgreSQL supports `ALTER TABLE … ADD/DROP COLUMN`, `ADD/DROP CONSTRAINT` directly. SQLite's
  `ALTER TABLE` is limited (no drop-constraint, limited drop-column) — for the prototype SQLite is
  **dry-run only**; unsupported ops are reported in the preview rather than emitted (FR-012a edge case).

## D4 — Diff scope and operation set

- **Decision**: `SchemaDiffer` compares two `SchemaSnapshot`s and emits, for the prototype:
  `CreateTable`, `DropTable` (destructive), `AddColumn`, `DropColumn` (destructive), `AddConstraint`,
  `DropConstraint`. Additive ops are emitted normally; drops are emitted **flagged destructive**.
  Column/constraint **alterations** that are not safely derivable (e.g. type change) are reported as
  "unsupported change — handle manually" rather than guessed.
- **Rationale**: Matches the clarified "additive + flagged drops, alters best-effort" scope; keeps the
  prototype tractable while covering the common evolution path. Drops are still generated so the chain
  stays complete, but gated at apply.
- **Alternatives rejected**: Full data-aware alters (heavy); additive-only (too limiting).

## D5 — Migration identity, hashing, and the git-style chain

- **Decision**: Each migration has a **sequential ordinal id** (`0001`, `0002`, …) + a human-readable
  name. The artifact records: id, name, **parentHash** (the content hash of the previous migration, or a
  sentinel for the first), its own **contentHash** (over the canonical-JSON ops + post snapshot), the
  neutral ops, and the post-change `SchemaSnapshot`. The chain is the ordered set of artifacts; the head
  is the highest ordinal. A migration's `parentHash` must equal the head's `contentHash`.
- **Divergence/rebase**: `create` and `apply` compute the local head and compare hashes. If a developer's
  pending change was authored against a parent whose hash no longer equals the current head's contentHash
  (someone inserted a migration), the tool refuses and instructs a **rebase** — regenerate the pending
  migration on top of the new head. Editing an already-applied migration changes its contentHash → the
  history table's recorded hash mismatches → detected (FR-005, SC-008).
- **Rationale**: Sequential ordinal = deterministic + obviously ordered (SC-007); content-hash chaining =
  git-style tamper-evidence and divergence detection without a server.
- **Alternatives rejected**: Timestamp ids (non-deterministic across machines — breaks SC-007);
  hash-only ids (order not human-obvious).

## D6 — Apply, history table, transactions, idempotency, destructive gate

- **Decision**: `apply` reads the applied set from a tool-managed history table via a `DbMigrationStore`
  (`IMigrationStore` impl over `IDbSession`), computes pending = chain − applied, and applies each
  pending migration's rendered DDL **in chain order, each in its own transaction**, recording
  `(id, name, contentHash, appliedAt)` on success. Re-running when applied == chain is a no-op
  ("up to date"). A migration flagged destructive is **not** applied unless an explicit
  acknowledgement flag is passed. History/chain divergence (unknown applied id, hash mismatch, DB ahead)
  aborts with a report.
- **Rationale**: Reuses `IDbSession` Begin/Execute/Commit (exists); mirrors `SchemaInitializer`'s
  transactional apply. Forward-only (no down).
- **History table**: a single table (e.g. `dormant_migration_history`) the tool creates on first use
  (`IF NOT EXISTS`); columns id, name, content_hash, applied_at. Lives in a tool-owned schema or the
  default schema (planning detail).

## D7 — CLI surface (ConsoleAppFramework)

- **Decision**: Add **ConsoleAppFramework** (net-new central package). `Dormant.Tool` exposes
  `dormant migration create [--name <n>]`, `dormant migration apply [--allow-destructive]`,
  `dormant migration status`, and `dormant migration dry-run --output-sql --provider <postgres|sqlite>`.
  The tool resolves the target model snapshot from the loaded consumer assembly's
  `ISchemaSnapshotProvider` registry and the DB connection from a flag/env var.
- **Rationale**: `Dormant.Tool` already sets `PackAsTool` + command `dormant`. ConsoleAppFramework is a
  source-generated, zero-reflection, AOT-friendly CLI framework — it aligns with Dormant's source-gen/AOT
  philosophy (commands become generated dispatch, no runtime reflection) better than System.CommandLine.
  Connection via env var matches the existing sample/test convention.
- **Alternatives rejected**: System.CommandLine (reflection/heavier, less aligned with the source-gen
  ethos); hand-rolled arg parsing (reinvents the wheel).
- **Open (plan detail)**: how the CLI loads the consumer's snapshot (load built assembly vs a thin
  consumer-invoked API). Prototype: a programmatic `MigrationRunner` API the consumer/tests call directly,
  plus the CLI for the assembly-loading path. Functional tests drive the API.

## D8 — Determinism, serialization, AOT posture

- **Decision**: Snapshots/artifacts serialize via **System.Text.Json with a source-generated context**
  (canonical: stable property order, no timestamps inside hashed content). The **generator-emitted
  snapshot + registry is reflection-free and AOT/trim-clean** (smoke-tested in `Dormant.Aot.SmokeTests`).
  The CLI + engine are dev-time and not AOT-published (Npgsql; ConsoleAppFramework itself is AOT-friendly), like the Testcontainers
  test projects.
- **Rationale**: Determinism (SC-007) requires canonical serialization free of machine/time values; STJ
  source-gen keeps the consumer-embedded snapshot trim/AOT-safe.

## D9 — Testing strategy

- **Decision**: (1) Verify snapshot test in `Dormant.SourceGeneration.Tests` — a fixed schema emits a
  byte-identical neutral snapshot (determinism). (2) `Dormant.Migrations.Tests` — unit tests feeding
  snapshot pairs to `SchemaDiffer` and asserting the expected neutral ops (incl. destructive flagging and
  unsupported-alter reporting). (3) `Dormant.Migrations.FunctionalTests` — TUnit + Testcontainers PG:
  create a migration from schema v1→v2, apply to a fresh DB, assert resulting schema + history; re-apply
  is a no-op; from-scratch vs migrated converge (SC-002); destructive gate; divergence/rebase refusal;
  dry-run renders SQL for PG and SQLite without applying.
- **Rationale**: Determinism + diff correctness are unit-testable cheaply; enforcement + apply need a real
  DB (project convention: never mock the provider).

## Open questions

None blocking. Plan-level details (artifact directory layout, history-table schema name, exact CLI
assembly-loading mechanism) are settled during implementation within the contracts below.

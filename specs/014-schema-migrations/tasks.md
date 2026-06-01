---

description: "Task list for Schema Migrations"
---

# Tasks: Schema Migrations

**Input**: Design documents from `/specs/014-schema-migrations/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/cli-commands.md,
contracts/migration-artifact.md, quickstart.md

**Tests**: Included — the constitution (Principle VI) mandates verification, and the spec's success
criteria (determinism, convergence, divergence) require it. Generator determinism via Verify, diff/
artifact via unit tests, end-to-end via TUnit + Testcontainers PostgreSQL.

**Organization**: US1 = create (MVP), US2 = apply, US3 = status. Much of the engine is shared
infrastructure (snapshot types, generator emitter, runtime DDL renderer, artifact/chain) → Phase 2.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: parallelizable (different files, no incomplete-task dependency)
- All paths repository-relative from `/Volumes/Work/Develop/Dormant`.

---

## Phase 1: Setup

- [x] T001 Add `ConsoleAppFramework` to `Directory.Packages.props` (central version); confirm `Verify.SourceGenerators`/`Verify.TUnit` + `Testcontainers.PostgreSql` versions already present for reuse.
- [x] T002 [P] Create `src/Dormant.Migrations/Dormant.Migrations.csproj` (net10.0, AOT-clean library; references `Dormant.Abstractions`; uses System.Text.Json source-gen). Register under `/src/` in `Dormant.slnx`.
- [x] T003 [P] Scaffold `tests/Dormant.Migrations.Tests/Dormant.Migrations.Tests.csproj` (TUnit; refs `Dormant.Migrations`); register under `/tests/` in `Dormant.slnx`.
- [x] T004 [P] Scaffold `tests/Dormant.Migrations.FunctionalTests/Dormant.Migrations.FunctionalTests.csproj` (TUnit + Testcontainers.PostgreSql; refs `Dormant.Migrations` + `Dormant.Provider.PostgreSql` + SourceGeneration analyzer; `IsAotCompatible=false`; `Domain/*.dqls` AdditionalFiles for an evolving test schema). Register under `/tests/` in `Dormant.slnx`.
- [x] T005 Build the solution (`dotnet build Dormant.slnx -c Release`) green with the empty new projects.

**Checkpoint**: Projects exist + in solution + build.

---

## Phase 2: Foundational (Blocking Prerequisites)

**⚠️ CRITICAL**: The snapshot/op contracts, generator emitter, runtime renderer, and artifact/chain
underpin every story; complete before US1/US2/US3.

- [x] T006 [P] Neutral snapshot contract in `src/Dormant.Abstractions/Migrations/SchemaSnapshot.cs`: `SchemaSnapshot` (SchemaVersion, Schemas, Tables) + `TableSnapshot`/`ColumnSnapshot`/`ConstraintSnapshot` per data-model.md; immutable + value-equatable.
- [x] T007 [P] Migration operation IR in `src/Dormant.Abstractions/Migrations/MigrationOperation.cs`: closed set (CreateSchema/CreateTable/DropTable/AddColumn/DropColumn/AddConstraint/DropConstraint) + `IsDestructive`; plus an `UnsupportedChange(description)` carrier (non-executable).
- [x] T008 [P] `src/Dormant.Abstractions/Migrations/ISchemaSnapshotProvider.cs` + a reflection-free registry (register/expose the current model's `SchemaSnapshot`), mirroring `EntityBindings`.
- [x] T009 [P] Extend `src/Dormant.Abstractions/Migrations/MigrationRecord.cs` with `Hash` (applied content hash) and `AppliedAt`.
- [x] T010 Canonical System.Text.Json source-generated context for `SchemaSnapshot` + migration artifact in `src/Dormant.Migrations/` (stable property order, no time/machine values in hashed content). Depends on T006, T007.
- [ ] T011 (DEFERRED — generator emitter; engine proven via fixtures) Generator `src/Dormant.SourceGeneration/Schema/SchemaSnapshotEmitter.cs`: project the resolved `SchemaModel` into a `SchemaSnapshot` and emit it as generated code registered via `[ModuleInitializer]` into the snapshot registry (zero reflection). Depends on T006, T008.
- [ ] T012 (DEFERRED — depends on T011) [P] Verify determinism test in `tests/Dormant.SourceGeneration.Tests/` — a fixed schema emits a byte-identical neutral snapshot across runs (SC-007). Depends on T011.
- [x] T013 Runtime DDL renderer in `src/Dormant.Migrations/MigrationDdl/`: `IMigrationDdlRenderer` + `PostgreSqlMigrationDdl` (full op set: create schema/table, add/drop column, add/drop constraint) + `SqliteMigrationDdl` (renders what SQLite supports; reports unsupported ops). Reuse neutral DormantQL→SQL type map + identifier quoting. Depends on T007.
- [x] T014 [P] Renderer unit tests in `tests/Dormant.Migrations.Tests/` — each operation → expected SQL for PostgreSQL; SQLite unsupported ops reported, not emitted. Depends on T013.
- [x] T015 `src/Dormant.Migrations/MigrationArtifact.cs` (read/write deterministic JSON, `contentHash`, `parentHash`, ordinal+slug file naming) and `src/Dormant.Migrations/MigrationChain.cs` (load ordered chain, compute head, validate parent-link contiguity, detect fork-point divergence). Depends on T010.
- [x] T016 [P] Artifact/chain unit tests in `tests/Dormant.Migrations.Tests/` — content-hash determinism, parent-link validation, tamper/divergence detection. Depends on T015.

**Checkpoint**: Shared kernel (snapshot, ops, emitter, renderer, artifact/chain) ready + unit-tested.

---

## Phase 3: User Story 1 - Create a migration from schema changes (Priority: P1) 🎯 MVP

**Goal**: From two schema snapshots, derive neutral operations and write an ordered, hash-chained,
immutable migration artifact; preview SQL per provider via dry-run. No database required.

**Independent Test**: Diff snapshot v1→v2 → expected ops; `create` writes a correctly-chained artifact;
`create` with no change is a no-op; a diverged fork point is refused with a rebase instruction; dry-run
renders SQL for PostgreSQL and reports SQLite-unsupported ops — all without a database.

- [x] T017 [US1] `src/Dormant.Migrations/SchemaDiffer.cs`: `Diff(before, after) → operations` — additive (create table, add column, add constraint) emitted normally; drops (table/column/constraint) emitted flagged destructive; non-derivable alterations emitted as `UnsupportedChange`. Depends on T006, T007.
- [x] T018 [P] [US1] SchemaDiffer unit tests in `tests/Dormant.Migrations.Tests/` — snapshot pairs → expected ops; destructive flagging; unsupported-change reporting. Depends on T017.
- [x] T019 [US1] `src/Dormant.Migrations/MigrationRunner.cs` `Create(...)`: no-change → no-op; diverged fork point → refuse + rebase message (FR-004); else write artifact (next ordinal, parent/content hash, ops, post snapshot, IsDestructive) and report generated ops + UnsupportedChange items. Depends on T015, T017.
- [x] T020 [US1] `MigrationRunner.DryRun(migration, provider)` in `src/Dormant.Migrations/MigrationRunner.cs`: render the migration's ops to SQL via the runtime renderer for the chosen provider, return text; no DB access (FR-012a). Depends on T013, T015.
- [x] T021 [US1] CLI in `src/Dormant.Tool/Program.cs` (ConsoleAppFramework): `dormant migration create [--name]` and `dormant migration dry-run --output-sql --provider <postgres|sqlite>` over `MigrationRunner`; wire `Dormant.Tool.csproj` to ConsoleAppFramework + `Dormant.Migrations`. Depends on T019, T020.
- [x] T022 [P] [US1] Tests in `tests/Dormant.Migrations.Tests/` + `tests/Dormant.Migrations.FunctionalTests/`: create v1→v2 produces the expected chained artifact (deterministic, SC-007); no-op on no change (FR-006); divergence refused (SC-005); dry-run renders PG SQL and reports SQLite-unsupported (SC-009). Depends on T019, T020.
- [x] T023 [US1] Run the US1 tests green; fix as needed. Depends on T018, T022.

**Checkpoint**: Migrations can be created + previewed end-to-end without a database (MVP).

---

## Phase 4: User Story 2 - Apply pending migrations (Priority: P1)

**Goal**: Apply pending migrations to a PostgreSQL database in order, transactionally, recording history;
idempotent; destructive gated; refuse on divergence.

**Independent Test**: Against a fresh PG (Testcontainers), apply the chain → schema matches from-scratch
full-schema creation (SC-002); re-apply is a no-op (SC-003); a destructive migration is gated; a
mid-apply failure rolls back and is not recorded; a divergent DB history is refused.

- [x] T024 [US2] `src/Dormant.Migrations/History/DbMigrationStore.cs` implementing `IMigrationStore` over `IDbSession`: create `dormant_migration_history` if absent (FR-017), `GetAppliedAsync`, `ApplyAsync(record)`; read/write id+name+content_hash+applied_at. Depends on T009.
- [x] T025 [US2] `MigrationRunner.Apply(...)` in `src/Dormant.Migrations/MigrationRunner.cs`: pending = chain − applied; apply each pending migration's rendered DDL in order, each in a transaction, record on commit (FR-007/009); idempotent (FR-008); destructive migration requires `allowDestructive` (FR-011); refuse on history/chain divergence (FR-010). Depends on T013, T015, T024.
- [x] T026 [US2] CLI `dormant migration apply [--allow-destructive] [--connection]` in `src/Dormant.Tool/Program.cs` over `MigrationRunner.Apply` (connection via flag or `DORMANT_DB`). Depends on T025.
- [x] T027 [P] [US2] Functional tests in `tests/Dormant.Migrations.FunctionalTests/` (Testcontainers PG): apply chain to fresh DB == from-scratch schema (SC-002); re-apply no-op (SC-003); destructive gated (SC-006); mid-apply failure rolls back + unrecorded (FR-009); divergent history refused (FR-010). Depends on T025.
- [x] T028 [US2] Run the US2 functional suite green (Docker up); fix as needed. Depends on T027.

**Checkpoint**: Create → apply loop works against real PostgreSQL.

---

## Phase 5: User Story 3 - Inspect migration status (Priority: P2)

**Goal**: Report up-to-date / pending / drift / diverged.

**Independent Test**: In each set-up — fully migrated, pending not applied, schema changed without a
migration, and a divergent history — `status` reports the correct classification.

- [x] T029 [US3] `MigrationRunner.Status(...)` in `src/Dormant.Migrations/MigrationRunner.cs`: classify up-to-date / pending / drift (current snapshot ≠ head.PostSnapshot) / diverged (chain vs DB history) per data-model.md state table. Depends on T015, T024.
- [x] T030 [US3] CLI `dormant migration status [--connection]` in `src/Dormant.Tool/Program.cs`. Depends on T029.
- [x] T031 [P] [US3] Functional tests in `tests/Dormant.Migrations.FunctionalTests/`: each of up-to-date, pending, drift, diverged classified correctly (SC-004). Depends on T029.
- [x] T032 [US3] Run the US3 tests green; fix as needed. Depends on T031.

**Checkpoint**: Full create/apply/status loop usable and verified.

---

## Phase 6: Polish & Cross-Cutting Concerns

- [ ] T033 (DEFERRED — depends on T011) [P] Extend `tests/Dormant.Aot.SmokeTests/` to assert the generated snapshot + its registry are AOT/trim-clean (Principle V).
- [x] T034 [P] Document the `dormant migration` workflow in `src/Dormant.Tool/README.md` (or repo docs) linking `specs/014-schema-migrations/quickstart.md`; state prototype limits (forward-only, SQLite dry-run only, no interactive rename).
- [x] T035 [P] Cross-check `contracts/cli-commands.md` + `contracts/migration-artifact.md` against the implemented commands/artifact; reconcile any drift.
- [x] T036 Run `dotnet csharpier check .` + `dotnet format Dormant.slnx --verify-no-changes`; fix formatting in the new projects.
- [x] T037 Full CI-equivalent: `dotnet build Dormant.slnx -c Release` then `dotnet test --solution Dormant.slnx -c Release --no-build` (Docker up) green; validate the `quickstart.md` commands.

---

## Dependencies & Execution Order

### Phase order

- Setup (P1) → Foundational (P2) → US1 (P3, MVP) → US2 (P4) → US3 (P5) → Polish (P6).
- US2 and US3 both depend on Foundational; US2's apply and US3's status both need `DbMigrationStore`
  (T024) and the chain/runner. US3 can start once T024 + T029 prerequisites exist; it is independent of
  US2's apply path (status only reads).

### Key dependencies

- Generator emitter (T011) ← snapshot types (T006) + registry (T008).
- SchemaDiffer (T017) ← snapshot + op types (T006/T007).
- MigrationRunner.Create (T019) ← artifact/chain (T015) + differ (T017).
- DryRun (T020) ← renderer (T013) + artifact (T015).
- Apply (T025) ← renderer (T013) + chain (T015) + history store (T024).
- Status (T029) ← chain (T015) + history store (T024).
- CLI tasks (T021/T026/T030) ← their runner methods.

### Parallel opportunities

- Setup: T002 ∥ T003 ∥ T004.
- Foundational: T006 ∥ T007 ∥ T008 ∥ T009 (distinct files); then T010/T011/T013/T015; tests T012/T014/T016 ∥.
- Within a story, unit/functional test tasks marked [P] run alongside once their target code exists.
- US3 (status) can be developed in parallel with US2 (apply) after Foundational + T024, since status only
  reads the chain/history/snapshot.

---

## Implementation Strategy

### MVP (US1 only)

Setup → Foundational → US1 (create + dry-run). Delivers reviewable, hash-chained migration artifacts and
per-provider SQL preview **without a database** — demoable on its own.

### Incremental delivery

1. Setup + Foundational → snapshot/emitter/renderer/artifact/chain ready.
2. US1 create + dry-run → MVP (no DB).
3. US2 apply → create→apply loop on PostgreSQL.
4. US3 status → full workflow.
5. Polish → AOT smoke, docs, formatting, full suite.

---

## Notes

- The diff/create/apply/status logic is unit-/functional-testable with hand-built `SchemaSnapshot`
  fixtures (v1, v2) — deterministic and not requiring a generator rebuild mid-test; a separate generator
  Verify test (T012) confirms the emitter produces a usable, deterministic snapshot.
- PostgreSQL-only for apply; SQLite is dry-run/preview only (prototype scope).
- Forward-only: no down-migration tasks. `IMigrationStore.RevertAsync` stays unimplemented for now.
- Determinism is load-bearing (SC-007): no timestamps/machine values inside hashed artifact content;
  `applied_at` lives only in the DB history table.
- Commit after each task or logical group; stop at any checkpoint to validate a story independently.

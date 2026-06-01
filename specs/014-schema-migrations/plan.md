# Implementation Plan: Schema Migrations

**Branch**: `014-schema-migrations` | **Date**: 2026-06-01 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/014-schema-migrations/spec.md`

## Summary

Prototype a GelData-style migration tool for Dormant. The DormantQL schema is captured at build time as
a **dialect-neutral schema snapshot** (emitted by the generator, registered like `EntityBindings`). A
`migration create` step diffs the current snapshot against the snapshot embedded in the last migration,
produces a **dialect-neutral operation list** (additive ops generated normally; drops generated but
flagged destructive; non-derivable alters reported), and writes an immutable, sequential-ordinal
migration artifact carrying a parent fork-point hash (git-style chain). `migration apply` renders those
ops to per-dialect SQL **at runtime** and executes pending migrations in order within a transaction,
recording each in a migration-history table; it refuses to proceed on a divergent history.
`migration status` reports applied/pending/drift/divergence. A dry-run (`--output-sql --provider`)
renders a migration's ops to SQL for a chosen provider without touching a database. Forward-only;
PostgreSQL-first for apply, with SQLite renderable for dry-run.

## Technical Context

**Language/Version**: C# 14 / .NET 10 (`net10.0`); the source generator stays `netstandard2.0`.

**Primary Dependencies**: existing Dormant `Abstractions`/`Core`/`Provider.PostgreSql`/`SourceGeneration`;
`System.Text.Json` (source-generated context) for snapshot/artifact serialization; **ConsoleAppFramework**
(net-new package) for the CLI — a source-generated, zero-reflection, AOT-friendly command framework that
fits Dormant's source-gen/AOT philosophy. TUnit + Testcontainers.PostgreSql for functional tests; Verify
for generator determinism snapshots.

**Storage**: Migration **artifacts** are version-controlled files under the consumer's schema directory
(e.g. `migrations/0001_<name>.json`). Migration **history** is a table the tool manages in the target
database (PostgreSQL). The diff reads neither — it is model-to-model.

**Testing**: Generator determinism via Verify (same schema → byte-identical snapshot). Diff engine unit
tests (snapshot pairs → expected ops). End-to-end via TUnit against ephemeral PostgreSQL (Testcontainers,
Docker) — create→apply→status→divergence, mirroring `tests/Dormant.Providers.ConformanceTests`.

**Target Platform**: Linux/macOS dev + GitHub `ubuntu-latest` CI (Docker for PG). The `dormant` CLI ships
as a `dotnet tool` (`PackAsTool=true`, command `dormant`).

**Project Type**: A managed library (`Dormant.Migrations`, net-new) + generator emitter additions + a CLI
front-end (`Dormant.Tool`). No web/UI.

**Performance Goals**: N/A — migrations are a dev/deploy-time action, not an app hot path. Determinism and
correctness over speed.

**Constraints**: `TreatWarningsAsErrors=true`; CSharpier + `dotnet format` clean. The generator-emitted
snapshot MUST be AOT/trim-clean and reflection-free (it runs inside AOT consumer apps). The CLI/diff/apply
engine is dev tooling and need not be AOT-published. Migration content MUST be deterministic (no
time/machine-dependent values — sequential ordinal ids, stable JSON).

**Scale/Scope**: One new library, ~6 net-new type clusters (snapshot, op IR, differ, runtime DDL
renderer, artifact store, history store), one generator emitter, one CLI with 3 commands + dry-run. Diff
covers entities/tables, members/columns, and constraints (PK/unique/check) — additive + flagged drops.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Constitution v2.1.0.

- **I. Developer Experience First** — ✅ A first-class migration workflow (create/apply/status/dry-run)
  with reviewable, version-controlled artifacts and git-style divergence handling. Directly improves
  time-to-evolve-schema.
- **II. Interface & Compatibility Stability** — ✅ Additive only: new migration types, a new
  `Dormant.Migrations` API, new CLI commands, and a **new generated artifact** (schema-snapshot registry,
  registered like `EntityBindings`). No existing public API, generated-code contract, or DSL changes.
  MINOR. The snapshot/artifact JSON shape becomes a compatibility surface → versioned with a
  `schemaVersion` field.
- **III. Statically-Known, Safe-by-Default Data Access** — ✅ Unaffected (schema-evolution tooling, not
  query result typing). The destructive-op gate reinforces the project's safety ethos.
- **IV. First-Class Tooling** — ✅ **This feature directly fulfills the principle's mandate**: tooling to
  "manage database schema migrations (create, apply, roll back, inspect status)." Reproducible via the
  documented `dormant` entry point; runs in CI.
- **V. Performance by Default (AOT/trimming)** — ⚠️ The generator-emitted snapshot + its registry MUST be
  reflection-free and AOT/trim-clean (verified by extending `Dormant.Aot.SmokeTests`). ConsoleAppFramework
  is itself source-generated and AOT-friendly (good fit), but the diff/apply engine pulls Npgsql + STJ, so
  the CLI is NOT AOT-published, mirroring the Testcontainers test projects. Recorded in Complexity
  Tracking.
- **VI. Quality & Testing Discipline** — ✅ Verify snapshots for generator determinism; diff unit tests;
  TUnit + Testcontainers end-to-end against a real PostgreSQL; CI-gated.

**Result**: PASS (one documented AOT-scope deviation for the dev-time CLI/engine; the generated snapshot
itself stays AOT-clean).

## Project Structure

### Documentation (this feature)

```text
specs/014-schema-migrations/
├── plan.md              # This file
├── research.md          # Phase 0 output
├── data-model.md        # Phase 1 output (snapshot, op IR, artifact, history)
├── quickstart.md        # Phase 1 output (the dormant migration workflow)
├── contracts/
│   ├── cli-commands.md      # dormant migration create|apply|status + dry-run contract
│   └── migration-artifact.md# the on-disk artifact + history-table contract
├── checklists/requirements.md
└── tasks.md             # /speckit-tasks output (NOT created here)
```

### Source Code (repository root)

```text
src/
├── Dormant.Abstractions/
│   └── Migrations/
│       ├── IMigrationStore.cs            # EXISTS (port) — used by the history store
│       ├── MigrationRecord.cs            # EXISTS — extended with Hash + AppliedAt
│       ├── SchemaSnapshot.cs             # NEW — neutral snapshot (Schemas/Tables/Columns/Constraints)
│       ├── MigrationOperation.cs         # NEW — neutral op IR (CreateTable/DropTable/AddColumn/…)
│       └── ISchemaSnapshotProvider.cs    # NEW — runtime registry of the current model's snapshot
│
├── Dormant.Migrations/                   # NEW runtime library (the engine)
│   ├── SchemaDiffer.cs                   # snapshot(before) × snapshot(after) → operations
│   ├── MigrationDdl/                      # runtime per-dialect DDL rendering for operations
│   │   ├── IMigrationDdlRenderer.cs
│   │   ├── PostgreSqlMigrationDdl.cs      # full (apply + dry-run)
│   │   └── SqliteMigrationDdl.cs          # render for dry-run (best-effort)
│   ├── MigrationArtifact.cs              # read/write the on-disk artifact + content/parent hashing
│   ├── MigrationChain.cs                 # load chain, head, fork-point + divergence/rebase detection
│   ├── MigrationRunner.cs               # create / apply / status / dry-run orchestration (API)
│   └── History/
│       └── DbMigrationStore.cs           # IMigrationStore over IDbSession (history table)
│
├── Dormant.SourceGeneration/
│   └── Schema/
│       └── SchemaSnapshotEmitter.cs      # NEW — emit the current SchemaModel as a neutral snapshot,
│                                          #        registered via [ModuleInitializer] (like bindings)
│
└── Dormant.Tool/
    ├── Dormant.Tool.csproj               # add ConsoleAppFramework; refs Dormant.Migrations + providers
    └── Program.cs                        # NEW — `dormant migration create|apply|status` + dry-run

tests/
├── Dormant.SourceGeneration.Tests/       # + Verify: snapshot emission is deterministic
├── Dormant.Migrations.Tests/             # NEW — SchemaDiffer unit tests (snapshot pairs → ops)
└── Dormant.Migrations.FunctionalTests/   # NEW — TUnit + Testcontainers PG: create→apply→status→diverge
```

**Structure Decision**: A new **`Dormant.Migrations`** library holds the engine (diff, runtime DDL
rendering, artifact + chain, history store, runner), keeping `Dormant.Core` lean and the capability
feature-first. The **neutral contract types** (`SchemaSnapshot`, `MigrationOperation`, snapshot-provider
registry) live in `Dormant.Abstractions.Migrations` (stable kernel), reused by both the generator
(emitting the current snapshot) and the engine (diff/render). `Dormant.Tool` becomes a thin CLI over
`MigrationRunner`. The generator gains one emitter that serializes the resolved `SchemaModel` into the
neutral snapshot and registers it at module init — the same reflection-free registry pattern as
`EntityBindings`, so the tool reads the consumer's current model with zero reflection.

Why a runtime DDL renderer (net-new) instead of reusing the existing `Ir/Dialects` renderers: those live
in the `netstandard2.0` **analyzer** assembly and are not runtime-referencable; migration operations are
computed at tool-run time, so rendering must be runtime-available. The new renderer reuses the neutral
type/name mappings (shared) and covers the prototype op set (create/drop table, add/drop column,
add/drop constraint).

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|-----------|------------|--------------------------------------|
| New `Dormant.Migrations` project | A distinct capability (diff/render/apply/chain) with its own deps (ConsoleAppFramework via the tool, STJ); keeps `Core`/`Abstractions` minimal and dependency-light. | Folding it into `Core` drags dev-tooling + serialization into the engine kernel that every consumer references. |
| Runtime migration-DDL renderer overlaps build-time `Ir/Dialects` type/name mapping | The existing renderers live in the `netstandard2.0` analyzer assembly and cannot be referenced at runtime; ops are computed at tool-run time. | Reusing the analyzer renderers at runtime would require referencing Roslyn at runtime; full extraction of dialect mapping into a shared runtime lib is a larger refactor deferred past the prototype (future work). |
| CLI/engine not AOT-published | ConsoleAppFramework is AOT-friendly, but Npgsql + STJ in the dev-time engine are not; matches `Dormant.Providers.ConformanceTests` precedent. | Forcing AOT on dev tooling yields third-party (Npgsql) warnings with no end-user benefit; the AOT guarantee that matters (generated snapshot + consumer apps) is preserved and smoke-tested. |

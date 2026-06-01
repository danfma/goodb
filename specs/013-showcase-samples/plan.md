# Implementation Plan: Showcase Samples

**Branch**: `013-showcase-samples` | **Date**: 2026-05-30 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/013-showcase-samples/spec.md`

## Summary

Re-introduce the two removed samples (Todo, Scheduling) as a **single TUnit functional-test project**
`tests/Dormant.FunctionalTests` that does double duty: it **demonstrates** each Dormant capability and
**is** part of the project's functional/regression suite (gates CI like any other test project). The
two domains are separate DormantQL modules under one `Domain/` folder (→ `Dormant.FunctionalTests.
Domain.Todo` and `…Domain.Scheduling`); a shared `Infra` namespace holds one PostgreSQL Testcontainers
fixture; per-domain use-case test groups hold the named `[Test]` cases. Every capability is proven by
a test that manipulates real data and asserts the outcome — including constraint violations being
rejected by the live PostgreSQL database. The `Quickstart` console stays in `samples/` (current syntax
only). Coverage emphasizes Feature 009 shaped reads and Feature 012 constraints/custom
scalars/inheritance, which currently have no living example.

## Technical Context

**Language/Version**: C# 14 / .NET 10 (`net10.0`), `LangVersion=14`, nullable + implicit usings on.

**Primary Dependencies**: TUnit 1.45.x (source-generated, AOT-native, on Microsoft.Testing.Platform);
Testcontainers.PostgreSql 4.1.x; `Dormant.Provider.PostgreSql`, `Dormant.SourceGeneration` (analyzer);
Npgsql 9.0.x (transitive via the PG provider).

**Storage**: PostgreSQL only, one ephemeral container per run via Testcontainers
(`postgres:16-alpine`); both modules' schemas applied by `DormantPostgres.EnsureCreatedAsync`. Each
domain is its own DormantQL module → its own DB schema → no table collision. No SQLite, no mocks.

**Testing**: TUnit `[Test]` methods are the demonstrations *and* the regression tests; `dotnet test
--solution Dormant.slnx` runs them. Domains are grouped (folders/namespaces) so each can be run via
filter, but they share one project and one fixture.

**Target Platform**: Linux/macOS dev + GitHub-hosted `ubuntu-latest` CI (Docker available; the
existing `tests/Dormant.Providers.ConformanceTests` already runs Testcontainers there).

**Project Type**: A test project (`OutputType=Exe` for MTP) under `tests/`. The `Quickstart` console
sample under `samples/` is preserved, unchanged in role.

**Performance Goals**: N/A. Keep wall-clock reasonable by starting **one** container shared across the
whole assembly (not per test/class), since both domains are isolated by schema and by fresh keys.

**Constraints**: `TreatWarningsAsErrors=true` (inherited) — must be warning-clean. CSharpier +
`dotnet format` clean (CI gates). Current (post-012) DormantQL syntax only.

**Scale/Scope**: One test project, two `.dqls`/`.dql` module pairs, a few user-owned record types,
~10 use-case test classes split across two domain folders. Plus solution + CI registration, orphan
cleanup, and README touch-ups.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

Constitution v2.1.0 principles:

- **I. Developer Experience First** — ✅ Strongly served. Runnable, readable examples that double as
  living docs ("every public symbol and DSL construct MUST ship with … at least one runnable
  example"); named use-case tests communicate intent.
- **II. Interface & Compatibility Stability** — ✅ Consumes the current public API and DSL; introduces
  no new contract surface. Now also actively **guards** against silent DSL/codegen drift (a broken
  demonstration fails CI).
- **III. Statically-Known, Safe-by-Default Data Access** — ✅ Uses flat entities + distinct
  projection/shape types as prescribed; `into` targets user-owned records at the Clean-Arch boundary.
- **IV. First-Class Tooling** — ✅ Reproducible via the single documented entry point (`dotnet test
  --solution`) and runs in CI; exercises the generator end-to-end. Strengthened: the samples are now
  the project's own functional tests.
- **V. Performance by Default (AOT/trimming)** — ⚠️ One justified deviation: `IsAotCompatible=false`
  (mirroring `tests/Dormant.Providers.ConformanceTests`) because Testcontainers/Npgsql/the test host
  are not AOT targets. Dormant-*generated* code's AOT guarantee remains proven by
  `Dormant.Aot.SmokeTests`. Recorded in Complexity Tracking.
- **VI. (Quality/Testing standards)** — ✅ TUnit built-in assertions, real provider via Testcontainers
  (never mocks), warning-clean, formatter-clean. Living under `tests/` makes the testing intent
  first-class.

**Result**: PASS (one documented, conventional deviation under Principle V).

## Project Structure

### Documentation (this feature)

```text
specs/013-showcase-samples/
├── plan.md              # This file
├── research.md          # Phase 0 output
├── data-model.md        # Phase 1 output (both domain modules)
├── quickstart.md        # Phase 1 output (how to run)
├── contracts/           # Phase 1 output
│   ├── coverage-matrix.md   # capability → domain module → named test case
│   └── schema-contracts.md  # the authored .dqls/.dql surfaces (current syntax)
├── checklists/
│   └── requirements.md
└── tasks.md             # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
tests/
├── Dormant.FunctionalTests/                 # NEW — single TUnit functional-test project
│   ├── Dormant.FunctionalTests.csproj        # Exe, TUnit + Testcontainers.PostgreSql, generator analyzer,
│   │                                         #   AdditionalFiles Domain/*.dqls + Domain/*.dql, IsAotCompatible=false
│   ├── Domain/                               # → generated namespaces Dormant.FunctionalTests.Domain.<Module>
│   │   ├── todo.dqls                         #   module todo: TodoList, Todo; scalar TodoTitle; constraints
│   │   ├── todo.dql                          #   module todo: mutations + queries (to-many shape)
│   │   ├── scheduling.dqls                   #   module scheduling: abstract Timestamped; Resource, Booking, Participant
│   │   ├── scheduling.dql                    #   module scheduling: mutations + queries (to-one/nested shapes, into, with)
│   │   └── BookingDigest.cs                  #   user-owned record for `into` (namespace …Domain)
│   ├── Infra/
│   │   └── PostgresFixture.cs                # namespace …Infra — one shared Testcontainers PG + ISessionFactory
│   └── UseCases/
│       ├── Todo/                             # namespace …UseCases.Todo
│       │   ├── CrudUseCases.cs
│       │   ├── QueryUseCases.cs
│       │   ├── ConstraintUseCases.cs
│       │   ├── CustomScalarUseCases.cs
│       │   └── ShapedReadUseCases.cs
│       └── Scheduling/                       # namespace …UseCases.Scheduling
│           ├── RelationshipUseCases.cs
│           ├── InheritanceUseCases.cs
│           ├── ConstraintUseCases.cs
│           ├── ShapedReadUseCases.cs
│           └── ProjectionUseCases.cs
│   └── README.md                            # what it demonstrates + how to run (Docker/PG required)
│
└── Dormant.Providers.ConformanceTests/      # existing — pattern reference (ProviderHarness, csproj, asserts)

samples/
└── Dormant.Sample.Quickstart/               # PRESERVED (console). Verify current syntax; otherwise untouched.

# REMOVED:
samples/Dormant.Sample.TodoApi/              # orphaned source-less dir + stale bin/obj → delete
samples/Dormant.Sample.SchedulingApi/        # orphaned source-less dir + stale bin/obj → delete

Dormant.slnx                                 # register Dormant.FunctionalTests under the /tests/ folder
.github/workflows/ci.yml                     # no change: `dotnet test --solution` already runs it
README.md                                    # "A Small Taste" → current syntax + mention the new test project
```

**Structure Decision**: One TUnit project under `tests/` named `Dormant.FunctionalTests`, hosting both
domains as separate DormantQL modules. The `Domain` namespace is obtained from the generator's
namespace formula (RootNamespace + folder + module): files in `Domain/` yield
`Dormant.FunctionalTests.Domain.Todo` / `…Domain.Scheduling`. `Infra` (one shared PostgreSQL fixture)
and `UseCases/<Domain>` are ordinary hand-authored namespaces. This mirrors the proven
`tests/Dormant.Providers.ConformanceTests` wiring (csproj item groups, `ProviderHarness`, `Throws(...)`
assertion style) so the project is idiomatic and low-risk, and — living under `tests/` — it is the
project's own functional suite.

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|-----------|------------|--------------------------------------|
| `Dormant.FunctionalTests` sets `IsAotCompatible=false` (deviates from the net10.0 default in `Directory.Build.props`) | Testcontainers, Npgsql, and the MTP test host are not Native-AOT targets; enabling AOT analysis emits unactionable warnings that `TreatWarningsAsErrors` turns into build failures. Matches `tests/Dormant.Providers.ConformanceTests`. | Keeping `IsAotCompatible=true` produces false-positive AOT warnings from third-party test infra, not from Dormant. The real AOT/trimming guarantee for generated code is already enforced by `Dormant.Aot.SmokeTests` (published AOT in CI). |
| Two DormantQL modules in one project sharing one database/fixture | The clarified decision is a single project; both modules apply to one ephemeral PG instance. | Two projects (prior plan) doubles container/fixture/csproj ceremony for what the user explicitly asked to consolidate; module = DB schema already isolates the domains. |

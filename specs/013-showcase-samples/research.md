# Phase 0 Research: Showcase Samples

All decisions are grounded in existing, working in-repo patterns (primarily
`tests/Dormant.Providers.ConformanceTests`) and the Feature 012 generator behavior. No open
NEEDS CLARIFICATION remain after the two `/speckit-clarify` sessions.

## D1 — A single TUnit functional-test project under `tests/`

- **Decision**: One project, `tests/Dormant.FunctionalTests` (`Microsoft.NET.Sdk`,
  `OutputType=Exe`, `TestingPlatformDotnetTestSupport=true`, referencing `TUnit`). The two domains
  (Todo, Scheduling) are separate DormantQL modules + use-case groups inside it. Demonstrations are
  `[Test]` methods; the project doubles as the functional/regression suite.
- **Rationale**: Clarified explicitly — move the samples into `tests/` and reuse them to test the
  project. TUnit is the project's standard framework (source-generated, AOT-native, on
  Microsoft.Testing.Platform; `dotnet test --solution` works). One project minimizes csproj/fixture
  ceremony while two modules keep the domains cleanly separated.
- **Alternatives rejected**: Two separate projects (prior plan — more ceremony for what the user asked
  to consolidate); console feature-tour / web API (dropped in earlier clarifications).

## D2 — `Domain` / `Infra` / `UseCases` separation via the namespace formula

- **Decision**: Put both modules' `.dqls`/`.dql` and user-owned record types under one `Domain/`
  folder; put the shared Testcontainers fixture under `Infra/`; put `[Test]` classes under
  `UseCases/Todo/` and `UseCases/Scheduling/`.
- **Rationale**: The generator computes the namespace as `RootNamespace + folder(s) + module`,
  PascalCased (verified: `schema/catalog.dqls` + `module catalog` →
  `Dormant.Providers.ConformanceTests.Schema.Catalog`). With `RootNamespace=Dormant.FunctionalTests`,
  `Domain/todo.dqls` (`module todo`) → `Dormant.FunctionalTests.Domain.Todo` and `Domain/scheduling.dqls`
  (`module scheduling`) → `Dormant.FunctionalTests.Domain.Scheduling`. `Infra` and `UseCases.<Domain>`
  are plain hand-authored namespaces.
- **Consequence**: `AdditionalFiles` globs are `Domain/*.dqls` + `Domain/*.dql` (catches both modules).

## D3 — One shared PostgreSQL container, applied for both modules

- **Decision**: An `Infra/PostgresFixture` starts one `postgres:16-alpine` container, calls
  `DormantPostgres.EnsureCreatedAsync(connectionString)` (which applies **all** modules in the project
  → the `todo` and `scheduling` DB schemas), and exposes
  `DormantPostgres.CreateSessionFactory(connectionString)`. Shared at **assembly** scope; tests
  isolate by fresh `Guid` keys / distinct data. Module = DB schema, so the two domains never collide.
- **Rationale**: Clarified to PostgreSQL-only and one project. One container per run is the cheapest
  correct option; the conformance `ProviderHarness` proves the start/apply/factory/dispose sequence
  (it starts a container, applies the schema, returns the factory). Assembly-shared sharing keeps the
  suite fast.
- **Alternatives rejected**: Per-test / per-class container (slower, unnecessary — schema + GUID keys
  already isolate); the CI `services: postgres` container (repo convention for provider tests is
  Testcontainers; it gives an isolated, version-pinned DB without coupling to the CI service).
- **Edge case**: No Docker → container start throws with a clear Docker message (Testcontainers
  default). Documented in the README and spec edge cases.
- **TUnit lifecycle**: use TUnit's shared data-source / `[Before(Assembly)]` style hook to start once
  and dispose at the end; exact attribute is an implementation detail.

## D4 — Constraint vocabulary actually supported (Feature 012)

- **Decision**: Demonstrate from the *implemented* stdlib only. Verified kinds in
  `SchemaParser.TryMapConstraintKind`: `primary`, `concurrency`, `unique`, `check`, `one_of`, `max`,
  `min`, `max_exclusive`, `min_exclusive`, `max_length`, `min_length`, `length`, `range`, `regex`.
  Member-level (`id: Uuid { constraint primary; }`), entity-level (`constraint check (…);`),
  multi-member (`constraint unique on (a, b);`), and SQL-name pinning (`constraint unique as name;`)
  are all supported (confirmed in `catalog.dqls`, `ConstraintEmitTests`, `SchemaValidator` `on (…)`).
- **Rationale**: Avoids authoring against a not-yet-implemented constraint name (which would be a
  diagnostic, not a demonstration). `check` covers value bounds expressively; `max_length` covers
  length; `unique`/`unique on (…)` cover single + multi-member.
- **Provider note**: PostgreSQL enforces all of the above; each constraint demo asserts a violating
  write is rejected (`Throws(...)` + `Assert.That(rejected).IsTrue()`).

## D5 — Custom scalars and inheritance (Feature 012) — confirmed syntax

- **Decision**: Use the exact forms proven by `ConstraintEmitTests`:
  - Scalar: `scalar TodoTitle extending String { constraint min_length(1); constraint max_length(200); }`
    then `title: TodoTitle;` — proves the scalar's constraints are inherited by the member.
  - Inheritance: `abstract entity Timestamped { created_at: DateTime; updated_at: DateTime;
    constraint check (created_at <= updated_at); }` and `entity Resource extending Timestamped { … }`
    — members + entity-level check flattened into the concrete table.
- **Rationale**: Canonical, tested constructs → guaranteed to compile and be enforced.

## D6 — Feature 009 shapes/projection/backlinks/with — confirmed syntax

- **Decision**: Mirror the `catalog.dql` proven forms: to-one `select a { title, writer: { name } }`;
  to-many `select a { title, tags: { label } }`; free composition + `into`
  `select { headline = a.title, authorName = a.writer.name } into <Record>`; backlink-driven to-many
  reads (the `tags: { … }` / `bookings: { … }` collections resolve via reverse navigation); and a
  **mutation-level `with`** value flow (as in the conformance `create_author_with_article` mutation).
- **Rationale**: Each is already generated and round-tripped in conformance → the new tests just
  re-tell the story in a domain-shaped, named-test form. NOTE: query-level `with`/CTEs are **not** in
  the implemented grammar (`ParseQuery` = `from · where? · order by* · select`); `with` exists only in
  the mutation path, so FR-010 demonstrates `with` in mutation form (C1 remediation).

## D7 — AOT posture

- **Decision**: `IsAotCompatible=false` on `Dormant.FunctionalTests`, exactly as
  `tests/Dormant.Providers.ConformanceTests`.
- **Rationale**: Testcontainers/Npgsql/test host are not AOT targets; forcing AOT analysis emits
  third-party warnings that `TreatWarningsAsErrors` would fail on. Dormant's own AOT guarantee is
  enforced by `Dormant.Aot.SmokeTests` (AOT-published in CI). Recorded in Complexity Tracking.

## D8 — Quickstart console: keep in `samples/`, verify only

- **Decision**: Leave `samples/Dormant.Sample.Quickstart` as the single console runnable. Verify its
  `schema/app.dqls`/`app.dql` already use current syntax (they do — `constraint primary`,
  `constraint concurrency`, PascalCase types) and leave it otherwise untouched.
- **Rationale**: Clarified to keep it as the one-command first-contact example, not moved, not
  converted, not duplicated.

## D9 — Solution, CI, README, orphan cleanup

- **Decision**: Register `Dormant.FunctionalTests` in `Dormant.slnx` under `/tests/`. No CI YAML
  change: `dotnet test --solution Dormant.slnx` already runs every test project; `dotnet build` builds
  the solution. Delete the orphaned `samples/Dormant.Sample.TodoApi` and
  `samples/Dormant.Sample.SchedulingApi` directories (empty sources + stale `bin`/`obj`). Update the
  README "A Small Taste" snippet (currently stale, pre-012) to current syntax and mention the new
  functional-test project + preserved Quickstart.
- **Rationale**: Minimal blast radius; leverages existing CI steps (build, CSharpier, dotnet format,
  dotnet test). The README snippet is the most visible example and is presently wrong.

## Open questions

None. All clarifications resolved (see spec "Clarifications"). Exact entity field lists are fixed in
`data-model.md`; they are sample design choices, not external contracts.

# Feature Specification: Showcase Samples

> **Historical record.** The syntax in this feature's documents is the one of its time. `from Entity alias`, `@parameter`, `orderby` and `limit`/`offset` were removed by feature 016, and `.dql`/`.dqls` files are now `.goql`. For today's syntax see the [guides](../../docs/guides/queries-and-mutations.md).

**Feature Branch**: `013-showcase-samples`

**Created**: 2026-05-30

**Status**: Draft

**Input**: User description: "Adicione novamente mais samples para testar e demonstrar as funcionalidades do Dormant."

## Context

The repository previously shipped three sample projects (`Dormant.Sample.Quickstart`,
`Dormant.Sample.TodoApi`, `Dormant.Sample.SchedulingApi`). Two of them — `TodoApi` and
`SchedulingApi` — have since lost their sources: only empty `schema/` folders and stale build
artifacts remain, and neither is referenced by the solution. Only `Quickstart` survives, and it
covers just the basic CRUD + flat-projection round-trip.

As a result, the newest and most differentiating capabilities of Dormant are **not demonstrated or
tested anywhere a developer can run them**:

- **Feature 009** — EdgeQL-style shaped reads (nested immutable projections, single-round-trip
  JSON aggregation, backlinks, free composition, read-side `with`/CTEs, projection into user
  records).
- **Feature 012** — the EdgeQL-style constraint system (`constraint unique/check/max_length/…`,
  multi-member and entity-level constraints, `as {name}`), custom scalar types
  (`scalar X extending …`), and entity inheritance/composition (`abstract entity` + `extending`).

This feature re-introduces the two removed samples as a **single functional-test project** (TUnit)
under `tests/`, named `Dormant.FunctionalTests`, that does double duty: it **demonstrates** each
Dormant capability *and* serves as the project's **functional/regression test suite**. Each
capability is exemplified by a **named test case acting as a use case** that manipulates real data
and asserts the observable outcome, so the suite both *shows* the feature and *proves* it. The two
domains (Todo, Scheduling) live as separate DormantQL modules inside the one project. Coverage
emphasizes the Feature 009 and Feature 012 capabilities that currently have no living example, while
still covering the core surface. The surviving `Quickstart` console remains in `samples/` as the
one-command first-contact runnable.

## Clarifications

### Session 2026-05-30

- Q: Format/scope of the re-added samples? → A: They become **TUnit test cases** (not web APIs and
  not console apps). Each feature is demonstrated by a test case acting as a use case that
  manipulates real data, with a `Domain` namespace and an `Infra` namespace separated from the tests.
- Q: How is the work organized? → A: As a **single functional-test project** `Dormant.FunctionalTests`
  located under `tests/`, hosting the `Todo` and `Scheduling` domains as separate DormantQL modules
  (subfolders/namespaces) rather than two separate projects.
- Q: Where does the project live and what is its role? → A: Under `tests/` (not `samples/`); it is
  **our functional test suite** for Dormant — it both demonstrates capabilities and gates CI like any
  other test project, so the samples are reused to test the project itself.
- Q: Should the prior minimal-web-API form be kept? → A: **No** — the web/ASP.NET form is dropped
  entirely; everything lives in the test cases.
- Q: Which provider(s) do the test cases run against? → A: **PostgreSQL only**, via ephemeral
  Testcontainers (Docker required), consistent with the project's existing provider/conformance
  testing convention.
- Q: What happens to the surviving `Dormant.Sample.Quickstart` console? → A: **Kept as-is** in
  `samples/` as the one-command, first-contact console runnable (light syntax touch-ups only); not
  converted to a test and not duplicated by the functional-test project.
- Q: Which capabilities should the suite prioritize demonstrating? → A: Cover the full core (CRUD,
  queries, relationships) **with emphasis** on the newer Feature 009 and Feature 012 capabilities
  that are not yet demonstrated.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Todo functional/demonstration group (Priority: P1)

Inside the `Dormant.FunctionalTests` project, the `Todo` domain module carries a set of TUnit test
cases — each named after the capability it exercises — that read like a guided tour and double as
regression tests: create/read/update/delete a todo, query todos, enforce a uniqueness and a
length/value constraint, use a custom scalar type, and read a todo list together with its todos as a
nested shape. The project keeps schema/entities in a `Domain` namespace and its session/provider/
fixture wiring in an `Infra` namespace, so the test cases stay focused on the use case and the data.

**Why this priority**: This is the highest-leverage deliverable and the MVP. It establishes the
project, the `Domain`/`Infra`/use-case structure, and the PostgreSQL fixture; proves the core surface
plus the most-requested Feature 012 capabilities (constraints, custom scalars) and a Feature 009
to-many shaped read; and is fully self-verifying. It delivers value even if the Scheduling group is
never added.

**Independent Test**: With Docker available, run the Todo group (e.g. via a test filter). Every test
case provisions/uses a PostgreSQL database, applies the Todo module schema, performs its use case
against real data, and asserts the outcome; the group passes.

**Acceptance Scenarios**:

1. **Given** the Todo module, **When** the group runs, **Then** there is a discrete, clearly-named
   test case for each demonstrated capability (CRUD, queries, each constraint, the custom scalar, the
   nested shaped read), and all pass.
2. **Given** a uniqueness or length/value constraint declared in the Todo schema, **When** a test
   case inserts data that violates it, **Then** the database rejects the write and the test asserts
   that rejection (the constraint is proven enforced, not merely declared).
3. **Given** a custom scalar type used by a Todo member, **When** a test case violates a constraint
   declared on that scalar, **Then** the rejection is observed, proving the scalar's constraints are
   inherited by the member.
4. **Given** a todo list with several todos, **When** a test case requests the list with its todos as
   a nested shape, **Then** the result is an immutable nested projection populated in a single
   database round-trip, and the test asserts the nested structure and contents.
5. **Given** the project layout, **When** a reader inspects it, **Then** domain entities/types live in
   a `Domain` namespace and session/provider/fixture wiring lives in an `Infra` namespace, separate
   from the test cases.

---

### User Story 2 - Scheduling functional/demonstration group (Priority: P2)

Inside the same project, the `Scheduling` domain module adds a richer set over a scheduling domain
(resources, bookings, participants) whose test cases exercise the relational and advanced-schema
features: multi-entity relationships, entity inheritance/composition, multi-member and entity-level
constraints, nested to-one and to-many shaped reads, projection into user-owned records, and
backlinks / read-side composition.

**Why this priority**: Adds the second domain and covers the capabilities the Todo group does not
(inheritance, multi-member/entity-level constraints, to-one shapes, backlinks, projection into user
records). Lower than P1 because the project, structure, and core proof already exist; this broadens
coverage.

**Independent Test**: With Docker available, run the Scheduling group. Each test case provisions/uses
a PostgreSQL database, applies the Scheduling module schema, performs its use case, and asserts the
outcome; the group passes.

**Acceptance Scenarios**:

1. **Given** an `abstract entity` extended by concrete scheduling entities, **When** the schema is
   applied, **Then** the inherited members exist on the concrete tables (flattened) and a test case
   reads/writes them successfully.
2. **Given** a multi-member constraint (e.g., a uniqueness/conflict rule spanning two members) and an
   entity-level constraint, **When** a test case violates each, **Then** the database rejects the
   write and the test asserts the rejection.
3. **Given** a resource with bookings and each booking with participants, **When** a test case reads
   the resource with a nested to-one and a nested to-many shape, **Then** the nested projection is
   returned in a single round-trip and the test asserts its structure.
4. **Given** a shaped read targeting a user-owned record type, **When** a test case executes it,
   **Then** the result materializes into the plain user record (no Dormant types) and the test
   asserts its values.
5. **Given** a backlink and a read-side `with` composition, **When** the corresponding test cases run,
   **Then** each returns the expected related data and asserts it.

---

### User Story 3 - Quickstart console preserved (Priority: P3)

A newcomer wants a single-command, no-ceremony console program that shows Dormant end-to-end at a
glance, separate from the functional-test suite.

**Why this priority**: The surviving `Quickstart` already serves this role; preserving it in
`samples/` (with only syntax touch-ups if needed) keeps the "run one command and see it work" entry
point without duplicating it in the test project. Lowest priority because it largely exists today.

**Independent Test**: Run the Quickstart console with its default settings; it completes the CRUD +
query round-trip and exits successfully (no Docker required).

**Acceptance Scenarios**:

1. **Given** a clean checkout, **When** the developer runs the Quickstart console, **Then** it
   completes its round-trip successfully using current DormantQL syntax.
2. **Given** the Quickstart schema/unit files, **When** they are inspected, **Then** they use only
   current (post-Feature-012) syntax.

---

### Edge Cases

- What happens when no Docker daemon is available? → The functional-test suite depends on ephemeral
  PostgreSQL via Testcontainers; without Docker it cannot run and MUST fail/skip with a clear message
  indicating Docker is required, never hang or fail opaquely. (The Quickstart console remains runnable
  without Docker.)
- What happens when a constraint is violated inside a test case? → The violation is the point of that
  test case: the database MUST reject the write and the test MUST assert the rejection, rather than
  the violation surfacing as an unhandled, unasserted error.
- What happens when the two domain modules share one database? → Each domain is its own DormantQL
  module (its own DB schema); their tables MUST NOT collide, and a test case in one domain MUST NOT
  depend on data created by another.
- What happens to the stale, source-less `TodoApi`/`SchedulingApi` build artifacts currently in the
  tree? → They MUST be removed so no orphaned sample remnants remain.
- What happens when a sample/test schema/unit file uses pre-Feature-012 syntax (lowercase types,
  trailing modifiers)? → All files MUST use the current syntax; none may rely on removed syntax.
- What happens when a demonstrated capability has no corresponding test case? → That capability is
  considered undemonstrated; every in-scope capability MUST map to at least one named test case.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The repository MUST provide a single **functional-test project** named
  `Dormant.FunctionalTests`, located under `tests/`, implemented with TUnit, whose test cases
  demonstrate and assert Dormant capabilities.
- **FR-002**: The project MUST host the **Todo** and **Scheduling** domains as **separate DormantQL
  modules** (distinct schema/unit files and use-case test groups) within the one project.
- **FR-003**: The project MUST separate a **`Domain` namespace** (the DormantQL entities/generated
  types plus any user-owned domain/record types, one module per domain) and an **`Infra` namespace**
  (session factory, provider wiring, and test fixtures) from the test cases themselves.
- **FR-004**: Each in-scope capability MUST be demonstrated by at least one **test case acting as a
  use case**: it manipulates real data through Dormant and asserts the observable outcome.
- **FR-005**: Test case names MUST communicate the capability/use case they demonstrate, so a reader
  can map a capability to a specific named test.
- **FR-006**: The test cases MUST run against **PostgreSQL provisioned ephemerally via
  Testcontainers** (Docker required), consistent with the project's existing provider testing
  convention; they MUST NOT depend on mocks.
- **FR-007**: The project MUST serve as part of the **functional/regression test suite** for Dormant:
  it runs under the standard `dotnet test` invocation and its failures gate CI like any other test
  project.
- **FR-008**: The suite MUST cover the core surface: basic CRUD, full-entity queries, flat
  projections, and relationships.
- **FR-009**: The suite MUST cover Feature 009 shaped reads: at least one nested to-one and one nested
  to-many projection returned in a single round-trip, and at least one projection into a user-owned
  record type.
- **FR-010**: The suite MUST cover backlink-driven reads (a to-many shape resolved via reverse
  navigation) and a **mutation-level `with` multi-statement value flow** (one bound insert feeding a
  dependent insert) at least once each. (Read-side `with`/CTEs in a `query` are not part of the
  implemented grammar; `with` is demonstrated in the mutation form.)
- **FR-011**: The suite MUST cover Feature 012 member-level and entity-level constraints, including at
  least one uniqueness constraint, one check/expression constraint, one length/value-bound
  constraint, and one multi-member constraint.
- **FR-012**: For each demonstrated constraint, a test case MUST insert violating data and assert
  that the live PostgreSQL database **rejects** it (constraints proven enforced, not merely declared).
- **FR-013**: The suite MUST cover at least one custom scalar type (`scalar … extending …`) and
  assert that a constraint declared on the scalar is inherited and enforced for a member using it.
- **FR-014**: The suite MUST cover entity inheritance/composition (an `abstract entity` plus an
  `extending` entity flattened into one table), with a test case reading/writing the inherited
  members.
- **FR-015**: Coverage MUST be assigned across the two domain modules: Todo covers CRUD, queries,
  uniqueness + length/value constraints, custom scalars, and a to-many shaped read; Scheduling covers
  relationships, inheritance, multi-member + entity-level constraints, to-one + to-many shaped reads,
  projection into user records, and backlinks/`with`.
- **FR-016**: All DormantQL schema (`.dqls`) and unit (`.dql`) files in the project MUST use the
  current (post-Feature-012) syntax; none may use removed syntax (lowercase type aliases or trailing
  type modifiers).
- **FR-017**: The project MUST be registered in the solution (under the `/tests/` grouping) so a
  standard solution-wide build and `dotnet test` include and run it.
- **FR-018**: The continuous-integration pipeline MUST run the project (in an environment where Docker
  is available) so that a demonstration/regression broken by future changes fails the build.
- **FR-019**: The project MUST build with zero trimming and zero AOT warnings appropriate to a
  Testcontainers-based test project, consistent with the existing provider/conformance test projects.
- **FR-020**: Orphaned remnants of the previously-removed samples (the empty source-less
  `samples/Dormant.Sample.TodoApi` and `samples/Dormant.Sample.SchedulingApi` directories and their
  stale build artifacts) MUST be removed so no dead sample directories remain.
- **FR-021**: The project MUST include brief in-repo documentation (e.g., a short README or header
  comments) stating which capabilities it demonstrates and how to run it (including the
  Docker/PostgreSQL requirement).
- **FR-022**: The surviving `Dormant.Sample.Quickstart` console MUST be preserved in `samples/` as the
  one-command, first-contact runnable, updated only as needed to use current DormantQL syntax; it MUST
  NOT be converted to a test nor duplicated by the functional-test project.
- **FR-023**: Project-level documentation that advertises samples or shows DormantQL snippets (e.g.,
  the repository README "A Small Taste") MUST be updated to current syntax and to reflect the new
  functional-test project and the preserved Quickstart sample.

### Key Entities *(include if feature involves data)*

- **Functional-test project (`tests/Dormant.FunctionalTests`)**: A TUnit project. A `Domain`
  namespace holds the two domain modules' entities/generated types plus user-owned record types; an
  `Infra` namespace holds the PostgreSQL session/fixture wiring; use-case test groups (one per domain)
  hold the scenarios.
- **Todo domain module**: A todo list and todo items, a custom scalar for a constrained title, and the
  use-case tests for CRUD, queries, constraints, custom scalars, and a to-many shape.
- **Scheduling domain module**: Resources, bookings, participants, and an abstract base entity, plus
  the use-case tests for relationships, inheritance, multi-member/entity-level constraints, to-one and
  to-many shapes, projection into a user record, and backlinks/`with`.
- **Quickstart console (`samples/Dormant.Sample.Quickstart`)**: The preserved first-contact runnable
  (current syntax), distinct from the functional-test suite.
- **Schema/unit files**: The `.dqls`/`.dql` inputs each module feeds to the generator; the
  authoritative, current-syntax illustrations of Dormant usage.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: With Docker available, `dotnet test` runs the `Dormant.FunctionalTests` project and it
  passes on the first attempt against ephemeral PostgreSQL.
- **SC-002**: 100% of Dormant's currently-shipping capability clusters — basic CRUD, full-entity and
  flat-projection queries, relationships, shaped/nested reads (to-one and to-many), backlinks,
  read-side composition, projection into user records, member/entity-level/multi-member constraints,
  custom scalar types, and entity inheritance — are demonstrated by at least one named test case.
- **SC-003**: Both previously-removed sample domains (Todo, Scheduling) exist again as functional-test
  modules, restored from sources and runnable.
- **SC-004**: Each demonstrated capability is traceable to a specific, clearly-named test case (a
  reader can find the test that proves a given capability).
- **SC-005**: The project visibly separates `Domain` and `Infra` namespaces from its test cases, and
  the two domains are isolated as separate modules.
- **SC-006**: Each demonstrated constraint is shown to be enforced by the live PostgreSQL database (at
  least one violating write per constraint is observably rejected and asserted), not merely declared.
- **SC-007**: The project builds as part of the standard solution build with zero errors and no new
  warnings (under `TreatWarningsAsErrors`).
- **SC-008**: The continuous-integration pipeline fails if any test in the project fails or it stops
  compiling — i.e., the samples actively test the project.
- **SC-009**: No schema/unit file uses removed DormantQL syntax, and no orphaned source-less sample
  directory or stale sample build artifact remains in the tree.
- **SC-010**: The Quickstart console still runs to completion with a single command using current
  syntax, with no Docker requirement.

## Assumptions

- "Sample/demonstration" now means **TUnit functional-test cases** whose use cases are executable and
  asserted — located under `tests/` and serving as the project's own functional/regression tests. The
  only runnable non-test sample is the preserved Quickstart console under `samples/`.
- A single project `Dormant.FunctionalTests` hosts both domains as separate DormantQL modules; the
  generator's namespace formula (RootNamespace + folder + module) yields `Dormant.FunctionalTests.
  Domain.Todo` and `Dormant.FunctionalTests.Domain.Scheduling` when the `.dqls`/`.dql` live under a
  `Domain/` folder.
- A Docker daemon is required to run the suite (matching the project's existing Testcontainers-based
  provider/conformance testing convention); CI already provisions Docker for the existing conformance
  suite, so no new CI infrastructure is assumed.
- The `Domain` namespace holds generated entities plus user-owned domain/record types; the `Infra`
  namespace holds session/provider setup and test fixtures (one shared PostgreSQL fixture suffices for
  both modules); use-case test groups (one per domain) hold the scenarios. Exact folder layout is a
  planning detail.
- Exact domain schemas (entity names, members, specific constraints) are planning details; this spec
  fixes the capability coverage, the single-project/two-module structure, the `tests/` location, and
  the `Domain`/`Infra` separation.
- The surviving `Quickstart` console keeps its current provider behavior (in-memory SQLite by default,
  PostgreSQL via environment variable); the PostgreSQL-only decision applies to the functional-test
  project.
- Updating advertised DormantQL snippets in the README is in scope only to the extent they are stale
  or reference the samples; a full documentation overhaul is out of scope.

---

description: "Task list for Showcase Samples"
---

# Tasks: Showcase Samples

**Input**: Design documents from `/specs/013-showcase-samples/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/coverage-matrix.md,
contracts/schema-contracts.md, quickstart.md

**Tests**: In this feature the **test cases ARE the deliverable** (each capability is demonstrated by
a named TUnit use-case test) and the project doubles as the functional/regression suite. There is no
separate test-vs-implementation split: authoring the `UseCases/**/*.cs` files is the implementation.
No additional unit-test layer is requested.

**Organization**: One project `tests/Dormant.FunctionalTests` with two DormantQL modules. US1 = Todo
module (MVP), US2 = Scheduling module, US3 = preserve the Quickstart console.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: US1 / US2 / US3
- All paths are repository-relative from `/Volumes/Work/Develop/Dormant`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Clean up orphans and scaffold the single functional-test project into the solution.

- [x] T001 Remove orphaned source-less samples: delete `samples/Dormant.Sample.TodoApi/` and `samples/Dormant.Sample.SchedulingApi/` (empty `schema/` dirs + stale `bin/`/`obj/` artifacts) so no dead sample directories remain (FR-020, SC-009).
- [x] T002 Scaffold `tests/Dormant.FunctionalTests/Dormant.FunctionalTests.csproj` per `contracts/schema-contracts.md` csproj contract (Exe, MTP, `IsAotCompatible=false`, TUnit + Testcontainers.PostgreSql package refs, PG-provider + SourceGeneration analyzer project refs, `AdditionalFiles` globbing `Domain/*.dqls` + `Domain/*.dql`); create empty folders `Domain/`, `Infra/`, `UseCases/Todo/`, `UseCases/Scheduling/`.
- [x] T003 Register `Dormant.FunctionalTests` under the `/tests/` folder in `Dormant.slnx`.
- [x] T004 Verify the empty solution builds: `dotnet build Dormant.slnx -c Release` succeeds with the new (test-less) project present.

**Checkpoint**: Project exists, is in the solution under `/tests/`, and builds empty.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The shared PostgreSQL fixture that every use-case test depends on, plus wiring checks.

**⚠️ CRITICAL**: Use-case tests in both stories require the fixture; complete this phase first.

- [x] T005 Author `tests/Dormant.FunctionalTests/Infra/PostgresFixture.cs` (namespace `Dormant.FunctionalTests.Infra`): start ONE `postgres:16-alpine` via Testcontainers, `await DormantPostgres.EnsureCreatedAsync(cs)` (applies all modules present → `todo` + `scheduling` schemas), expose `ISessionFactory` from `DormantPostgres.CreateSessionFactory(cs)`, `IAsyncDisposable` teardown; assembly-shared lifecycle via TUnit shared data-source / `[Before(Assembly)]`. Mirror `tests/Dormant.Providers.ConformanceTests/ProviderHarness.cs`, PostgreSQL-only and single-shot. Also add a small `Throws(Func<Task>)` helper (as in `ConstraintConformanceTests`) for constraint-rejection assertions.
- [x] T006 Confirm wiring needs no extra work: central package versions for `TUnit` and `Testcontainers.PostgreSql` exist in `Directory.Packages.props` (they do); `dotnet test --solution Dormant.slnx` (CI "Run tests") and `dotnet build` already pick up the new `/tests/` project — record in the PR description (FR-017, FR-018, SC-008).

**Checkpoint**: The shared fixture compiles; both stories can proceed in parallel.

---

## Phase 3: User Story 1 - Todo functional/demonstration group (Priority: P1) 🎯 MVP

**Goal**: The `todo` module + `UseCases/Todo` test group demonstrate + assert CRUD, queries, a
uniqueness constraint, a value-bound check, a custom scalar's inherited length constraints, and a
to-many shaped read.

**Independent Test**: With Docker running, run the Todo group (`dotnet test … --treenode-filter
"/*/*/*Todo*/*"`); it applies the `todo` schema and all its use-case tests pass.

### Domain (schema + units)

- [x] T007 [P] [US1] Author `tests/Dormant.FunctionalTests/Domain/todo.dqls` per `contracts/schema-contracts.md`: `scalar TodoTitle extending String` (min_length 1, max_length 200); `entity TodoList` (`id` primary, `name` unique `as todo_list_name_key`, `items: Set<Todo>`); `entity Todo` (`id` primary, `title: TodoTitle`, `position: Int` `check (position >= 0)`, `done: Bool`, `list: TodoList`). Current syntax only (FR-016).
- [x] T008 [US1] Author `tests/Dormant.FunctionalTests/Domain/todo.dql`: mutations `create_list`, `create_todo`, `complete_todo` (update), `delete_todo` (delete); queries `todos_by_list` (full entity), `todo_titles` (flat projection), `list_with_items` (to-many shape). Depends on T007.
- [x] T009 [US1] Build the project so the generator emits the `todo` entities + session methods into `Dormant.FunctionalTests.Domain.Todo`; resolve any generator diagnostics (ORM0xx) by adjusting the schema/units. Depends on T008.

### UseCases (the demonstrations) — namespace `Dormant.FunctionalTests.UseCases.Todo`

- [x] T010 [P] [US1] `tests/Dormant.FunctionalTests/UseCases/Todo/CrudUseCases.cs`: `Create_then_get_returns_todo`, `Update_marks_todo_done`, `Delete_removes_todo`. Depends on T009, T005.
- [x] T011 [P] [US1] `tests/Dormant.FunctionalTests/UseCases/Todo/QueryUseCases.cs`: `Todos_by_list_returns_all` (full-entity), `Todo_titles_projects_id_and_title` (flat projection type). Depends on T009, T005.
- [x] T012 [P] [US1] `tests/Dormant.FunctionalTests/UseCases/Todo/ConstraintUseCases.cs`: `Duplicate_list_name_is_rejected` (unique), `Negative_position_is_rejected` (check) — insert violating data, assert rejection via `Throws(...)` → `Assert.That(rejected).IsTrue()` (FR-012, SC-006). Depends on T009, T005.
- [x] T013 [P] [US1] `tests/Dormant.FunctionalTests/UseCases/Todo/CustomScalarUseCases.cs`: `Empty_title_is_rejected`, `Overlong_title_is_rejected` — prove the scalar's constraints are inherited + enforced for `Todo.title` (FR-013). Depends on T009, T005.
- [x] T014 [P] [US1] `tests/Dormant.FunctionalTests/UseCases/Todo/ShapedReadUseCases.cs`: `List_with_items_returns_nested_shape` — assert the nested immutable projection + contents from `list_with_items` (FR-009 to-many). Depends on T009, T005.
- [x] T015 [US1] Run the Todo group with Docker up; all use-case tests green; fix as needed. Depends on T010–T014.

**Checkpoint**: Todo module fully demonstrates + asserts its capability set independently (MVP).

---

## Phase 4: User Story 2 - Scheduling functional/demonstration group (Priority: P2)

**Goal**: The `scheduling` module + `UseCases/Scheduling` test group demonstrate + assert multi-entity
relationships, entity inheritance/composition (flattened), multi-member + entity-level constraints,
to-one and to-many shaped reads (backlink), projection into a user-owned record, and a mutation-level
`with` value flow.

**Independent Test**: With Docker running, run the Scheduling group (`dotnet test … --treenode-filter
"/*/*/*Scheduling*/*"`); it applies the `scheduling` schema and all its use-case tests pass.

### Domain (schema + units + record)

- [x] T016 [P] [US2] Author `tests/Dormant.FunctionalTests/Domain/scheduling.dqls` per `contracts/schema-contracts.md`: `abstract entity Timestamped` (`created_at`, `updated_at`, entity-level `check (created_at <= updated_at)`); `entity Resource extending Timestamped` (`id` primary, `name` unique, `bookings: Set<Booking>`); `entity Booking extending Timestamped` (`id` primary, `resource: Resource`, `slot: Int`, `day: Int`, `slot: Int`, `start_at`, `end_at`, `participants: Set<Participant>`, `constraint unique on (day, slot) as bookings_day_slot_key` (multi-member targets value columns — a relationship FK is not a valid `on (…)` target), `constraint check (start_at <= end_at) as booking_interval_check` (named so it does not collide with the flattened inherited check); `entity Participant` (`id` primary, `booking: Booking`, `name`). Current syntax only.
- [x] T017 [P] [US2] Author `tests/Dormant.FunctionalTests/Domain/BookingDigest.cs` (namespace `Dormant.FunctionalTests.Domain`): `public sealed record BookingDigest(string ResourceName, int Slot);`.
- [x] T018 [US2] Author `tests/Dormant.FunctionalTests/Domain/scheduling.dql`: mutations `create_resource`, `create_booking`, `add_participant`, `book_with_participant` (mutation-level `with` value flow — bound booking id flows into the dependent participant insert, `returning p.id`); queries `bookings_by_resource_name` (predicate navigation), `booking_card` (to-one shape), `resource_schedule` (single-level to-many `select r { name, bookings: { day, slot } }` — backlink-driven), `booking_participants` (single-level to-many `select b { slot, participants: { name } }` — backlink; nested-in-nested shapes are unsupported by the generator), `booking_digest` (`select { … } into Dormant.FunctionalTests.Domain.BookingDigest`). Depends on T016, T017.
- [x] T019 [US2] Build the project so the generator emits the `scheduling` entities into `Dormant.FunctionalTests.Domain.Scheduling`; resolve generator diagnostics by adjusting schema/units. Depends on T018.

### UseCases (the demonstrations) — namespace `Dormant.FunctionalTests.UseCases.Scheduling`

- [x] T020 [P] [US2] `tests/Dormant.FunctionalTests/UseCases/Scheduling/RelationshipUseCases.cs`: `Bookings_by_resource_name` (navigation predicate), `Booking_exposes_resource_id` (FK id scalar `ResourceId`). Depends on T019, T005.
- [x] T021 [P] [US2] `tests/Dormant.FunctionalTests/UseCases/Scheduling/InheritanceUseCases.cs`: `Resource_carries_timestamps` (inherited members persist on the flattened table), `Inverted_timestamps_are_rejected` (inherited entity-level check enforced). Depends on T019, T005.
- [x] T022 [P] [US2] `tests/Dormant.FunctionalTests/UseCases/Scheduling/ConstraintUseCases.cs`: `Double_booking_same_slot_is_rejected` (multi-member `unique on (day, slot)`), `Inverted_interval_is_rejected` (entity-level `start_at <= end_at`) — assert rejection via SqlState (SC-006). Depends on T019, T005.
- [x] T023 [P] [US2] `tests/Dormant.FunctionalTests/UseCases/Scheduling/ShapedReadUseCases.cs`: `Booking_card_includes_resource` (to-one shape), `Resource_schedule_includes_bookings` + `Booking_participants_includes_participants` (two single-level to-many shapes via backlink, single round-trip each). Depends on T019, T005.
- [x] T024 [P] [US2] `tests/Dormant.FunctionalTests/UseCases/Scheduling/ProjectionUseCases.cs`: `Booking_digest_into_record` (materialize into `BookingDigest`), `Book_with_participant_flows_id` (mutation-level `with` — assert the returned participant id and that its `BookingId` equals the bound booking). Backlink-driven read is already proven by T023 (`Resource_schedule…` to-many). Depends on T019, T005.
- [x] T025 [US2] Run the Scheduling group with Docker up; all use-case tests green; fix as needed. Depends on T020–T024.

**Checkpoint**: Scheduling module fully demonstrates + asserts its capability set independently.

---

## Phase 5: User Story 3 - Quickstart console preserved (Priority: P3)

**Goal**: Keep the one-command console in `samples/` as the first-contact runnable, on current syntax.

**Independent Test**: `dotnet run --project samples/Dormant.Sample.Quickstart` completes its
round-trip on the default in-memory SQLite and exits 0 (no Docker).

- [x] T026 [P] [US3] Audit `samples/Dormant.Sample.Quickstart/schema/app.dqls` + `schema/app.dql` for current (post-012) syntax; they already use `constraint primary`/`constraint concurrency` + PascalCase types — fix only if any removed syntax is found (FR-016, SC-010).
- [x] T027 [US3] Run `dotnet run --project samples/Dormant.Sample.Quickstart` and confirm a successful round-trip (no Docker needed). Depends on T026.

**Checkpoint**: Quickstart still runs one-command and is current-syntax.

---

## Phase 6: Polish & Cross-Cutting Concerns

- [x] T028 [P] Author `tests/Dormant.FunctionalTests/README.md`: which capabilities the project demonstrates, the `Domain`/`Infra`/`UseCases` layout, and how to run it (Docker/PostgreSQL required) (FR-021).
- [x] T029 [P] Update repository `README.md` "A Small Taste" snippet to current DormantQL syntax (replace `uuid primary;`/`str`/`int concurrency` with `id: Uuid { constraint primary; }`, PascalCase types) and mention the new `Dormant.FunctionalTests` project + preserved Quickstart (FR-023).
- [x] T030 [P] Cross-check `specs/013-showcase-samples/contracts/coverage-matrix.md`: every capability row maps to a real, named test method in the authored `UseCases/**/*.cs`; reconcile naming drift (SC-002, SC-004).
- [x] T031 Run `dotnet csharpier check .` and `dotnet format Dormant.slnx --verify-no-changes`; fix formatting in the new project (CI gates; `TreatWarningsAsErrors` clean — FR-019, SC-007).
- [x] T032 Run the full suite as CI does: `dotnet build Dormant.slnx -c Release` then `dotnet test --solution Dormant.slnx -c Release --no-build`; confirm the new project runs green and no orphan dirs/artifacts remain (`git status` clean of `samples/Dormant.Sample.TodoApi`/`SchedulingApi`) (SC-001, SC-008, SC-009).
- [x] T033 Validate `specs/013-showcase-samples/quickstart.md` end-to-end (each documented command works).

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: no dependencies. T002 after T001-ish; T003 after T002; T004 after T003.
- **Foundational (Phase 2)**: after Setup. T005 (shared fixture) BLOCKS all use-case tests in both stories.
- **US1 (Phase 3)** and **US2 (Phase 4)**: both depend on Setup + Foundational (T005); independent of each other (different module files + different `UseCases/<Domain>/` folders) — can run in parallel.
- **US3 (Phase 5)**: independent of US1/US2 (touches only the existing Quickstart).
- **Polish (Phase 6)**: after the stories it validates (T032 after US1+US2; T028/T029/T030 once the relevant material exists).

### Within Each Story

- Domain schema (`.dqls`) → units (`.dql`) → build/generate → UseCases.
- The shared `Infra/PostgresFixture` (T005, Foundational) is a prerequisite for all UseCases.
- The 5 `UseCases/<Domain>/*.cs` files within a story are mutually independent → all [P] after that story's Domain build (T009 / T019) and the fixture (T005).

### Parallel Opportunities

- Entire US1 ∥ entire US2 (different files; share only the already-built fixture).
- US3 ∥ US1/US2.
- Within US1: T010–T014 ∥. Within US2: T016 ∥ T017, then T020–T024 ∥.
- Polish: T028 ∥ T029 ∥ T030.

---

## Parallel Example: User Story 1

```bash
# After T009 (generated) + T005 (shared fixture), the five demonstrations are independent files:
Task: "CrudUseCases.cs in tests/Dormant.FunctionalTests/UseCases/Todo/"
Task: "QueryUseCases.cs in tests/Dormant.FunctionalTests/UseCases/Todo/"
Task: "ConstraintUseCases.cs in tests/Dormant.FunctionalTests/UseCases/Todo/"
Task: "CustomScalarUseCases.cs in tests/Dormant.FunctionalTests/UseCases/Todo/"
Task: "ShapedReadUseCases.cs in tests/Dormant.FunctionalTests/UseCases/Todo/"
```

---

## Implementation Strategy

### MVP First (User Story 1 only)

1. Phase 1 Setup → 2. Phase 2 Foundational (fixture) → 3. Phase 3 (Todo module) → **STOP & VALIDATE**
   (run the Todo group, Docker up) → demo it as the MVP.

### Incremental Delivery

1. Setup + Foundational → project wired, orphans gone, shared fixture ready.
2. US1 Todo module → independently green → MVP.
3. US2 Scheduling module → independently green.
4. US3 Quickstart verified.
5. Polish (READMEs, formatting, full-suite, coverage cross-check).

### Parallel Team Strategy

After Setup+Foundational: Dev A → US1 (Todo), Dev B → US2 (Scheduling), Dev C → US3 + README polish.
The two domains share only the already-built fixture; their module files and `UseCases/<Domain>/`
folders don't overlap.

---

## Notes

- The use-case tests are the product AND the project's regression suite; "tests green" = feature done.
- Every constraint demonstration MUST insert violating data and assert the DB rejected it — declaring
  the constraint is not enough (SC-006).
- PostgreSQL-only via Testcontainers; Docker required for US1/US2 (not US3).
- Two domains = two DormantQL modules = two DB schemas in one database; no cross-domain data
  dependencies between tests.
- Keep all `.dqls`/`.dql` on current (post-012) syntax; lowercase aliases / trailing modifiers MUST
  NOT appear (SC-009).
- Commit after each task or logical group; stop at any checkpoint to validate a story independently.

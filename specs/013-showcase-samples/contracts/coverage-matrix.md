# Contract: Capability → Use-Case Coverage Matrix

The "contract" of this feature is that **every shipping Dormant capability is proven by at least one
named test case** (FR-004, FR-005, SC-002, SC-004) inside the single `tests/Dormant.FunctionalTests`
project. This matrix is the acceptance surface: each row maps to a concrete `[Test]` method whose name
communicates the capability. Names below are canonical proposals (wording may be refined, but the
mapping and the "name says the capability" property must hold).

## Todo module — `UseCases/Todo/`

| Capability cluster | Use-case test (proposed) | Class | Asserts |
|---|---|---|---|
| Insert + read by key | `Create_then_get_returns_todo` | `CrudUseCases` | round-tripped values |
| Update | `Update_marks_todo_done` | `CrudUseCases` | `done` flips |
| Delete | `Delete_removes_todo` | `CrudUseCases` | subsequent read empty |
| Full-entity query | `Todos_by_list_returns_all` | `QueryUseCases` | count + membership |
| Flat projection | `Todo_titles_projects_id_and_title` | `QueryUseCases` | projection type shape |
| Uniqueness constraint enforced | `Duplicate_list_name_is_rejected` | `ConstraintUseCases` | write rejected |
| Value-bound check enforced | `Negative_position_is_rejected` | `ConstraintUseCases` | write rejected |
| Custom scalar (inherited constraint) enforced | `Empty_title_is_rejected`, `Overlong_title_is_rejected` | `CustomScalarUseCases` | write rejected |
| To-many shaped read (1 round-trip) | `List_with_items_returns_nested_shape` | `ShapedReadUseCases` | nested immutable projection |

## Scheduling module — `UseCases/Scheduling/`

| Capability cluster | Use-case test (proposed) | Class | Asserts |
|---|---|---|---|
| Relationship navigation in predicate | `Bookings_by_resource_name` | `RelationshipUseCases` | filtered set |
| FK id scalar exposed | `Booking_exposes_resource_id` | `RelationshipUseCases` | `ResourceId` value |
| Inheritance flattening (read/write inherited members) | `Resource_carries_timestamps` | `InheritanceUseCases` | inherited columns persist |
| Inherited entity-level check enforced | `Inverted_timestamps_are_rejected` | `InheritanceUseCases` | write rejected |
| Multi-member unique enforced (`unique on (day, slot)`) | `Double_booking_same_slot_is_rejected` | `ConstraintUseCases` | write rejected |
| Entity-level check enforced | `Inverted_interval_is_rejected` | `ConstraintUseCases` | write rejected |
| To-one shaped read | `Booking_card_includes_resource` | `ShapedReadUseCases` | nested to-one |
| To-many shaped read (resource → bookings, backlink) | `Resource_schedule_includes_bookings` | `ShapedReadUseCases` | nested set, 1 round-trip |
| To-many shaped read (booking → participants, backlink) | `Booking_participants_includes_participants` | `ShapedReadUseCases` | nested set, 1 round-trip |
| Projection into user-owned record | `Booking_digest_into_record` | `ProjectionUseCases` | plain record materialized |
| Backlink-driven read (to-many via reverse nav) | `Resource_schedule_includes_bookings` + `Booking_participants_includes_participants` | `ShapedReadUseCases` | nested sets resolved via backlink (two single-level to-many shapes) |
| Mutation-level `with` value flow | `Book_with_participant_flows_id` | `ProjectionUseCases` | bound insert id flows to dependent insert |

## Cross-cutting acceptance

- **Structure (SC-005)**: the project has `Domain` (both modules' generated entities + user records),
  `Infra` (one PostgreSQL fixture), `UseCases/Todo` + `UseCases/Scheduling` (the tests) as distinct
  namespaces; the two domains are isolated modules (separate DB schemas).
- **Provider (FR-006)**: all tests run against ephemeral PostgreSQL (Testcontainers), no mocks.
- **Dual role (FR-007, SC-008)**: the project is part of `dotnet test`; its failures gate CI.
- **Enforcement (SC-006)**: every "constraint … rejected" row inserts violating data and asserts the
  database raised an error (`Throws(...)` → `Assert.That(rejected).IsTrue()`).
- **Build/CI (SC-007, SC-008)**: project in `Dormant.slnx` under `/tests/`; `dotnet build` + `dotnet
  test --solution` (CI) include it; warning-clean.
- **No stale syntax / no orphans (SC-009)**: all `.dqls`/`.dql` current syntax; old source-less
  `samples/Dormant.Sample.TodoApi`/`SchedulingApi` dirs + stale `bin`/`obj` removed.
- **Quickstart (SC-010)**: console still runs one-command from `samples/`; snippets current syntax.

## Capability completeness checklist (SC-002)

Basic CRUD ✓ · full-entity query ✓ · flat projection ✓ · relationships/navigation ✓ · FK id scalar ✓
· to-one shape ✓ · to-many shape ✓ · nested-in-nested shape ✓ · projection into user record ✓ ·
backlink-driven read ✓ · mutation-level `with` value flow ✓ · member constraint ✓ · entity-level constraint ✓ · multi-member
constraint ✓ · custom scalar (inherited constraints) ✓ · entity inheritance/composition ✓ ·
PostgreSQL provider ✓ · constraint enforcement proven ✓.

> Note: nested-in-nested collection shapes are intentionally NOT claimed — the generator does not
> support them (see plan.md / research.md); the to-many capability is covered by two single-level
> shapes (`resource_schedule`, `booking_participants`).

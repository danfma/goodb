# Phase 1 Data Model: Showcase Samples

Two self-contained domains live as separate DormantQL modules inside the single
`tests/Dormant.FunctionalTests` project. These are demonstration schemas chosen to exhibit the target
capabilities; they are not external contracts. All syntax is current (post-Feature-012).

> Namespace note: files live under the project's `Domain/` folder, so generated types land in
> `Dormant.FunctionalTests.Domain.Todo` and `Dormant.FunctionalTests.Domain.Scheduling`. Each module
> is its own DB schema, so the two domains share one database without table collisions.

---

## Todo domain — module `todo` (`Dormant.FunctionalTests.Domain.Todo`)

### Custom scalar

- **TodoTitle** `extending String` — `min_length(1)`, `max_length(200)`. Demonstrates that
  constraints declared on a scalar are inherited by every member typed with it.

### Entities

- **TodoList**
  - `id: Uuid` — `constraint primary`
  - `name: String` — `constraint unique as todo_list_name_key`
  - `items: Set<Todo>` — to-many backlink (driven by `Todo.list`)
- **Todo**
  - `id: Uuid` — `constraint primary`
  - `title: TodoTitle` — inherits the scalar's length constraints
  - `position: Int` — `constraint check (position >= 0)`
  - `done: Bool`
  - `list: TodoList` — required to-one (FK id scalar `ListId`)

### Capability coverage (Todo)

| Capability | Where |
|---|---|
| CRUD (insert/read/update/delete) | mutations + `GetAsync<Todo>` |
| Full-entity query | `todos_by_list` |
| Flat projection | `todo_titles` |
| Uniqueness constraint (enforced) | `TodoList.name unique` → duplicate rejected |
| Length constraint via custom scalar (enforced) | `Todo.title : TodoTitle` → over-long/empty rejected |
| Value-bound check constraint (enforced) | `Todo.position check (>= 0)` → negative rejected |
| To-many shaped read (single round-trip) | `list_with_items` → `select l { name, items: { title, done } }` |

---

## Scheduling domain — module `scheduling` (`Dormant.FunctionalTests.Domain.Scheduling`)

### Abstract base (inheritance/composition)

- **abstract entity Timestamped**
  - `created_at: DateTime`
  - `updated_at: DateTime`
  - `constraint check (created_at <= updated_at)` (entity-level; flattened onto each extender)

### Entities

- **Resource** `extending Timestamped`
  - `id: Uuid` — `constraint primary`
  - `name: String` — `constraint unique`
  - `bookings: Set<Booking>` — to-many backlink (driven by `Booking.resource`)
- **Booking** `extending Timestamped`
  - `id: Uuid` — `constraint primary`
  - `resource: Resource` — required to-one (FK id scalar `ResourceId`)
  - `day: Int` — calendar day key
  - `slot: Int` — discrete time slot
  - `start_at: DateTime`
  - `end_at: DateTime`
  - `participants: Set<Participant>` — to-many backlink (driven by `Participant.booking`)
  - entity-level: `constraint unique on (day, slot) as bookings_day_slot_key`
    (multi-member, value columns only — one booking per day + slot; relationship FKs are not valid
    `on (…)` targets, so `day` carries the multi-member demo while `resource` drives the shapes)
  - entity-level: `constraint check (start_at <= end_at)`
- **Participant**
  - `id: Uuid` — `constraint primary`
  - `booking: Booking` — required to-one (FK id scalar `BookingId`)
  - `name: String`

### User-owned record (for `into`)

- **BookingDigest** (`Dormant.FunctionalTests.Domain`) —
  `public sealed record BookingDigest(string ResourceName, int Slot);` — the Clean-Arch projection
  target.

### Capability coverage (Scheduling)

| Capability | Where |
|---|---|
| Multi-entity relationships + navigation | `Booking.resource`, `Participant.booking`, predicates |
| Entity inheritance/composition (flattened) | `Resource`/`Booking extending Timestamped` |
| Inherited entity-level check (enforced) | `Timestamped check (created_at <= updated_at)` rejected |
| Multi-member unique constraint (enforced) | `unique on (day, slot)` → duplicate day+slot rejected |
| Entity-level check (enforced) | `Booking check (start_at <= end_at)` rejected |
| To-one shaped read | `booking_card` → `select b { slot, resource: { name } }` |
| To-many shaped read (backlink) | `resource_schedule` → `select r { name, bookings: { day, slot } }` |
| To-many shaped read (backlink) | `booking_participants` → `select b { slot, participants: { name } }` |
| Projection into user record | `booking_digest … into Dormant.FunctionalTests.Domain.BookingDigest` |
| Backlink-driven read | `resource_schedule` to-many resolved via the `Booking.resource` reverse nav |
| Mutation-level `with` value flow | `book_with_participant` — bound Booking insert feeds Participant insert |

---

## Relationship summary

```text
Todo module:        TodoList 1 ──< Todo            (Todo.list → TodoList ; TodoList.items backlink)

Scheduling module:  Resource 1 ──< Booking         (Booking.resource ; Resource.bookings backlink)
                    Booking  1 ──< Participant      (Participant.booking ; Booking.participants backlink)
                    Resource, Booking ──▷ Timestamped (abstract base, flattened)
```

## Validation rules → enforced-constraint demonstrations

Every rule below maps to a use-case test that inserts violating data and asserts the database rejects
it (FR-012 / SC-006):

- TodoList.name unique → duplicate name rejected.
- Todo.title (TodoTitle) length bounds → empty / over-long title rejected.
- Todo.position `>= 0` → negative position rejected.
- Booking `unique on (day, slot)` → second booking of same day+slot rejected.
- Booking `start_at <= end_at` → inverted interval rejected.
- Timestamped `created_at <= updated_at` (inherited) → inverted timestamps rejected on a concrete row.

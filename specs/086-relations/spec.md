# Feature Specification: Relations — A Reference Is a Key

**Issue**: `#59`  
**Feature Branches**: `feat/relations-schema` (Part 1), `feat/relations-keys` (Part 2), `feat/relations-queries` (Part 3)  
**Status**: Part 1 in progress (Parts 1–4 decided by owner; Part 4 implemented by #146)

## Context

A reference is a member whose value is a key of another entity. It says every relation, so there is one place for
each: no `foreign key` declaration in `rules`, and no second member for the column.

```goql
entity Room {
  id: Uuid @primary;
  tenant_id: Uuid;
  code: String;
  name: String;

  rules {
    unique(tenant_id, code);
  }
}

entity Student {
  id: Uuid @primary;
  tenant_id: Uuid;
  name: String;

  rules {
    unique(tenant_id, id);
  }
}

entity Booking {
  id: Uuid @primary;
  tenant_id: Uuid;
  student: Student by (tenant_id shared, id) @when_deleted(delete);
  room: Room by (tenant_id shared, code);
}
```

Emits:

```sql
FOREIGN KEY ("tenant_id", "student_id") REFERENCES "student" ("tenant_id", "id") ON DELETE CASCADE,
FOREIGN KEY ("tenant_id", "room_code") REFERENCES "room" ("tenant_id", "code")
```

This specification covers the whole of `#59`, split into four sequential parts delivered in one release (`0.1.0-alpha.2`):

| Part | Branch | Scope |
| --- | --- | --- |
| **Part 1** | `feat/relations-schema` | Schema syntax (`by (…)`, `shared`, `shared with`, every part shared, `@when_deleted(restrict)`), DDL on PostgreSQL and SQLite, migrations reading/writing/reviewing the new form, converter, both grammars, completion, hover, and docs |
| **Part 2** | `feat/relations-keys` | Typed C# keys (`<Entity>Key` for every entity, `<Entity>By<Parts>` for alternate keys), AOT JSON converters, `GetAsync(key)`, entity properties replacing `<Ref>Id`, shaped target projections |
| **Part 3** | `feat/relations-queries` | Queries, parameters (`Room by (tenant_id, code)`), key comparisons, projections, backlink collections over alternate keys, writing by key and by parts, `insert` bindings |
| **Part 4** | *(pending owner decision)* | Migrations converting an existing member into a reference over the same column (`room_code: String` → `room: Room by (code)`) keeping the column and its data |

---

## Part 1: Schema, DDL, Migrations, Converter, and Tooling (`feat/relations-schema`)

### 1.1 Reference syntax

| Form | Meaning |
| --- | --- |
| `room: Room;` | By the primary key of `Room`, each part in a column of its own |
| `room: Room by (a, b);` | By exactly this key of `Room`, which is its primary key or an unconditional `unique` (no `where:`), in any order |
| `a shared` | The member `a` of the owner holds this part of the target key |
| `a shared with x` | The member `x` of the owner holds this part of the target key |

- **Names inside `by (…)`**: after `by`, every part name is of the target (a value member, a to-one reference, or a
  dotted `ref.part` matching a `primary`/`unique` target); only the name following `with` is of the owner.
- **Parentheses are required after `by`**, even for a single part: `room: Room by (code);`. Writing `room: Room by code;`
  or `room: Room by ();` is `ORM628`.
- **Optionality**: `?` stands on the type before `by`: `room: Room? by (tenant_id shared, code);`. Placing `?` after
  `by (…)` is `ORM628`.
- **Annotations** (`@when_deleted`, `@column`, `@unique`, `@index`, `@postgres::index`) follow `by (…)` and apply to
  the relation as a whole.
- **Contextual words**: `by`, `shared`, and `with` remain free as member, parameter, alias, and entity names
  (`by: String;`, `shared: Bool;`, `with: String;`, `room: Room by (shared shared with with);`).
- **Removed syntax (`ORM105`)**:
  - `Student(tenant_id: tenant_id)` and `Student(tenant_id: tenant_id)?` are removed (`ORM105`, showing the new `by (…)`
    form; collection options on a non-collection target without a matching member remain `ORM300`).
  - `foreign key` in `rules`, `@foreign_key` before an entity, and `add`/`remove foreign key` in `.goml` are removed
    (`ORM105`, pointing to a reference member with `by (…)`).

### 1.2 Column layout, naming, and target key validation

- **Column order**: the foreign key column order follows the target's matched `primary` or `unique` constraint,
  preserving byte-for-byte identical SQL when converting schemas from the previous form.
- **Own column names**:
  - Without `by`: single-column primary key keeps `<ref>_id` (or `@column("…")`); composite primary key uses
    `<ref>_<part>`.
  - With `by (…)` and one own column: `@column("…")` names that column if written; otherwise `<ref>_<part>` (so
    `student: Student by (tenant_id shared, id)` produces `student_id`, and `room: Room by (code)` produces
    `room_code`).
  - With `by (…)` and more than one own column: each own part uses `<ref>_<part>`; `@column("…")` is refused (`ORM341`).
  - With every part shared (zero own columns): no new column is added to the table; `@column("…")` is refused (`ORM631`).
- **Target key rules**:
  - A plain reference (no `by`) requires the target to have a primary key (`ORM166`).
  - A `by (…)` reference targets either the target's primary key or an unconditional `unique` (no `where:`) over the
    exact same columns in any order (`ORM352` otherwise; explains when only a partial `unique` with `where:` exists).
    The target need not have a primary key if `by (…)` targets a `unique`.
  - Every target part in `by (…)` must name a column-holding member (or `ref.part`) of the target (`ORM350`), and must
    be required, non-collection, and an identifying type (`ORM629`; e.g. optional members, collections, `Bytes`, and
    `JsonText` cannot be referenced).
  - Duplicate parts inside `by (…)` and keys exceeding 32 columns are `ORM628`.
- **Shared part rules**:
  - The owner holder (`a` in `a shared`, `x` in `a shared with x`) must be a declared or inherited value member or
    to-one reference of the owner (not the reference itself, not `@generated` or `@concurrency`, not circular), matching
    the target part's type/C# type (`ORM351`) and `@postgres::column_type` (`ORM394`). Two parts cannot map to the same
    target column through different owner columns (`ORM351`).
  - When the reference still has at least one column of its own, every shared owner member MUST be required (`ORM351`).

### 1.3 Every part shared (Section 5)

- Allowed (`ORM353` is removed): e.g. `room: Room by (code shared with room_code);` over an owner member that exists
  for its own reason, or when one of the shared members is the table's own primary key:
  ```goql
  entity Child {
    parent_id: Uuid @primary;
    tenant_id: Uuid;
    parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete);
  }
  ```
  emitting `FOREIGN KEY (tenant_id, parent_id) REFERENCES parent (tenant_id, id) ON DELETE CASCADE`.
- **Optionality**: only when every part is shared may a shared owner member be optional (`?`).
  - If at least one shared owner member is optional, the relation MUST be optional (`Room? by (…)`, `ORM630` otherwise):
    with any part missing there is no relation.
  - If every shared owner member is required, the relation MUST NOT be optional (`Room by (…)`, `ORM630` otherwise).
  - An all-shared optional reference adds no `AllOrNone` check constraint over the owner's own members: with any part
    missing, SQL `MATCH SIMPLE` treats the relation as absent.
- In Part 1, existing C# entity generation keeps `<Ref>Id`/`<Ref><Part>` for own columns and adds no extra property
  for zero-own-column references; typed key properties arrive in Part 2.
- Limits of Part 1, each an error at build time: a `with` binding that holds a primary key is neither assigned to nor
  compared with a reference by another key (`ORM065`; take the part with `returning`); a reference member of a
  `record` takes no `by (…)` (`ORM413`); a reference by another key with two or more columns of its own is not assigned
  (`ORM065`), there is no parameter type for another key (`ORM553` or `ORM065`/`ORM342` for the primary one), and
  references that hold different keys are not compared (`ORM065`/`ORM342`). A reference by another key that also shares
  a part is compared with a value through the member it refers by, `b.room.code == code`, and the `ORM342` of it says so.

### 1.4 Delete rules (`@when_deleted`, Section 6)

- `@when_deleted` accepts `delete` (`ON DELETE CASCADE`), `null` (`ON DELETE SET NULL`), and `restrict`
  (`ON DELETE RESTRICT`). Any other word or invalid placement is `ORM595`.
- `@when_deleted(null)`:
  - Requires an optional reference (`?`) and none of the cleared columns in the primary key (`ORM596`).
  - Clears the reference's own columns; when every part is shared, clears the optional shared members among them.
  - When the cleared columns are a strict subset of the foreign key's columns (own columns beside required shared
    columns, or optional shared columns beside required shared columns in an all-shared reference), emits
    `ON DELETE SET NULL ("col", …)` (PostgreSQL 15+) and requires `<GoodbDatabase>PostgreSql</GoodbDatabase>` (`ORM597`).
  - When every column of the foreign key is cleared (no shared columns, or all-shared where every shared member is
    optional), emits plain `ON DELETE SET NULL` on both PostgreSQL and SQLite.
- Changing a referenced key value that rows refer to is refused by the database; there is no `@when_updated` rule yet.

### 1.5 Databases and migrations (Part 1)

- **Byte-for-byte SQL**: converting a schema from `Target(a: b)` to `Target by (…)` produces byte-for-byte identical
  PostgreSQL and SQLite DDL and query/command SQL.
- **Migrations (`.goml`)**:
  - `create entity`, `adopt entity`, `external entity`, `add`, `alter`, and `restore` parse and write `by (…)` and
    `@when_deleted(restrict)`.
  - `migration create` compares the target key (`KeyParts`) and delete rule (`restrict` included) of every reference,
    including all-shared references that own no columns of their own.
  - Changing the key of a relation changes its columns and follows existing reference alteration rules (never by guess).
  - PostgreSQL and SQLite migration application, rebuild guards, `DerivedNames`, `ForeignKeysInDatabase`, `status`,
    `apply`, and `baseline` handle keys to a `unique`, all-shared references, and `ON DELETE RESTRICT` (`ORM598` on
    delete-rule or referenced-key divergence).

### 1.6 Converter and tooling (Part 1)

- `tooling/convert-annotations` rewrites `Target(a: a)` → `Target by (a shared, …)` and `Target(a: x)?` →
  `Target? by (a shared with x, …)` across `.goql`, `.goml`, `.cs`, and `.md` files (idempotently, preserving
  collection aliases and collection options, resolving the target's key from the file or project when present and
  leaving a note when the target's key cannot be determined).
- Tree-sitter (`goodbql`, `goml`), TextMate, and Zed `highlights.scm` recognize `by (…)`, `shared`, `with`, and
  `restrict`.
- Completion offers `by` after a reference target, target key parts inside `by (…)`, `shared` / `with` and compatible
  owner holders, and `delete` / `null` / `restrict` in `@when_deleted(…)`.
- Hover displays `ON DELETE RESTRICT`, column-scoped `SET NULL` for all-shared references, and the referenced key.
- Docs updated: `llms.txt`, `docs/guides/goodbql-schema.md`, `docs/guides/migrations.md`, `docs/guides/multi-tenancy.md`,
  `docs/guides/existing-databases.md`, `tooling/RELEASES.md`, and `CLAUDE.md`.

---

## Part 2: Typed Keys in C# (`feat/relations-keys`, Section 2)

- Every entity with a primary key gets `public readonly record struct <Entity>Key(…)` (accessibility follows
  `GoodbAccessibility`), including single-column primary keys (`StudentKey(Guid Id)`). No `<Ref>Id` property is
  emitted beside the key property.
- Alternate keys referenced via `by (…)` get `public readonly record struct <Entity>By<Parts>(…)` (PascalCase parts
  joined with `And`, in the target constraint's declared order, e.g. `RoomByTenantIdAndCode(Guid TenantId, string Code)`).
  When a `by (…)` key contains the whole primary key (e.g. `Student by (tenant_id shared, id)` where `id` is the
  primary key), the C# key type is `<Entity>Key` (`StudentKey`), because the primary key identifies the row and the
  owner holds the shared parts.
- Entity properties: `public required StudentKey Student { get; init; }`,
  `public required RoomByTenantIdAndCode Room { get; init; }` (nullable `T?` when optional, including all-shared
  references whose key is assembled from the owner's shared members).
- No implicit conversion from raw values to key types (prevents passing a `RoomKey` where a `StudentKey` is expected).
- AOT-clean `System.Text.Json.Serialization.JsonConverter<T>` generated per key type (no reflection): single-part keys
  serialize as their scalar value; multi-part keys serialize as JSON objects with property names matching their parts.
- `ISession.GetAsync` takes the typed key (`session.GetAsync(new StudentKey(id))`), inferring the entity type from the
  key type.
- Entities never hold the target entity; shaped queries generate projection types where `booking.Room.Code` compiles on
  both the entity and the shape, while `booking.Room.Name` compiles only on the shape.
- Diagnostic `ORM632`: generated key type name (`<Entity>By<Parts>` or `<Entity>Key`) collides with another type or
  member name.

---

## Part 3: Queries and Writing (`feat/relations-queries`, Sections 3 & 4)

- **Queries**:
  - `b.room.code` reads the row's column with no join; `b.room.name` joins `Room` over every pair of the key.
  - Unit parameters take entity keys: `student: Student` → `StudentKey`, `room: Room by (tenant_id, code)` →
    `RoomByTenantIdAndCode`. `ORM553` is removed. `shared` in a parameter or record `by (…)` is `ORM633`.
  - `==` / `!=` compares keys of the same type (`b.student == student`). Comparing a reference with a plain value is
    `ORM634` (tells the author to write `b.student.id == id` or pass a key); comparing incompatible key types is
    `ORM635`.
  - `select b { id; student }` projects the typed key.
  - Backlink collections (`bookings: Set<Booking>` in `Room`) join on the reference's key pairs, not only the primary key.
- **Writing**:
  - `b.student = student` writes the reference's own columns and checks shared parts (`SharedPartMismatchException`).
  - Writing by parts (`b.room.code = code`) requires every own part to be assigned; assigning a shared part directly,
    omitting an own part, mixing whole and part assignment, or assigning directly to an all-shared reference (`b.room = r`)
    is `ORM636`. So is a literal `null` beside a part that has a value (#116): an optional reference is there whole or not at
    all. A parameter that may be missing and a value with `??` stay with the `CHECK` of the table.
  - `with` bindings of `insert` hold `<Entity>Key` (primary key); assigning that binding to a reference by another key
    is `ORM637` (tells the author to take the part from `returning`).

---

## Part 4: Migrations Converting a Member Into a Reference (`feat/relations-migrations`, Section 7)

No new migration syntax is introduced; a scalar member becomes a relation (with one own part) using `rename` followed
immediately by `alter`:

```goml
alter entity Booking {
  rename room_code to room;
  alter room: Room by (tenant_id shared, code);
}
```

```sql
ALTER TABLE booking ADD CONSTRAINT booking_tenant_id_room_code_fkey
  FOREIGN KEY (tenant_id, room_code) REFERENCES room (tenant_id, code);
```

- **Fused change**: `rename` + `alter` are one change; the column transitions from its name before `rename` to its name
  after `alter`. If the column name is unchanged (`room_code`), the column is untouched and only the foreign key is
  added; if the column name differs, `RENAME COLUMN` runs first while preserving data.
- **Same member name**: `alter room: Room by (tenant_id shared, code);` over `room: String` renames column `room` to
  `room_code` and adds the foreign key.
- **Reverse direction**: `rename room to room_code; alter room_code: String;` drops the foreign key and keeps the column.
- **Type & nullability**: the column's type and the target part's type must match (`ORM236` otherwise); required↔optional
  changes follow existing `alter` rules.
- **Data integrity**: any row referring to a missing target fails the migration atomically; `create` adds a comment
  noting this (as for added `@unique`).
- **`create`** (#146): it writes the two lines where it is sure that both are one member, which is the same name or the same
  column, with the same type and size of the part. Where it is not sure it guesses no `rename`, and writes what it writes for
  any two members.
- **What names the member** (#146) goes on naming its column, `room.code` from then on. A member that is the whole primary
  key, that another relation shares, or that a policy or an index with a call reads, is refused with `ORM236`, since none of these takes a part.
- **SQLite**: rebuilds the table preserving data.
- **Multiple own parts**: keep the scalar members and add an all-shared relation over them:
  `add room: Room by (tenant_id shared, floor shared with room_floor, code shared with room_code);`.
- Diagnostics `ORM638`–`ORM639` are reserved for any Part 4-specific migration refusals if needed.

---

## Diagnostics

### Added (`ORM628`–`ORM639`)

| Code | Part | Severity | Meaning |
| --- | --- | --- | --- |
| `ORM628` | 1 | Error | Invalid `by (…)` key clause (missing parentheses, empty, duplicate part, `?` after `by`, `by` on non-reference, malformed `shared`/`with`, >32 columns) |
| `ORM629` | 1 | Error | Target part in `by (…)` cannot be part of a key (optional, collection, or non-identifying type) |
| `ORM630` | 1 | Error | Optionality mismatch on an all-shared reference (optional shared member requires `?`; all-required shared members cannot be `?`) |
| `ORM631` | 1 | Error | `@column("…")` on an all-shared reference (has no column of its own) |
| `ORM632` | 2 | Error | Generated key type name (`<Entity>By<Parts>`) collides with another type or member |
| `ORM633` | 3 | Error | Invalid `by (…)` on a parameter or record (e.g. `shared` in a parameter or record, or `by` on a non-entity) |
| `ORM634` | 3 | Error | Reference compared directly with a plain value instead of naming the part (`b.student.id == id`) or passing a key |
| `ORM635` | 3 | Error | Comparison or assignment between incompatible key types |
| `ORM636` | 3 | Error | Invalid assignment to a shared part, incomplete assignment by parts, or direct assignment to an all-shared reference |
| `ORM637` | 3 | Error | `insert` binding (primary key) assigned to a reference by another key |
| `ORM638`–`ORM639` | 4 | *(Reserved)* | Reserved for Part 4 (converting a member into a reference in migrations) |

### Changed or removed

| Code | Change |
| --- | --- |
| `ORM105` | Also reports removed `Target(a: b)` shared-part syntax (showing the `by (…)` form) and removed `foreign key` / `@foreign_key` |
| `ORM350` | Unchanged (unknown target member in `by (…)` that has no column) |
| `ORM351` | Unchanged (unfit owner member holding a shared part, including optional holder when reference still owns columns) |
| `ORM352` | Generalized: parts in `by (…)` do not match the target's primary key or any unconditional `unique` (no `where:`) |
| `ORM353` | **Removed** (every part shared is now allowed) |
| `ORM354` | **Removed** (superseded by `ORM628` for `by (…)` and `ORM105` for old `Target(…)` syntax) |
| `ORM553` | **Removed in Part 3** (single-part entity keys are valid parameter types) |
| `ORM595`–`ORM598` | Updated for `@when_deleted(restrict)` and all-shared optional `@when_deleted(null)` |

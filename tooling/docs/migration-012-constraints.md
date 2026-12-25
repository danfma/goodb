# Migration Guide — Feature 012 (EdgeQL-Style Constraints + PascalCase Types)

> **Superseded in part (028).** The `constraint …;` blocks this guide describes were replaced by annotations
> (`@primary`, `@unique`, `@check`, …). See "Annotations" in [the schema guide](../../docs/guides/goodbql-schema.md);
> `tooling/convert-annotations` rewrites a file.

Feature 012 is a **breaking (MAJOR)** change to the GoodbQL schema language. This guide lists every
change and how to migrate your `.goql` files. The compiler flags removed syntax with
source-located diagnostics (`ORM003`, `ORM105`) pointing at the new form.

## 1. Value types are now PascalCase

The lowercase type aliases are removed. Rename every value type:

| Old (removed) | New |
|---------------|-----|
| `str` / `string` | `String` |
| `int` / `int32` | `Int` |
| `int64` / `long` | `Long` |
| `int16` | `Short` |
| `float32` / `float` | `Float` |
| `float64` / `double` | `Double` |
| `decimal` | `Decimal` |
| `bool` / `boolean` | `Bool` |
| `uuid` | `Uuid` |
| `datetime` | `DateTime` |
| `date` | `Date` |
| `json` | `Json` |
| `bytes` | `Array<Byte>` (planned) |

A leftover lowercase type now reports **ORM003**. Built-in type names are reserved (an entity may not
be named `Date`, `String`, etc.).

## 2. Member rules move from modifiers to annotations

The trailing `primary` / `concurrency` / `db("…")` modifiers are removed. Write annotations in front of the member:

| Old (removed) | New |
|---------------|-----|
| `id: uuid primary;` | `@primary id: Uuid;` |
| `version: int concurrency;` | `@concurrency version: Int;` |
| `email: str db("email_col");` | `@column("email_col") email: String;` |

A leftover modifier reports **ORM105** with the new text. A member with no rules keeps the plain `name: Type;` form.

## 3. Constraints

Written in front of a member, a scalar or an entity. Parentheses are left out when there is no argument; values are
positional.

```dqls
@unique(email, name: "users_email_alt") # entity-level / multi-field
@check(age >= 0) # cross-field boolean expression
entity User {
  @primary id: Uuid;
  @unique(name: "users_email_key")
  @max_length(255)
  @regex("^[^@]+@[^@]+$")
  email: String;
  @range(0, 130) age: Int;
  @one_of("Active", "Closed") status: String;

}
```

Standard library: `unique`, `check`, `one_of`, `max`, `min`, `max_exclusive`, `min_exclusive`,
`max_length`, `min_length`, `length`, `range`, `regex`, plus `primary` / `concurrency`.

- `name: "…"` pins the SQL constraint name (else a deterministic default). Duplicate names in a
  module report **ORM032**.
- A type-incompatible constraint reports **ORM030**; an unknown annotation **ORM106**; a missing
  referenced member **ORM031**.
- `check` references the entity's own columns only — there is no relationship navigation.

## 4. Annotations (metadata)

```dqls
@column("note_title") title: String;
```

`@column("…")` sets the database column name (replaces `db("…")`). Unknown annotation names report
**ORM106**. Constraints on reference and collection members are not supported (ORM036).

## 5. Custom scalar types

```dqls
@min_length(3)
@max_length(30)
scalar Username extending String;

entity Account { @primary id: Uuid; handle: Username; }
```

A member typed with a scalar inherits the scalar's constraints. Scalars must be declared **before**
use. An unknown base reports **ORM033**.

## 6. Inheritance & composition

```dqls
@check(created_at <= updated_at)
abstract entity Timestamped {
  created_at: DateTime;
  updated_at: DateTime;
}

entity Article extending Timestamped {
  @primary id: Uuid;
  @max_length(200) title: String;
}
```

`abstract entity` emits no table; `extending` flattens inherited members + constraints into the
concrete entity's single table. Bases must be declared before use. A duplicate member name or unknown
base reports **ORM034**.

## Provider notes

- **PostgreSQL** (primary): every constraint kind enforced, including `regex` (`~`).
- **SQLite**: all enforced except `regex` (no native REGEXP) — omitted at the database level.

# Feature 101: a function over a member, and nulls that are the same

An index (063) named members, and parts of references (096). It takes the call of a declared function (042) too, and may
take two nulls for one value (#203). The two forms land one after the other.

## 1. A function over a member

```goql
function lower(value: String): String = "lower"

entity User {
  id: Uuid @primary
  email: String
  name: String
  day: Date

  rules {
    unique(lower(email))
    index(lower(name) desc, day)
  }
}
```

- **FR-001**: The call of a declared `function` is a member of the key of `index(…)`, `postgres::index(…)` and `unique(…)`,
  beside plain members and parts of references, with `asc`, `desc` and `where:` as they are beside a member. It is written
  `name(…)`, or `module.name(…)` for a function of another module (049). An index that a template declares calls the
  function of the module where it is written, as a default does (072).
- **FR-002**: An argument is a value member of the entity or a literal: no arithmetic, no other call, no value of the
  session and no part of a reference (`ORM692`). A reference and a collection of entities are no value (`ORM508`), and a call
  that names no member is refused, as it gives every row the same value (`ORM508`).
- **FR-003**: The call is held to the declaration as a call of a unit is: how many arguments, their types, and no optional
  member for a parameter without `?`. The function needs a name on each database that has the index. What does not fit is
  `ORM508`.
- **FR-004**: A `unique` with a call is a unique **index** and no constraint, as one with `where:` is. No reference, `Map` or
  `GetAsync` relies on it, and `matched by` does not name it. `else discard` without `matched by` meets it as any other
  unique key.
- **FR-005**: The SQL of the call is that of a unit, so the database finds the index for a query that writes the same call.
- **FR-006**: The derived name is made of the name of the function in GoodbQL and of the columns that it reads:
  `user_lower_email_key`. Two calls that only differ in a literal need `name:` (`ORM032`).
- **FR-007**: The function has to give the same for the same value. The build cannot know it: PostgreSQL refuses one that is
  not `IMMUTABLE`, and SQLite one that is not registered as deterministic, when the index is made.

### Migrations

- **FR-010**: A migration writes the call as it is declared, and the function has to be in the migrations as it has for a
  default (066): `create` writes `create function` before it, `drop function` of one that an index calls is refused, and so is
  an `alter function` whose signature the index does not fit. An `alter function` that gives another function of the database
  makes the index again.
- **FR-011**: The index follows a rename of a member that the call reads, and goes with it.
- **FR-012**: `rename module` changes the calls of its functions.

### What a database has

- **FR-020**: An expression of the catalog is compared with what the database itself makes of the declared one. PostgreSQL
  writes both back, over a temporary copy of the table in a transaction that is rolled back; on SQLite the tokens are
  compared, as those of a condition are. One that differs is another index: `ORM574` in `status`, `ORM575` for an `adopt`. One
  that could not be compared is a warning of `status` and `baseline` with the reason, and is not adopted: whether two rows
  are one depends on what the index is over.
- **FR-021**: A collation is compared, for an expression and for a plain column: an index that orders by another one than its
  column, or than its expression has by itself, is another index, and the message names the collation. No form says a
  collation, so such an index stays in `postgres::sql`.

## 2. Nulls that are the same

```goql
rules { unique(shop, code, nulls: same) }
```

- **FR-030**: `nulls: same` in a `unique(…)` of `rules` makes two nulls one value; null stays apart from every value, an empty
  text and a zero included. It stands beside `where:`, `name:` and calls. `same` is the one value that it takes, and `index`
  does not take it (`ORM109`).
- **FR-031**: A column of the key has to be of an optional member or reference, or of an optional member that a call reads.
  Else it changes nothing, and is `ORM510`.
- **FR-032**: PostgreSQL has `CREATE UNIQUE INDEX … (shop, code) NULLS NOT DISTINCT`. SQLite has
  `CREATE UNIQUE INDEX … (shop, ifnull(code, ''), code IS NULL)`: each column that may be null, and each call, takes two
  places. That of a `Decimal` is `ifnull(price, '0') COLLATE goodb_decimal`, since the function loses the collation of the
  column, and `1.0` and `1.00` are one value.
- **FR-033**: It is an index and no constraint, as FR-004 says of a call.
- **FR-034**: Migrations add, adopt and remove it. A member that turns optional or required makes the index of SQLite again.
- **FR-035**: `status` and `adopt` compare it both ways: PostgreSQL by its catalog, SQLite by the key. `adopt` takes the index
  of a constraint `UNIQUE NULLS NOT DISTINCT`, and the removal of such an index drops the constraint, if there is one.
- **FR-036**: PostgreSQL before 15 answers with a syntax error, and the migration leaves nothing. Goodb does not ask for the
  version first: the build does not know it, and no other statement does.

## Decided here

- The issue shows `UNIQUE NULLS NOT DISTINCT (shop, code)`, the constraint. It is an index on PostgreSQL too: it refuses the
  same rows with the same error, takes `where:` and a call, and is one thing in both databases.
- A function that gives `T?` over members that all have a value does not count as an optional member: the issue asks for one
  among the names.

- A reference of one column is refused as an argument. The issue says members and literals, and the column of a reference
  follows the key of its target.
- An optional member needs a parameter with `?`. A unit writes `??` there, and an index has no such form.
- `include:` takes no call.
- A `unique` over a function that gives a `Decimal` is refused where the project has SQLite (`ORM508`): SQLite would compare
  the texts, and `1.0` and `1.00` would be two values.

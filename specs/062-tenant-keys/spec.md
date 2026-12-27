# Feature Specification: The Tenant In A Key, And The Column Type Of A Function

**Feature Branch**: `062-tenant-keys`

**Created**: 2026-12-27

**Status**: Implemented

## Part 1: `@default(session::x)` on a member of a composite key

```goql
session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id)
@primary(tenant_id, id)
entity Operation {
  tenant_id: Uuid @default(session::tenant_id);
  id: Uuid;
  name: String;
}
```

A tenant that leads the key was `ORM156`, so every `insert` took as a parameter what the session holds.

### Requirements

- **FR-001** A member of a primary key of several parts takes a default from a session value. The same holds for one that
  a trait or an abstract entity declares: the entity whose key it becomes a part of is judged.
  All the parts may: `@primary(tenant_id, user_id)` is a table with one row for each user, and a second `insert` of the
  session fails by the key.
- **FR-002** `ORM156` stays for a literal or `std::now()` on a part of a key (a key has no value of the schema), and for
  any default on a key of one member (every row that a session inserts would have the same key). Each message says why.
- **FR-003** An `insert` that leaves the member out writes the value of the session; one that writes it wins.
- **FR-004** Nothing else is new. The key of a result, of `returning` and of a `with` binding is read from the row that was
  written, so it is whole; `on conflict` compares the columns that the statement writes; a reference that shares the part
  (040) compares its key with the value of the session before anything is sent. `GetAsync` takes a whole key from the
  caller, as before: it does not fill a part of it from the session.
- **FR-005** The column has the default on PostgreSQL, as a column outside a key does. SQLite binds the value in the
  `insert`, and isolates nothing. A migration adds and drops the default of a key column (`alter member`) with rows in
  the table; a change of the key itself is still written with `declare`.

### Open

A reference takes no `@default`, so `shop: Shop @default(session::shop_id)` is refused (`ORM036`), in a key or not.
Whether it should, and what a reference to a composite key would take, is not decided.

## Part 2: `@postgres::column_type` on a declared function

```goql
function is_open(period: String @postgres::column_type("daterange")): Bool = postgres::"pg_catalog.upper_inf";
function hull(one: String @postgres::column_type("daterange"), other: String @postgres::column_type("daterange")):
  String @postgres::column_type("daterange") = postgres::"public.hull";
```

An argument that is no parameter is cast to the declared type, so a `daterange` column reached `upper_inf` as `text`,
which PostgreSQL has no such function for (`42883`).

### Requirements

- **FR-006** A parameter and the result of a `function` take `@postgres::column_type`, after the type and its `?`, with the
  rules of a member (044): only a `String` or a `Uuid`, and `ORM390` to `ORM393`. Any other annotation there is `ORM036`.
- **FR-007** An argument for such a parameter that reads a column of that very type is passed as it is. Everything else is
  cast to the type: another column, a parameter, a session value, a literal, what is computed. A text type is cast to
  without its length, which an explicit cast would cut to.
- **FR-008** A result with a column type is a value of that column type, as a column is: it is read as the GoodbQL type,
  meets a column or a value as a column does, and goes to a function of the same type as it is. It was a few lines, since
  the rules of 044 already follow where a value comes from.
- **FR-009** Without the annotation nothing changes, and on SQLite the annotation changes nothing.
- **FR-010** `migration status --check` and `apply --project` ask the database for the function with the annotated types
  of its parameters. As before, they do not ask what it returns.
- **FR-011** The language server reports what the build reports, and hover over the function and its parameters shows the
  annotation.

### Not done

A collection parameter takes no column type (`daterange[]`). The casts of 044 are not extended: a type that PostgreSQL
does not convert to from `text` fails when the statement runs.

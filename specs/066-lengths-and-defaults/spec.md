# Feature Specification: A length of two bounds, and a default of a function

**Feature Branch**: `066-lengths-and-defaults`

**Status**: Implemented

## `@length(min, max)`

```goql
sku: String @length(3, 20);
body: Bytes @length(1, 4096, name: "body_size");
scalar Code extending String @length(2, 8);
```

- One constraint, which holds both bounds: characters of a `String`, bytes of a `Bytes`. The order is that of
  `@range(min, max)`. Its derived name is that of `@length(n)`, `{table}_{column}_len`.
- `@length(n)` is as it was, the text of the DDL included.
- A least length above the most is `ORM118`, which says which is over which. `@range` is refused in the same way, its
  bounds compared by value; it took them in any order when this was written.
- Beside `@min_length` or `@max_length` it is one more constraint, as `@range` is beside `@min`.
- Migrations write and read it, and one that only widens cannot fail.

## `@default(f())`

```goql
function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7";
function next_code(prefix: String): String = "public.next_code";

entity Product { id: Uuid @primary @default(uuidv7()); code: String @default(next_code("P")); }
```

Goodb has no function of its own that makes a value in C#. A value made in C# is passed by the application.

- The function is one that the **module where the default is written** declares (042), or one of another written
  `module.name(…)` (072); never `module::`. Its arguments are literals: a text, a number,
  `true` or `false` (`ORM525` for anything else). Its result is the type of the member, and a result that may be NULL
  goes on an optional member alone. What does not fit is `ORM156`.
- It may be on the only member of a primary key, unlike a literal. A part of a key of several members takes none.
- An `insert` that leaves the member out, of a mutation or of a migration (031), calls the function in the statement;
  the column has it as its default too.
  No `overwrite` is needed to assign the member.
- A shared part of a key (040) that the function fills is compared in the statement, which calls the function again: a
  function that gives another value at each call fails that comparison, and the member is then assigned.
- `on conflict` over a key of one member that the function fills and the insert leaves out can never meet a row:
  `ORM526`. Over a `@unique` member it is taken, as a function may give one value to several inserts (the user of the
  session).
- PostgreSQL: `DEFAULT f()`. SQLite: `DEFAULT (f())`, which `CREATE TABLE` takes for any function and which needs the
  function to be registered on the connection that inserts. `ALTER TABLE ADD COLUMN` takes none, so a migration builds
  the table again.
- A function with no name for a database gives the column no default there, and the unit that would call it throws, as
  any call of it does.

### Migrations

A migration file says all it needs, so it declares the functions that its defaults call, as it declares session values:

```goql
create function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7";
alter function uuidv7(): Uuid = postgres::"public.uuidv7";
drop function uuidv7;
```

- `create` writes `create function` before the first default that calls it, and `alter function` when the declaration
  changes. It removes none by itself: one that the schema no longer declares is a `drop function` in a comment, and a
  new signature of one that a default calls is a comment too. A function that moved to another module (072) is the
  exception, as nothing is lost with its former declaration.
- A default that calls a function which no statement declared is refused, and so is `drop function` of one that is read.
- The function has to be in the database when the column is made. A `postgres::sql { … }` block written before the
  statement that uses it may create it.
- A required member with such a default goes to a table with rows without a `todo`, and each row gets its own call.
  SQLite rebuilds the table, and `apply` has no function of the application: one that SQLite has not stops the migration
  when there are rows.

# Feature Specification: The size of a column is of its type, and `column_type` has the last word

**Feature Branch**: `079-sized-types`

**Status**: Approved

The owner approved on 2026-12-27: `String(n)` and `Decimal(p, s)`; `@postgres::column_type` over every type, with its
table of compatible types; `force: true`; a column smaller than the size being an error; and that `@length(n)` goes
away.

Two decisions are readings that the owner may change: a decimal with too many digits after the point for its column is
refused in C#, and `DecimalPlaces` is public because generated code calls it.

## Summary

```goodbql
scalar Code extending String(8);

entity Product {
  id: Uuid @primary;
  name: String(120);                                           # varchar(120)
  price: Decimal(18, 2) @min(0);                               # numeric(18,2), and a CHECK
  secret: String(200) @min_length(12);                         # the size, and a rule over the value
  tax_id: String @postgres::column_type("varchar(11)");        # the last word
  rate: Decimal(10, 4) @postgres::column_type("numeric(12,6)");
  legacy_total: Decimal @postgres::column_type("text", force: true);
}
```

**The type gives the column its default; `@postgres::column_type` replaces it whole, on PostgreSQL, with its size,
for every GoodbQL type.**

`@max_length(n)` and `@length(min, max)` stay what they are: rules over values (a `CHECK`). The size is of the column.

## Sizes

- `String(n)` is `varchar(n)`, with `n` from 1 to 10485760. `Decimal(p, s)` is `numeric(p, s)`, with `p` from 1 to 28
  (what a C# `decimal` holds) and `s` from 0 to `p`. `String` stays `text` and `Decimal` stays `numeric`.
- `Decimal(p)` is refused (`ORM568`): write `Decimal(p, 0)`. A number that is out of range is `ORM568` too.
- A size stands on a member, of an entity, a `trait` or a `record`, on the base of a `scalar` and in an `alias`. Anywhere else it is `ORM569`: any other
  type, a parameter, a result, a `function`, a `session` value, an element of a collection, a key of a `Map`, a member
  that names a `scalar` or an `alias` (write the size where that one is declared). A `scalar` that has a size cannot be
  the element of a collection, as one that has a constraint cannot.
- The C# type does not change, and two sizes of one type compare and assign as before.

## `@postgres::column_type` on every type

It wins over the size of the type. The column has to hold what the type promises, else it is `ORM393`, which says both
sizes and the ways out (a smaller size in the type, a larger column, `force: true`):

- `String(120)` over `varchar(11)`; `Decimal(18, 2)` over `numeric(10,2)` (digits before the point) or
  `numeric(18,1)` (digits after it).
- A rule that is over the size of the column: `@max_length(200)`, `@length(1, 200)` or `@min_length(200)` over
  `varchar(11)`. `@max_length(11)` over `varchar(11)` is allowed, since SQLite has the rule alone.

A larger column is right, and so is a type without a size over a column that has one.

### Which column types a type may have

The names are those of PostgreSQL, unqualified. A type that is not here is `ORM393`, which says what the type takes,
why this one is not there, and the way out: `force: true`.

| GoodbQL type | Column types |
| --- | --- |
| `String` | any |
| `Uuid` | `uuid`, `text`, `varchar`, `varchar(n)` with n ≥ 36, `char(36)` |
| `Byte`, `Short` | `smallint`, `integer`, `bigint`, `numeric` |
| `Int` | `integer`, `bigint`, `numeric` |
| `Long` | `bigint`, `numeric` |
| `Decimal` | `numeric`, `numeric(p, s)` |
| `Float` | `real`, `float8` |
| `Double` | `float8` |
| `Char` | `text`, `varchar`, `varchar(n)` |
| `Bool` | `boolean` |
| `DateTime` | `timestamptz` |
| `LocalDateTime` | `timestamp` |
| `Date` | `date` |
| `Time` | `time` |
| `Json` | `jsonb` |
| `JsonText` | `json` |
| `Bytes` | `bytea` |

`char(1)` is not there for `Char`: PostgreSQL reads a space kept in it as no character, which a `char` cannot be.
Every line of the table is proved on PostgreSQL by `ColumnTypeTableConformanceTests`.

The other names PostgreSQL has for these (`int2`, `int4`, `int8`, `int`, `decimal`, `float4`, `bool`, `bpchar`,
`character`) are the same types. Nothing else is listed until a test shows it written, read, compared and ordered as
C# does.

### `force: true`

`@postgres::column_type("text", force: true)` skips that check and only that one. The text is still read by the rules
of `ORM392`, and the casts are written as for any other column. The author answers for what the database then does.
`force: false` is as if it were not there, and a `force: true` that was not needed is accepted in silence. A change that
only adds or removes `force` is no change of the database.

## The SQL (PostgreSQL)

A size is the column type `varchar(n)` or `numeric(p,s)`, so the casts of spec 044 hold: what meets the column is cast
to it, the column never is, what is read comes back in the type of the member.

**A cast never cuts or rounds**: it is written without the size (`$1::varchar`, `$1::numeric`), except for `Uuid`,
which always fits. A filter `price == 1.239` over `numeric(18,2)` finds no row.

## Decimals that PostgreSQL would round

PostgreSQL rounds in silence what is written to `numeric(p, s)`. A parameter assigned to such a column that has more
decimals than it holds (zeros at the end do not count) is refused in C#, before anything is sent, with the member, the
number of decimals of the value and the size, never the value. It is for `Decimal(p, s)` and for a `numeric(p, s)` of
`column_type`. On SQLite the limit is that of the type. What SQL computes is rounded by the database.

Since issue #72, every value of C# that may reach the column is held: a parameter in a branch of `? :` or on a side of
`??` and `??=`, a session value (also of `@default(session::x)`) and the value of a `with` binding, although the
database may not take it. A binding is looked at before the statement that sends it, and the refusal then forbids the
commit (070).

- A member of a `record` is held as a parameter is, be it a parameter itself, an item of a list that is inserted (055) or
  an item of a collection (048): every item before the first statement runs. An insert from a list holds it to the column
  of the insert and to that of the update of its conflict. A value to compare, as that of `-=`, is not held.
- A literal that a unit assigns and the size does not hold, or that a `numeric(p, s)` of `column_type` would round, is
  `ORM570` at the build, alone or as a branch of `? :` and `??`. An `external entity` is not judged.

## SQLite

SQLite has no size. The table gets a `CHECK` with a name of its own (`{table}_{column}_size`):

- `String(n)`: `length(column) <= n`.
- `Decimal(p, s)`: the value lies strictly between `-(10^(p-s) - 5·10^-(s+1))` and its opposite. Those are exactly the
  values that `numeric(p, s)` refuses on PostgreSQL, which rounds first. What SQL computes with more decimals is kept as
  it is on SQLite and rounded on PostgreSQL.

`@postgres::column_type` changes nothing on SQLite. A column of a reference has no check of its own: its foreign key
holds it to a key that has one.

## `@length(n)`

`@length(n)` alone meant "exactly n", and everybody read "up to n". It is refused (`ORM118`), with the ways out:
`String(n)`, `@max_length(n)` or `@length(n, n)`. `tooling/convert-annotations` rewrites it to `@length(n, n)`.
A migration that is recorded in `migrations.lock` still replays it; a new one is refused.

## Rules that the size makes useless or impossible

`ORM570`: `String(120) @max_length(120)` or more; `String(8) @min_length(9)`; `@length` in the same way; a value of
`@one_of` or `@default` that does not fit; for a `Decimal`, a bound or a value with more decimals or more digits than
it has.

## Migrations

- `create` writes the size on the member (`name: String(120);`). A larger size, or no size, is `alter`. A smaller size,
  or from no size to one, is refused (`ORM255`): write it with `declare`, since a value that is there may not fit.
- That holds under a `column_type` that leaves the column as it is, since SQLite holds the size; `restore` too.
- A member goes back to the column of its GoodbQL type by `alter` only when that column holds every value of the one it
  leaves (`Int` from `smallint`, not from `bigint` or `numeric`); any other is written with `declare`.
- A part of a key of several is judged by its type and column type when it is restored, not by its size; the foreign
  key holds the column to the key.
- `migration rebase` gives a line to a new file, so it judges it as `migration lock` does.
- The members of a `record` change as those of an entity do: `alter` for a larger size, `declare` for the others.
- `numeric`: allowed with as many or more digits before the point and as many or more after it.
- PostgreSQL does not read the table for a larger `varchar(n)` or a larger `numeric(p, s)` with the same `s`.
- The size of a key goes to the columns of its references and changes with it.
- `apply` and `status` compare the size of an `external entity` with that of its table: a smaller column is refused.

## Diagnostics

| Id | |
| --- | --- |
| `ORM118` | `@length(n)` |
| `ORM392` | the text is not the name of a type |
| `ORM393` | the GoodbQL type, its size or a rule cannot be kept in that column type |
| `ORM394` | two column types for one column, two sizes of a shared part included |
| `ORM255` | (migrations) a change of column type that has to be written with `declare` |
| `ORM568` | a size that is not one |
| `ORM569` | a size where none is taken |
| `ORM570` | a rule or a value that the size makes useless or impossible |

# Feature Specification: The type of a column in one database

**Feature Branch**: `044-column-types`

**Status**: Implemented

## Summary

```goodbql
id: Uuid @primary @postgres::column_type("varchar(36)");
email: String @postgres::column_type("public.citext");
scalar Address extending String @postgres::column_type("inet");
```

A member or a `scalar` says which PostgreSQL type its column has. The C# type does not change: Goodb writes the casts in
the SQL. It is for databases whose columns are not of the types that Goodb creates (a `Uuid` kept in `text`), and for
types that Goodb does not have (`citext`, `inet`, an `enum`).

## The annotation

- It goes after the type of a member, or after the base type of a `scalar`. On a reference, a collection, an entity, a
  module or an alias it is `ORM101`, as any annotation that does not stand there.
- It takes a database: `@column_type("…")` alone is `ORM390`, whose message says to write
  `@postgres::column_type("…")`.
- `@sqlite::column_type` is refused (`ORM391`): SQLite has no type of a column that a value is converted to.
- A member of a scalar that has a column type has it too. A member that writes another one is `ORM394`; writing the same
  one is allowed.
- A reference takes none of its own: its column has the type of the key that it points to, part by part for a composite
  key, parts shared by two references included. Two key types that would give one shared column two column types are
  `ORM394`.
- A member of a collection of values (`Set<Address>`) over a scalar with a column type is `ORM393`: arrays are not
  supported.

## The text

```
type     := name [ "(" digits [ "," digits ] ")" ]
name     := identifier [ "." identifier ]
identifier := [A-Za-z_][A-Za-z0-9_]*
```

Anything else is `ORM392`, `text[]`, `double precision` and `"Mood"` included: the text is written into SQL and is never
SQL of its own. It is written **unquoted**, so that `varchar`, `char`, `timestamptz` and the rest keep their meaning (a
quoted `"char"` is another type of PostgreSQL). PostgreSQL folds an unquoted name to lower case, so Goodb does: a type
created as `"Mood"` cannot be named.

## Which types a member may have

| GoodbQL type | Column types |
| --- | --- |
| `String` | any: every type has a text form |
| `Uuid` | `uuid`, `text`, `varchar`, `varchar(n)` with n ≥ 36, `char(36)` |
| every other type | none (`ORM393`) |

The names of the `Uuid` row are unqualified. The types of that row hold a `Guid` as its 36 characters in lower case,
which PostgreSQL writes, so equality and order are those of `Guid` in C#. A `char(n)` with n > 36 pads, so it is not on
the list; a `varchar(n)` with n < 36 does not hold a `Guid`. Text does not do for `Decimal`, which would order `"10"`
before `"9"`, and nothing else is on the list until it is shown to compare and order as C# does.

A `String` compares, orders, and has `Min`/`Max` **as the column does**: `citext` without regard to case, an `enum` in
the order of its labels, `inet` by address.

## The SQL (PostgreSQL)

SQLite, and every schema without the annotation, keep their SQL byte for byte.

1. **What is compared with the column is cast to the type of the column**: a parameter (`$1::varchar(36)`,
   `$1::public.citext`, `$1::mood[]` for a list), a computed value (`CAST(lower($1) AS public.citext)`), another column.
   A literal is left, since PostgreSQL reads an untyped literal as the type of what it meets.
2. **The column is never cast to compare it**, so its index is used. Casting the column reads the whole table.
3. Between two columns of different types, the side that stands lower in the key of its table is cast: a column outside
   the key before a part of a composite key, and a part before a key of one column, so that the index of the key is used.
   It is the column that is in the key, by whichever member it is read: one that several members hold (040) is in the
   key when any of them is.
4. **What is written to the column** is cast the same way. For a `String`, the cast is written **without the length**
   (`$1::varchar`, `$1::bpchar` for `char(n)`): an explicit cast to `varchar(n)` cuts a longer value without an error,
   and a comparison would find a row that C# says is not equal. The column then refuses a value that is too long. A `Uuid`
   is always 36 characters, so it keeps the length.
5. **What is read is cast to the type of the member** (`id::uuid`, `address::text`), only where it is selected or
   returned. Inside subqueries, orders, `distinct` and aggregates the column is as it is.
6. A function of texts (`Contains`, `StartsWith`, `ToLower`, `Length`, concatenation, a pattern, `@regex`,
   `@max_length`) reads the column as text (`address::text`). A function of the database (042) is given its parameter
   types, which casts the column.
7. `inet::text` writes the netmask (`10.0.0.1/32`); `char(n)::text` drops the padding.
8. A `Uuid` in `text` or `varchar` is compared as text: a value stored in upper case is not found.
9. An item of a map (047) is a column like any other: the key in brackets is cast to the type of the column of the key,
   and what is read of the item, its key, its foreign keys and a `value:` of a collection `from:` an entity, is cast to
   the type of the member.
10. A value of the session (041) is of the GoodbQL type it was declared with. It is cast to the type of the column where
    an `insert` writes it, where a policy compares it, and in the default of the column
    (`(NULLIF(current_setting('…', true), '')::uuid)::varchar(36)`).

Every column that is read carries its GoodbQL type and its column type as one value (`StoredType`), so that a new reader
cannot name the one and forget the other.

## Migrations

- The column type is in the schema snapshot (`ColumnSnapshot.ColumnType`) and in `.goml`, on the member.
- `create` writes `alter` for a change of column type that cannot refuse or lose a value: between the types of the `Uuid`
  row, and for a `String` to `text`, to `varchar` without a length, or to a `varchar` at least as long. It is
  `ALTER COLUMN … TYPE … USING …::…`, with the cast written without the length, so that a value that does not fit stops
  the migration and nothing is cut. Foreign keys over the column are dropped and added again, and every column that
  refers to a key changes with it.
- Every other change of the column type of a `String` (`text` to `citext` or `inet`, a shorter `varchar`) is refused as
  spec 031 refuses any change of type that is not a widening: `ORM255`, write it with `declare`.
- A `Uuid` column of an existing table goes from `text` to `uuid` by removing the annotation: `create` writes it, and a
  value that is not a `Uuid` stops the migration, which runs in a transaction.
- PostgreSQL retypes no column that a policy reads, and no default follows its column to another type: the policy and the
  default, of the schema or of the session, are dropped before and set again after, of the new type.
- A policy and the value of a session default are written by Goodb alone, so a `declare` that changes one is `ORM243`:
  another type of a column that the policy reads is such a change, and one of any other column is not. Where the change
  of type is also `ORM255`, one file does it in three steps: `remove @postgres::policy(…)`, the change with `declare`,
  and `add @postgres::policy(…)`. The SQL of the `run` is the user's: it drops a default that does not follow the column
  and sets it again of the new type, which Goodb does not check.
- SQLite runs nothing for such a change.
- `baseline` compares names only (027), as before.

## Types of extensions

Goodb creates no type. An extension that the schema declares (043) gives the types of the extension: migrations activate
it before any table, so `create` and `apply` need nothing by hand. The type is named with the schema that the extension
names:

```goodbql
postgres::extension citext @schema("ext");

entity Account { id: Int @primary; email: String @unique @postgres::column_type("ext.citext"); }
```

A `unique` and an index take the operators of the type from wherever it is. A statement finds them only through the
`search_path`: with `ext` outside of it, a comparison with a `citext` column is that of `text`, which regards case. Put
the schema on the `search_path`, or the extension in a schema that is there.

An `enum`, and any type that no extension gives, has to be in the database before its tables.

## Diagnostics

| Id | |
| --- | --- |
| `ORM390` | `@column_type` without a database |
| `ORM391` | `@sqlite::column_type` |
| `ORM392` | the text is not the name of a type |
| `ORM393` | the GoodbQL type cannot be kept in that column type |
| `ORM394` | two column types for one column |
| `ORM255` | (migrations) a change of column type that has to be written with `declare` |

## Out of scope

Arrays; creating types (an extension of the schema gives its own, 043); `@sqlite::column_type`; other GoodbQL types than
`String` and `Uuid`.

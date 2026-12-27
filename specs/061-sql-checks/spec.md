# Feature Specification: A `check` written in SQL

**Feature Branch**: `061-sql-checks`

**Status**: Implemented

## Summary

```goql
@check(issued_at <= due_at, name: "invoice_dates")                             // GoodbQL, the default
@check("length(code) = 11", language: "sql", name: "code_length")              // SQL, in every database
@postgres::check("code ~ '^[0-9]+$'", language: "sql", name: "code_digits")    // SQL, in PostgreSQL alone
@postgres::check(amount > 0, name: "positive")                                 // GoodbQL, in PostgreSQL alone
```

`@check` takes the conditions of a `where`, which the build checks and both databases hold. What GoodbQL cannot say is
written in SQL, and says so.

## The language of a check

- Without `language:` the condition is GoodbQL, in quotes or not: `@check("amount > 0")` is `@check(amount > 0)`, with
  the same model, SQL, snapshot and migration. An error inside a text stands at its place in the file.
- A text that does not parse as GoodbQL, or that calls a function, keeps its error and adds that SQL takes
  `language: "sql"`. The note is left out when `language:` is written.
- `language:` takes `"goql"`, the default, and `"sql"`. Another value is `ORM500`, which names both.
- With `language: "sql"` the condition is a text; an expression without quotes is `ORM501`.
- A text in a schema has one escape, `\"` (016). A GoodbQL condition in quotes that needs a quote inside a text of its
  own cannot be written that way; without quotes it can.

## One database

`@postgres::check` and `@sqlite::check` hold in that database alone, whatever their language (028, 041). The catalog of
annotations says that `check` takes a database. The same name may be written once for each database, for a rule that
each spells its own way; a name written twice for one database, or once without a prefix and once with one, is `ORM032`.

## SQL

- `name:` is required (`ORM502`): Goodb derives no name from a text that it does not read.
- The SQL is written as it is, in parentheses. A text that would leave them is `ORM503`: empty, a parenthesis that is
  not matched, a `;` or a comment (`--`, `/*`) outside a quoted text, a quoted text or identifier that is not closed.
  Quoted texts, quoted identifiers, `E'…'` and dollar quoting of PostgreSQL, and `` ` `` and `[…]` of SQLite are read,
  by the rules of the database the check is for; one of every database is read by the rules of both. Nothing else of the
  SQL is read.
- It stands where `@check` stands before an entity, an abstract entity or a trait, and on a member. On a member it has to
  name the column itself.
- **On a `scalar` it is refused** (`ORM504`). A scalar is a type that members of many names have, so its members have
  columns of many names, and Goodb reads nothing of the SQL: there is no way for one text to name the column of each.
  A text that names one column would hold for one member and break the table of the next. A word that stands for the
  column would be a syntax of its own inside SQL, which the owner of the language has not decided.
- A violation is that of any check, by name, on both databases.
- An SQL that the database refuses is found when the migration or the creation of the schema runs.

## Migrations

- The text, the database and the name are part of the constraint: a change of one is `remove` and `add` (or the member
  restated). `remove @postgres::check(name: "x")` removes that of PostgreSQL; `remove @check(name: "x")` removes every
  check of that name.
- A constraint of one database has no statement in the other, in `create`, `apply`, `script`, `baseline`, the history
  comparison and the rebuild of a table in SQLite.
- The snapshot says the database of a constraint (`ConstraintSnapshot.Database`).
- **Renaming a column leaves the text as it was.** The database rewrites the constraint it has, but the schema and the
  migrations keep the old text, which a new schema writes again. `migration create` says so in a comment wherever it
  writes, or suggests, a rename of a column of a table with an SQL check. PostgreSQL goes on; SQLite, which has to build
  the table again for some changes, then finds a constraint that no migration declares and refuses the migration.
  Changing the SQL in the migration that renames, or on its own before such a change, is what lets it build the table.
  A migration that renames or drops a column and has the table built again is refused too (`ORM249`) where a check in SQL
  that it leaves as it was names that column: the new table would hold the rule over the column that has the name by then.

- `keep` and `drop` of a member say nothing of a check in SQL that names its column, which Goodb does not read: a
  `drop` needs the `remove` of that check too.

## Diagnostics

| Id | |
| --- | --- |
| `ORM500` | `language:` is neither `"goql"` nor `"sql"` |
| `ORM501` | an expression without quotes with `language: "sql"` |
| `ORM502` | an SQL check without `name:` |
| `ORM503` | SQL that would leave the parentheses of the constraint |
| `ORM504` | an SQL check on a `scalar` |

## Out of scope

Reading or checking the SQL; SQL in `@default`, `where` or a policy; a placeholder for the column.

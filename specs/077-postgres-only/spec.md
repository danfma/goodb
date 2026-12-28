# Feature 077: a project that runs on PostgreSQL alone

## Why

Some errors of the build exist only because a schema has to run on SQLite too. Two modules with a table `invoices` each
are two tables on PostgreSQL and one on SQLite (`ORM013`); `ORM132` refuses in a `@check` what the two compute
differently. A project that never opens SQLite pays for it.

```xml
<PropertyGroup>
  <GoodbDatabase>PostgreSql</GoodbDatabase>
</PropertyGroup>
```

## Rules

- The project says it. It is never taken from the packages it refers to: a rule that is lifted in silence would fail at
  run time where another project runs the library on SQLite.
- The one value is `PostgreSql`, ignoring case. Unset or empty means both databases, as before. Any other value is
  `ORM564`, and the project is judged as for both.
- Without the property, nothing changes: the generated files are byte for byte the same.
- The generator, the language server and `goodb` read it.

## What is said of SQLite, and what becomes of it with the property

| What | Becomes |
|---|---|
| `ORM013`, two entities are one table on SQLite (module and name, or case) | not said; one table on PostgreSQL still is |
| `ORM131` (two types, one file name) | judged by the tables of PostgreSQL |
| `ORM132`, `Decimal` `+ - * / %` and unary `-` in a `@check` or a policy | accepted |
| `ORM132`, `+` of texts in a `@check` or a policy | accepted, written `\|\|` |
| `ORM132`, `Float` arithmetic | kept: PostgreSQL computes a `Float` with a whole number or a literal in double precision |
| `ORM132`, `%` of a `Double` | kept: PostgreSQL has none |
| `ORM132`, every other refusal of the language | kept; the message no longer speaks of two databases |
| `ORM066` (case changed for ASCII letters only) | not said |
| `ORM133` (entity without a column) | kept, with its message no longer about SQLite: PostgreSQL creates and reads such a table, but no `insert` can write a row of it (an empty one is `ORM059`), and it has no key to be referred to |
| `ORM013`, two members over one column, ignoring case | kept: the replay and the planner of migrations find names ignoring case |
| `ORM032`, two names in a schema or a table, ignoring case | kept, for the same reason |
| `ORM032`, what follows from two tables whose names differ in case alone | not said; the one name that both write in their schema still is |
| `ORM032`, one index name in two modules | not said: PostgreSQL keeps the names of indexes in the schema of their table |
| `where:` of `@index` and `@unique`, in GoodbQL | judged as a `@check`, by the rows of `ORM132` above |
| `on conflict` over a partial `@unique` that holds the whole-number key of its entity | accepted: only the rowid of SQLite takes no such target |
| the table of a collection (`table:`), its names and its statements | as the table of an entity |
| at most 63 members in a `record`, and at most 64 lists in an `insert` from one | kept |
| `ORM500`–`504`, the SQL of a `@check` is read by the rules of each database | kept: the parser reads a file without the settings of the project |
| `@generated` only on the only member of a key | kept: lifting it needs identity columns and reads that Goodb does not write |
| `ORM391` (`@sqlite::column_type`), `@sqlite::policy` | kept: they are about writing something for SQLite |
| `ORM494` (row lock in a project of the SQLite provider alone) | kept, as it is taken from the packages and only adds |
| `ORM2xx` of `apply` on SQLite (rebuild would lose) | not reached: SQLite is refused first |

## Run time

- The generated code has no SQL for SQLite. Every unit of such a project refuses a SQLite session before any statement,
  with a message that names `GoodbDatabase`; so do `GetAsync` and `EnsureCreatedAsync`. On PostgreSQL nothing more is
  allocated.
- A referenced project keeps its own setting. A SQLite session over an application of both kinds opens; the units of the
  projects for both databases work, those of a project for PostgreSQL alone throw. `EnsureCreatedAsync` on SQLite, which
  creates the tables of every loaded schema, refuses the whole and runs nothing.

## Migrations

- Files written before the property replay to the same text and the same `migrations.lock`.
- `migration create` asks for nothing about SQLite. Data statements are judged as the units of the project are.
- `apply`, `status`, `baseline`, `mark` and `script` work from the files. Files that only PostgreSQL can hold are applied to
  PostgreSQL, and over SQLite they are refused with a message that names `GoodbDatabase`, before any statement. Where a
  project is at hand (`--project`, or one in the current folder), its property refuses SQLite whatever the files hold.
  A project that MSBuild cannot read, or a value that there is not, is a warning and refuses nothing: the files alone
  still refuse what only PostgreSQL can hold.
- The build judges the migrations by the setting of the project whose folder they are in. The migrations of an
  application hold the schema of what it refers to: an application of a library for PostgreSQL alone, whose schema needs
  it, says the property too.
- Taking the property away brings the errors back, in the schema and in the migrations.

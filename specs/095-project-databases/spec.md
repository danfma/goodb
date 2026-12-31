# Feature 095: A Project Says Its Databases

**Feature Branch**: `feat/issue-153`

**Status**: In work

## Why

A project that said nothing was one for PostgreSQL and SQLite, so an application of PostgreSQL alone met rules that do
not concern it and carried SQL that never runs, unless it found the property of [077](../077-postgres-only/spec.md).
And `PreparedStatement` prepared nothing.

## 1. The property

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>
<GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>
```

- A list of `PostgreSql` and `Sqlite`, in any order, ignoring case and spaces. A name twice counts once.
- Required where the project has `.goql` files: without it, or with an empty one, `ORM680` shows the line to paste.
- `GoodbDatabase` (077) is `ORM681`, which says the new name. A value that there is not is `ORM564`.
- Each is said once, of the project and not of a file. The project is then judged as before this feature: by the value
  of `GoodbDatabase` if that is what it has, and otherwise for both. So a project that built has one error and no other.
- It is never taken from the packages, and neither is a rule: the row lock (`ORM494`, `ORM654`), the warning of a write in
  parts (`ORM585`) and two foreign keys of one name (`ORM032`) go by the property too, where 059 and 091 read the providers.
- With `Sqlite` alone, the rules that exist only for PostgreSQL are not said: `ORM116`, two tables that only PostgreSQL
  takes for one, and the names of `ORM032` that only PostgreSQL has. What is left is one set of whole names for tables and
  indexes, and the names of the constraints of each table, told as far as 63 bytes, as Goodb tells them in migrations.
  A rule about `postgres::…` that the user wrote stays.
- The other limits of PostgreSQL are not said either: columns that differ past 63 bytes (`ORM013`), longer names of
  functions, foreign keys, extensions and roles, the names of policies, a `JsonText` in an index, and the database schema
  `goodb` in migrations. The parsers do not know the databases: they mark such a problem and keep what they read, and
  the reader of the schema and the replay leave it out.
- Still said with `Sqlite` alone, as rules of the language: two constraints of one table that are the same in 63 bytes,
  since a migration finds a constraint by them on either database; a key of more than 32 columns; and what is not well
  formed in a `postgres::policy`.
- With `Sqlite` alone, a `policy` that every database has to hold is `ORM696`, where it is written (#215), also in a
  `trait` that no entity extends yet: SQLite refuses to run with it. `postgres::policy` stays, and isolates nothing
  there. It is said of the `.goql` files and not of migrations, which are not written again once they were applied.
- The list may stand over several lines. The editor reads it from `Directory.Build.targets` too.

## 2. The generated code

**One database**: the SQL is a constant, with no `switch`. The unit refuses a session of another database first.

```csharp
if (__session.Dialect != global::Goodb.Abstractions.Providers.DialectId.PostgreSql)
{
    throw new global::System.NotSupportedException("…");
}

var __statement = new global::Goodb.Abstractions.Querying.SqlStatement(
    """
    SELECT "id" FROM "app"."user"
    """,
    …);
```

**Several**: the SQL of each database is in a file of its own, and the file of the methods asks for a text by the name
of its unit, so it does not grow with the number of databases. The same holds for the bindings of entities and of the
tables of collections.

```csharp
// Schema.App.AppQueries.app.g.cs
var __statement = new global::Goodb.Abstractions.Querying.SqlStatement(
    __AppQueries_app_Sql.Of(__session.Dialect).AllUsersSql,
    …);

// Schema.App.AppQueries.app.Sql.g.cs: a member for each text, and the one place that chooses the database
internal abstract class __AppQueries_app_Sql
{
    public abstract string AllUsersSql { get; }
    public abstract string SearchSql(bool name);

    public static __AppQueries_app_Sql Of(DialectId dialect) => dialect switch { … };
}

// Schema.App.AppQueries.app.PostgreSql.g.cs, and one like it for SQLite
internal sealed class __AppQueries_app_SqlPostgreSql : __AppQueries_app_Sql { … }
```

- A text that optional parameters change is composed in the file of the database, told which of them have a value. Where
  one database writes the operands in another order, it says the order too, and the method binds by it.
- Still in the file of the methods, since they are not SQL: the transaction that SQLite needs around some inserts of
  several statements, with the ordered insert whose steps differ by database, and the decimal places that a value may
  have where the databases compute with other limits.

## 3. Who reads it

The build, `goodb` and `goodb-language-server` read it alike. Migrations that were applied replay to the same text and
the same `migrations.lock`.

## 4. `SqlStatement`

`PreparedStatement` has the name `SqlStatement` and the same members. There is no alias: the name was public only for
SQL of one's own. The tree of SQL inside the compiler keeps its own internal `SqlStatement`.

## Sizes

The smoke test of AOT (`tests/Goodb.Aot.SmokeTests`, two `.goql` files, `linux-x64`, Release):

| | Generated C# | Binary |
|---|---|---|
| Before, both databases | 448,023 bytes in 55 files | 14,660,096 bytes |
| Before, PostgreSQL alone (`GoodbDatabase`) | 422,784 bytes in 55 files | 14,619,136 bytes |
| After, both databases | 441,546 bytes in 136 files | 14,656,000 bytes |
| After, PostgreSQL alone (`GoodbDatabases`) | 388,573 bytes in 55 files | 14,606,848 bytes |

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
- It is never taken from the packages.
- With `Sqlite` alone, the rules that exist only for PostgreSQL are not said.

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

**Several**: the SQL of each database is in a file of its own (`AppQueries.PostgreSql.g.cs`,
`AppQueries.Sqlite.g.cs`), and the file of the methods names no database, so it does not grow with their number. The
same holds for the bindings of entities.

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

# Goodb

An AOT-first ORM for .NET 10 and later: schema, queries and mutations are written in GoodbQL (`.goql` files), and a source
generator turns them into C# types, session extension methods and SQL that is fixed at build time.

Goodb is alpha software: every version may break the one before it, and the release says what to change.

## Packages

- `Goodb.Provider.PostgreSql` or `Goodb.Provider.Sqlite`: what an application refers to. The engine, the
  abstractions and the source generator come with it.
- `Goodb.Abstractions` with `Goodb.SourceGeneration`: enough for a library that only has a schema, without a database
  driver.
- `Goodb.Tool`: the `goodb` command, for migrations (`dotnet tool install Goodb.Tool --prerelease`).
- `Goodb.Migrations`: the engine of migrations that `goodb` runs on. It has no API of its own.
- `Goodb.Language`: the front end of GoodbQL, which comes with the migration engine. It has no API of its own.
- `Goodb.LanguageServer`: the `goodb-language-server` command, which shows the diagnostics of the build in an editor.
  Not published yet: it needs a native package for each platform.
- `Goodb.Spatial.PostgreSql`: the PostGIS companion. Not published yet.

Every `.goql` file of a project is read by the generator. Set `EnableDefaultGoodbItems` to `false` to list them
yourself in `AdditionalFiles`, or add a file to `DefaultItemExcludes` to leave only that one out.

Documentation: <https://github.com/danfma/goodb/blob/main/docs/getting-started.md>

For a coding agent: <https://raw.githubusercontent.com/danfma/goodb/main/llms.txt>

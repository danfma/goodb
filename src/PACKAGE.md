# Goodb

An AOT-first ORM for .NET 10: schema, queries and mutations are written in GoodbQL (`.goql` files), and a source
generator turns them into C# types, session extension methods and SQL that is fixed at build time.

Goodb is pre-release software.

## Packages

- `Goodb.Provider.PostgreSql` or `Goodb.Provider.Sqlite`: what an application refers to. The engine, the
  abstractions and the source generator come with it.
- `Goodb.Tool`: the `goodb` command, for migrations (`dotnet tool install Goodb.Tool --prerelease`).
- `Goodb.Migrations`: the migration engine, for an application that applies its migrations itself.
- `Goodb.Spatial.PostgreSql`: the PostGIS companion.

Every `.goql` file of a project is read by the generator. Set `EnableDefaultGoodbItems` to `false` to list them
yourself in `AdditionalFiles`.

Documentation: <https://github.com/danfma/goodb/blob/main/docs/getting-started.md>

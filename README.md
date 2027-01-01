<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/public/brand/wordmark-dark.svg">
    <img src="docs/public/brand/wordmark.svg" alt="Goodb" width="328" height="96">
  </picture>
</h1>

Goodb is an AOT-first ORM for .NET 10 and later. You author schema and data-access units in GoodbQL, and a Roslyn source generator turns those files into generated C# types, session extension methods, and build-time SQL.

The project is early, but the direction is deliberately sharp: predictable data access for Native AOT applications, with no runtime query compilation on the core path and no reflection-based hot path mapping.

Documentation: [danfma.github.io/goodb](https://danfma.github.io/goodb/).

## Why Goodb Exists

Most ORM trouble shows up as uncertainty: data that looks loaded but is not, queries that are assembled at runtime, and reflection-heavy behavior that fights trimming and Native AOT. Goodb pushes the shape of data access into the build.

Its main design bets are:

- Build-time SQL: GoodbQL units are parsed and rendered by the generator before the application runs.
- Native AOT focus: generated metadata, accessors, and materializers avoid hot-path runtime code generation and reflection.
- Statically-known result shapes: a query returns a full entity or a distinct projection type, never a partially-populated entity.
- Flat entities, explicit shapes: an entity carries its columns and foreign key ids; related data is read only when a query's `select` shape asks for it, so unloaded data is not mistaken for empty data.
- Command-driven writes: writes are authored as named `mutation` units instead of relying on implicit mutable change tracking.
- PostgreSQL first: PostgreSQL is the reference provider, and the same units run on SQLite; each dialect's SQL is rendered at build time.

## Current Status

Goodb is **alpha** pre-release software: the language and API still change between versions.

Status highlights:

- Implemented: GoodbQL `.goql` files with schema, queries and mutations; shapes, parameters by name, `order by` / `skip` / `take`, upsert; PostgreSQL and SQLite providers; alpha NuGet packages on nuget.org.
- Implemented: `.goml` migrations (create, apply, status, script, rebase, baseline) on PostgreSQL and SQLite.
- Planned: grouping, spatial types (`Goodb.Spatial.PostgreSql` is not published yet).
- Not planned: an NMemory provider. It was considered: NMemory has no SQL, so Goodb's SQL would not run on it, and what
  imitates PostgreSQL is not PostgreSQL. PostgreSQL is the focus and SQLite stays first class; to test, see
  [testing](docs/guides/testing.md).

See [docs/status.md](docs/status.md) for the detailed capability matrix.

## Install

Goodb packages are on nuget.org as **alpha** pre-releases (`.NET 10` and `.NET 11`). Add the provider package for your database:

```sh
dotnet add package Goodb.Provider.PostgreSql --prerelease
# or for SQLite:
dotnet add package Goodb.Provider.Sqlite --prerelease
```

Each provider brings `Goodb.Core`, `Goodb.Abstractions`, and `Goodb.SourceGeneration` transitively. A class library that holds only `.goql` schemas can reference `Goodb.Abstractions` and `Goodb.SourceGeneration` instead.

Say which databases the schema runs on, in a `<PropertyGroup>` of the project that has the `.goql` files:

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>   <!-- or Sqlite, or PostgreSql;Sqlite -->
```

Install the `goodb` command-line tool for `.goml` migrations:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

`Goodb.LanguageServer` is there from `0.1.0-alpha.2`; `Goodb.Spatial.PostgreSql` is not published yet. Follow [Getting started](docs/getting-started.md) to go from an empty folder to your first query, and see [Migrations](docs/guides/migrations.md) for the migration workflow.

## A Small Taste

GoodbQL lives in `.goql` files. A module declares its entities:

```goql
module app

entity User {
  id: Uuid @primary
  email: String(254) @unique
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}

entity Post {
  id: Uuid @primary
  title: String(200)
  author: User
  tags: Set<String>
}
```

`posts` is the other side of `author` and has no column; `tags`, a collection of values, is a column of `Post`
([references and collections](docs/guides/references-and-collections.md#collections-of-values)).

and the queries and mutations over them, in the same file or another one of the module:

```goql
mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}

query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}

query newest_contacts(since: DateTime, page: Int) {
  from u in User
  where u.created_at >= since
  order by u.created_at descending
  take page
  select {
    u.id
    u.email
  }
}
```

The generator maps `create_user` to a C# method named `CreateUser`, and `user_by_email` to `UserByEmail`. `select one`
gives the user or `null` (`User?`), which the build takes because `email` is `@unique`; without `one` a query gives a list.

## Editor Support

GoodbQL has dedicated editor tooling for `.goql` and `.goml` files:

- **Zed**: syntax highlighting and the language server (`Goodb.LanguageServer`), see the [language server guide](docs/guides/language-server-zed.md).
- **GitHub / repository viewers**: best-effort syntax highlighting via `.gitattributes` (see the [Editor Integration Guide](tooling/docs/editor-integration.md)).

## Where To Go Next

- [Documentation site](https://danfma.github.io/goodb/)
- [Documentation index](docs/index.md)
- [Getting started](docs/getting-started.md)
- [Capability status](docs/status.md)
- [Benchmarks](docs/benchmarks/index.md)
- [Schema basics](docs/guides/schema-basics.md)
- [Types, constraints, and indexes](docs/guides/types-and-constraints.md)
- [References and collections](docs/guides/references-and-collections.md)
- [Queries](docs/guides/queries.md)
- [Shapes, joins, and subqueries](docs/guides/shapes-joins-and-subqueries.md)
- [Mutations](docs/guides/mutations.md)
- [Sessions and transactions](docs/guides/sessions-and-transactions.md)
- [Multi-tenancy](docs/guides/multi-tenancy.md)
- [Testing against a real PostgreSQL](docs/guides/testing.md)
- [Migrations](docs/guides/migrations.md)
- [Custom types and database features](docs/guides/custom-types-and-database-features.md)
- [Groups, collections, functions, and raw SQL](docs/guides/advanced-units.md)
- [Existing databases](docs/guides/existing-databases.md)
- [Naming and generated code](docs/guides/naming-and-generated-code.md)
- [Diagnostics](docs/diagnostics/index.md)

## Contributing

To build, test, or pack Goodb from source, or to read the architecture, design decisions, and raw benchmark tables, see [Contribute](docs/contributing/index.md).

## License

[MIT](LICENSE)

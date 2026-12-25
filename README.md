# Goodb

Goodb is an AOT-first ORM for .NET 10. You author schema and data-access units in GoodbQL, and a Roslyn source generator turns those files into generated C# types, session extension methods, and build-time SQL.

The project is early, but the direction is deliberately sharp: predictable data access for Native AOT applications, with no runtime query compilation on the core path and no reflection-based hot path mapping.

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

Goodb is pre-release project code. The current repository includes the core abstractions, source generator, PostgreSQL and SQLite providers, migrations engine and command-line tool, sample project, and test projects.

Status highlights:

- Implemented: GoodbQL `.goql` files with schema, queries and mutations; shapes, parameters by name, `order by` / `skip` / `take`, upsert; PostgreSQL and SQLite providers.
- Partial: migrations apply on PostgreSQL only.
- Planned: aggregates and grouping, spatial types, publishing the NuGet packages.
- Deferred: NMemory provider support as a future, opt-in, non-AOT provider.

See [docs/status.md](docs/status.md) for the detailed capability matrix.

## Install

The packages are **not published yet**: nuget.org does not have them. Pack them from the sources into a folder:

```sh
git clone https://github.com/danfma/goodb.git
dotnet pack goodb/Goodb.slnx -c Release -o "$PWD/feed"
```

Next to that folder, or in any folder above your project, make a `nuget.config` that takes the packages of Goodb from
it and from nowhere else. Without the mapping, a package that somebody else publishes under one of these names could be
installed in place of yours:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="goodb" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="goodb">
      <package pattern="Goodb.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

Then, in a `net10.0` project, refer to the provider of your database, `Goodb.Provider.Sqlite` or
`Goodb.Provider.PostgreSql`:

```sh
dotnet add package Goodb.Provider.Sqlite --prerelease
```

The engine, the abstractions and the source generator come with it, also to a project that refers to yours. Every
`.goql` file of the project is compiled: there is nothing to list. Set the `EnableDefaultGoodbItems` property to
`false` to list the files yourself in `AdditionalFiles`, or add a file to `DefaultItemExcludes` to leave only that one
out.

A library that only has a schema does not need a database driver: refer to `Goodb.Abstractions` and
`Goodb.SourceGeneration` there, and to the provider in the application.

The `goodb` command, for migrations, is a .NET tool:

```sh
dotnet tool install --global Goodb.Tool --source ./feed --prerelease
```

NuGet keeps what it restored once: after packing changed sources under the same version, delete the `goodb.*` folders
of your packages folder (`dotnet nuget locals global-packages --list` names it).

## A Small Taste

GoodbQL lives in `.goql` files. A module declares its entities:

```goql
module app;

entity User {
  @primary id: Uuid;
  @unique email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  @concurrency version: Int;
}

entity Post {
  @primary id: Uuid;
  title: String;
  author: User;
}
```

and the queries and mutations over them, in the same file or another one of the module:

```goql
mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}

query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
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

The generator maps `create_user` to a C# method named `CreateUser`, and `users_by_email` to `UsersByEmail`.

Runnable examples live in two places: the `samples/Goodb.Sample.Quickstart` console (one command, no
Docker — defaults to in-memory SQLite), and `tests/Goodb.FunctionalTests`, a TUnit project that
demonstrates each capability (shapes, constraints, custom scalars, inheritance, relationships) as a
named use-case test against real PostgreSQL and doubles as the regression suite.

## Prerequisites

- .NET 10 SDK. The repository `global.json` currently pins SDK `10.0.201` with `latestFeature` roll-forward.
- Docker for the PostgreSQL provider integration tests.
- A local PostgreSQL connection string only when running the full quickstart sample round-trip.

Common local commands:

```sh
./build.sh build
./build.sh test
./build.sh all
```

`./build.sh all` runs provider tests that require Docker.

## Editor Support

GoodbQL has dedicated editor tooling:

- **VS Code**: Best experience via the official GoodbQL extension (syntax highlighting + language configuration).
- **Zed**: Supported via a development extension using the shared Tree-sitter grammar.
- **GitHub / repository viewers**: Best-effort support via `.gitattributes` language mapping (see the [Editor Integration Guide](tooling/docs/editor-integration.md)).

All grammars and extensions are maintained under `tooling/`. See the [Editor Integration Guide](tooling/docs/editor-integration.md) for installation and usage details.

## Where To Go Next

- [Documentation index](docs/index.md)
- [Getting started](docs/getting-started.md)
- [Capability status](docs/status.md)
- [GoodbQL schema guide](docs/guides/goodbql-schema.md)
- [Queries and mutations guide](docs/guides/queries-and-mutations.md)
- [Sessions and transactions](docs/guides/sessions-and-transactions.md)
- [Migrations](docs/guides/migrations.md)
- [Naming and generated code](docs/guides/naming-and-generated-code.md)
- [Architecture](docs/architecture.md)
- [Design decisions](docs/design-decisions.md)

The documentation is derived from the SpecKit artifacts in `specs/` and the project constitution. See [docs/speckit-sources.md](docs/speckit-sources.md) for the source map.

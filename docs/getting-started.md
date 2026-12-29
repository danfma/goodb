# Getting Started

This guide goes from installing the packages to a first query. "Build The Repository" and "Use The Existing Sample" are about a
local checkout, where the projects refer to each other.

## Prerequisites

- .NET 11 SDK, for this repository. `global.json` currently specifies SDK `11.0.100` with `latestFeature` roll-forward.
- Docker if you want to run the PostgreSQL provider tests.
- A PostgreSQL connection string if you want the quickstart sample to run a full database round-trip.

## Install

Goodb is published on nuget.org as an **alpha** pre-release: the language and API still change between versions.

In a project targeting .NET 10 or .NET 11 (`net10.0`, `net11.0`), add the provider package for your database:

```sh
dotnet add package Goodb.Provider.PostgreSql --prerelease
# or for SQLite:
dotnet add package Goodb.Provider.Sqlite --prerelease
```

Each provider brings `Goodb.Core`, `Goodb.Abstractions`, and `Goodb.SourceGeneration` transitively — also to projects that reference yours. Every `.goql` file in the project is compiled automatically. Set `<EnableDefaultGoodbItems>false</EnableDefaultGoodbItems>` to list files manually in `<AdditionalFiles>`, or add a file to `DefaultItemExcludes` to leave only that one out.

A class library that holds only schemas does not need a database driver: add `Goodb.Abstractions` and `Goodb.SourceGeneration` there, and add the provider in the application:

```sh
dotnet add package Goodb.Abstractions --prerelease
dotnet add package Goodb.SourceGeneration --prerelease
```

The `goodb` command, for migrations, is a .NET tool (`Goodb.Tool`, which includes `Goodb.Migrations`, `Goodb.Language`, and both database providers):

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

From a project folder with `.goql` files, create and apply the first migration:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"    # or a PostgreSQL connection string
goodb migration status --connection "Data Source=app.db"
```

`create` writes `migrations/0001_init.goml` and `migrations/migrations.lock`; keep both in version control. The [migrations guide](guides/migrations.md) has the rest.

A project that only ever runs on PostgreSQL may set `<GoodbDatabase>PostgreSql</GoodbDatabase>`, which lifts the [rules that exist for SQLite](guides/custom-types-and-database-features.md#a-schema-that-runs-on-postgresql-alone). The commands above that use `app.db` then refuse.

The [language server](guides/language-server-zed.md) for editors, `Goodb.LanguageServer`, is on nuget.org from `0.1.0-alpha.2`. `Goodb.Spatial.PostgreSql`, an empty PostGIS companion today, is **not published yet**.

### Packing From Sources

If you are working on Goodb itself and want to test local changes as packages, pack into a local folder:

```sh
dotnet pack Goodb.slnx -c Release -o "$PWD/feed"
```

Put a `nuget.config` beside `feed` (above your test project) mapping `Goodb.*` to `feed`:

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

After repacking changed sources under the same version, delete the cached `goodb.*` folders from your global packages folder (`dotnet nuget locals global-packages --list`).

## Build The Repository

From the repository root:

```sh
./build.sh build
```

If the repository has not been restored yet and the build reports a missing `project.assets.json`, run:

```sh
./build.sh restore
./build.sh build
```

For the full local verification path:

```sh
./build.sh all
```

The full path runs provider tests that need Docker.

## Use The Existing Sample

The sample project lives at:

```text
samples/Goodb.Sample.Quickstart/
```

Its schema, mutations and queries are in one GoodbQL file:

```text
samples/Goodb.Sample.Quickstart/schema/app.goql
```

Run it without any database server: it applies the schema to SQLite in memory, inserts, loads and queries.

```sh
dotnet run --project samples/Goodb.Sample.Quickstart
```

Set `GOODB_SAMPLE_DB` to a PostgreSQL connection string to run the same units on PostgreSQL:

```sh
GOODB_SAMPLE_DB="Host=localhost;Database=goodb;Username=postgres;Password=postgres" dotnet run --project samples/Goodb.Sample.Quickstart
```

The exact connection string depends on your local PostgreSQL setup.

## Define A Schema

Schema modules use `.goql` files:

<!-- example:name schema -->
```goql
module app

entity User {
  id: Uuid @primary
  email: String
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}

entity Post {
  id: Uuid @primary
  title: String
  author: User
}
```

Important first-pass rules:

- `module app` maps the module to the database schema and generated namespace segment.
- Each item ends with a new line (or `;` between two on the same line); annotations follow the type: `id: Uuid @primary`.
- Value types are PascalCase: `Uuid`, `String`, `Int`, `DateTime`, and the others in [schema basics](guides/schema-basics.md#value-types).
- Members are required by default.
- `?` marks an optional value.
- `author: User` is a single reference. The C# entity holds its typed key, `UserKey Author` (`post.Author.Id`), not a raw `AuthorId`.
- `posts: Set<Post>` is a relationship collection. A query reads it by naming it in the shape it selects.

More detail: [schema basics](guides/schema-basics.md), [types, constraints, and indexes](guides/types-and-constraints.md), and [references and collections](guides/references-and-collections.md).

## Author A Mutation

Write units live in `.goql` files and use `mutation`:

<!-- example:uses schema -->
```goql
module app

mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

This unit generates a C# method named `CreateUser`. Insert result inference and `returning` options are covered in [mutations](guides/mutations.md).

## Author A Query

Read units use `query`:

<!-- example:uses schema -->
```goql
query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
```

This unit generates a C# method named `UsersByEmail`. The selected shape is a full `User` entity.

Projection queries select exactly the requested fields:

<!-- example:uses schema -->
```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  order by u.email ascending
  select {
    u.id
    u.email
  }
}
```

That produces a distinct projection result type instead of a partially-populated `User`.

## Call The Generated Surface

The sample demonstrates the generated entity and session extension methods:

```csharp
await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);

await using (var session = await factory.OpenSessionAsync())
{
    await session.CreateUser(id, "ada@example.com", DateTime.UtcNow);
}

await using (var session = await factory.OpenSessionAsync())
{
    foreach (var user in await session.UsersByEmail("ada@example.com"))
    {
        Console.WriteLine(user.Email);
    }
}
```

Generated namespaces use `PascalCaseEachPart(RootNamespace + schema folders + module)`. In the sample, the generated namespace is `Goodb.Sample.Quickstart.Schema.App`.

More detail: [naming and generated code](guides/naming-and-generated-code.md).

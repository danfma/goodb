# Getting Started

This guide goes from installing the packages to a first query. "Build The Repository" and "Use The Existing Sample" are about a
local checkout, where the projects refer to each other.

## Prerequisites

- .NET 10 SDK, for this repository. `global.json` currently specifies SDK `10.0.201` with `latestFeature` roll-forward.
- Docker if you want to run the PostgreSQL provider tests.
- A PostgreSQL connection string if you want the quickstart sample to run a full database round-trip.

## Install

The packages are **not published yet**: nuget.org does not have them. Pack them from the sources into a folder:

```sh
git clone https://github.com/danfma/goodb.git
dotnet pack goodb/Goodb.slnx -c Release -o "$PWD/feed"
```

In the folder that has `feed`, which must also be above your project, make a `nuget.config` that takes the packages of
Goodb from there and from nowhere else. Without the mapping, a package that somebody else publishes under one of these names could be
installed in place of yours. `<clear />` leaves out every other source that your machine has: add the ones you need.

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

Then, in a project for .NET 10 or .NET 11 (`net10.0`, `net11.0`), refer to the provider of your database, `Goodb.Provider.Sqlite` or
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

The `goodb` command, for migrations, is a .NET tool. Install it from the folder of that `nuget.config` or from one below
it, such as the one of your project:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

From the folder of a project with `.goql` files, the first migration and the database it gives:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"    # or a PostgreSQL connection string
goodb migration status --connection "Data Source=app.db"
```

`create` writes `migrations/0001_init.goml` and `migrations/migrations.lock`; keep both in version control. The
[migrations guide](guides/migrations.md) has the rest.

A project that only ever runs on PostgreSQL may say `<GoodbDatabase>PostgreSql</GoodbDatabase>`, which lifts the
[rules that exist for SQLite](guides/goodbql-schema.md#a-schema-that-runs-on-postgresql-alone). The commands above that
use `app.db` then refuse.

NuGet keeps what it restored once: after packing changed sources under the same version, delete the `goodb.*` folders
of your packages folder (`dotnet nuget locals global-packages --list` names it).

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

```goql
module app;

entity User {
  id: Uuid @primary;
  email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  version: Int @concurrency;
}

entity Post {
  id: Uuid @primary;
  title: String;
  author: User;
}
```

Important first-pass rules:

- `module app;` maps the module to the database schema and generated namespace segment.
- Members use `name: Type`, followed by `;`, and annotations before the `;`: `id: Uuid @primary;`.
- Value types are PascalCase: `Uuid`, `String`, `Int`, `DateTime`, and the others in the [schema guide](guides/goodbql-schema.md#value-types).
- Members are required by default.
- `?` marks an optional value.
- `author: User` is a single reference. The C# entity has its key, `AuthorId`.
- `posts: Set<Post>` is a relationship collection. A query reads it by naming it in the shape it selects.

More detail: [GoodbQL schema guide](guides/goodbql-schema.md).

## Author A Mutation

Write units live in `.goql` files and use `mutation`:

```goql
module app;

mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

This unit generates a C# method named `CreateUser`. Insert result inference and `returning` options are covered in [queries and mutations](guides/queries-and-mutations.md).

## Author A Query

Read units use `query`:

```goql
query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
```

This unit generates a C# method named `UsersByEmail`. The selected shape is a full `User` entity.

Projection queries select exactly the requested fields:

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
    await foreach (var user in session.UsersByEmail("ada@example.com"))
    {
        Console.WriteLine(user.Email);
    }
}
```

Generated namespaces use `PascalCaseEachPart(RootNamespace + schema folders + module)`. In the sample, the generated namespace is `Goodb.Sample.Quickstart.Schema.App`.

More detail: [naming and generated code](guides/naming-and-generated-code.md).

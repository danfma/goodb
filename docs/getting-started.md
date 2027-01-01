<script setup>
import { onMounted } from 'vue';
import { redirectFromHash } from './.vitepress/redirect.mjs';

const anchors = {
  "install": "getting-started#1-create-a-project",
  "packing-from-sources": "contributing/index#packing-from-sources",
  "build-the-repository": "contributing/index#build-and-test-the-repository",
  "use-the-existing-sample": "contributing/index#use-the-existing-sample",
  "define-a-schema": "getting-started#2-write-a-goql-file",
  "author-a-mutation": "getting-started#2-write-a-goql-file",
  "author-a-query": "getting-started#2-write-a-goql-file",
  "call-the-generated-surface": "getting-started#4-call-both-from-programcs"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Getting Started

This guide takes you from an empty folder to a row read from a database. It starts with SQLite so nothing needs to be installed beyond the .NET SDK, then shows the three lines that change for PostgreSQL.

Goodb is published on nuget.org as an **alpha** pre-release: the language and API still change between versions.

## Prerequisites

- .NET 10 SDK or later (packages target `.NET 10` and work on `.NET 11` as well).

## 1. Create A Project

Create a console project and add the SQLite provider package:

```sh
mkdir HelloGoodb
cd HelloGoodb
dotnet new console
dotnet add package Goodb.Provider.Sqlite --prerelease
```

Then say in the project which databases its schema runs on, in a `<PropertyGroup>` of `HelloGoodb.csproj`:

```xml
<GoodbDatabases>Sqlite</GoodbDatabases>
```

It is required where a project has `.goql` files (`ORM680`): `PostgreSql`, `Sqlite`, or both as `PostgreSql;Sqlite`.

Each provider brings `Goodb.Core`, `Goodb.Abstractions`, and `Goodb.SourceGeneration` transitively. Every `.goql` file in the project is compiled automatically into C# types, session extension methods, and build-time SQL.

## 2. Write A `.goql` File

Create `schema/app.goql` with an entity, a mutation, and a query:

```goql
module app

entity User {
  id: Uuid @primary
  email: String(254) @unique
}

mutation create_user(id: Uuid, email: String) {
  insert User u {
    u.id = id
    u.email = email
  }
}

query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

- `module app` names the database schema and generated namespace segment.
- Each item ends with a new line (or `;` between two items on the same line); annotations follow the type.
- `create_user` generates `session.CreateUser(…)`, and `user_by_email` generates `session.UserByEmail(…)`.
- `select one` gives the user, or `null` when there is none. It builds because `email` is `@unique`; without `one` a query gives a
  list ([one row at most](guides/queries.md#one-row-at-most-select-one)).

## 3. Create And Apply The First Migration

Install the `goodb` command-line tool once:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

Generate the initial migration from your schema and apply it to a local SQLite database file:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"
```

`create` writes `migrations/0001_init.goml` and `migrations/migrations.lock`; keep both in version control.

## 4. Call Both From `Program.cs`

Replace `Program.cs` with code that inserts a user and reads it back:

```csharp
using Goodb.Provider.Sqlite;
using HelloGoodb.Schema.App;

const string connectionString = "Data Source=app.db";

await using var factory = GoodbSqlite.CreateSessionFactory(connectionString);

var id = Guid.CreateVersion7();

await using (var session = await factory.OpenSessionAsync())
{
    await session.CreateUser(id, "ada@example.com");
}

await using (var session = await factory.OpenSessionAsync())
{
    var user = await session.UserByEmail("ada@example.com");
    Console.WriteLine(user?.Email);
}
```

Generated namespaces follow `PascalCaseEachPart(RootNamespace + schema folders + module)`, which gives `HelloGoodb.Schema.App` here.

## 5. Run It

```sh
dotnet run
```

It prints:

```text
ada@example.com
```

## Switching To PostgreSQL

The `.goql` file and migrations stay the same. Replace the provider package:

```sh
dotnet remove package Goodb.Provider.Sqlite
dotnet add package Goodb.Provider.PostgreSql --prerelease
```

Say the new database in `HelloGoodb.csproj`, without which PostgreSQL is refused (`PostgreSql;Sqlite` keeps both):

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>
```

It needs a PostgreSQL server with an empty database, which `goodb` does not create:

```sql
create database hello_goodb;
```

Apply the existing migration to PostgreSQL:

```sh
goodb migration apply --connection "Host=localhost;Database=hello_goodb;Username=postgres;Password=postgres"
```

Change three lines in `Program.cs`:

```csharp
using Goodb.Provider.PostgreSql;
// ...
const string connectionString = "Host=localhost;Database=hello_goodb;Username=postgres;Password=postgres";

await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
```

## Project Options

- **Schemas in a class library**: a library that holds only `.goql` files needs no database driver — add `Goodb.Abstractions` and `Goodb.SourceGeneration` there, and add the provider package in the application. Set `<EnableDefaultGoodbItems>false</EnableDefaultGoodbItems>` to list `.goql` files manually in `<AdditionalFiles>` ([naming and generated code](guides/naming-and-generated-code.md)).
- **The databases of a schema**: `<GoodbDatabases>` lists them, `PostgreSql;Sqlite` for both. With one, the checks that exist only for the other are lifted ([the databases of a project](guides/custom-types-and-database-features.md#the-databases-of-a-project)).
- **Keeping `goodb` in sync**: the `Goodb.Tool` version must match the Goodb packages referenced by your project; update it alongside package upgrades with `dotnet tool update --global Goodb.Tool --prerelease` ([migrations](guides/migrations.md)).

## Where To Go Next

- [Schema basics](guides/schema-basics.md), [types, constraints, and indexes](guides/types-and-constraints.md), and [references and collections](guides/references-and-collections.md)
- [Queries](guides/queries.md), [shapes, joins, and subqueries](guides/shapes-joins-and-subqueries.md), and [mutations](guides/mutations.md)
- [Sessions and transactions](guides/sessions-and-transactions.md) and [multi-tenancy](guides/multi-tenancy.md)
- [Migrations](guides/migrations.md) and [testing against a real PostgreSQL](guides/testing.md)
- [Naming and generated code](guides/naming-and-generated-code.md) and [diagnostics](diagnostics/index.md)
- [Language server in Zed](guides/language-server-zed.md)
- [Capability status](status.md) and [benchmarks](benchmarks/index.md)

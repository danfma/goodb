# Migrations

This guide goes from an empty folder to the second migration of a PostgreSQL database, and then says how the `goodb` tool
behaves.

You need the .NET 10 SDK, Git and Docker (for the database of this guide).

## From An Empty Folder To The Second Migration

### 1. The Sources And The Tool

The packages of Goodb are not published yet: take the sources, pack the tool from them and install it.

```bash
mkdir workshop
cd workshop
git clone https://github.com/danfma/goodb.git
dotnet pack goodb/src/Goodb.Tool -o feed
dotnet tool install --global Goodb.Tool --source ./feed --prerelease
```

The .NET SDK says which folder to add to `PATH` when the folder of global tools is not there yet.

### 2. A Project With A Schema

```bash
dotnet new console -o Planner
cd Planner
mkdir schema
```

Replace `Planner.csproj` with:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="../goodb/src/Goodb.Abstractions/Goodb.Abstractions.csproj" />
    <ProjectReference Include="../goodb/src/Goodb.SourceGeneration/Goodb.SourceGeneration.csproj"
                      OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  </ItemGroup>

  <ItemGroup>
    <CompilerVisibleProperty Include="RootNamespace" />
    <CompilerVisibleProperty Include="ProjectDir" />
    <AdditionalFiles Include="schema/*.goql" />
  </ItemGroup>
</Project>
```

A program that queries the database also references a provider, such as `Goodb.Provider.PostgreSql`
([getting started](../getting-started.md)). The migrations do not need it.

Write `schema/planner.goql`:

```dql
module planner;

entity Task {
  id: Int @primary;
  title: String;
}
```

### 3. A Database

```bash
docker run -d --name planner-db -e POSTGRES_PASSWORD=secret -p 5432:5432 postgres:17-alpine
export GOODB_DB="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=secret"
```

The tool takes the connection string from `--connection` or from `GOODB_DB`. Wait a few seconds for the database to start.

### 4. The First Migration

```bash
goodb migration create --name init
goodb migration apply
goodb migration status
```

`create` builds the project and writes `migrations/0001_init.json`; `apply` answers `Applied: 0001`; `status` answers
`State: UpToDate`. Keep the `migrations` folder in version control.

### 5. The Second Migration

Change `schema/planner.goql`, adding an optional member:

```dql
module planner;

entity Task {
  id: Int @primary;
  title: String;
  done: Bool?;
}
```

```bash
goodb migration status
```

`State: Drift`: the schema is ahead of the last migration.

```bash
goodb migration create --name add_done
goodb migration dry-run
goodb migration status
goodb migration apply
goodb migration status
```

`create` writes `migrations/0002_add_done.json`; `dry-run` prints its SQL without touching the database; `status` answers
`State: Pending` with `0002`, and after `apply`, `State: UpToDate`.

To throw the database of this guide away: `docker rm -f planner-db`. To remove the tool:
`dotnet tool uninstall --global Goodb.Tool`.

## Which Commands Read The Project

| Command | Reads | Needs a database |
| --- | --- | --- |
| `create` | The schema of the project and the migration files | No |
| `status` | The migration files, and the schema of the project for drift | Yes |
| `apply` | The migration files alone | Yes |
| `baseline` | The migration files alone | Yes |
| `dry-run` | The migration files alone | No |

So a machine that deploys needs the `migrations` folder and the tool, not the sources.

### Finding The Project

```bash
goodb migration create --project ../Planner
goodb migration create --project src/App/App.csproj --configuration Release
goodb migration create --no-build
```

- Without `--project`, the tool reads the one `.csproj` of the current folder.
- It builds the project first. With `--no-build` it reads what an earlier build left: give the same `--configuration` and
  `--framework` as that build, and remember that a schema changed after it is not seen.
- A project with several target frameworks needs `--framework`.
- When the build fails, the tool shows its errors and ends with the exit code of the build.

The tool loads the assembly of the project and runs its module initializers, which register the schema. It does not run its
entry point. Module initializers that you wrote run too.

### Schemas In Libraries

The schema of the project and of every project and package it refers to, directly or not, add up to one schema, so entities
may be in a library. Each table has to be declared by one assembly. The schema of a project referenced with
`Private="false"`, which the build does not copy, is not read.

### Where The Migrations Are

`--migrations-dir` is relative to the **current folder**, also when `--project` names another one, and is `migrations` by
default. So every command finds the same folder from the same place, with or without a project. Run the tool from the folder
that holds `migrations`, or name it.

### Status Without A Project

When there is no `--project` and the current folder does not hold exactly one project, `status` still compares the files with
the database, and says `Drift: not checked`. `UpToDate` then means that every migration of the folder is applied.

## SQL Blocks

A migration holds SQL where `create` cannot write a change, or where only the database can say it:

```goml
sql { DELETE FROM app.audit WHERE id < 0; }
postgres::sql { CREATE INDEX audit_at ON app.audit (at); }
sqlite::sql { CREATE INDEX "audit_at" ON "app.audit" (at); }
```

`sql { … }` runs on every database, `postgres::sql { … }` on PostgreSQL alone and `sqlite::sql { … }` on SQLite alone:
`database::thing` exists in that database only, as `std::now()` belongs to `std`. There is no form for a list of
databases: write one block for each. Neither `postgres` nor `sqlite` is a reserved word.

Earlier versions wrote `sql(postgres) { … }` and `sql(sqlite) { … }`. Each is now `ORM105` with the new text, and the
converter rewrites them, leaving every body byte by byte:

```bash
dotnet run tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

The hash of a migration is that of its text, so run `goodb migration lock` after it.

## A Column That Passes To Another Member

A migration changes columns, not members. When a column stays and the member that it holds is another one, no statement
is needed, and what the rows hold is read as something else: two references that exchange their column names, or a member
that moves from its own column to that of another. `create` lists each such column as a change that it cannot generate,
with both members, and `status` shows it as drift:

```text
! unsupported (handle manually): Column 'article.first_person' held member 'writer' and now holds member 'editor': …
```

- If the data has to follow the members, move it with your own SQL, or undo the change of the column names.
- A member renamed with the column it had (`@column("…")`) is not listed: the old name is gone, and no column held the new
  one. A new member that takes the column of one that left looks the same, so it is not listed either.
- As with every change that cannot be generated, a migration is created only when there is something else to write, and
  records the new members then. Until that, `status` answers `Drift` and `create` fails with the same list.

Tables are compared the same way: two entities that exchange their table names, and an entity that takes the table of
another one, are listed, and an entity renamed with the table it had (`@table("…")`) is not:

```text
! unsupported (handle manually): Table 'first_list' held entity 'planner.Inbox' and now holds entity 'planner.Archive': …
```

A rename that keeps the name in the database writes no migration, so the recorded schema keeps the earlier name until the
next one that `create` writes. Until then:

- two names that were both renamed and afterwards exchanged are not listed, and neither is one that was renamed and
  afterwards takes the place of one that left;
- a new member or entity that takes the earlier name makes the renamed one be listed, with nothing to move.

Everyone who works on one `migrations` folder updates the tool together: an earlier version does not know the recorded
members and entities, and reports a migration that holds them as edited after creation.

`create` cannot tell, and says nothing, when the last migration was written by an earlier version of the tool, which did
not record the members or the entities. They are recorded by the next migration that `create` writes.

## References That Share Members

A migration writes a reference that shares members as the schema does, `student: Student(tenant_id: tenant_id)`. A rename
of the member of the owner or of the target takes the foreign key with it, and `keep` and `restore` leave the shared column
where it is, since it belongs to its own member.

- When the key of the target has one member (with a `@unique` over it and the shared ones), making a reference start or
  stop sharing only replaces the foreign key. Starting to share is refused (`ORM244`) over rows that point at another
  tenant.
- When the primary key of the target holds the shared member, a reference that stops sharing gets a column of its own for
  it, which has to be filled from the shared one, and one that starts to share leaves that column. `create` writes a
  `declare` block for you to complete.

## A File That Cannot Be Read

Every `.json` file of the folder is a migration. A command that reads the folder stops at the first one that is not, and
says which and why, such as a file that is no JSON, one that lacks a member (also one that could be `null`, which Goodb
writes out), or one of a later format:

```text
Cannot read migration file '/work/migrations/0002_add_due.json': JSON deserialization for type … was missing required properties…
```

## A Migration That Fails

`apply` runs each migration in a transaction and stops at the first one that fails. It prints the migrations it applied
before, then which one failed, then what the database said:

```text
Applied: 0001
Migration 0002 failed.
23505: could not create unique index "member_code_key"
```

A program that calls `MigrationRunner.ApplyAsync` gets the exception of the database as it was thrown, with the id of the
migration in `exception.Data[MigrationRunner.FailedMigrationKey]`.

## Exit Codes

`0` when the command did what was asked, `status` with `Pending` or `Drift` too: read the `State:` line. Any other code comes
with a message on standard error: an unknown command or option, a project that cannot be found, built or loaded, a folder of
migrations that is not there, a database that cannot be reached, a refused `apply` or a `Diverged` history.

## What The Tool Cannot Load

| Message | What to do |
| --- | --- |
| `has no Goodb schema` | Run it for the project that has the `.goql` files, or one that refers to it |
| `was built against Goodb.Abstractions …` | Install the tool from the same sources as the project |
| `which the tool cannot load` | The project targets a newer .NET than the tool runs on, or not .NET at all |

The check of `Goodb.Abstractions` compares versions with their prerelease part, so `0.1.0-preview.1` is not
`0.1.0-preview.2`. The commit a build comes from is not compared: builds of the sources that give the same version are not
told apart, so install the tool again when you update the sources.

## Limits

- A migration written before this version keeps the text of its checks. Where one compares a computed whole number, as
  `price >= count + 1` over a `Decimal` does, the SQLite script of `dry-run` still compares it in floating point.
- `apply` and `baseline` are for PostgreSQL; `dry-run` also renders SQLite.
- There are no down migrations.
- Changes that cannot be generated, such as the type of a member, are listed by `create`. When there is nothing else to
  write, it creates no migration and fails.
- A changed `@default` is an operation (`setDefault`) that destroys nothing. A member that gains or loses `@generated` in
  an existing table is listed as a change that cannot be generated.
- A database that already has its tables starts with [`baseline`](existing-databases.md#migrations-the-baseline).

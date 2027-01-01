# goodb (CLI)

The `goodb` command-line tool: a front end of the engine of `.goml` migrations in `Goodb.Migrations`
([specification](../../specs/031-migration-language/spec.md)). Built with **ConsoleAppFramework** (source-generated,
AOT-friendly).

## Commands

```bash
goodb migration create   [--name <name>] [--empty] [<project options>]
goodb migration apply    [--connection <cs>] [--allow-destructive] [--history-schema <schema>] [<project options>]
goodb migration status   [--connection <cs>] [--check] [--strict] [--history-schema <schema>] [<project options>]
goodb migration script   --provider <postgres|sqlite> [--from <n>] [--to <n>] [--allow-destructive] [--history-schema <schema>] [<project options>]
goodb migration rebase   [--onto <ref>] [--move <name>] [<project options>]
goodb migration lock     [<project options>]
goodb migration baseline [--through <n>] [--connection <cs>] [--history-schema <schema>] [<project options>]
goodb migration mark     <number or name> (--applied | --forget) [--connection <cs>] [--history-schema <schema>] [<project options>]
goodb migration mark     --converted [--accept <name,name>] [--connection <cs>] [--history-schema <schema>] [<project options>]

<project options>: [--project <folder or .csproj>] [--no-build] [--configuration <name>] [--framework <tfm>]
```

Every command takes `--migrations-dir <folder>`, relative to the current folder, also with `--project`, and `migrations` by
default. What each does, and the exit codes, are in [`docs/guides/migrations.md`](../../docs/guides/migrations.md).

`create` and `status` read the schema of a project, and so does `apply` with a project option, for its functions. The others
work from the migration files, and ask the project only for its `GoodbDatabases`, without building it. A command that is used wrongly
ends with a message on standard error and an exit code that is not 0.

## How the schema of a project is read

As `dotnet ef` reads a model:

1. The project is `--project`, or the one `.csproj` of the current folder.
2. `dotnet build` runs, unless `--no-build`. `dotnet msbuild` then tells the path of the assembly and of what it refers to.
3. The assembly is loaded in an `AssemblyLoadContext` of its own, which shares `Goodb.Abstractions` with the tool, and the
   module initializers of the project, and of the projects and packages it refers to that hold a schema, run. They register their
   snapshots, with the text of their `.goql` files, in `SchemaSnapshotRegistry`, which adds them up. The entry point never
   runs.

The tool is not published as AOT, so it may use reflection here. The generated code does not.

## Scope

- PostgreSQL and SQLite. Forward-only (no down migrations).
- Tests: `tests/Goodb.Migrations.Tests` (no database), `tests/Goodb.Providers.ConformanceTests` (the engine on both
  databases) and `tests/Goodb.Migrations.FunctionalTests` (the tool run as a process over temporary projects).

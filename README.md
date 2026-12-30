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

Goodb is **alpha** pre-release software: the language and API still change between versions. The repository includes the core abstractions, source generator, PostgreSQL and SQLite providers, migrations engine and command-line tool, sample project, and test projects.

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

Install the `goodb` command-line tool for `.goml` migrations:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

`Goodb.LanguageServer` is there from `0.1.0-alpha.2`; `Goodb.Spatial.PostgreSql` is not published yet. See [Getting started](docs/getting-started.md#install) for full setup (including packing from source) and [Migrations](docs/guides/migrations.md) for the migration workflow.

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

- .NET 11 SDK. The repository `global.json` currently pins SDK `11.0.100` with `latestFeature` roll-forward. The packages are for .NET 10 and later; the tests run on .NET 11.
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

GoodbQL has dedicated editor tooling, for `.goql` files and for the Goodb Migration Language (`.goml`):

- **Zed**: The editor we support first, via a development extension using the shared Tree-sitter grammar.
- **GitHub / repository viewers**: Best-effort support via `.gitattributes` language mapping (see the [Editor Integration Guide](tooling/docs/editor-integration.md)).

All grammars and extensions are maintained under `tooling/`. See the [Editor Integration Guide](tooling/docs/editor-integration.md) for installation and usage details.

## Documentation Site

`docs/` builds as a static site with [VitePress](https://vitepress.dev), with search, in English and in Brazilian
Portuguese (`docs/pt/`). It is published at [https://danfma.github.io/goodb/](https://danfma.github.io/goodb/) by
`.github/workflows/pages.yml` on pushes to `main` and after a release.

The site has two parts. The root is the documentation of the last published version, built from its tag, and
`next/` is that of `main`. A correction to the published documentation waits for the next release, unless its
commit is also on a branch `docs-v<version>`, such as `docs-v0.1.0-alpha.2`: the root is then built from that
branch, at the next run of the workflow (a push to the branch starts none; run it from `main`).

The tools of the tag build its pages; `docs/.vitepress/frame.mjs` and the theme of the working tree are put over
them, which add the switch between versions.

Running it locally needs Node.js 22 or later:

```sh
cd docs
npm ci
npm run dev                       # http://localhost:5173/goodb/, the working tree, reloads while you write
npm run build && npm run preview  # both parts, as CI makes them; needs the release tags
npm test && npm run check         # keeps the translations with their English pages
```

The build fails on a link to a page or to an anchor that does not exist. A new page of `docs/` needs one entry in
`docs/.vitepress/sidebar.mjs`, which the tests ask for.

`npm run check` fails when a translation changes a code block, and only warns when its English page changed after it was
translated. After translating or updating `docs/pt/<page>`, run `npm run record -- <page>`.

`npm run check` also checks that every `ORM…` diagnostic descriptor in `src/Goodb.Language/Diagnostics/` has an example
in `docs/diagnostics/examples/` (or is listed in `docs/diagnostics/missing-examples.txt`). Diagnostic pages are generated
at site build time and are not committed.

Whoever renames, splits or removes a page of `docs/` corrects the paths in `docs/pt/`, without translating anything:

- Renamed: move `docs/pt/<page>` to the new path and rename its key in `docs/pt/translations.json`, so it keeps the
  version that it was translated from.
- Split: the translation stays with the page that keeps the name, or follows the part that it translates, as for a rename.
- Removed: delete `docs/pt/<page>` and run `npm run record`, which drops the records of pages that are gone.

Then correct the links of the other pages of `docs/pt/` to it; the build names the dead ones.

## Where To Go Next

- [Documentation site](https://danfma.github.io/goodb/)
- [Documentation index](docs/index.md)
- [Getting started](docs/getting-started.md)
- [Capability status](docs/status.md)
- [Schema basics](docs/guides/schema-basics.md)
- [Types, constraints, and indexes](docs/guides/types-and-constraints.md)
- [References and collections](docs/guides/references-and-collections.md)
- [Queries](docs/guides/queries.md)
- [Shapes, joins, and subqueries](docs/guides/shapes-joins-and-subqueries.md)
- [Mutations](docs/guides/mutations.md)
- [Sessions and transactions](docs/guides/sessions-and-transactions.md)
- [Multi-tenancy](docs/guides/multi-tenancy.md)
- [Testing against a real PostgreSQL](docs/guides/testing.md): one database for each test, from a template. Run the
  application under test as a role that is no superuser, has no `BYPASSRLS` and owns no table: the others pass over
  every policy.
- [Migrations](docs/guides/migrations.md)
- [Custom types and database features](docs/guides/custom-types-and-database-features.md)
- [Groups, collections, functions, and raw SQL](docs/guides/advanced-units.md)
- [Existing databases](docs/guides/existing-databases.md)
- [Naming and generated code](docs/guides/naming-and-generated-code.md)
- [Diagnostics](docs/diagnostics/index.md)
- [Architecture](docs/architecture.md)
- [Design decisions](docs/design-decisions.md)

The documentation is derived from the SpecKit artifacts in `specs/` and the project constitution. See [docs/speckit-sources.md](docs/speckit-sources.md) for the source map.

## License

[MIT](LICENSE)

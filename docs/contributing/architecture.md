# Architecture

Goodb is organized as a multi-package .NET library with a Roslyn source generator and provider adapters. The architecture favors small capability boundaries and one-directional dependencies toward stable abstractions.

## Component Map

```text
src/
├── Goodb.Abstractions/        stable kernel contracts and low-level types
├── Goodb.Core/                runtime engine, sessions, diagnostics, schema apply
├── Goodb.Language/            front end of GoodbQL, without Roslyn: parsers, model, validation, naming, SQL
├── Goodb.LanguageServer/      the language server: diagnostics, colors of names, definition and hover
├── Goodb.Migrations/          migration engine
├── Goodb.SourceGeneration/    the source generator: C# emission and diagnostics for Roslyn
├── Goodb.Provider.PostgreSql/ PostgreSQL provider adapter
├── Goodb.Provider.Sqlite/     SQLite provider adapter
├── Goodb.Spatial.PostgreSql/  PostGIS/spatial companion package
├── Goodb.Tool/                command-line tool surface
├── Shared/                    source that several projects compile
└── StoredValues/              source of the stored form of values, compiled into both providers

samples/
└── Goodb.Sample.Quickstart/   generated-surface sample

tests/
├── Goodb.Core.Tests/
├── Goodb.Language.Tests/
├── Goodb.LanguageServer.Tests/
├── Goodb.SourceGeneration.Tests/
├── Goodb.Provider.PostgreSql.Tests/
├── Goodb.Spatial.PostgreSql.Tests/
├── Goodb.Aot.SmokeTests/
└── Goodb.Benchmarks/
```

## Dependency Direction

The intended dependency direction is inward:

```text
providers/tools/samples -> core/source generation -> abstractions
tool -> migrations, language, providers      (it reaches the internals of the first two: InternalsVisibleTo)
migrations -> language, abstractions
core -> abstractions                                 (it reaches the internals that run a batch: InternalsVisibleTo)
language server -> language
```

`Goodb.Abstractions` contains stable contracts and dependency-light types. Providers adapt concrete engines to those contracts. Generated code binds consumer projects to the public/generated-code contract, so generated shapes are treated as compatibility surface.

One reference goes against the picture, and only for packaging: `Goodb.Core` refers to `Goodb.SourceGeneration`, so that
the package of a provider brings the generator with it. The engine uses nothing of it (an alias keeps it from doing so by
accident), and generated code needs `Goodb.Abstractions` only.

## The Front End of GoodbQL

`Goodb.Language` reads GoodbQL: lexer, parsers, model, validation, naming, the lowering of entities to tables and the SQL
renderers. It has no dependency, so that a program that is not a compiler can read a schema.

The generator does not refer to it. It **compiles the same source files** into its own assembly, because an analyzer that
needs a second assembly fails to load where only the generator is handed over. Two rules follow:

- A source under `src/Goodb.Language` must build for `netstandard2.0` (in the generator) and `net10.0` (in the library),
  and uses no Roslyn. Its positions and diagnostics are its own; `Reporting/RoslynDiagnostics` of the generator turns
  them into Roslyn's.
- A new diagnostic goes into `AnalyzerReleases.Unshipped.md` of the generator as before. A test of `Goodb.Language`, not
  Roslyn's analyzer, checks that it did.

Its types are internal and keep the `Goodb.SourceGeneration` namespaces they had in the generator. It is a package
because `Goodb.Migrations` refers to it: the engine takes from it the column types, the key clauses and the byte limit of
names, and the data statements of a migration, planned as mutations and written by the renderers of the generated code
with a literal for each value. `Goodb.LanguageServer` asks it what is wrong with a project (`ProjectCheck` and
`MigrationCheck`), what each name of it names (`NameIndex`) and what there is to show of one (`Hovering`). The signature
of a unit in C# is derived once, in `UnitSignature`, for the generator and for a hover. The server uses its internals and
neither Roslyn nor MSBuild (specs/039-language-server).

## Abstraction Groups

The stable kernel is grouped by capability rather than generic "ports" terminology:

- `Entities`: entity binding support, the contract between a generated entity and the engine.
- `Sessions`: session, explicit transaction and session factory abstractions.
- `Querying`: SQL statements, compiled queries/commands, row materializers, field and collection readers, parameter writers, and
  `KeyedSet<T>`, the set that a query returns.
- `Providers`: data source, database session, SQL dialect/provider contracts.
- `Mapping`: type binding registries, and the values that both databases store alike (`UtcInstant`, `WallClockDateTime`,
  `StoredSet`).
- `Migrations`: the snapshot of the schema that generated code registers.

## Generation Pipeline

GoodbQL files are added to the project as source-generator inputs:

```text
.goql schema files
  -> schema parser/model       (Goodb.Language)
  -> validation                (Goodb.Language)
  -> generated entities and entity bindings

.goql query/mutation files
  -> unit parser/model         (Goodb.Language)
  -> SQL representation/rendering
  -> generated session extension methods
  -> generated materializers and parameter binders
```

SQL is produced at build time for the core query path. Runtime values are bound as parameters; the query/result shape is not built dynamically at runtime.

## Source Compiled Into Several Projects

Two folders of `src` are no project: their files are compiled into those that need them, as internal types, so that no
package has to publish what is only about how Goodb stores a value or asks a database.

- `StoredValues`: the JSON of a collection of values (specs/037-value-collections) and the text of the values in it,
  compiled into both providers. Another provider that stores collections as JSON takes the folder in the same way.
- `Shared/PostgreSql`: what the migrations and the provider both know of the database, such as the extensions and the
  lock of a schema. `Shared/Sqlite` has the text of a decimal in a column: of the projects of `src`, only the SQLite
  provider compiles it, and the tests of the migrations do too.

The data statements of migrations and the queries of views write their values as literals (`WrittenConstant`,
`SqliteWrittenLiteral`). They are in `Goodb.Language`, which runs inside the compiler and cannot compile those files, so
`WrittenConstantTests` holds what they write against what the providers store.

## Provider Boundary

PostgreSQL is the reference provider, and SQLite runs the same units without Docker:

- A SQL engine plugs in through a dialect: the generator renders one SQL text per dialect at build time, and the session
  says which of them it takes.
- A provider without SQL, such as one over NMemory, was considered and is not planned: it would need an execution strategy
  of its own, and what imitates PostgreSQL is not PostgreSQL. PostgreSQL is the focus, SQLite stays first class, and tests
  run on [a real PostgreSQL](../guides/testing.md).

The goal is that authored GoodbQL remains stable while provider-specific SQL details stay behind provider/dialect boundaries.

## Safety Model

Goodb avoids partially-loaded entities:

- A query returns a full entity or a distinct projection type.
- Projection types contain exactly the selected fields.
- An entity holds its columns and the keys of what it refers to; related data is read only by a query whose shape asks for it.
- There is no implicit lazy loading hidden behind property access.

Those choices follow the constitution's safe-by-default data access principle.

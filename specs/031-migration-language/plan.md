# Implementation Plan: The Language of Migrations

**Feature**: [spec.md](spec.md) | **Date**: 2026-12-25 | **Status**: waiting for the owner to approve the syntax

## Before starting

Everything the specification depends on is in `main` (checked on 2026-12-25, after 032). The data statements also need
literals of dates, times and `Uuid` in `where` (piece K of the [phases](spec.md#phases)).

## Structure

```text
src/Goodb.Language/          netstandard2.0, no Roslyn
  Syntax/                    lexer, the schema parser, the unit parser, the migration parser, the sql-block scanner
  Modeling/                  entity model, validation, naming, lowering to tables and constraints
  Replay/                    applying statements to a model; the diagnostics ORM230-239, ORM247, ORM248
  Sql/                       SQL IR and dialect renderers
src/Goodb.SourceGeneration/  compiles the same sources as Goodb.Language; maps diagnostics and locations to Roslyn
src/Goodb.Migrations/        net10.0; references Goodb.Language
  Authoring/                 replayed model vs project model -> statements (`create`), lock file, rebase
  Execution/                 statements -> operations -> SQL, apply, script, SQLite rebuild (the operations move here
                             from Abstractions)
  History/                   the history table, order check, baseline, mark
src/Goodb.Tool/              commands only; gains a reference to Goodb.Provider.Sqlite
```

`CREATE TABLE`, columns and constraints are rendered **only** by `Goodb.Language/Sql`; `Execution` uses it and adds the
`ALTER` statements. The DDL type maps and constraint rendering that `Goodb.Migrations` copies today go away.

The types of `Goodb.Language` are internal, since they are also compiled into the generator, with `InternalsVisibleTo` for
`Goodb.Migrations`, `Goodb.Tool` and the tests. No test project references both the generator's internals and the library's.

### Why a library, and why compiled into the generator

The compiler of the generator is needed at apply time (data statements), and already before that: the replay has to lower
entities to tables and names **exactly** as the generator does.

Two things were tried with throwaway probes (not committed):

- **The tool references the generator assembly.** It works: a `net10.0` program loaded the `netstandard2.0` assembly,
  parsed a schema and rendered `CREATE TABLE` for both dialects. It drags Roslyn with it (two assemblies, about 9 MB) and
  reaches internals.
- **The generator references a separate library.** A consumer that references only the generator project got
  `CS8784: Could not load file or assembly`. Every `ProjectReference` consumer would need a second analyzer reference.

So: one set of sources, in its own project, **also compiled into the generator** (`<Compile Include="..\Goodb.Language\**\*.cs" Exclude="..\Goodb.Language\bin\**;..\Goodb.Language\obj\**">`).
The tool references `Goodb.Language` and never the generator. Roslyn stays at the edge: today the parsers use `TextSpan`,
`LinePositionSpan` and `DiagnosticDescriptor`, and `LiteralValue` and the snapshot emitter use `SymbolDisplay`. The library
gets its own position and diagnostic types; C# emission stays in the generator.

### Data statements (what it takes)

1. The parser already exists; `insert`/`update`/`delete` without the unit around them.
2. The validators of `CommandEmitter` (assignments, filters, required members) move out of the C# emitter into `Modeling`.
3. A catalog built from the replayed model instead of from schema files.
4. A literal as an SQL value. In `where` and in assignments a literal becomes a C# expression bound as a parameter; for
   `@default` the generator already writes it into the SQL as each provider stores it (`ColumnDefaults`, `RenderFilled`,
   029). Data statements use that.

## Phases

In the specification: [Phases](spec.md#phases). Each piece is test first and ends green on both databases.

The random-schema harness of the earlier migration work (two schemas, migrate A to B, compare the catalog with a created B)
should be rewritten as a test of pieces F, G and I: the person's edits aside, it is the check of SC-001 and SC-002.

## Risks

| Risk | Answer |
| --- | --- |
| Derived names change in a later generator and an old directory gives other SQL | Golden fixtures of names (FR-009) |
| A SQLite rebuild loses something | Compare the real table first; refuse on anything unknown; test cascades |
| Npgsql splits or rewrites a hand-written body | A probe sent a multi-statement body with `$$`, `@>`, `:` and `$1` inside a string unharmed; piece G keeps such a test |
| Piece A is large and touches the generator | It changes no behaviour and goes alone |

## Facts checked while writing the spec

On PostgreSQL 17 and the SQLite of the provider's packages (3.54.0 reported), with throwaway code:

- PostgreSQL keeps constraint names when a column or table is renamed; `DROP NOT NULL` on a key column is `42P16`;
  `CREATE INDEX CONCURRENTLY` in a transaction, or in a batch of several statements, is `25001`; a new enum value used
  before commit is `55P04`; `DROP SCHEMA` of a non-empty schema is `2BP01`.
- SQLite runs `DROP NOT NULL` on a table with rows; cannot drop a `unique` constraint; ignores
  `PRAGMA foreign_keys` inside a transaction; with foreign keys on, `DROP TABLE` of a referenced table removed the rows of a
  child with `ON DELETE CASCADE`.
- SQLite 3.54.0 has no `RENAME CONSTRAINT` and no `SET DEFAULT`; it adds a column with a non-constant default only to
  an empty table.
- PostgreSQL 17 keeps one of two `unique` over the same columns in `CREATE TABLE`, the first written.
- Git conflicts on two appends to the lock, and on an edit of its last line against an append.

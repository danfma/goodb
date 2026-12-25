# Implementation Plan: The Language of Migrations

**Feature**: [spec.md](spec.md) | **Date**: 2026-12-25 | **Status**: waiting for the owner to approve the syntax

## Before starting

`028-annotations` and the fixes of `fix/migration-findings-on-main-ff` have to be in `main` (the reading of a project's
schema, from `fix/tool-reads-the-schema`, is already there). The data statements (phase G) also need
`016`/`025`.

## Structure

```text
src/Goodb.Language/          netstandard2.0, no Roslyn
  Syntax/                    lexer, the schema parser, the unit parser, the migration parser, the sql-block scanner
  Modeling/                  entity model, validation, naming, lowering to tables and constraints
  Replay/                    applying statements to a model; the diagnostics ORM180-189, ORM197, ORM198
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

So: one set of sources, in its own project, **also compiled into the generator** (`<Compile Include="..\Goodb.Language\**">`).
The tool references `Goodb.Language` and never the generator. Roslyn stays at the edge: today the parsers use `TextSpan`,
`LinePositionSpan` and `DiagnosticDescriptor`, and `LiteralValue` and the snapshot emitter use `SymbolDisplay`. The library
gets its own position and diagnostic types; C# emission stays in the generator.

### Data statements (what it takes)

1. The parser already exists; `insert`/`update`/`delete` without the unit around them.
2. The validators of `CommandEmitter` (assignments, filters, required members) move out of the C# emitter into `Modeling`.
3. A catalog built from the replayed model instead of from schema files.
4. **New**: a literal as an SQL value. Today a literal becomes a C# expression bound as a parameter. Each dialect has to
   write it as the provider would store it.

## Phases

Each ends green on both databases, test first.

| Phase | What | Proof |
| --- | --- | --- |
| A | Extract `Goodb.Language`; `//` comments | Generated output is byte-identical; all generator tests unchanged |
| B | Migration parser and `sql` scanner | Each row of the scanner table; disagreeing dialects refused; every error with its location |
| C | Replay and build checks; snapshot gains member names | Replay of `create` output equals the schema, over every schema of the repository |
| D | `create`, lock | The "What `create` writes" table, one test per row; a second `create` writes nothing |
| E | SQL, `apply`, history, `status`, `script`; remove the JSON pieces | PostgreSQL: catalog equals `EnsureCreated` (SC-001); rows survive (SC-002) |
| F | SQLite `apply`, with the rebuild | Same on SQLite; every refusal of the rebuild; cascading children survive |
| G | `rebase`, `baseline`, `mark` | The three stories as tests, with a real Git repository |
| H | Data statements | A row written by a migration is found by a query, per type and database |
| I | Grammars (tree-sitter, TextMate, VS Code, Zed), guides | `tooling/grammar` fixtures |

The random-schema harness of the earlier migration work (two schemas, migrate A to B, compare the catalog with a created B)
should be rewritten as a test of phases D to F: the person's edits aside, it is the check of SC-001 and SC-002.

## Risks

| Risk | Answer |
| --- | --- |
| Derived names change in a later generator and an old directory gives other SQL | Golden fixtures of names (FR-009) |
| A SQLite rebuild loses something | Compare the real table first; refuse on anything unknown; test cascades |
| Npgsql splits or rewrites a hand-written body | A probe sent a multi-statement body with `$$`, `@>`, `:` and `$1` inside a string unharmed; phase E keeps such a test |
| Phase A is large and touches the generator | It changes no behaviour and goes alone |

## Facts checked while writing the spec

On PostgreSQL 17 and the SQLite of the provider's packages (3.54.0 reported), with throwaway code:

- PostgreSQL keeps constraint names when a column or table is renamed; `DROP NOT NULL` on a key column is `42P16`;
  `CREATE INDEX CONCURRENTLY` in a transaction, or in a batch of several statements, is `25001`; a new enum value used
  before commit is `55P04`; `DROP SCHEMA` of a non-empty schema is `2BP01`.
- SQLite runs `DROP NOT NULL` on a table with rows; cannot drop a `unique` constraint; ignores
  `PRAGMA foreign_keys` inside a transaction; with foreign keys on, `DROP TABLE` of a referenced table removed the rows of a
  child with `ON DELETE CASCADE`.
- Git conflicts on two appends to the lock, and on an edit of its last line against an append.

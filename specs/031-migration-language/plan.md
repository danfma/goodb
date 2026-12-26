# Implementation Plan: The Goodb Migration Language

**Feature**: [spec.md](spec.md) | **Date**: 2026-12-25 | **Status**: approved by the owner on 2026-12-25; built (the [phases](spec.md#phases) say what each piece was)

## Before starting

Everything the specification depends on is in `main` (checked on 2026-12-25, after 032). The data statements (second phase) need literals of dates, times
and `Uuid` in `where` (piece K of the [phases](spec.md#phases)).

## Structure

```text
src/Goodb.Language/          net10.0, no Roslyn; its sources also compile as netstandard2.0 in the generator
  Parsing/                   lexer, the schema parser, the unit parser, the migration parser, the sql-block scanner
  Schema/                    entity model rules, constraint names, lowering to tables and constraints
  Expressions/               translation of expressions to the SQL IR
  Diagnostics/               the rules and locations, without Roslyn
  Migrations/Files/          names, numbers and the lock of a directory of migrations
  Replay/                    applying statements to a model
  Ir/                        SQL IR and dialect renderers
  Emit/                      the naming convention, and what naming takes from C#
src/Goodb.SourceGeneration/  compiles the same sources as Goodb.Language; maps diagnostics and locations to Roslyn
src/Goodb.Migrations/        net10.0; references Goodb.Language
  Files/                     reading a directory of migrations and replaying it, for no database in particular
  Authoring/                 replayed model vs project model -> statements (`create`, and what `status` calls drift),
    Comparison/ Matching/    lock file, rebase; its parts: comparing, matching, planning, writing the text, and the
    Planning/ Writing/       directory on disk
    Rebasing/ Files/
  Translation/               the steps of a replay -> tables before and after -> database changes, with the port for
    PostgreSql/ Sqlite/      what a database decides of it, and what each of the two decides
  Changes/                   the database changes, neutral; PostgreSql/ for their SQL, Sqlite/ for those that are only of
    PostgreSql/ Sqlite/      SQLite, whose SQL is chosen where it is applied
  Applying/                  a directory prepared for a database, the order that database got it in, apply and script,
    PostgreSql/ Sqlite/      behind ports; one of each for the lock, the history, the SQL and the looking up of tables, and
                             in Sqlite/ the rebuild of a table with its guards
  Recording/                 baseline and mark
  Status/                    status
src/Goodb.Tool/              commands only; gains a reference to Goodb.Provider.Sqlite
src/Shared/                  a source compiled into two assemblies that have none in common for it
```

`CREATE TABLE`, columns and constraints are rendered **only** by `Goodb.Language/Ir`; `Changes` uses it and adds the
`ALTER` statements. The DDL type maps that `Goodb.Migrations` copied went away in piece C; its rendering of a check,
which started from the text in a snapshot, went with the JSON engine in H.

The types of `Goodb.Language` are internal, since they are also compiled into the generator, with `InternalsVisibleTo` for
`Goodb.Migrations`, `Goodb.Tool`, the language server and the tests. No test project references both the generator's internals and the library's.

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
2. The validators of `CommandEmitter` (assignments, filters, required members) move out of the C# emitter into `Schema`.
3. A catalog built from the replayed model instead of from schema files.
4. A literal as an SQL value. In `where` and in assignments a mutation binds it as a parameter; a data statement has the
   statement that the planner gives written by the same renderer (`RenderWritten`), with a literal of the type and form of
   that parameter in its place (`PostgreSqlBoundLiteral`, `SqliteBoundLiteral`).

## The databases behind the ports

A database is behind `Applying/IMigrationDatabase`, which gives what is its own: the decisions of the translation
(`Translation/IDatabaseTranslation`: what it keeps of a table, when names clash, which changes take the tables of one
state to the next), the writer of those changes, the lock, the history, the script and the looking up of tables.
`Translation/PostgreSql` and `Applying/PostgreSql` are what PostgreSQL gives, and `Translation/Sqlite` and
`Applying/Sqlite` what SQLite does. A change of SQLite carries its table before and after it, which a rebuild needs.

What the ports still leave, now that SQLite is behind them:

- What is prepared says its database, but the connection comes apart from it: `MigrationApplier`, `MigrationRecorder`
  and `MigrationStatusReader` can be given that of another, which only the adapter refuses. The tool takes both from one `DatabaseTarget`.
- A rebuild is a statement whose SQL is only known where it runs: `SqliteStatementExecution` and `SqliteScriptText` tell it
  by its type. With a third database, running one whole migration moves behind a port.
- `TranslatedUnit` holds the tables before and after each unit, and nothing but tests reads them.
- Finding two keys or two columns of one name is written for each database.
- `DropConstraint.OthersRemain` is there for the `unique`s that PostgreSQL folds, and `SchemaNames` takes `public` for a
  schema of every database.
- `RowsThatRefuse` asks for a SQLSTATE, which SQLite does not have, and `HistorySchema` holds the name rules of PostgreSQL.
- `PreparedMigration` asks the writer whether a `sql` block is one statement, and `MigrationRefusal` words some failures
  as PostgreSQL's. What a `declare` drops is named as PostgreSQL names it, also on SQLite.

## Phases

In the specification: [Phases](spec.md#phases), with the files, types and tests of pieces A, C, D and E. Each piece is
test first and ends green on both databases. H, the switch of the commands to the new engine and the removal of the JSON
one, is done: [Piece H](spec.md#piece-h).

The random-schema harness of the earlier migration work (two schemas, migrate A to B, compare the catalog with a created B)
should be rewritten as a test of pieces F, G and I: the person's edits aside, it is the check of SC-001 and SC-002.

## Risks

| Risk | Answer |
| --- | --- |
| Derived names change in a later generator and an old directory gives other SQL | Golden fixtures of names (FR-009) |
| A later SQLite refuses to drop a foreign key in place, which it does not document | A test pins it on the library in use; `apply` falls back to the rebuild |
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
- SQLite 3.54.0 drops a **named** foreign key with `ALTER TABLE … DROP CONSTRAINT`, written for one column or for the
  table, with rows, inside a transaction with foreign keys on, and rolls it back; `integrity_check` stays `ok`. Its pages
  (read on 2026-12-25) document `DROP CONSTRAINT` for `NOT NULL` and `check` only. It refuses a key without a name, a
  `unique`, a primary key and `ADD CONSTRAINT … FOREIGN KEY`. `DROP COLUMN` is refused while a table-level key names the
  column, and runs once the key is dropped.
- A commit succeeds after `foreign_key_check` returned rows. `DROP TABLE` of a table that a view or trigger names succeeds
  and leaves it broken; a later rename or `DROP COLUMN` then fails. With rows that refer through a foreign key,
  `DROP TABLE` of the referred table fails.
- PostgreSQL 17 refuses `DROP TABLE` (`2BP01`) while a foreign key, a view or a column of the row type refers; adding a
  foreign key over rows that refer to nothing is `23503`.
- PostgreSQL 17 keeps one of two `unique` over the same columns in `CREATE TABLE`, the first written.
- Git conflicts on two appends to the lock, and on an edit of its last line against an append.

# Implementation Plan: The Goodb Migration Language

**Feature**: [spec.md](spec.md) | **Date**: 2026-12-25 | **Status**: approved by the owner on 2026-12-25; pieces A, C, D and E are next

## Before starting

Everything the specification depends on is in `main` (checked on 2026-12-25, after 032). Piece A is being built on
`031-language-library`. The data statements (second phase) need literals of dates, times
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
    PostgreSql/              what a database decides of it, and what PostgreSQL decides
  Changes/                   the database changes, neutral; PostgreSql/ for their SQL
  Applying/                  a directory prepared for a database, the order that database got it in, apply and script,
    PostgreSql/              behind ports; PostgreSql/ for the lock, the history, the SQL and the looking up of tables
  Recording/                 baseline and mark
  Status/                    status
  (Baseline/, History/, MigrationDdl/ and the files at the root are the JSON engine, which goes in H)
src/Goodb.Tool/              commands only; gains a reference to Goodb.Provider.Sqlite
src/Shared/                  a source compiled into two assemblies that have none in common for it
```

`CREATE TABLE`, columns and constraints are rendered **only** by `Goodb.Language/Ir`; `Changes` uses it and adds the
`ALTER` statements. The DDL type maps that `Goodb.Migrations` copies today go away in piece C; its rendering of a check,
which starts from the text in a snapshot, goes with the JSON engine in H.

The types of `Goodb.Language` are internal, since they are also compiled into the generator, with `InternalsVisibleTo` for
`Goodb.Migrations` and the tests. No test project references both the generator's internals and the library's.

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
4. A literal as an SQL value. In `where` and in assignments a literal becomes a C# expression bound as a parameter; for
   `@default` the generator already writes it into the SQL as each provider stores it (`ColumnDefaults`, `RenderFilled`,
   029). Data statements use that.

## What piece I still meets

A database is behind `Applying/IMigrationDatabase`, which gives what is its own: the decisions of the translation
(`Translation/IDatabaseTranslation`: what it keeps of a table, when names clash, which changes take the tables of one
state to the next), the writer of those changes, the lock, the history, the script and the looking up of tables.
`Translation/PostgreSql` and `Applying/PostgreSql` are what PostgreSQL gives. A translation carries, for each unit, the
tables before and after it, which a database that rebuilds a table needs.

What SQLite still needs:

- `IChangeWriter` writes all the SQL before a database is opened, from the changes alone. SQLite has to look at the real
  table to choose between altering it in place and rebuilding it, and a refused statement has to lead to the rebuild:
  running one whole migration has to move behind a port, with the `foreign_key_check` before its commit and the SQL that
  the history records.
- `IRunLock` is a lock of a session that lives through several transactions and can be asked about. SQLite has no
  advisory lock: what takes its place is to be decided.
- That port has to get the units and not the changes alone: `PreparedDirectory` flattens them today, so the tables before
  and after do not reach what runs. Nor do they say which column became which, or what the existing rows get, and a
  rebuild copies rows by both: `MemberOrigins` and the fills go with them.
- Switching the foreign keys off does nothing on SQLite inside a transaction, and `MigrationRun` begins one before it
  prepares the session. It also records the SQL before running it, when SQLite does not know yet what will run.
- A reference whose target is created by a later statement has no foreign key in the `PhysicalTable` of its own creation,
  only the name of the member in `References`: the key comes with the target, and would be a rebuild of a table just
  created. The table has to say which keys wait for their target.
- `PreparedMigration.Unwritable` stops `apply` and `script` alike. A rebuild is refused by `script` alone, and
  `IScriptText` cannot refuse.
- `MigrationApplier` and `MigrationScript` take the database and, apart from it, migrations prepared for one: with two
  databases they have to come from the same place.
- Some of `Translation/PostgreSql` is of the language and not of PostgreSQL, and moves up before it is written twice: the
  pairing of columns by member, the refusals of `ORM243`, and the finding of two keys or two columns of one name.
- `DropConstraint.OthersRemain` is there for the `unique`s that PostgreSQL folds, and `SchemaNames` takes `public` for a
  schema of every database.
- `ORM244` is told from the SQLSTATE of the failure, and `HistorySchema` holds the name rules of PostgreSQL.
- `PreparedMigration` asks the writer whether a `sql` block is one statement, and `MigrationRefusal` words some failures
  as PostgreSQL's.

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

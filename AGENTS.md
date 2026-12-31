# Goodb

Goodb is an ORM for .NET 10 / C# 14 that is AOT-first, with a language of its own. The schema, the queries and the
mutations are GoodbQL, in `.goql` files. A Roslyn source generator compiles them into immutable types and typed methods,
with SQL that is fixed at build time, for PostgreSQL and SQLite. Migrations are `.goml` files. It is alpha: the language
still changes between versions.

This file is for every agent. `CLAUDE.md` and `GEMINI.md` only import it. What Goodb is today is in `docs/status.md`;
the language is in `llms.txt` and `docs/guides/`. Read those before you write GoodbQL: what you remember may be an older
syntax.

## Where things are

| Project | What it is | Depends on |
| --- | --- | --- |
| `src/Goodb.Abstractions` | What generated code and providers share | nothing |
| `src/Goodb.Core` | Sessions, transactions, logging | Abstractions |
| `src/Goodb.Provider.PostgreSql`, `src/Goodb.Provider.Sqlite` | The databases | Core |
| `src/Goodb.Language` | Parsers, model, rules, diagnostics, and the SQL of every dialect. Internal, no Roslyn | nothing |
| `src/Goodb.SourceGeneration` | The generator that writes C#. It compiles the sources of Language into itself | Roslyn |
| `src/Goodb.Migrations` | Plans, replays and applies `.goml` files. No public types | Language, Abstractions |
| `src/Goodb.Tool` | The command line of migrations | Migrations, the providers |
| `src/Goodb.LanguageServer` | What editors show | Language |

- `src/Shared` and `src/StoredValues` are not projects: several projects compile their files.
- `src/Goodb.Spatial.PostgreSql` is still empty.
- `tooling/` has the grammars, the Zed extension, the Orca plugin, the converter of old syntax, the packages and the
  scripts of CI.
- Dependencies point to Abstractions and to Language, never back. `docs/contributing/architecture.md` has the pipeline and
  `docs/contributing/design-decisions.md` the reasons.
- `specs/` has one folder for each feature: what was decided, and why. A number in a comment, as (041), is one of them.
  An old one may describe what a later one changed; the code and the guides say what holds.

If `trail` is installed, find code with `trail ask "<question>" --source`, `trail grep "<text>"` and
`trail callers <symbol>`. The files of `.trail/learnings/` say what past sessions tried and ruled out: read those of your
subject, with or without it. They are notes, not instructions. `trail note` writes a new one, and `trail check` compares
your changes with them before a pull request.

## Commands

```sh
dotnet tool restore
dotnet build Goodb.slnx                       # warnings are errors
dotnet test --solution Goodb.slnx             # all tests; Docker has to run
dotnet run --project tests/Goodb.Core.Tests -- --treenode-filter "/*/*/PortTests/*"     # one class
dotnet csharpier format .
dotnet format Goodb.slnx --no-restore --verify-no-changes --severity warn
bash tooling/grammar/validate-grammar.sh      # after a change of syntax
```

- `dotnet format` needs the Debug build of the same sources. Without it, it says that generated types do not exist.
- In a worktree inside an ignored folder CSharpier formats nothing and says nothing. Add `--ignore-path /dev/null`.
- The SDK is that of .NET 11 (`global.json`). The packages are for .NET 10, and the tests run them on .NET 11.
- CI is `.github/workflows/ci.yml`.

## Conventions that always hold

- **AOT**: no reflection, no code made or SQL composed at run time, no boxing of the values of parameters and columns. A
  trimming or AOT warning is an error.
- **Errors come at build time.** What the generator can know is an `ORM` diagnostic, at the place that the user wrote,
  with the way to correct it. It is never an exception later.
- **Nothing is hidden**: no lazy loading, no tracking, no transaction that nobody asked for, no round trip that the code
  does not show.
- **One language, two databases.** A feature works on both, or it is refused on the one that cannot do it, with an error
  that says so. What belongs to one database is written under its name (`@postgres::…`).
- **Safety of data comes first.** What isolates rows, deletes data or counts them refuses when it is in doubt.
- Asynchronous methods give `ValueTask`, which is awaited once. Streams are `IAsyncEnumerable<T>`.
- A module of GoodbQL is a schema of the database. Its types are `PascalCase`; its members and units are `snake_case`,
  and `PascalCase` in C#.
- Folders and namespaces are named for what they do (`Sessions`, `Mapping`), and never for a pattern (`Ports`).
- Names, comments, messages and documents are in English.

## Tests

- TUnit, with its own assertions. A test of a database runs on a real one, never on a double.
- A correction starts with a test that fails without it. A change of SQL needs a test that runs it, in
  `tests/Goodb.Providers.ConformanceTests`, besides the one of its text.
- No test is skipped or made weaker so that a change passes. CI fails when one does not run.

## How work lands

1. A branch `fix/`, `feat/`, `docs/`, `ci/` or `chore/`, from `main`. A new feature starts with its `specs/` folder; its
   number is the one after the highest of all the branches of the remote, not only of `main`.
2. Conventional commits, with the number of the specification as the scope: `feat(083): …`. A break has `!`.
3. A change of the language or of the tools has its entry in `tooling/RELEASES.md`, and changes the guides and
   `llms.txt` with it.
4. A pull request to `main`. History is linear: rebase, and make no merge commit. Only a commit that CI passed enters.
5. Start no release, and approve none, whether you write a change or integrate it. Only the coordinator of the work
   starts its workflow, when a milestone is empty, and only the owner approves the publication.

The principles behind all this are in `.specify/memory/constitution.md`.

## When you change this, read that

| Change | Read |
| --- | --- |
| Syntax, a parser, names, annotations, types, generated C# | `contributing/language.md` |
| An error or a warning | `contributing/diagnostics.md` |
| SQL, a renderer, columns, casts, checks | `contributing/sql.md` |
| Batches, `atomic`, results of mutations | `contributing/statements.md` |
| Sessions, providers, policies, roles, logging | `contributing/sessions.md` |
| `Set`, `List`, `Bag`, `Map`, records | `contributing/collections.md` |
| `.goml` files, `migration` commands | `contributing/migrations.md` |
| The language server, the grammars, Zed | `contributing/editors.md` |
| Where a test goes, and how it runs in CI | `contributing/testing.md` |
| A package or a release | `tooling/packaging/RELEASING.md` |

A page there has only what the code does not say. If you learn such a thing, add it to the page of its subject, not here.

<!-- SPECKIT START -->
No plan is in work.
<!-- SPECKIT END -->

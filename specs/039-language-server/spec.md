# Feature 039 – Language Server

## What it does

`goodb-language-server` (`src/Goodb.LanguageServer`) speaks LSP over its standard streams and shows, while a file is
written, the diagnostics that the build would report: of the schema and the units of each project with an open file, of
its migrations and of their lock. This first slice does nothing else.

It is a native AOT executable, and the .NET tool `Goodb.LanguageServer` (one package for each platform, and `any` for
the rest). It uses `Goodb.Language` and neither Roslyn nor MSBuild: `ProjectCheck.Run` for schema and units,
`MigrationCheck.Run` for migrations. No rule is written in the server; its only diagnostic of its own is
`analysis-failed`: the library is asked about all the files of a project at once, so when it throws, each of them is
given it, the schema and units or the migrations, whichever call it was.

## Which files are a project

A file belongs to the nearest folder above it with a `.csproj` whose build takes it. What the build takes is what the
SDK and `Goodb.SourceGeneration.targets` take by default: every `.goql`, and the migrations and lock of `migrations/`,
but nothing below the topmost `bin` and `obj`, below a folder whose name starts with a dot, or, in the web SDKs, below
`node_modules`, `jspm_packages` and `bower_components`. `RootNamespace`, `GoodbNamingConvention` and
`GoodbMigrationChecks` are read from the project file and the nearest `Directory.Build.props`. A `.goql`, or any other
document opened as one, of no project is judged alone; a migration or a lock of none is not judged. A project stays
loaded, and its problems shown, after its last document is closed; it goes with its project file.
`tests/Goodb.LanguageServer.Tests/Storage/BuildFilesTests` holds the choice of files against MSBuild.

Not read: MSBuild conditions (a property in a conditional group is left out), imports, `EnableDefaultGoodbItems=false`
and `EnableDefaultItems=false`, a `DefaultItemExcludes` of the project, files listed as `AdditionalFiles` and `Link`s,
and what changes the severity of a diagnostic or silences it (`NoWarn`, `TreatWarningsAsErrors`, `.editorconfig`). In
such a project the server may say something else than the build. At most 20,000 folders of a project are read. A project
that sets `EnableDefaultGoodbItems` to `false` and lists its files is read as if it did not, and of several project
files in one folder the first by name counts. The rules are those of the version of the server, which it does not
compare with the version of `Goodb.SourceGeneration` in the project: keep both the same.

## Threads, and what each owns

| Thread | Owns |
|---|---|
| Messages | Reads the input and fills the queue; it touches nothing else. |
| Main (session) | The protocol: lifecycle, the open documents and their texts, what changed on the disk. It hands immutable states to the diagnosis. |
| Diagnosis | The projects, what is kept between two states, the disk, and what was told to the client. 16 MB of stack, for the parsers go down with the nesting of a text. |

The writer of messages is shared, and locks.

## Invariants

- **Never less than the build**, in the projects whose settings it reads (above). The server says every diagnostic of
  the generator, with the same code, message and place. It says more only where the generator writes a file as a whole
  and stays silent: the units of a file with a syntax error, and of a file where a unit reaches an entity that lacks
  members. `tests/Goodb.SourceGeneration.Tests/Agreement` holds this over the schemas of the repository, broken with a
  fixed seed. Places differ only where the protocol cannot say them: past the end of a file, and inside a surrogate
  pair.
- **The library orders the rules.** Each diagnosis calls it with all the texts of the project.
- **The last state wins.** A newer one cancels the diagnosis that runs, and nothing older is published after it. One
  that follows a cancelled one is left to end, or one who types faster than a diagnosis takes would get no answer.
- **What is kept changes nothing.** Of the projects it has loaded, the server says what one that was just started, and
  opened the same projects, would say.
- Positions are UTF-16, or UTF-8 when the client offers it.
- The extension of the migration files comes from `MigrationFileName.Extension`.

## Limits

On the native executable. `tooling/language-server/measure.py` measures them and fails on one that is exceeded; it is
run by hand, on a machine at rest.

| What | Limit |
|---|---|
| `initialize`, the executable started directly | 50 ms |
| An edit until its problem, project of the conformance tests | 100 ms |
| The executable | 10 MB |

## Slices that follow, in this order

1. Diagnostics (this feature).
2. The symbols of the project.
3. An index, go to definition and hover; `StreamJsonRpc` replaces the transport, for requests that run together and are
   cancelled.
4. Semantic tokens.
5. Migrations.
6. Find references.
7. Completion.
8. Rename.
9. Format.
10. Code actions.
11. Document symbols.

Also open: releases of the executable for each platform, which the Zed extension could then download.
